use std::cell::RefCell;
use std::cmp::Reverse;
use std::collections::{HashMap, HashSet};
use std::fs::{self, File, OpenOptions};
use std::io::{self, BufReader, Read, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicI32, AtomicUsize, Ordering};
use std::sync::Arc;
use zip::ZipArchive;

pub const OK: i32 = 0;
pub const FAILED: i32 = 1;
pub const CANCELLED: i32 = 2;

const PARALLEL_MIN_BYTES: u64 = 4 * 1024 * 1024;
const PARALLEL_MIN_FILES: usize = 32;
const MAX_THREADS: usize = 8;
const READ_BUFFER: usize = 64 * 1024;
const WRITE_BUFFER: usize = 1024 * 1024;

static HELPERS: AtomicUsize = AtomicUsize::new(0);

thread_local! {
    static LAST_ERROR: RefCell<String> = const { RefCell::new(String::new()) };
}

#[derive(Debug)]
pub enum ExtractError {
    Cancelled,
    Failed(String),
}

impl From<io::Error> for ExtractError {
    fn from(e: io::Error) -> Self {
        ExtractError::Failed(e.to_string())
    }
}

impl From<zip::result::ZipError> for ExtractError {
    fn from(e: zip::result::ZipError) -> Self {
        ExtractError::Failed(e.to_string())
    }
}

pub enum EntryName {
    Skip,
    Unsafe,
    Path(String, bool),
}

pub fn normalize_entry_name(name: &str) -> EntryName {
    let unified = name.replace('\\', "/");
    let is_dir = unified.ends_with('/');
    let mut parts = Vec::new();
    for part in unified.split('/') {
        if part.is_empty() || part == "." {
            continue;
        }
        if part == ".."
            || part.chars().any(|character| character.is_control() || matches!(character, ':' | '<' | '>' | '"' | '|' | '?' | '*'))
            || part.ends_with(['.', ' '])
            || windows_reserved_name(part)
        {
            return EntryName::Unsafe;
        }
        parts.push(part);
    }
    if parts.is_empty() {
        return EntryName::Skip;
    }
    EntryName::Path(parts.join("/"), is_dir)
}

fn windows_reserved_name(component: &str) -> bool {
    let base = component.split('.').next().unwrap_or_default().trim_end_matches(['.', ' ']).to_ascii_uppercase();
    matches!(base.as_str(), "CON" | "PRN" | "AUX" | "NUL" | "CONIN$" | "CONOUT$")
        || ["COM", "LPT"].iter().any(|prefix| {
            base.strip_prefix(prefix).is_some_and(|suffix| {
                matches!(suffix, "1" | "2" | "3" | "4" | "5" | "6" | "7" | "8" | "9" | "¹" | "²" | "³")
            })
        })
}

#[derive(Clone)]
struct SharedFile {
    file: Arc<File>,
    length: u64,
    position: u64,
}

impl SharedFile {
    fn open(path: &Path) -> io::Result<Self> {
        let file = File::open(path)?;
        let length = file.metadata()?.len();
        Ok(Self { file: Arc::new(file), length, position: 0 })
    }
}

impl Read for SharedFile {
    fn read(&mut self, buffer: &mut [u8]) -> io::Result<usize> {
        #[cfg(windows)]
        let read = std::os::windows::fs::FileExt::seek_read(&*self.file, buffer, self.position)?;
        #[cfg(unix)]
        let read = std::os::unix::fs::FileExt::read_at(&*self.file, buffer, self.position)?;
        self.position += read as u64;
        Ok(read)
    }
}

impl Seek for SharedFile {
    fn seek(&mut self, target: SeekFrom) -> io::Result<u64> {
        let position = match target {
            SeekFrom::Start(position) => Some(position),
            SeekFrom::End(offset) => self.length.checked_add_signed(offset),
            SeekFrom::Current(offset) => self.position.checked_add_signed(offset),
        };
        self.position = position.ok_or(io::ErrorKind::InvalidInput)?;
        Ok(self.position)
    }
}

type Archive = ZipArchive<BufferedFile>;

struct BufferedFile(BufReader<SharedFile>);

impl BufferedFile {
    fn new(file: SharedFile) -> Self {
        Self(BufReader::with_capacity(READ_BUFFER, file))
    }
}

impl Clone for BufferedFile {
    fn clone(&self) -> Self {
        Self::new(self.0.get_ref().clone())
    }
}

impl Read for BufferedFile {
    fn read(&mut self, buffer: &mut [u8]) -> io::Result<usize> {
        self.0.read(buffer)
    }
}

impl Seek for BufferedFile {
    fn seek(&mut self, target: SeekFrom) -> io::Result<u64> {
        self.0.seek(target)
    }
}

struct Item {
    index: usize,
    target: PathBuf,
    size: u64,
}

struct Helper;

impl Helper {
    fn claim(limit: usize) -> Option<Self> {
        HELPERS
            .try_update(Ordering::Relaxed, Ordering::Relaxed, |active| (active < limit).then_some(active + 1))
            .ok()
            .map(|_| Self)
    }
}

impl Drop for Helper {
    fn drop(&mut self) {
        HELPERS.fetch_sub(1, Ordering::Relaxed);
    }
}

fn ensure_directory(root: &Path, relative: &Path, ready: &mut HashSet<PathBuf>) -> Result<(), ExtractError> {
    let mut current = root.to_path_buf();
    for component in relative.components() {
        current.push(component);
        if !ready.contains(&current) {
            ensure_one_directory(&current)?;
            ready.insert(current.clone());
        }
    }
    Ok(())
}

fn ensure_one_directory(path: &Path) -> Result<(), ExtractError> {
    match fs::symlink_metadata(path) {
        Ok(metadata) if metadata.file_type().is_symlink() || !metadata.is_dir() => {
            Err(ExtractError::Failed("Extraction path contains a link or file".into()))
        }
        Ok(_) => Ok(()),
        Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(fs::create_dir_all(path)?),
        Err(error) => Err(error.into()),
    }
}

fn create_target(path: &Path) -> Result<File, ExtractError> {
    match OpenOptions::new().write(true).create_new(true).open(path) {
        Err(error) if error.kind() == io::ErrorKind::AlreadyExists => {
            if fs::symlink_metadata(path).is_ok_and(|metadata| metadata.file_type().is_symlink() || !metadata.is_file()) {
                return Err(ExtractError::Failed("Extraction target is not a regular file".into()));
            }
            Ok(File::create(path)?)
        }
        result => Ok(result?),
    }
}

fn plan(archive: &mut Archive, root: &Path, filter: Option<&HashSet<String>>, stop: &dyn Fn() -> bool) -> Result<Vec<Item>, ExtractError> {
    let mut ready = HashSet::new();
    let mut items: Vec<Item> = Vec::with_capacity(archive.len());
    let mut places: HashMap<String, usize> = HashMap::with_capacity(archive.len());
    for index in 0..archive.len() {
        if stop() {
            return Err(ExtractError::Cancelled);
        }
        let entry = archive.by_index_raw(index)?;
        let name = entry.name()?;
        let (relative, is_dir) = match normalize_entry_name(&name) {
            EntryName::Skip => continue,
            EntryName::Unsafe => return Err(ExtractError::Failed(format!("Unsafe entry path {name}"))),
            EntryName::Path(relative, is_dir) => (relative, is_dir || entry.is_dir()),
        };
        if filter.is_some_and(|filter| is_dir || !filter.contains(&relative.to_lowercase())) {
            continue;
        }
        let key = if cfg!(windows) { relative.to_lowercase() } else { relative.clone() };
        let relative = Path::new(&relative);
        if is_dir {
            ensure_directory(root, relative, &mut ready)?;
            continue;
        }
        if let Some(parent) = relative.parent() {
            ensure_directory(root, parent, &mut ready)?;
        }
        let item = Item { index, target: root.join(relative), size: entry.size() };
        match places.get(&key) {
            Some(&place) => items[place] = item,
            None => {
                places.insert(key, items.len());
                items.push(item);
            }
        }
    }
    Ok(items)
}

fn read_full(source: &mut impl Read, buffer: &mut [u8]) -> io::Result<usize> {
    let mut filled = 0;
    while filled < buffer.len() {
        match source.read(&mut buffer[filled..]) {
            Ok(0) => break,
            Ok(read) => filled += read,
            Err(error) if error.kind() == io::ErrorKind::Interrupted => {}
            Err(error) => return Err(error),
        }
    }
    Ok(filled)
}

fn extract_item(archive: &mut Archive, item: &Item, buffer: &mut Vec<u8>) -> Result<(), ExtractError> {
    let mut entry = archive.by_index(item.index)?;
    let mut target = create_target(&item.target)?;
    if item.size >= WRITE_BUFFER as u64 {
        target.set_len(item.size)?;
    }
    let wanted = (item.size + 1).min(WRITE_BUFFER as u64) as usize;
    if buffer.len() < wanted {
        buffer.resize(wanted, 0);
    }
    loop {
        let read = read_full(&mut entry, buffer)?;
        target.write_all(&buffer[..read])?;
        if read < buffer.len() {
            return Ok(());
        }
    }
}

fn work(mut archive: Archive, items: &[Item], next: &AtomicUsize, failed: &AtomicBool, cancel: &(dyn Fn() -> bool + Sync)) -> Result<(), ExtractError> {
    let mut buffer = Vec::new();
    while let Some(item) = items.get(next.fetch_add(1, Ordering::Relaxed)) {
        if failed.load(Ordering::Relaxed) || cancel() {
            return Err(ExtractError::Cancelled);
        }
        if let Err(error) = extract_item(&mut archive, item, &mut buffer) {
            failed.store(true, Ordering::Relaxed);
            return Err(error);
        }
    }
    Ok(())
}

pub fn extract(
    zip_path: &Path,
    dest: &Path,
    filter: Option<&HashSet<String>>,
    cancel: &(dyn Fn() -> bool + Sync),
) -> Result<(), ExtractError> {
    ensure_one_directory(dest)?;
    let mut archive = ZipArchive::new(BufferedFile::new(SharedFile::open(zip_path)?))?;
    let mut items = plan(&mut archive, dest, filter, cancel)?;
    items.sort_by_key(|item| Reverse(item.size));
    let total = items.iter().fold(0u64, |sum, item| sum.saturating_add(item.size));
    let cores = std::thread::available_parallelism().map_or(1, |count| count.get());
    let wanted = if total >= PARALLEL_MIN_BYTES || items.len() >= PARALLEL_MIN_FILES { cores.min(MAX_THREADS).min(items.len()) } else { 1 };
    let (next, failed) = (AtomicUsize::new(0), AtomicBool::new(false));
    let results: Vec<Result<(), ExtractError>> = std::thread::scope(|scope| {
        let threads: Vec<_> = (1..wanted)
            .map_while(|_| Helper::claim(cores))
            .filter_map(|helper| {
                let archive = archive.clone();
                let (items, next, failed) = (&items, &next, &failed);
                std::thread::Builder::new()
                    .spawn_scoped(scope, move || {
                        let _helper = helper;
                        work(archive, items, next, failed, cancel)
                    })
                    .ok()
            })
            .collect();
        let own = work(archive, &items, &next, &failed, cancel);
        threads
            .into_iter()
            .map(|thread| thread.join().unwrap_or_else(|_| Err(ExtractError::Failed("Extraction thread panicked".into()))))
            .chain([own])
            .collect()
    });
    let mut cancelled = cancel();
    for result in results {
        match result {
            Err(ExtractError::Cancelled) => cancelled = true,
            result => result?,
        }
    }
    if cancelled { Err(ExtractError::Cancelled) } else { Ok(()) }
}

unsafe fn utf16_string(ptr: *const u16, len: usize) -> Option<String> {
    if ptr.is_null() {
        return None;
    }
    String::from_utf16(std::slice::from_raw_parts(ptr, len)).ok()
}

fn set_error(message: String) {
    LAST_ERROR.with(|e| *e.borrow_mut() = message);
}

#[no_mangle]
pub extern "C" fn vp_version() -> u32 {
    1
}

#[no_mangle]
pub unsafe extern "C" fn vp_extract(
    zip_ptr: *const u16,
    zip_len: usize,
    dest_ptr: *const u16,
    dest_len: usize,
    filter_ptr: *const u16,
    filter_len: usize,
    cancel_flag: *const AtomicI32,
) -> i32 {
    let outcome = std::panic::catch_unwind(|| {
        let zip_path = utf16_string(zip_ptr, zip_len).ok_or_else(|| ExtractError::Failed("Invalid archive path".into()))?;
        let dest = utf16_string(dest_ptr, dest_len).ok_or_else(|| ExtractError::Failed("Invalid destination path".into()))?;
        let filter: Option<HashSet<String>> = if filter_ptr.is_null() {
            None
        } else {
            let text = utf16_string(filter_ptr, filter_len).ok_or_else(|| ExtractError::Failed("Invalid filter".into()))?;
            Some(
                text.split('\n')
                    .filter_map(|line| match normalize_entry_name(line) {
                        EntryName::Path(name, _) => Some(name.to_lowercase()),
                        _ => None,
                    })
                    .collect(),
            )
        };
        let flag = if cancel_flag.is_null() { None } else { Some(&*cancel_flag) };
        let cancel = move || flag.is_some_and(|f| f.load(Ordering::Relaxed) != 0);
        extract(Path::new(&zip_path), &PathBuf::from(dest), filter.as_ref(), &cancel)
    });
    match outcome {
        Ok(Ok(())) => OK,
        Ok(Err(ExtractError::Cancelled)) => CANCELLED,
        Ok(Err(ExtractError::Failed(message))) => {
            set_error(message);
            FAILED
        }
        Err(_) => {
            set_error("Extraction panicked".into());
            FAILED
        }
    }
}

#[no_mangle]
pub unsafe extern "C" fn vp_last_error(buffer: *mut u16, capacity: usize) -> usize {
    LAST_ERROR.with(|e| {
        let encoded: Vec<u16> = e.borrow().encode_utf16().collect();
        if !buffer.is_null() && capacity > 0 {
            let n = encoded.len().min(capacity);
            std::ptr::copy_nonoverlapping(encoded.as_ptr(), buffer, n);
        }
        encoded.len()
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;
    use zip::write::SimpleFileOptions;

    fn write_archive(path: &Path, name: &str) {
        let mut archive = zip::ZipWriter::new(File::create(path).unwrap());
        archive.start_file(name, SimpleFileOptions::default()).unwrap();
        archive.write_all(b"package data").unwrap();
        archive.finish().unwrap();
    }

    fn path(name: &str) -> Option<(String, bool)> {
        match normalize_entry_name(name) {
            EntryName::Path(p, d) => Some((p, d)),
            _ => None,
        }
    }

    #[test]
    fn normalizes_backslash_paths() {
        assert_eq!(path("content\\fonts\\a.ttf"), Some(("content/fonts/a.ttf".into(), false)));
        assert_eq!(path("shaders\\"), Some(("shaders".into(), true)));
        assert!(matches!(normalize_entry_name("\\"), EntryName::Skip));
        assert_eq!(path("\\RobloxPlayerBeta.exe"), Some(("RobloxPlayerBeta.exe".into(), false)));
    }

    #[test]
    fn rejects_escaping_paths() {
        assert!(matches!(normalize_entry_name("..\\evil.dll"), EntryName::Unsafe));
        assert!(matches!(normalize_entry_name("C:\\Windows\\x"), EntryName::Unsafe));
        assert!(matches!(normalize_entry_name("a/../../b"), EntryName::Unsafe));
        assert!(matches!(normalize_entry_name("\\\\server\\share\\..\\x"), EntryName::Unsafe));
    }

    #[test]
    fn rejects_windows_path_aliases_and_device_names() {
        for name in [".. /escape.dll", "a/.. ./escape.dll", "a/CON.txt", "a/CON .txt", "a/nul", "a/CONIN$", "a/COM1.dll", "a/LPT².txt", "a/trailing.", "a/bad?.dll", "a/null\0.dll"] {
            assert!(matches!(normalize_entry_name(name), EntryName::Unsafe), "{name:?}");
        }
        assert_eq!(path("content/console.txt"), Some(("content/console.txt".into(), false)));
    }

    #[test]
    fn extracts_deflated_archives_and_preserves_filters_and_cancellation() {
        let temp = tempfile::tempdir().unwrap();
        let archive = temp.path().join("package.zip");
        let output = temp.path().join("output");
        write_archive(&archive, "content/data.txt");
        let filter = HashSet::from(["other.txt".into()]);
        extract(&archive, &output, Some(&filter), &|| false).unwrap();
        assert!(!output.join("content/data.txt").exists());
        extract(&archive, &output, None, &|| false).unwrap();
        assert_eq!(fs::read(output.join("content/data.txt")).unwrap(), b"package data");
        assert!(matches!(extract(&archive, &output, None, &|| true), Err(ExtractError::Cancelled)));
    }

    #[test]
    fn extracts_many_files_in_parallel_and_replaces_existing_ones() {
        let temp = tempfile::tempdir().unwrap();
        let path = temp.path().join("package.zip");
        let output = temp.path().join("output");
        let content = |index: usize| -> Vec<u8> { (0..if index == 99 { 3_000_000 } else { index * 2_000 }).map(|byte| (byte * index) as u8).collect() };
        let mut archive = zip::ZipWriter::new(File::create(&path).unwrap());
        for index in 0..100 {
            archive.start_file(format!("folder{}/deep/file{index}.bin", index % 7), SimpleFileOptions::default()).unwrap();
            archive.write_all(&content(index)).unwrap();
        }
        archive.finish().unwrap();
        for _ in 0..2 {
            extract(&path, &output, None, &|| false).unwrap();
            for index in 0..100 {
                let file = output.join(format!("folder{}/deep/file{index}.bin", index % 7));
                assert!(fs::read(&file).unwrap() == content(index), "{file:?}");
                fs::write(&file, vec![9; 5_000_000 / (index + 1)]).unwrap();
            }
        }
    }

    #[test]
    fn keeps_the_last_entry_when_a_name_repeats() {
        let temp = tempfile::tempdir().unwrap();
        let path = temp.path().join("package.zip");
        let mut archive = zip::ZipWriter::new(File::create(&path).unwrap());
        for (name, data) in [("data\\file.txt", "first, longer"), ("data/file.txt", "last")] {
            archive.start_file(name, SimpleFileOptions::default()).unwrap();
            archive.write_all(data.as_bytes()).unwrap();
        }
        archive.finish().unwrap();
        extract(&path, &temp.path().join("output"), None, &|| false).unwrap();
        assert_eq!(fs::read(temp.path().join("output/data/file.txt")).unwrap(), b"last");
    }

    #[test]
    fn reports_damaged_content() {
        let temp = tempfile::tempdir().unwrap();
        let path = temp.path().join("package.zip");
        let mut archive = zip::ZipWriter::new(File::create(&path).unwrap());
        for index in 0..40 {
            archive.start_file(format!("{index}.txt"), SimpleFileOptions::default().compression_method(zip::CompressionMethod::Stored)).unwrap();
            archive.write_all(format!("content of {index}").as_bytes()).unwrap();
        }
        archive.finish().unwrap();
        let mut bytes = fs::read(&path).unwrap();
        let place = bytes.windows(13).position(|part| part == b"content of 25").unwrap();
        bytes[place] ^= 1;
        fs::write(&path, bytes).unwrap();
        assert!(matches!(extract(&path, &temp.path().join("output"), None, &|| false), Err(ExtractError::Failed(_))));
    }

    #[test]
    fn rejects_archive_paths_before_writing_outside_the_destination() {
        let temp = tempfile::tempdir().unwrap();
        let archive = temp.path().join("package.zip");
        write_archive(&archive, ".. /outside.txt");
        assert!(extract(&archive, &temp.path().join("output"), None, &|| false).is_err());
        assert!(!temp.path().join("outside.txt").exists());
    }

    #[test]
    fn rejects_existing_symlinks_without_overwriting_their_targets() {
        let temp = tempfile::tempdir().unwrap();
        let archive = temp.path().join("package.zip");
        let output = temp.path().join("output");
        let outside = temp.path().join("outside");
        fs::create_dir(&output).unwrap();
        fs::create_dir(&outside).unwrap();
        #[cfg(unix)]
        std::os::unix::fs::symlink(&outside, output.join("content")).unwrap();
        #[cfg(windows)]
        assert!(std::process::Command::new("powershell.exe")
            .args(["-NoProfile", "-NonInteractive", "-Command", "$ErrorActionPreference = 'Stop'; New-Item -ItemType Junction -Path $env:VOIDPKG_TEST_TARGET -Target $env:VOIDPKG_TEST_SOURCE | Out-Null"])
            .env("VOIDPKG_TEST_TARGET", output.join("content"))
            .env("VOIDPKG_TEST_SOURCE", &outside)
            .status().unwrap().success());
        write_archive(&archive, "content/data.txt");
        assert!(extract(&archive, &output, None, &|| false).is_err());
        assert!(!outside.join("data.txt").exists());
    }
}

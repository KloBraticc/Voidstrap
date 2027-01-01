#![allow(clippy::missing_safety_doc)]

#[cfg(any(windows, target_os = "linux"))]
mod content;
#[cfg_attr(windows, path = "windows.rs")]
#[cfg_attr(target_os = "linux", path = "linux.rs")]
#[cfg_attr(not(any(windows, target_os = "linux")), path = "unsupported.rs")]
mod system;

use std::fs::{self, Metadata};
use std::io;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::thread;
use std::time::{Duration, SystemTime};

pub const DONE: i32 = 0;
pub const FAILED: i32 = 1;
pub const STOPPED: i32 = 2;
pub const UNSUPPORTED: i32 = 3;

const SMALLEST_USEFUL_FILE: u64 = 4096;
const SETTLED_AFTER: Duration = Duration::from_secs(120);

static STOP: AtomicBool = AtomicBool::new(false);

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Report {
    pub files: u64,
    pub compressed: u64,
    pub already_compressed: u64,
    pub busy: u64,
    pub size: u64,
    pub saved: u64,
}

#[cfg_attr(not(any(windows, target_os = "linux")), allow(dead_code))]
pub(crate) enum Outcome {
    Compressed(u64),
    Already(u64),
    Unsuitable,
    Busy,
    Unsupported,
}

pub fn compress_folder(root: &Path, now: SystemTime, stop: &AtomicBool, report: &mut Report) -> i32 {
    let Ok(metadata) = fs::metadata(root) else {
        return FAILED;
    };
    if !metadata.is_dir() {
        return FAILED;
    }
    if !system::supports(root) {
        return UNSUPPORTED;
    }
    let mut folders = vec![root.to_path_buf()];
    while let Some(folder) = folders.pop() {
        system::prepare_folder(&folder);
        let Ok(entries) = fs::read_dir(&folder) else {
            continue;
        };
        for entry in entries.flatten() {
            if stop.load(Ordering::Relaxed) {
                return STOPPED;
            }
            let Ok(metadata) = entry.metadata() else {
                continue;
            };
            if metadata.is_symlink() || system::is_link(&metadata) {
                continue;
            }
            if metadata.is_dir() {
                folders.push(entry.path());
            } else if metadata.is_file() && !visit(entry.path(), &metadata, now, report) {
                return UNSUPPORTED;
            }
        }
    }
    DONE
}

fn visit(path: PathBuf, metadata: &Metadata, now: SystemTime, report: &mut Report) -> bool {
    report.files += 1;
    report.size += metadata.len();
    if metadata.len() <= SMALLEST_USEFUL_FILE || is_recent(metadata, now) || system::is_managed(metadata) {
        return true;
    }
    match system::compress(&path, metadata.len()) {
        Ok(Outcome::Compressed(saved)) => {
            report.compressed += 1;
            report.saved += saved;
        }
        Ok(Outcome::Already(saved)) => {
            report.already_compressed += 1;
            report.saved += saved;
        }
        Ok(Outcome::Unsuitable) => {}
        Ok(Outcome::Unsupported) => return false,
        Ok(Outcome::Busy) | Err(_) => report.busy += 1,
    }
    true
}

fn is_recent(metadata: &Metadata, now: SystemTime) -> bool {
    metadata
        .modified()
        .ok()
        .and_then(|changed| now.duration_since(changed).ok())
        .is_some_and(|age| age < SETTLED_AFTER)
}

fn run(root: PathBuf) -> io::Result<(i32, Report)> {
    let worker = thread::Builder::new().name("voidcache".into()).spawn(move || {
        system::lower_priority();
        let mut report = Report::default();
        let status = compress_folder(&root, SystemTime::now(), &STOP, &mut report);
        (status, report)
    })?;
    worker.join().map_err(|_| io::Error::other("the worker stopped unexpectedly"))
}

#[no_mangle]
pub extern "C" fn voidcache_version() -> u32 {
    1
}

#[no_mangle]
pub extern "C" fn voidcache_stop() {
    STOP.store(true, Ordering::Relaxed);
}

#[no_mangle]
pub unsafe extern "C" fn voidcache_compress(path: *const u8, length: usize, report: *mut Report) -> i32 {
    if path.is_null() || length == 0 {
        return FAILED;
    }
    let Ok(root) = std::str::from_utf8(std::slice::from_raw_parts(path, length)) else {
        return FAILED;
    };
    match catch_unwind(AssertUnwindSafe(|| run(PathBuf::from(root)))) {
        Ok(Ok((status, result))) => {
            if !report.is_null() {
                report.write(result);
            }
            status
        }
        _ => FAILED,
    }
}

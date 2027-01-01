use crate::content::is_packed;
use crate::Outcome;
use std::ffi::{CStr, CString};
use std::fs::{File, Metadata, OpenOptions};
use std::io;
use std::mem::{size_of, zeroed};
use std::os::fd::AsRawFd;
use std::os::unix::ffi::OsStrExt;
use std::os::unix::fs::OpenOptionsExt;
use std::path::Path;
use std::ptr::null_mut;

const BTRFS: u32 = 0x9123_683E;
const PROPERTY: &CStr = c"btrfs.compression";
const ALGORITHM: &[u8] = b"zstd";

const MAP_EXTENTS: u32 = 0xC020_660B;
const WRITE_FIRST: u32 = 0x1;
const EXTENT_ENCODED: u32 = 0x8;
const EXTENT_INLINE: u32 = 0x200;
const EXTENTS: usize = 32;

const REWRITE_RANGE: u32 = 0x4030_9410;
const REWRITE_COMPRESSED: u64 = 1;
const ZSTD: u32 = 3;

#[repr(C)]
#[derive(Clone, Copy)]
struct Extent {
    logical: u64,
    physical: u64,
    length: u64,
    reserved: [u64; 2],
    flags: u32,
    more: [u32; 3],
}

#[repr(C)]
struct ExtentMap {
    start: u64,
    length: u64,
    flags: u32,
    mapped: u32,
    count: u32,
    reserved: u32,
    extents: [Extent; EXTENTS],
}

#[repr(C)]
struct Rewrite {
    start: u64,
    length: u64,
    flags: u64,
    extent_threshold: u32,
    algorithm: u32,
    unused: [u32; 4],
}

const _: () = assert!(size_of::<Rewrite>() == 48 && size_of::<Extent>() == 56);

pub fn supports(root: &Path) -> bool {
    let Ok(name) = CString::new(root.as_os_str().as_bytes()) else {
        return false;
    };
    unsafe {
        let mut system: libc::statfs = zeroed();
        libc::statfs(name.as_ptr(), &mut system) == 0 && system.f_type as u32 == BTRFS
    }
}

pub fn prepare_folder(folder: &Path) {
    let Ok(name) = CString::new(folder.as_os_str().as_bytes()) else {
        return;
    };
    unsafe {
        if libc::getxattr(name.as_ptr(), PROPERTY.as_ptr(), null_mut(), 0) <= 0 {
            libc::setxattr(name.as_ptr(), PROPERTY.as_ptr(), ALGORITHM.as_ptr().cast(), ALGORITHM.len(), 0);
        }
    }
}

pub fn is_link(_: &Metadata) -> bool {
    false
}

pub fn is_managed(_: &Metadata) -> bool {
    false
}

pub fn compress(path: &Path, length: u64) -> io::Result<Outcome> {
    let mut file = open(path)?;
    let flags = extent_flags(&file)?;
    if flags & EXTENT_ENCODED != 0 {
        return Ok(Outcome::Already(0));
    }
    if flags & EXTENT_INLINE != 0 || is_packed(&mut file, length)? {
        return Ok(Outcome::Unsuitable);
    }
    let request = Rewrite {
        start: 0,
        length: u64::MAX,
        flags: REWRITE_COMPRESSED,
        extent_threshold: u32::MAX,
        algorithm: ZSTD,
        unused: [0; 4],
    };
    if unsafe { libc::ioctl(file.as_raw_fd(), REWRITE_RANGE as _, &request) } < 0 {
        return match io::Error::last_os_error().raw_os_error() {
            Some(libc::ENOTTY | libc::EOPNOTSUPP) => Ok(Outcome::Unsupported),
            _ => Ok(Outcome::Busy),
        };
    }
    Ok(Outcome::Compressed(0))
}

pub fn lower_priority() {
    unsafe {
        let thread = libc::syscall(libc::SYS_gettid) as libc::id_t;
        libc::setpriority(libc::PRIO_PROCESS as _, thread, 19);
    }
}

fn open(path: &Path) -> io::Result<File> {
    OpenOptions::new()
        .read(true)
        .write(true)
        .custom_flags(libc::O_NOATIME | libc::O_NOFOLLOW)
        .open(path)
        .or_else(|_| OpenOptions::new().read(true).custom_flags(libc::O_NOFOLLOW).open(path))
}

fn extent_flags(file: &File) -> io::Result<u32> {
    let mut map: ExtentMap = unsafe { zeroed() };
    map.length = u64::MAX;
    map.flags = WRITE_FIRST;
    map.count = EXTENTS as u32;
    if unsafe { libc::ioctl(file.as_raw_fd(), MAP_EXTENTS as _, &mut map) } < 0 {
        return Err(io::Error::last_os_error());
    }
    let mapped = (map.mapped as usize).min(EXTENTS);
    Ok(map.extents[..mapped].iter().fold(0, |flags, extent| flags | extent.flags))
}

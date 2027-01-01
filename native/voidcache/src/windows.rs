use crate::content::is_packed;
use crate::Outcome;
use std::ffi::c_void;
use std::fs::{File, Metadata, OpenOptions};
use std::io;
use std::mem::size_of_val;
use std::os::windows::ffi::OsStrExt;
use std::os::windows::fs::{MetadataExt, OpenOptionsExt};
use std::os::windows::io::AsRawHandle;
use std::path::Path;
use std::ptr::{null, null_mut};

const SET_EXTERNAL_BACKING: u32 = 0x9030C;
const GET_EXTERNAL_BACKING: u32 = 0x90310;
const XPRESS_BACKING: [u32; 5] = [1, 2, 1, 3, 0];

const INVALID_FUNCTION: i32 = 1;
const NOT_SUPPORTED: i32 = 50;
const COMPRESSION_NOT_BENEFICIAL: i32 = 344;
const INVALID_FILE_SIZE: u32 = u32::MAX;

const GENERIC_READ: u32 = 0x8000_0000;
const WRITE_ATTRIBUTES: u32 = 0x100;
const SHARE_EVERYTHING: u32 = 7;

const SPARSE: u32 = 0x200;
const REPARSE_POINT: u32 = 0x400;
const NTFS_COMPRESSED: u32 = 0x800;
const OFFLINE: u32 = 0x1000;
const ENCRYPTED: u32 = 0x4000;

const PRIORITY_LOWEST: i32 = -2;
const KEEP_TIME: u64 = u64::MAX;

#[link(name = "kernel32")]
extern "system" {
    fn DeviceIoControl(
        device: *mut c_void,
        code: u32,
        input: *const c_void,
        input_size: u32,
        output: *mut c_void,
        output_size: u32,
        returned: *mut u32,
        overlapped: *mut c_void,
    ) -> i32;
    fn GetCompressedFileSizeW(name: *const u16, high: *mut u32) -> u32;
    fn GetCurrentThread() -> *mut c_void;
    fn SetThreadPriority(thread: *mut c_void, priority: i32) -> i32;
    fn SetFileTime(file: *mut c_void, created: *const u64, accessed: *const u64, written: *const u64) -> i32;
}

pub fn supports(_: &Path) -> bool {
    true
}

pub fn prepare_folder(_: &Path) {}

pub fn is_link(metadata: &Metadata) -> bool {
    metadata.file_attributes() & REPARSE_POINT != 0
}

pub fn is_managed(metadata: &Metadata) -> bool {
    metadata.file_attributes() & (SPARSE | NTFS_COMPRESSED | OFFLINE | ENCRYPTED) != 0
}

pub fn compress(path: &Path, length: u64) -> io::Result<Outcome> {
    let mut file = open(path)?;
    if is_compressed(&file) {
        return Ok(Outcome::Already(saved(path, length)));
    }
    if is_packed(&mut file, length)? {
        return Ok(Outcome::Unsuitable);
    }
    let done = unsafe {
        DeviceIoControl(
            file.as_raw_handle(),
            SET_EXTERNAL_BACKING,
            XPRESS_BACKING.as_ptr().cast(),
            size_of_val(&XPRESS_BACKING) as u32,
            null_mut(),
            0,
            &mut 0,
            null_mut(),
        )
    };
    if done != 0 {
        return Ok(Outcome::Compressed(saved(path, length)));
    }
    let error = io::Error::last_os_error();
    match error.raw_os_error() {
        Some(COMPRESSION_NOT_BENEFICIAL) => Ok(Outcome::Unsuitable),
        Some(INVALID_FUNCTION | NOT_SUPPORTED) => Ok(Outcome::Unsupported),
        _ => Ok(Outcome::Busy),
    }
}

pub fn lower_priority() {
    unsafe {
        SetThreadPriority(GetCurrentThread(), PRIORITY_LOWEST);
    }
}

fn open(path: &Path) -> io::Result<File> {
    let opened = OpenOptions::new().access_mode(GENERIC_READ | WRITE_ATTRIBUTES).share_mode(SHARE_EVERYTHING).open(path);
    let Ok(file) = opened else {
        return OpenOptions::new().access_mode(GENERIC_READ).share_mode(SHARE_EVERYTHING).open(path);
    };
    unsafe {
        SetFileTime(file.as_raw_handle(), null(), &KEEP_TIME, null());
    }
    Ok(file)
}

fn is_compressed(file: &File) -> bool {
    let mut backing = [0u32; 5];
    unsafe {
        DeviceIoControl(
            file.as_raw_handle(),
            GET_EXTERNAL_BACKING,
            null(),
            0,
            backing.as_mut_ptr().cast(),
            size_of_val(&backing) as u32,
            &mut 0,
            null_mut(),
        ) != 0
    }
}

fn saved(path: &Path, length: u64) -> u64 {
    let name: Vec<u16> = path.as_os_str().encode_wide().chain([0]).collect();
    let mut high = 0;
    let low = unsafe { GetCompressedFileSizeW(name.as_ptr(), &mut high) };
    if low == INVALID_FILE_SIZE {
        return 0;
    }
    length.saturating_sub(u64::from(high) << 32 | u64::from(low))
}

#![allow(clippy::missing_safety_doc)]

#[cfg(any(windows, target_os = "linux"))]
mod content;
#[cfg_attr(windows, path = "windows.rs")]
#[cfg_attr(target_os = "linux", path = "linux.rs")]
#[cfg_attr(not(any(windows, target_os = "linux")), path = "unsupported.rs")]
mod system;

use std::cmp::Reverse;
use std::fs::{self, Metadata};
use std::io;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering};
use std::thread;
use std::time::{Duration, SystemTime};

pub const DONE: i32 = 0;
pub const FAILED: i32 = 1;
pub const STOPPED: i32 = 2;
pub const UNSUPPORTED: i32 = 3;

const SMALLEST_USEFUL_FILE: u64 = 4096;
const MOST_THREADS: usize = 16;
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

impl Report {
    fn add(&mut self, part: &Report) {
        self.files += part.files;
        self.compressed += part.compressed;
        self.already_compressed += part.already_compressed;
        self.busy += part.busy;
        self.size += part.size;
        self.saved += part.saved;
    }
}

#[cfg_attr(not(any(windows, target_os = "linux")), allow(dead_code))]
pub(crate) enum Outcome {
    Compressed(u64),
    Already(u64),
    Unsuitable,
    Busy,
    Unsupported,
}

struct Candidate {
    path: PathBuf,
    length: u64,
}

pub fn compress_folder(root: &Path, now: SystemTime, threads: usize, stop: &AtomicBool, report: &mut Report) -> i32 {
    if !fs::metadata(root).is_ok_and(|metadata| metadata.is_dir()) {
        return FAILED;
    }
    if !system::supports(root) {
        return UNSUPPORTED;
    }
    let mut candidates = find_candidates(root, now, stop, report);
    candidates.sort_unstable_by_key(|candidate| Reverse(candidate.length));
    let next = AtomicUsize::new(0);
    let refused = AtomicBool::new(false);
    let work = || {
        let mut part = Report::default();
        while !stop.load(Ordering::Relaxed) && !refused.load(Ordering::Relaxed) {
            let Some(candidate) = candidates.get(next.fetch_add(1, Ordering::Relaxed)) else {
                break;
            };
            if !visit(candidate, &mut part) {
                refused.store(true, Ordering::Relaxed);
            }
        }
        part
    };
    let helpers = threads.clamp(1, MOST_THREADS).min(candidates.len().max(1)) - 1;
    thread::scope(|scope| {
        let started: Vec<_> = (0..helpers)
            .filter_map(|_| {
                thread::Builder::new()
                    .spawn_scoped(scope, || {
                        system::lower_priority();
                        work()
                    })
                    .ok()
            })
            .collect();
        report.add(&work());
        for part in started.into_iter().filter_map(|helper| helper.join().ok()) {
            report.add(&part);
        }
    });
    if refused.into_inner() {
        UNSUPPORTED
    } else if stop.load(Ordering::Relaxed) {
        STOPPED
    } else {
        DONE
    }
}

fn find_candidates(root: &Path, now: SystemTime, stop: &AtomicBool, report: &mut Report) -> Vec<Candidate> {
    let mut candidates = Vec::new();
    let mut folders = vec![root.to_path_buf()];
    while let Some(folder) = folders.pop() {
        system::prepare_folder(&folder);
        let Ok(entries) = fs::read_dir(&folder) else {
            continue;
        };
        for entry in entries.flatten() {
            if stop.load(Ordering::Relaxed) {
                return candidates;
            }
            let Ok(metadata) = entry.metadata() else {
                continue;
            };
            if metadata.is_symlink() || system::is_link(&metadata) {
                continue;
            }
            if metadata.is_dir() {
                folders.push(entry.path());
            } else if metadata.is_file() {
                let length = metadata.len();
                report.files += 1;
                report.size += length;
                if length > SMALLEST_USEFUL_FILE && !is_recent(&metadata, now) && !system::is_managed(&metadata) {
                    candidates.push(Candidate { path: entry.path(), length });
                }
            }
        }
    }
    candidates
}

fn visit(candidate: &Candidate, report: &mut Report) -> bool {
    match system::compress(&candidate.path, candidate.length) {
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

fn run(root: PathBuf, threads: usize) -> io::Result<(i32, Report)> {
    let worker = thread::Builder::new().name("voidcache".into()).spawn(move || {
        system::lower_priority();
        let mut report = Report::default();
        let status = compress_folder(&root, SystemTime::now(), threads, &STOP, &mut report);
        (status, report)
    })?;
    worker.join().map_err(|_| io::Error::other("the worker stopped unexpectedly"))
}

#[no_mangle]
pub extern "C" fn voidcache_version() -> u32 {
    2
}

#[no_mangle]
pub extern "C" fn voidcache_stop() {
    STOP.store(true, Ordering::Relaxed);
}

#[no_mangle]
pub unsafe extern "C" fn voidcache_compress(path: *const u8, length: usize, threads: usize, report: *mut Report) -> i32 {
    if path.is_null() || length == 0 {
        return FAILED;
    }
    let Ok(root) = std::str::from_utf8(std::slice::from_raw_parts(path, length)) else {
        return FAILED;
    };
    match catch_unwind(AssertUnwindSafe(|| run(PathBuf::from(root), threads))) {
        Ok(Ok((status, result))) => {
            if !report.is_null() {
                report.write(result);
            }
            status
        }
        _ => FAILED,
    }
}

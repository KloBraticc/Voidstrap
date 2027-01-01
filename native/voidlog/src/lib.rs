#![allow(clippy::missing_safety_doc)]

mod search;

use search::{first_break, last_break, Search};
use std::fs::File;
use std::io::{self, ErrorKind};
use std::ops::Range;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::{Condvar, Mutex, PoisonError};
use std::time::{Duration, Instant, UNIX_EPOCH};

const CHUNK: usize = 256 * 1024;
const SMALL_BUFFER: usize = 16 * 1024;
const MAX_LINE: usize = 4 * 1024 * 1024;
const HEAD: usize = 1024;

#[derive(Debug)]
pub enum Next<'a> {
    Line(&'a [u8]),
    Idle,
    Restarted,
}

enum Step {
    Line(Range<usize>),
    Idle,
    Restarted,
}

pub struct Tail {
    file: File,
    search: Search,
    position: u64,
    buffer: Vec<u8>,
    next: usize,
    complete: usize,
    filled: usize,
    skipping: bool,
    at_end: bool,
    head: Vec<u8>,
}

impl Tail {
    pub fn open(path: &str, markers: &[&str]) -> io::Result<Tail> {
        Ok(Tail {
            file: File::open(path)?,
            search: Search::new(markers).map_err(io::Error::other)?,
            position: 0,
            buffer: vec![0; SMALL_BUFFER],
            next: 0,
            complete: 0,
            filled: 0,
            skipping: false,
            at_end: true,
            head: Vec::new(),
        })
    }

    pub fn poll(&mut self) -> io::Result<Next<'_>> {
        Ok(match self.step()? {
            Step::Line(line) => Next::Line(&self.buffer[line]),
            Step::Idle => Next::Idle,
            Step::Restarted => Next::Restarted,
        })
    }

    pub fn modified(&self) -> io::Result<i64> {
        let time = self.file.metadata()?.modified()?;
        Ok(match time.duration_since(UNIX_EPOCH) {
            Ok(after) => after.as_millis() as i64,
            Err(before) => -(before.duration().as_millis() as i64),
        })
    }

    fn step(&mut self) -> io::Result<Step> {
        let mut looked = false;
        loop {
            if let Some(line) = self.search.find_line(&self.buffer, self.next, self.complete) {
                self.next = (line.end + 1).min(self.complete);
                return Ok(Step::Line(line));
            }
            self.next = self.complete;
            if self.at_end {
                if looked {
                    return Ok(Step::Idle);
                }
                let length = file_length(&self.file)?;
                if length == self.position {
                    self.release_memory();
                    return Ok(Step::Idle);
                }
                if length < self.position || !self.has_same_head()? {
                    self.restart();
                    return Ok(Step::Restarted);
                }
                self.make_room(length - self.position);
            } else {
                self.make_room(CHUNK as u64);
            }
            let read = read_at(&self.file, &mut self.buffer[self.filled..], self.position)?;
            looked = true;
            self.at_end = read < self.buffer.len() - self.filled;
            self.take(read);
        }
    }

    fn take(&mut self, read: usize) {
        let fresh = self.filled..self.filled + read;
        if self.head.len() < HEAD && self.position == self.head.len() as u64 {
            let missing = (HEAD - self.head.len()).min(read);
            self.head.extend_from_slice(&self.buffer[fresh.start..fresh.start + missing]);
        }
        self.position += read as u64;
        if self.skipping {
            let Some(offset) = first_break(&self.buffer[fresh.clone()]) else {
                return;
            };
            self.skipping = false;
            self.next = fresh.start + offset + 1;
            self.complete = self.next;
        }
        self.filled = fresh.end;
        if let Some(offset) = last_break(&self.buffer[fresh.start.max(self.next)..fresh.end]) {
            self.complete = fresh.start.max(self.next) + offset + 1;
        } else if self.filled - self.complete > MAX_LINE {
            self.forget();
            self.skipping = true;
        }
    }

    fn make_room(&mut self, wanted: u64) {
        if self.complete > 0 {
            self.buffer.copy_within(self.complete..self.filled, 0);
            self.filled -= self.complete;
            self.next = 0;
            self.complete = 0;
        }
        let wanted = wanted.min(CHUNK as u64) as usize + 1;
        if self.buffer.len() - self.filled < wanted {
            self.buffer.resize((self.filled + wanted).next_power_of_two(), 0);
        }
    }

    fn release_memory(&mut self) {
        if self.buffer.len() > SMALL_BUFFER && self.filled - self.complete < SMALL_BUFFER {
            self.buffer.copy_within(self.complete..self.filled, 0);
            self.filled -= self.complete;
            self.next = 0;
            self.complete = 0;
            self.buffer.truncate(SMALL_BUFFER);
            self.buffer.shrink_to_fit();
        }
    }

    fn has_same_head(&self) -> io::Result<bool> {
        let mut now = [0; HEAD];
        let now = &mut now[..self.head.len()];
        let mut known = 0;
        while known < now.len() {
            match read_at(&self.file, &mut now[known..], known as u64)? {
                0 => return Ok(false),
                read => known += read,
            }
        }
        Ok(now == self.head)
    }

    fn restart(&mut self) {
        self.forget();
        self.position = 0;
        self.skipping = false;
        self.head.clear();
    }

    fn forget(&mut self) {
        self.next = 0;
        self.complete = 0;
        self.filled = 0;
    }
}

fn read_at(file: &File, buffer: &mut [u8], position: u64) -> io::Result<usize> {
    loop {
        #[cfg(windows)]
        let result = std::os::windows::fs::FileExt::seek_read(file, buffer, position);
        #[cfg(unix)]
        let result = std::os::unix::fs::FileExt::read_at(file, buffer, position);
        match result {
            Err(error) if error.kind() == ErrorKind::Interrupted => continue,
            result => return result,
        }
    }
}

#[cfg(windows)]
fn file_length(file: &File) -> io::Result<u64> {
    use std::os::windows::io::AsRawHandle;

    #[link(name = "kernel32")]
    extern "system" {
        fn GetFileSizeEx(file: *mut std::ffi::c_void, length: *mut u64) -> i32;
    }

    let mut length = 0;
    if unsafe { GetFileSizeEx(file.as_raw_handle(), &mut length) } == 0 {
        return Err(io::Error::last_os_error());
    }
    Ok(length)
}

#[cfg(unix)]
fn file_length(file: &File) -> io::Result<u64> {
    Ok(file.metadata()?.len())
}

#[derive(Default)]
struct Stop {
    stopped: Mutex<bool>,
    changed: Condvar,
}

impl Stop {
    fn request(&self) {
        *self.stopped.lock().unwrap_or_else(PoisonError::into_inner) = true;
        self.changed.notify_all();
    }

    fn requested_within(&self, time: Duration) -> bool {
        let stopped = self.stopped.lock().unwrap_or_else(PoisonError::into_inner);
        let waited = self.changed.wait_timeout_while(stopped, time, |stopped| !*stopped);
        *waited.unwrap_or_else(PoisonError::into_inner).0
    }
}

struct Reader {
    tail: Tail,
    pending: Option<Range<usize>>,
}

pub struct Handle {
    reader: Reader,
    stop: Stop,
}

impl Reader {
    fn wait(&mut self, stop: &Stop, interval: Duration, timeout: Duration) -> io::Result<Step> {
        if let Some(line) = self.pending.take() {
            return Ok(Step::Line(line));
        }
        let started = Instant::now();
        loop {
            let step = self.tail.step()?;
            if !matches!(step, Step::Idle) {
                return Ok(step);
            }
            let left = timeout.saturating_sub(started.elapsed());
            if left.is_zero() || stop.requested_within(interval.min(left)) {
                return Ok(Step::Idle);
            }
        }
    }
}

#[no_mangle]
pub extern "C" fn voidlog_version() -> u32 {
    2
}

#[no_mangle]
pub unsafe extern "C" fn voidlog_open(path: *const u8, path_length: usize, markers: *const u8, markers_length: usize) -> *mut Handle {
    if path.is_null() || markers.is_null() {
        return std::ptr::null_mut();
    }
    catch_unwind(AssertUnwindSafe(|| {
        let path = std::str::from_utf8(std::slice::from_raw_parts(path, path_length)).ok()?;
        let markers = std::str::from_utf8(std::slice::from_raw_parts(markers, markers_length)).ok()?;
        let list: Vec<&str> = markers.split('\n').collect();
        let tail = Tail::open(path, &list).ok()?;
        Some(Box::into_raw(Box::new(Handle { reader: Reader { tail, pending: None }, stop: Stop::default() })))
    }))
    .ok()
    .flatten()
    .unwrap_or(std::ptr::null_mut())
}

#[no_mangle]
pub unsafe extern "C" fn voidlog_wait(
    handle: *mut Handle,
    interval_ms: u32,
    timeout_ms: u32,
    buffer: *mut u8,
    capacity: usize,
    length: *mut usize,
) -> i32 {
    if handle.is_null() || length.is_null() || (buffer.is_null() && capacity > 0) {
        return -1;
    }
    catch_unwind(AssertUnwindSafe(|| {
        let reader = &mut (*handle).reader;
        let stop = &(*handle).stop;
        let line = match reader.wait(stop, Duration::from_millis(interval_ms.max(1).into()), Duration::from_millis(timeout_ms.into())) {
            Ok(Step::Line(line)) => line,
            Ok(Step::Idle) => return 0,
            Ok(Step::Restarted) => return 2,
            Err(_) => return -1,
        };
        *length = line.len();
        if line.len() > capacity {
            reader.pending = Some(line);
            return 3;
        }
        std::ptr::copy_nonoverlapping(reader.tail.buffer[line].as_ptr(), buffer, *length);
        1
    }))
    .unwrap_or(-1)
}

#[no_mangle]
pub unsafe extern "C" fn voidlog_stop(handle: *const Handle) {
    if !handle.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| (*handle).stop.request()));
    }
}

#[no_mangle]
pub unsafe extern "C" fn voidlog_modified(handle: *const Handle) -> i64 {
    if handle.is_null() {
        return i64::MIN;
    }
    catch_unwind(AssertUnwindSafe(|| (*handle).reader.tail.modified().unwrap_or(i64::MIN))).unwrap_or(i64::MIN)
}

#[no_mangle]
pub unsafe extern "C" fn voidlog_close(handle: *mut Handle) {
    if handle.is_null() {
        return;
    }
    let _ = catch_unwind(AssertUnwindSafe(|| drop(Box::from_raw(handle))));
}

mod error;
mod media;
mod mp4;
mod ring;
mod session;

#[cfg(windows)]
#[path = "windows/mod.rs"]
mod platform;

#[cfg(unix)]
#[path = "unix/mod.rs"]
mod platform;

#[cfg(test)]
mod tests;

use error::{Code, Error, Result};
use session::{Config, Session, Status, Target};
use std::ffi::{c_char, CStr};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::Path;
use std::sync::{Arc, Mutex, MutexGuard, PoisonError};

static SESSION: Mutex<Option<Session>> = Mutex::new(None);
static DETAIL: Mutex<String> = Mutex::new(String::new());

const CAP_FORMATS: u32 = 0b111;
const CAP_AUDIO_OFF: u32 = 1 << 4;
const CAP_AUDIO_DESKTOP: u32 = 1 << 5;
const CAP_AUDIO_GAME: u32 = 1 << 6;
const CAP_ENCODER_AUTO: u32 = 1 << 7;
const CAP_ENCODER_HARDWARE: u32 = 1 << 8;
const CAP_ENCODER_SOFTWARE: u32 = 1 << 9;
const CAP_VIDEO_H264: u32 = 1 << 10;
const CAP_VIDEO_HEVC: u32 = 1 << 11;

fn lock<T>(mutex: &Mutex<T>) -> MutexGuard<'_, T> {
    mutex.lock().unwrap_or_else(PoisonError::into_inner)
}

fn note(error: &Error) {
    *lock(&DETAIL) = error.to_string();
}

fn guard<T>(work: impl FnOnce() -> Result<T>) -> std::result::Result<T, i32> {
    let result = catch_unwind(AssertUnwindSafe(work)).unwrap_or_else(|_| Err(Error::new(Code::Internal, "unexpected failure")));
    result.map_err(|error| {
        note(&error);
        error.code as i32
    })
}

fn call(work: impl FnOnce() -> Result<()>) -> i32 {
    guard(work).err().unwrap_or(0)
}

fn hub() -> Result<Arc<session::Hub>> {
    lock(&SESSION).as_ref().map(|session| session.hub.clone()).ok_or_else(|| Error::new(Code::NotRunning, "the clipper is not running"))
}

unsafe fn path<'a>(text: *const c_char) -> Result<&'a Path> {
    if text.is_null() {
        return Err(Error::new(Code::Internal, "missing path"));
    }
    CStr::from_ptr(text).to_str().map(Path::new).map_err(|error| Error::new(Code::Internal, error))
}

#[cfg(windows)]
unsafe fn optional_text(text: *const c_char) -> Result<Option<String>> {
    if text.is_null() {
        return Ok(None);
    }
    let value = CStr::from_ptr(text).to_str().map_err(|error| Error::new(Code::Internal, error))?;
    Ok((!value.is_empty()).then(|| value.to_owned()))
}

#[cfg(unix)]
#[no_mangle]
pub unsafe extern "C" fn vc_setup(ffmpeg: *const c_char, display: *const c_char) -> i32 {
    call(|| {
        platform::setup(path(ffmpeg)?, path(display)?);
        Ok(())
    })
}

#[no_mangle]
pub extern "C" fn vc_capabilities() -> u32 {
    let (hardware_h264, software_h264, hardware_hevc, software_hevc) = platform::video_availability();
    let mut capabilities = CAP_FORMATS | CAP_AUDIO_OFF | CAP_AUDIO_DESKTOP | CAP_ENCODER_AUTO;
    if hardware_h264 || hardware_hevc {
        capabilities |= CAP_ENCODER_HARDWARE;
    }
    if software_h264 || software_hevc {
        capabilities |= CAP_ENCODER_SOFTWARE;
    }
    if hardware_h264 || software_h264 {
        capabilities |= CAP_VIDEO_H264;
    }
    if hardware_hevc || software_hevc {
        capabilities |= CAP_VIDEO_HEVC;
    }
    if cfg!(windows) {
        capabilities |= CAP_AUDIO_GAME;
    }
    capabilities
}

#[no_mangle]
pub unsafe extern "C" fn vc_audio_endpoints(output: *const c_char, microphone: *const c_char) -> i32 {
    call(|| {
        #[cfg(windows)]
        platform::set_audio_endpoints(optional_text(output)?, optional_text(microphone)?);
        #[cfg(not(windows))]
        let _ = (output, microphone);
        Ok(())
    })
}

#[no_mangle]
pub unsafe extern "C" fn vc_start(config: *const Config) -> i32 {
    call(|| {
        let config = *config.as_ref().ok_or_else(|| Error::new(Code::Internal, "missing settings"))?;
        config.validate_audio()?;
        let old = lock(&SESSION).take();
        drop(old);
        let session = Session::start(config, platform::capture)?;
        *lock(&SESSION) = Some(session);
        Ok(())
    })
}

#[no_mangle]
pub extern "C" fn vc_stop() -> i32 {
    call(|| {
        let session = lock(&SESSION).take();
        drop(session);
        Ok(())
    })
}

#[no_mangle]
pub extern "C" fn vc_aim(target: Target) {
    if let Ok(hub) = hub() {
        hub.aim(target);
    }
}

#[no_mangle]
pub unsafe extern "C" fn vc_status(status: *mut Status) {
    if let Some(status) = status.as_mut() {
        *status = hub().map(|hub| hub.status()).unwrap_or_default();
    }
}

#[no_mangle]
pub unsafe extern "C" fn vc_save(output: *const c_char, seconds: u32) -> i32 {
    call(|| hub()?.save(path(output)?, seconds))
}

#[no_mangle]
pub unsafe extern "C" fn vc_record_start(output: *const c_char) -> i32 {
    call(|| hub()?.record(path(output)?))
}

#[no_mangle]
pub extern "C" fn vc_record_stop() -> i32 {
    call(|| hub()?.finish())
}

#[no_mangle]
pub unsafe extern "C" fn vc_trim(input: *const c_char, output: *const c_char, start_ms: i64, end_ms: i64) -> i32 {
    call(|| mp4::read(path(input)?)?.cut(path(output)?, start_ms * 1000..end_ms * 1000))
}

#[no_mangle]
pub unsafe extern "C" fn vc_length(input: *const c_char) -> i64 {
    let length = guard(|| {
        let input = path(input)?;
        let movie = mp4::read(input)?;
        let length = (movie.window.end - movie.window.start) / 1000;
        let _ = movie.repair(input);
        Ok(length)
    });
    length.unwrap_or_else(|code| -(code as i64))
}

#[no_mangle]
pub unsafe extern "C" fn vc_still(input: *const c_char, output: *const c_char, time_ms: i64, width: u32) -> i32 {
    call(|| platform::still(path(input)?, path(output)?, time_ms, width))
}

unsafe fn copy(from: &str, text: *mut c_char, capacity: u32) {
    if text.is_null() || capacity == 0 {
        return;
    }
    let length = from.floor_char_boundary(from.len().min(capacity as usize - 1));
    std::ptr::copy_nonoverlapping(from.as_ptr() as *const c_char, text, length);
    *text.add(length) = 0;
}

#[no_mangle]
pub unsafe extern "C" fn vc_detail(text: *mut c_char, capacity: u32) {
    copy(&lock(&DETAIL), text, capacity);
}

#[no_mangle]
pub unsafe extern "C" fn vc_about(text: *mut c_char, capacity: u32) {
    copy(&hub().map(|hub| hub.about()).unwrap_or_default(), text, capacity);
}

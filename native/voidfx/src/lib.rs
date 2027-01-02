#![cfg(windows)]
#![allow(clippy::missing_safety_doc)]

mod clock;
mod engine;
mod error;
mod gpu;
mod meter;
mod motion;
mod pace;
mod settings;

#[cfg(test)]
mod tests;

use engine::{Engine, Order};
use error::{Error, Result};
use gpu::borrow;
use std::ffi::{c_char, c_void};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::{Mutex, PoisonError};
use windows::Win32::Graphics::Direct3D11::{ID3D11Device, ID3D11DeviceContext};

static DETAIL: Mutex<String> = Mutex::new(String::new());

#[repr(C)]
pub struct Request {
    source: *mut c_void,
    target: *mut c_void,
    left: u32,
    top: u32,
    width: u32,
    height: u32,
    smoothing: u32,
    blur: u32,
    time: f64,
}

fn guard<T>(work: impl FnOnce() -> Result<T>) -> Option<T> {
    let result = catch_unwind(AssertUnwindSafe(work)).unwrap_or_else(|_| Err(Error::new("unexpected failure")));
    result.map_err(|error| *DETAIL.lock().unwrap_or_else(PoisonError::into_inner) = error.to_string()).ok()
}

#[no_mangle]
pub unsafe extern "C" fn voidfx_open(device: *mut c_void, context: *mut c_void, step: i32) -> *mut Engine {
    let made = guard(|| Engine::new(borrow::<ID3D11Device>(&device)?.clone(), borrow::<ID3D11DeviceContext>(&context)?.clone(), usize::try_from(step).ok()));
    made.map_or(std::ptr::null_mut(), |engine| Box::into_raw(Box::new(engine)))
}

#[no_mangle]
pub unsafe extern "C" fn voidfx_close(engine: *mut Engine) {
    if !engine.is_null() {
        let _ = guard(|| {
            drop(Box::from_raw(engine));
            Ok(())
        });
    }
}

#[no_mangle]
pub unsafe extern "C" fn voidfx_draw(engine: *mut Engine, request: *const Request) -> i32 {
    let done = guard(|| {
        let engine = engine.as_mut().ok_or_else(|| Error::new("the engine is closed"))?;
        let request = request.as_ref().ok_or_else(|| Error::new("the request is missing"))?;
        engine.draw(&Order {
            source: borrow(&request.source)?,
            target: borrow(&request.target)?,
            left: request.left,
            top: request.top,
            width: request.width,
            height: request.height,
            smoothing: request.smoothing,
            blur: request.blur,
            time: request.time,
        })
    });
    i32::from(done.is_some())
}

#[no_mangle]
pub unsafe extern "C" fn voidfx_about(engine: *const Engine, text: *mut c_char, capacity: u32) {
    copy(&engine.as_ref().map(Engine::about).unwrap_or_default(), text, capacity);
}

#[no_mangle]
pub unsafe extern "C" fn voidfx_detail(text: *mut c_char, capacity: u32) {
    copy(&DETAIL.lock().unwrap_or_else(PoisonError::into_inner), text, capacity);
}

unsafe fn copy(from: &str, text: *mut c_char, capacity: u32) {
    if text.is_null() || capacity == 0 {
        return;
    }
    let length = from.floor_char_boundary(from.len().min(capacity as usize - 1));
    std::ptr::copy_nonoverlapping(from.as_ptr() as *const c_char, text, length);
    *text.add(length) = 0;
}


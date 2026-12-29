#![cfg(windows)]
#![allow(clippy::missing_safety_doc)]

use std::ffi::c_void;
use std::mem::zeroed;
use std::ptr::{null, null_mut};
use std::sync::atomic::{AtomicI32, AtomicI64, Ordering};
use std::sync::{mpsc, Mutex};
use std::thread::{self, JoinHandle};

const LENGTH: usize = 8192;
const LOW_LEVEL_MOUSE: i32 = 14;
const MOUSE_MOVED: usize = 0x200;
const RIGHT_DOWN: usize = 0x204;
const RIGHT_UP: usize = 0x205;
const QUIT: u32 = 0x12;
const TIME_CRITICAL: i32 = 15;
const EACH_MONITOR: *mut c_void = -4isize as *mut c_void;

#[repr(C)]
#[derive(Clone, Copy)]
struct Point {
    x: i32,
    y: i32,
}

#[repr(C)]
struct MouseEvent {
    place: Point,
    data: u32,
    flags: u32,
    time: u32,
    extra: usize,
}

#[repr(C)]
struct Message {
    window: *mut c_void,
    kind: u32,
    first: usize,
    second: isize,
    time: u32,
    place: Point,
}

type Procedure = unsafe extern "system" fn(i32, usize, isize) -> isize;

#[link(name = "user32")]
extern "system" {
    fn SetWindowsHookExW(kind: i32, procedure: Procedure, module: *mut c_void, thread: u32) -> *mut c_void;
    fn UnhookWindowsHookEx(hook: *mut c_void) -> i32;
    fn CallNextHookEx(hook: *mut c_void, code: i32, first: usize, second: isize) -> isize;
    fn GetCursorPos(place: *mut Point) -> i32;
    fn GetMessageW(message: *mut Message, window: *mut c_void, from: u32, to: u32) -> i32;
    fn PostThreadMessageW(thread: u32, kind: u32, first: usize, second: isize) -> i32;
    fn SetThreadDpiAwarenessContext(context: *mut c_void) -> *mut c_void;
}

#[link(name = "kernel32")]
extern "system" {
    fn GetModuleHandleW(name: *const u16) -> *mut c_void;
    fn GetCurrentThread() -> *mut c_void;
    fn GetCurrentThreadId() -> u32;
    fn SetThreadPriority(thread: *mut c_void, priority: i32) -> i32;
    fn QueryPerformanceCounter(count: *mut i64) -> i32;
}

#[repr(C)]
struct Move {
    time: AtomicI64,
    x: AtomicI32,
    y: AtomicI32,
    cursor_x: AtomicI32,
    cursor_y: AtomicI32,
    pressed: AtomicI32,
}

#[repr(C)]
pub struct Moves {
    count: AtomicI64,
    list: [Move; LENGTH],
}

struct Listener {
    thread: JoinHandle<()>,
    id: u32,
}

static MOVES: Moves = Moves {
    count: AtomicI64::new(0),
    list: [const { Move::new() }; LENGTH],
};

static LISTENER: Mutex<Option<Listener>> = Mutex::new(None);

impl Move {
    const fn new() -> Self {
        Self {
            time: AtomicI64::new(0),
            x: AtomicI32::new(0),
            y: AtomicI32::new(0),
            cursor_x: AtomicI32::new(0),
            cursor_y: AtomicI32::new(0),
            pressed: AtomicI32::new(0),
        }
    }
}

impl Moves {
    fn add(&self, time: i64, cursor: Point, wanted: Point, pressed: Option<bool>) {
        let count = self.count.load(Ordering::Relaxed);
        let last = &self.list[(count as usize).wrapping_sub(1) % LENGTH];
        let next = &self.list[count as usize % LENGTH];
        let (x, y) = (wanted.x.wrapping_sub(cursor.x), wanted.y.wrapping_sub(cursor.y));
        next.time.store(time, Ordering::Relaxed);
        next.x.store(last.x.load(Ordering::Relaxed).wrapping_add(x), Ordering::Relaxed);
        next.y.store(last.y.load(Ordering::Relaxed).wrapping_add(y), Ordering::Relaxed);
        next.cursor_x.store(cursor.x, Ordering::Relaxed);
        next.cursor_y.store(cursor.y, Ordering::Relaxed);
        next.pressed.store(pressed.map_or_else(|| last.pressed.load(Ordering::Relaxed), i32::from), Ordering::Relaxed);
        self.count.store(count + 1, Ordering::Release);
    }
}

unsafe extern "system" fn notice(code: i32, kind: usize, event: isize) -> isize {
    if code >= 0 && matches!(kind, MOUSE_MOVED | RIGHT_DOWN | RIGHT_UP) {
        let (mut time, mut cursor) = (0, Point { x: 0, y: 0 });
        QueryPerformanceCounter(&mut time);
        if GetCursorPos(&mut cursor) != 0 {
            let (wanted, pressed) = match kind {
                RIGHT_DOWN => (cursor, Some(true)),
                RIGHT_UP => (cursor, Some(false)),
                _ => ((*(event as *const MouseEvent)).place, None),
            };
            MOVES.add(time, cursor, wanted, pressed);
        }
    }
    CallNextHookEx(null_mut(), code, kind, event)
}

unsafe fn listen(started: mpsc::Sender<u32>) {
    SetThreadPriority(GetCurrentThread(), TIME_CRITICAL);
    SetThreadDpiAwarenessContext(EACH_MONITOR);
    let hook = SetWindowsHookExW(LOW_LEVEL_MOUSE, notice, GetModuleHandleW(null()), 0);
    let _ = started.send(if hook.is_null() { 0 } else { GetCurrentThreadId() });
    if hook.is_null() {
        return;
    }
    let mut message: Message = zeroed();
    while GetMessageW(&mut message, null_mut(), 0, 0) > 0 {}
    UnhookWindowsHookEx(hook);
}

#[no_mangle]
pub extern "C" fn voidmouse_start() -> *const Moves {
    let Ok(mut listener) = LISTENER.lock() else { return null() };
    if listener.is_none() {
        let (started, wait) = mpsc::channel();
        let Ok(thread) = thread::Builder::new().name("voidmouse".into()).spawn(move || unsafe { listen(started) }) else { return null() };
        match wait.recv() {
            Ok(id) if id != 0 => *listener = Some(Listener { thread, id }),
            _ => return null(),
        }
    }
    &MOVES
}

#[no_mangle]
pub extern "C" fn voidmouse_stop() {
    let Ok(mut listener) = LISTENER.lock() else { return };
    if let Some(Listener { thread, id }) = listener.take() {
        unsafe { PostThreadMessageW(id, QUIT, 0, 0) };
        let _ = thread.join();
    }
}

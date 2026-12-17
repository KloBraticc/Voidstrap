use std::ffi::{CStr, CString, c_char, c_int, c_uint, c_void};
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};

unsafe extern "C" {
    fn vr_open(path_utf8: *const c_char) -> *mut c_void;
    fn vr_close(scene: *mut c_void);
    fn vr_step(scene: *mut c_void, dt_seconds: f64);
    fn vr_render(scene: *mut c_void, bgra: *mut c_uint, width: c_int, height: c_int, stride_bytes: c_int) -> c_int;
    fn vr_load_avatar_obj(scene: *mut c_void, obj_path_utf8: *const c_char, texture_png_path_utf8: *const c_char) -> c_int;
    fn vr_load_avatar_mtl(scene: *mut c_void, obj_path_utf8: *const c_char, mtl_path_utf8: *const c_char) -> c_int;
    fn vr_pointer(scene: *mut c_void, kind: c_int, x: f32, y: f32, width: c_int, height: c_int) -> c_int;
    fn vr_last_error() -> *const c_char;
    fn vr_set_time_mode(scene: *mut c_void, mode: c_int, speed: f32) -> c_int;
    fn vr_set_time_of_day(scene: *mut c_void, hour: f32) -> c_int;
    fn vr_load_avatar_animation(scene: *mut c_void, path_utf8: *const c_char) -> c_int;
}

const MAX_DIMENSION: u32 = 4096;
const CYCLE_TIME_MODE: c_int = 2;
const CYCLE_SPEED: f32 = 48.0;

fn random_hour() -> f32 {
    let nanos = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|time| time.as_nanos() as u64).unwrap_or(0);
    let mut value = nanos ^ ((std::process::id() as u64) << 32);
    value ^= value >> 33;
    value = value.wrapping_mul(0xff51afd7ed558ccd);
    value ^= value >> 33;
    (value % 24_000) as f32 / 1000.0
}
const FRAME_BUDGET: Duration = Duration::from_micros(16_600);
const SLOW_FRAME_MS: f32 = 24.0;
const FAST_FRAME_MS: f32 = 12.0;
const MIN_SCALE: f32 = 0.6;

fn last_error() -> String {
    unsafe {
        let pointer = vr_last_error();
        if pointer.is_null() {
            String::new()
        } else {
            CStr::from_ptr(pointer).to_string_lossy().into_owned()
        }
    }
}

pub struct Scene {
    handle: *mut c_void,
}

unsafe impl Send for Scene {}

impl Scene {
    pub fn open(path: &str) -> Result<Self, String> {
        let path = CString::new(path).map_err(|error| error.to_string())?;
        let handle = unsafe { vr_open(path.as_ptr()) };
        if handle.is_null() {
            return Err(last_error());
        }
        unsafe {
            vr_set_time_mode(handle, CYCLE_TIME_MODE, CYCLE_SPEED);
            vr_set_time_of_day(handle, random_hour());
        }
        Ok(Self { handle })
    }

    pub fn load_avatar(&mut self, obj: &str, material: &str) -> Result<(), String> {
        let is_mtl = material.to_ascii_lowercase().ends_with(".mtl");
        let obj = CString::new(obj).map_err(|error| error.to_string())?;
        let material = CString::new(material).map_err(|error| error.to_string())?;
        let loaded = unsafe {
            if is_mtl {
                vr_load_avatar_mtl(self.handle, obj.as_ptr(), material.as_ptr())
            } else {
                vr_load_avatar_obj(self.handle, obj.as_ptr(), material.as_ptr())
            }
        };
        if loaded == 0 {
            return Err(last_error());
        }
        Ok(())
    }

    pub fn load_animation(&mut self, path: &str) -> Result<(), String> {
        let path = CString::new(path).map_err(|error| error.to_string())?;
        if unsafe { vr_load_avatar_animation(self.handle, path.as_ptr()) } == 0 {
            return Err(last_error());
        }
        Ok(())
    }

    pub fn step(&mut self, dt: f64) {
        unsafe { vr_step(self.handle, dt) }
    }

    pub fn render(&mut self, buffer: &mut [u32], width: u32, height: u32) -> Result<(), String> {
        if buffer.len() < (width * height) as usize {
            return Err("the frame buffer is too small".into());
        }
        let ok = unsafe { vr_render(self.handle, buffer.as_mut_ptr(), width as c_int, height as c_int, (width * 4) as c_int) };
        if ok == 0 { Err(last_error()) } else { Ok(()) }
    }

    pub fn pointer(&mut self, kind: PointerKind, x: f32, y: f32, width: u32, height: u32) -> bool {
        unsafe { vr_pointer(self.handle, kind as c_int, x, y, width.max(1) as c_int, height.max(1) as c_int) == 1 }
    }
}

impl Drop for Scene {
    fn drop(&mut self) {
        unsafe { vr_close(self.handle) }
    }
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum PointerKind {
    Down = 0,
    Move = 1,
    Up = 2,
}

pub struct Frame {
    pub width: u32,
    pub height: u32,
    pub pixels: Vec<u32>,
}

#[derive(Default)]
struct Control {
    view_width: u32,
    view_height: u32,
    active: bool,
    quit: bool,
    pointers: Vec<(PointerKind, f32, f32)>,
}

pub struct Shared {
    control: Mutex<Control>,
    wake: Condvar,
    frame: Mutex<Option<Frame>>,
    spare: Mutex<Vec<u32>>,
    pub frame_id: AtomicU64,
    pub frame_micros: AtomicU32,
    pub fps_tenths: AtomicU32,
    pub scale_permille: AtomicU32,
    pub over_character: AtomicBool,
    pub dragging: AtomicBool,
    pub failed: AtomicBool,
}

pub struct Renderer {
    pub shared: Arc<Shared>,
    thread: Option<JoinHandle<()>>,
}

impl Renderer {
    pub fn start(place: String, avatar: Option<(String, String)>) -> Self {
        let shared = Arc::new(Shared {
            control: Mutex::new(Control::default()),
            wake: Condvar::new(),
            frame: Mutex::new(None),
            spare: Mutex::new(Vec::new()),
            frame_id: AtomicU64::new(0),
            frame_micros: AtomicU32::new(0),
            fps_tenths: AtomicU32::new(0),
            scale_permille: AtomicU32::new(1000),
            over_character: AtomicBool::new(false),
            dragging: AtomicBool::new(false),
            failed: AtomicBool::new(false),
        });
        let worker = shared.clone();
        let thread = std::thread::Builder::new()
            .name("scene".into())
            .spawn(move || run(worker, place, avatar))
            .ok();
        Self { shared, thread }
    }

    pub fn set_view(&self, width: u32, height: u32, active: bool) {
        let mut control = self.shared.control.lock().unwrap();
        let changed = control.view_width != width || control.view_height != height || control.active != active;
        control.view_width = width;
        control.view_height = height;
        control.active = active && width > 0 && height > 0;
        drop(control);
        if changed {
            self.shared.wake.notify_all();
        }
    }

    pub fn pointer(&self, kind: PointerKind, x: f32, y: f32) {
        let mut control = self.shared.control.lock().unwrap();
        if kind == PointerKind::Move && matches!(control.pointers.last(), Some((PointerKind::Move, _, _))) {
            control.pointers.pop();
        }
        control.pointers.push((kind, x, y));
        drop(control);
        self.shared.wake.notify_all();
    }

    pub fn take_frame(&self) -> Option<Frame> {
        self.shared.frame.lock().unwrap().take()
    }

    pub fn recycle(&self, frame: Frame) {
        let mut spare = self.shared.spare.lock().unwrap();
        if spare.capacity() < frame.pixels.capacity() {
            *spare = frame.pixels;
        }
    }
}

impl Drop for Renderer {
    fn drop(&mut self) {
        self.shared.control.lock().unwrap().quit = true;
        self.shared.wake.notify_all();
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

fn find_idle_animation(obj: &str) -> Option<String> {
    let directory = std::path::Path::new(obj).parent()?;
    std::fs::read_dir(directory)
        .ok()?
        .filter_map(|entry| entry.ok())
        .map(|entry| entry.path())
        .find(|path| {
            path.file_name()
                .and_then(|name| name.to_str())
                .is_some_and(|name| name.starts_with("idle-") && name.ends_with(".rbxm"))
        })
        .and_then(|path| path.to_str().map(str::to_owned))
}

fn run(shared: Arc<Shared>, place: String, avatar: Option<(String, String)>) {
    let mut scene = match Scene::open(&place) {
        Ok(scene) => scene,
        Err(error) => {
            crate::actions::log(&format!("The scene could not be opened: {error}"));
            shared.failed.store(true, Ordering::Relaxed);
            return;
        }
    };
    if let Some((obj, png)) = avatar {
        if let Err(error) = scene.load_avatar(&obj, &png) {
            crate::actions::log(&format!("The avatar could not be loaded: {error}"));
        } else if let Some(idle) = find_idle_animation(&obj) {
            if let Err(error) = scene.load_animation(&idle) {
                crate::actions::log(&format!("The idle animation could not be loaded: {error}"));
            }
        }
    }
    let mut scale = 1.0f32;
    let mut settle_frames = 0u32;
    let mut average_ms = 0.0f32;
    let mut last_step = Instant::now();
    let mut fps_window = Instant::now();
    let mut fps_frames = 0u32;
    let mut render_width = 0u32;
    let mut render_height = 0u32;
    loop {
        let (view_width, view_height, pointers) = {
            let mut control = shared.control.lock().unwrap();
            while !control.quit && !control.active {
                control = shared.wake.wait(control).unwrap();
                last_step = Instant::now();
                fps_window = Instant::now();
                fps_frames = 0;
            }
            if control.quit {
                return;
            }
            (control.view_width, control.view_height, std::mem::take(&mut control.pointers))
        };
        let started = Instant::now();
        let width = ((view_width as f32 * scale) as u32).clamp(1, MAX_DIMENSION);
        let height = ((view_height as f32 * scale) as u32).clamp(1, MAX_DIMENSION);
        if render_width != 0 {
            for (kind, x, y) in pointers {
                let over = scene.pointer(kind, x * render_width as f32 / view_width.max(1) as f32, y * render_height as f32 / view_height.max(1) as f32, render_width, render_height);
                shared.over_character.store(over, Ordering::Relaxed);
                match kind {
                    PointerKind::Down => shared.dragging.store(over, Ordering::Relaxed),
                    PointerKind::Up => shared.dragging.store(false, Ordering::Relaxed),
                    PointerKind::Move => {}
                }
            }
        }
        let dt = last_step.elapsed().as_secs_f64().clamp(0.0, 0.1);
        last_step = Instant::now();
        scene.step(dt);
        let mut pixels = std::mem::take(&mut *shared.spare.lock().unwrap());
        pixels.resize((width * height) as usize, 0);
        if let Err(error) = scene.render(&mut pixels, width, height) {
            crate::actions::log(&format!("Rendering failed: {error}"));
            shared.failed.store(true, Ordering::Relaxed);
            return;
        }
        render_width = width;
        render_height = height;
        let elapsed = started.elapsed();
        let millis = elapsed.as_secs_f32() * 1000.0;
        shared.frame_micros.store(elapsed.as_micros() as u32, Ordering::Relaxed);
        if let Some(old) = shared.frame.lock().unwrap().replace(Frame { width, height, pixels }) {
            *shared.spare.lock().unwrap() = old.pixels;
        }
        shared.frame_id.fetch_add(1, Ordering::Release);
        fps_frames += 1;
        let window = fps_window.elapsed();
        if window >= Duration::from_millis(500) {
            shared.fps_tenths.store((fps_frames as f32 * 10.0 / window.as_secs_f32()) as u32, Ordering::Relaxed);
            fps_frames = 0;
            fps_window = Instant::now();
        }
        average_ms = if average_ms <= 0.0 { millis } else { average_ms * 0.92 + millis.min(40.0) * 0.08 };
        settle_frames += 1;
        if settle_frames > 90 {
            if average_ms > SLOW_FRAME_MS && scale > MIN_SCALE {
                scale = (scale * 0.9).max(MIN_SCALE);
                settle_frames = 0;
                average_ms = 0.0;
            } else if average_ms < FAST_FRAME_MS && scale < 1.0 {
                scale = (scale * 1.15).min(1.0);
                settle_frames = 0;
                average_ms = 0.0;
            }
        }
        shared.scale_permille.store((scale * 1000.0) as u32, Ordering::Relaxed);
        if let Some(rest) = FRAME_BUDGET.checked_sub(started.elapsed()) {
            std::thread::sleep(rest);
        }
    }
}

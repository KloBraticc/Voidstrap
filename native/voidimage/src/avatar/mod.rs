mod animation;
mod assemble;
mod cage;
mod clock;
mod clothing;
mod crew;
mod draco;
mod draw;
mod lanes;
mod loader;
mod math;
mod mesh;
mod model;
mod motion;
mod outfit;
mod raster;
mod reader;
mod render_file;
mod replay;
mod scene;
mod shade;
mod shadow;
mod snapshot;
mod sprites;
mod stage;
mod texture;
mod tuck;
mod view;
mod work;
mod xml;

use animation::Animation;
use crew::Crew;
use draw::{Moment, Renderer, Target};
use loader::{Build, Host};
use math::{vec3, Bounds};
use outfit::Outfit;
use scene::Scene;
use snapshot::Snapshot;
use stage::{Listener, Shown, Stage};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::path::PathBuf;
use std::sync::Arc;
use texture::Texture;

unsafe fn bytes<'a>(data: *const u8, length: usize) -> &'a [u8] {
    if data.is_null() {
        &[]
    } else {
        std::slice::from_raw_parts(data, length)
    }
}

unsafe fn text<'a>(data: *const u8, length: usize) -> std::borrow::Cow<'a, str> {
    String::from_utf8_lossy(bytes(data, length))
}

fn guard<T>(fallback: T, work: impl FnOnce() -> T) -> T {
    catch_unwind(AssertUnwindSafe(work)).unwrap_or(fallback)
}

unsafe fn shared<T>(value: *const T) -> Option<Arc<T>> {
    (!value.is_null()).then(|| {
        Arc::increment_strong_count(value);
        Arc::from_raw(value)
    })
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_build(host: Host, outfit: *const u8, outfit_length: usize, content: *const u8, content_length: usize) -> *mut Build {
    guard(std::ptr::null_mut(), || {
        let outfit = Outfit::read(&text(outfit, outfit_length));
        let content = PathBuf::from(text(content, content_length).into_owned());
        Box::into_raw(Box::new(Build::new(host, outfit, content)))
    })
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_build_start(build: *const Build) {
    guard((), || (*build).start());
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_build_supply(build: *const Build, id: i64, data: *const u8, length: usize) {
    guard((), || (*build).supply(id, (!data.is_null()).then(|| bytes(data, length))));
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_build_stop(build: *const Build) {
    guard((), || (*build).stop());
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_build_free(build: *mut Build) {
    if !build.is_null() {
        guard((), || drop(Box::from_raw(build)));
    }
}

#[no_mangle]
pub extern "C" fn vi_avatar_forget() {
    guard((), loader::forget);
}

#[repr(C)]
pub struct NamedFile {
    name: *const u8,
    name_length: usize,
    data: *const u8,
    length: usize,
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_scene_from_render(
    shapes: *const u8,
    shapes_length: usize,
    materials: *const u8,
    materials_length: usize,
    files: *const NamedFile,
    count: usize,
    bounds: *const f32,
    camera: *const f32,
) -> *const Scene {
    guard(std::ptr::null(), || {
        let files = if files.is_null() { &[][..] } else { std::slice::from_raw_parts(files, count) };
        let names: Vec<_> = files.iter().map(|file| text(file.name, file.name_length)).collect();
        let pictures: Vec<(&str, &[u8])> = names.iter().zip(files).map(|(name, file)| (&**name, bytes(file.data, file.length))).collect();
        let bounds = (!bounds.is_null()).then(|| {
            let value = |index: usize| *bounds.add(index);
            Bounds { low: vec3(value(0), value(1), value(2)), high: vec3(value(3), value(4), value(5)) }
        });
        let camera = (!camera.is_null()).then(|| [*camera, *camera.add(1)]);
        let scene = render_file::read(&text(shapes, shapes_length), &text(materials, materials_length), &pictures, bounds, camera);
        scene.map_or(std::ptr::null(), |scene| Arc::into_raw(Arc::new(scene)))
    })
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_scene_size(scene: *const Scene) -> u64 {
    (*scene).size() as u64
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_scene_free(scene: *const Scene) {
    if !scene.is_null() {
        guard((), || drop(Arc::from_raw(scene)));
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_backdrop(pixels: *const u32, width: u32, height: u32) -> *const Texture {
    if pixels.is_null() || width == 0 || height == 0 || width > 16384 || height > 16384 {
        return std::ptr::null();
    }
    guard(std::ptr::null(), || {
        let pixels = std::slice::from_raw_parts(pixels, width as usize * height as usize).to_vec();
        Arc::into_raw(Arc::new(Texture::new(pixels, width as usize, height as usize)))
    })
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_backdrop_free(backdrop: *const Texture) {
    if !backdrop.is_null() {
        guard((), || drop(Arc::from_raw(backdrop)));
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage(listener: Listener, every_frame: i32) -> *mut Stage {
    guard(std::ptr::null_mut(), || Stage::start(listener, every_frame != 0).map_or(std::ptr::null_mut(), |stage| Box::into_raw(Box::new(stage))))
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_free(stage: *mut Stage) {
    if !stage.is_null() {
        guard((), || drop(Box::from_raw(stage)));
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_show(stage: *const Stage, scene: *const Scene, aim: i32) -> u32 {
    guard(0, || shared(scene).map_or(0, |scene| (*stage).show(scene, aim != 0)))
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_backdrop(stage: *const Stage, backdrop: *const Texture) {
    guard((), || (*stage).set_backdrop(shared(backdrop)));
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_resize(stage: *const Stage, width: u32, height: u32) {
    guard((), || (*stage).resize(width, height));
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_active(stage: *const Stage, active: i32, calm: i32) {
    guard((), || (*stage).set_active(active != 0, calm != 0));
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_hold(stage: *const Stage, held: i32) {
    guard((), || (*stage).steer(|motion, _| if held != 0 { motion.hold() } else { motion.release() }));
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_turn(stage: *const Stage, yaw: f64, pitch: f64) {
    guard((), || (*stage).steer(|motion, _| motion.turn(yaw, pitch)));
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_shift(stage: *const Stage, right: f64, up: f64) {
    guard((), || {
        (*stage).steer(|motion, scene| {
            if let Some(scene) = scene {
                motion.shift(right, up, scene);
            }
        })
    });
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_zoom(stage: *const Stage, factor: f64) {
    guard((), || (*stage).steer(|motion, _| motion.zoom(factor)));
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_rotate(stage: *const Stage, turning: i32) {
    guard((), || (*stage).steer(|motion, _| motion.set_turning(turning != 0)));
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_stand(stage: *const Stage, turned: f64) {
    guard((), || (*stage).steer(|motion, _| motion.stand(turned)));
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_still(stage: *const Stage, still: i32) {
    guard((), || (*stage).set_still(still != 0));
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_play(stage: *const Stage, animation: *const Animation, seconds: f64) {
    guard((), || {
        if let Some(animation) = shared(animation) {
            (*stage).play(animation, seconds);
        }
    });
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_animation(data: *const u8, length: usize) -> *const Animation {
    guard(std::ptr::null(), || Animation::read(bytes(data, length)).map_or(std::ptr::null(), |animation| Arc::into_raw(Arc::new(animation))))
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_animation_free(animation: *const Animation) {
    if !animation.is_null() {
        guard((), || drop(Arc::from_raw(animation)));
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_recenter(stage: *const Stage) {
    guard((), || {
        (*stage).steer(|motion, scene| {
            if let Some(scene) = scene {
                motion.recenter(scene.yaw);
            }
        })
    });
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_take(stage: *const Stage, shown: *mut Shown) -> i32 {
    guard(0, || {
        (*stage).take().map_or(0, |frame| {
            *shown = frame;
            1
        })
    })
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_stage_give_back(stage: *const Stage) {
    guard((), || (*stage).give_back());
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_snapshot_write(scene: *const Scene, backdrop: *const Texture, width: u32, height: u32, path: *const u8, path_length: usize) -> i32 {
    if width == 0 || height == 0 || width > 2048 || height > 2048 {
        return 0;
    }
    guard(0, || {
        let Some(scene) = shared(scene) else { return 0 };
        let backdrop = shared(backdrop);
        let mut pixels = vec![0; (width * height) as usize];
        let camera = motion::resting_camera(&scene, height as f64 / width as f64);
        let target = Target { pixels: &mut pixels, width: width as usize, height: height as usize };
        Renderer::new(scene).render(target, &camera, Moment::default(), 0.0, backdrop.as_deref(), &mut Crew::new(0));
        let path = PathBuf::from(text(path, path_length).into_owned());
        Snapshot { pixels, width, height }.write(&path).is_ok() as i32
    })
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_snapshot_read(path: *const u8, path_length: usize, width: *mut u32, height: *mut u32) -> *mut Snapshot {
    guard(std::ptr::null_mut(), || {
        let path = PathBuf::from(text(path, path_length).into_owned());
        Snapshot::read(&path).map_or(std::ptr::null_mut(), |snapshot| {
            (*width, *height) = (snapshot.width, snapshot.height);
            Box::into_raw(Box::new(snapshot))
        })
    })
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_snapshot_pixels(snapshot: *const Snapshot) -> *const u32 {
    (*snapshot).pixels.as_ptr()
}

#[no_mangle]
pub unsafe extern "C" fn vi_avatar_snapshot_free(snapshot: *mut Snapshot) {
    if !snapshot.is_null() {
        guard((), || drop(Box::from_raw(snapshot)));
    }
}

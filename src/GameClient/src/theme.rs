use freya::prelude::Color;
use std::sync::atomic::{AtomicBool, Ordering};

static LIGHT: AtomicBool = AtomicBool::new(false);
static SOLID: AtomicBool = AtomicBool::new(false);

pub const FONT: &str = "Poppins";
pub const RADIUS_SM: f32 = 8.0;
pub const RADIUS: f32 = 10.0;
pub const RADIUS_LG: f32 = 12.0;
pub const NAVBAR_HEIGHT: f32 = 64.0;
pub const STEP_MS: u64 = 320;
pub const STEP_SLIDE: f32 = 44.0;

pub fn set_light(light: bool) {
    LIGHT.store(light, Ordering::Relaxed);
}

pub fn set_solid(solid: bool) {
    SOLID.store(solid, Ordering::Relaxed);
}

pub fn is_light() -> bool {
    LIGHT.load(Ordering::Relaxed)
}

fn pick(dark: Color, light: Color) -> Color {
    if is_light() { light } else { dark }
}

pub fn page() -> Color {
    pick(Color::from_rgb(0x11, 0x17, 0x1C), Color::from_rgb(0xEE, 0xF1, 0xF6))
}

pub fn elevated() -> Color {
    pick(Color::from_rgb(0x15, 0x1C, 0x22), Color::from_rgb(0xFF, 0xFF, 0xFF))
}

pub fn card() -> Color {
    let alpha = if SOLID.load(Ordering::Relaxed) { 0xFF } else { 0xD9 };
    pick(Color::from_argb(alpha, 0x1A, 0x22, 0x29), Color::from_argb(alpha, 0xFF, 0xFF, 0xFF))
}

pub fn border() -> Color {
    pick(Color::from_argb(0x1A, 0xFF, 0xFF, 0xFF), Color::from_argb(0x1A, 0x00, 0x00, 0x00))
}

pub fn text() -> Color {
    pick(Color::from_rgb(0xD5, 0xDB, 0xFF), Color::from_rgb(0x1A, 0x1F, 0x2B))
}

pub fn secondary() -> Color {
    pick(Color::from_rgb(0x75, 0x78, 0x83), Color::from_rgb(0x5D, 0x62, 0x70))
}

pub fn hover() -> Color {
    pick(Color::from_argb(0x14, 0xFF, 0xFF, 0xFF), Color::from_argb(0x12, 0x00, 0x00, 0x00))
}

pub fn pressed() -> Color {
    pick(Color::from_argb(0x24, 0xFF, 0xFF, 0xFF), Color::from_argb(0x20, 0x00, 0x00, 0x00))
}

pub fn accent() -> Color {
    Color::from_rgb(0x2B, 0x4B, 0xFF)
}

pub fn accent_hover() -> Color {
    Color::from_rgb(0x41, 0x5E, 0xFF)
}

pub fn accent_pressed() -> Color {
    Color::from_rgb(0x24, 0x40, 0xDB)
}

pub fn on_accent() -> Color {
    Color::WHITE
}

pub fn glow(alpha: u8) -> Color {
    Color::from_argb(alpha, 0x18, 0x78, 0xF1)
}

pub fn live() -> Color {
    Color::from_rgb(0x3D, 0xD6, 0x8C)
}

pub fn scrim() -> Color {
    pick(Color::from_argb(0xB3, 0x0A, 0x0E, 0x12), Color::from_argb(0x99, 0xD8, 0xDD, 0xE6))
}

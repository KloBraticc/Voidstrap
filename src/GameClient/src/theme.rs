use freya::prelude::Color;
use std::sync::atomic::{AtomicBool, Ordering};

static LIGHT: AtomicBool = AtomicBool::new(false);
static SOLID: AtomicBool = AtomicBool::new(false);

pub const FONT: &str = "Poppins";
pub const RADIUS_SM: f32 = 8.0;
pub const RADIUS: f32 = 12.0;
pub const RADIUS_LG: f32 = 16.0;
pub const NAVBAR_HEIGHT: f32 = 68.0;
pub const STEP_MS: u64 = 320;
pub const STEP_SLIDE: f32 = 44.0;
pub const SPACE_MD: f32 = 16.0;
pub const SPACE_LG: f32 = 24.0;
pub const SPACE_XL: f32 = 32.0;
pub const TOGGLE_MS: u64 = 180;

pub const BACKGROUND: Color = Color::from_rgb(0x0E, 0x0C, 0x15);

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
    pick(BACKGROUND, Color::from_rgb(0xF2, 0xF0, 0xF8))
}

pub fn elevated() -> Color {
    pick(Color::from_rgb(0x18, 0x15, 0x22), Color::from_rgb(0xFF, 0xFF, 0xFF))
}

pub fn card() -> Color {
    let alpha = if SOLID.load(Ordering::Relaxed) { 0xFF } else { 0xC8 };
    pick(Color::from_argb(alpha, 0x19, 0x16, 0x24), Color::from_argb(alpha, 0xFF, 0xFF, 0xFF))
}

pub fn surface() -> Color {
    pick(Color::from_argb(0x0D, 0xFF, 0xFF, 0xFF), Color::from_argb(0x0A, 0x2A, 0x14, 0x5C))
}

pub fn border() -> Color {
    pick(Color::from_argb(0x17, 0xFF, 0xFF, 0xFF), Color::from_argb(0x17, 0x2A, 0x14, 0x5C))
}

pub fn border_strong() -> Color {
    pick(Color::from_argb(0x2A, 0xFF, 0xFF, 0xFF), Color::from_argb(0x2A, 0x2A, 0x14, 0x5C))
}

pub fn text() -> Color {
    pick(Color::from_rgb(0xEE, 0xEA, 0xF8), Color::from_rgb(0x1C, 0x18, 0x2A))
}

pub fn secondary() -> Color {
    pick(Color::from_rgb(0x9A, 0x93, 0xB0), Color::from_rgb(0x5E, 0x58, 0x72))
}

pub fn muted() -> Color {
    pick(Color::from_rgb(0x6E, 0x68, 0x84), Color::from_rgb(0x8A, 0x84, 0x9C))
}

pub fn hover() -> Color {
    pick(Color::from_argb(0x12, 0xFF, 0xFF, 0xFF), Color::from_argb(0x10, 0x2A, 0x14, 0x5C))
}

pub fn pressed() -> Color {
    pick(Color::from_argb(0x20, 0xFF, 0xFF, 0xFF), Color::from_argb(0x1C, 0x2A, 0x14, 0x5C))
}

pub fn accent() -> Color {
    Color::from_rgb(0x8B, 0x5C, 0xF6)
}

pub fn accent_hover() -> Color {
    Color::from_rgb(0x9D, 0x74, 0xF8)
}

pub fn accent_pressed() -> Color {
    Color::from_rgb(0x7C, 0x3A, 0xED)
}

pub fn accent_text() -> Color {
    pick(Color::from_rgb(0xC4, 0xB0, 0xFC), Color::from_rgb(0x6D, 0x28, 0xD9))
}

pub fn accent_soft(alpha: u8) -> Color {
    Color::from_argb(alpha, 0x8B, 0x5C, 0xF6)
}

pub fn on_accent() -> Color {
    Color::WHITE
}

pub fn shade(alpha: u8) -> Color {
    pick(Color::from_argb(alpha, 0x0A, 0x08, 0x10), Color::from_argb(alpha / 2, 0xF2, 0xF0, 0xF8))
}

pub fn shadow(alpha: u8) -> Color {
    Color::from_argb(alpha, 0x05, 0x02, 0x0C)
}

pub fn live() -> Color {
    Color::from_rgb(0x3D, 0xD6, 0x8C)
}

pub fn scrim() -> Color {
    pick(Color::from_argb(0xC0, 0x08, 0x06, 0x0E), Color::from_argb(0x99, 0xDC, 0xD8, 0xE8))
}

pub fn mix(from: Color, to: Color, t: f32) -> Color {
    let t = t.clamp(0., 1.);
    let lerp = |a: u8, b: u8| (a as f32 + (b as f32 - a as f32) * t).round() as u8;
    Color::from_argb(lerp(from.a(), to.a()), lerp(from.r(), to.r()), lerp(from.g(), to.g()), lerp(from.b(), to.b()))
}

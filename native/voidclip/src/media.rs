use std::sync::Arc;

const MICROS: i128 = 1_000_000;
const SOFTWARE_HEIGHT: u32 = 1080;
const SOFTWARE_FPS: u32 = 60;
const LARGEST_RATE: [f64; 4] = [8e6, 16e6, 28e6, 50e6];

pub const QUALITY: [u32; 4] = [34, 31, 28, 24];
pub const SOUND_RATE: u32 = 48_000;
pub const SOUND_BITRATE: u32 = 160_000;

pub type Size = (u32, u32);

pub fn limits(height: u32, fps: u32, software: bool) -> (u32, u32) {
    let height = if height == 0 { u32::MAX } else { height };
    let fps = fps.clamp(15, 240);
    if software { (height.min(SOFTWARE_HEIGHT), fps.min(SOFTWARE_FPS)) } else { (height, fps) }
}

pub fn fit(from: Size, limit: u32) -> Size {
    let height = limit.min(from.1) & !1;
    let width = (from.0 as u64 * height as u64 + from.1 as u64) / (from.1.max(1) as u64 * 2) * 2;
    (width as u32, height)
}

pub fn largest_rate(quality: usize, size: Size, fps: u32) -> f64 {
    LARGEST_RATE[quality] * (size.0 as f64 * size.1 as f64 * fps as f64 / (1920.0 * 1080.0 * 60.0)).powf(0.75)
}

#[derive(Clone, Debug, PartialEq)]
pub struct Track {
    pub video: bool,
    pub timescale: u32,
    pub step: u32,
    pub width: u16,
    pub height: u16,
    pub description: Arc<[u8]>,
}

impl Track {
    pub fn micros(&self, ticks: i64) -> i64 {
        (ticks as i128 * MICROS).div_euclid(self.timescale.max(1) as i128) as i64
    }

    pub fn ticks(&self, micros: i64) -> i64 {
        (micros as i128 * self.timescale as i128 + MICROS / 2).div_euclid(MICROS) as i64
    }
}

#[derive(Clone)]
pub struct Packet {
    pub track: usize,
    pub key: bool,
    pub dts: i64,
    pub cts: i32,
    pub data: Arc<[u8]>,
}

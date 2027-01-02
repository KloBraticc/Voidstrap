use super::lanes::{with_lanes, Lanes};
use super::math::Rgb;
use crate::Picture;

const MAX_SIDE: usize = 1024;
const MAX_BYTES: u64 = 64 * 1024 * 1024;
const MAX_PACKED: usize = 16 * 1024 * 1024;
const SEE_THROUGH: u32 = 250;
const SCAN_LIMIT: f32 = 96.0;
const SCAN_MARGIN: i32 = 2;
const CAST_ALPHA: u32 = 110;
const EVEN: u32 = 0x00FF_00FF;

#[derive(Clone, Copy, Debug)]
#[repr(C)]
pub struct Level {
    pub start: u32,
    pub width: u32,
    pub height: u32,
}

pub struct Texture {
    pub pixels: Vec<u32>,
    pub levels: Vec<Level>,
    pub transparent: bool,
}

impl Texture {
    pub fn decode(data: &[u8]) -> Option<Texture> {
        if data.len() > MAX_PACKED {
            return None;
        }
        let input: &'static [u8] = unsafe { std::slice::from_raw_parts(data.as_ptr(), data.len()) };
        let mut picture = Picture::open(input, 0, MAX_BYTES).ok()?;
        let (width, height) = (picture.width as usize, picture.height as usize);
        let mut pixels = vec![0u32; width * height];
        picture.read(bytes_of(&mut pixels)).ok()?;
        drop(picture);
        Some(Texture::new(pixels, width, height))
    }

    pub fn new(mut pixels: Vec<u32>, mut width: usize, mut height: usize) -> Texture {
        while width > MAX_SIDE || height > MAX_SIDE {
            let mut smaller = vec![0; half(width) * half(height)];
            halve(&pixels, width, height, &mut smaller);
            pixels = smaller;
            (width, height) = (half(width), half(height));
        }
        let transparent = pixels.iter().any(|pixel| pixel >> 24 < SEE_THROUGH);
        let mut levels = vec![Level { start: 0, width: width as u32, height: height as u32 }];
        let mut total = width * height;
        while width > 1 || height > 1 {
            (width, height) = (half(width), half(height));
            levels.push(Level { start: total as u32, width: width as u32, height: height as u32 });
            total += width * height;
        }
        pixels.reserve_exact(total - pixels.len());
        pixels.resize(total, 0);
        for pair in levels.windows(2) {
            let (above, below) = pixels.split_at_mut(pair[1].start as usize);
            let count = (pair[1].width * pair[1].height) as usize;
            halve(&above[pair[0].start as usize..], pair[0].width as usize, pair[0].height as usize, &mut below[..count]);
        }
        Texture { pixels, levels, transparent }
    }

    pub fn shrunk(&self, side: u32) -> Option<Texture> {
        let first = self.levels.iter().position(|level| level.width.max(level.height) <= side).filter(|first| *first > 0)?;
        let start = self.levels[first].start;
        let levels = self.levels[first..].iter().map(|level| Level { start: level.start - start, ..*level }).collect();
        Some(Texture { pixels: self.pixels[start as usize..].to_vec(), levels, transparent: self.transparent })
    }

    pub fn over(&self, color: Rgb) -> Texture {
        let top = self.levels[0];
        let mut pixels = self.pixels[..(top.width * top.height) as usize].to_vec();
        unsafe { lay_over(&mut pixels, color) };
        Texture::new(pixels, top.width as usize, top.height as usize)
    }

    pub fn is_opaque(&self, corners: [[f32; 2]; 3]) -> bool {
        let top = self.levels[0];
        let size = [top.width as f32, top.height as f32];
        let mut low = [0.0f32; 2];
        let mut high = [0.0f32; 2];
        for axis in 0..2 {
            let least = corners.iter().map(|c| c[axis]).fold(f32::MAX, f32::min);
            let most = corners.iter().map(|c| c[axis]).fold(f32::MIN, f32::max);
            low[axis] = (least - least.floor()) * size[axis];
            high[axis] = (most - least.floor()) * size[axis];
            if !(high[axis] - low[axis] < SCAN_LIMIT && high[axis] <= size[axis]) {
                return false;
            }
        }
        let range = |axis: usize| (low[axis] as i32 - SCAN_MARGIN).max(0) as usize..((high[axis] as i32 + SCAN_MARGIN + 1).max(0) as usize).min(size[axis] as usize);
        range(1).all(|y| self.pixels[y * top.width as usize..][range(0)].iter().all(|pixel| pixel >> 24 >= SEE_THROUGH))
    }

    pub fn casts(&self, u: f32, v: f32) -> bool {
        let level = self.levels[1.min(self.levels.len() - 1)];
        let place = |value: f32, size: u32| (((value - value.floor()) * size as f32) as u32).min(size - 1);
        let index = level.start + place(v, level.height) * level.width + place(u, level.width);
        self.pixels[index as usize] >> 24 > CAST_ALPHA
    }

    pub fn alpha(&self, u: f32, v: f32, lod: f32) -> f32 {
        let lod = lod.clamp(0.0, self.levels.len() as f32 - 1.0);
        let whole = lod as usize;
        let near = self.level_alpha(self.levels[whole], u, v);
        let blend = lod - whole as f32;
        if blend <= 0.02 {
            return near;
        }
        near + (self.level_alpha(self.levels[whole + 1], u, v) - near) * blend
    }

    fn level_alpha(&self, level: Level, u: f32, v: f32) -> f32 {
        let split = |value: f32, size: u32| {
            let at = (value - value.floor()) * size as f32 - 0.5;
            let first = at.floor();
            (first.max(0.0) as u32, ((first + 1.0) as u32).min(size - 1), at - first)
        };
        let (left, right, tx) = split(u, level.width);
        let (top, bottom, ty) = split(v, level.height);
        let read = |x: u32, y: u32| (self.pixels[(level.start + y * level.width + x) as usize] >> 24) as f32;
        let above = read(left, top) + (read(right, top) - read(left, top)) * tx;
        let below = read(left, bottom) + (read(right, bottom) - read(left, bottom)) * tx;
        above + (below - above) * ty
    }
}

with_lanes! {
    unsafe fn lay_over(pixels: &mut [u32], color: Rgb) => lay_over_lanes;
}

#[inline(always)]
unsafe fn lay_over_lanes<S: Lanes>(pixels: &mut [u32], color: Rgb) {
    let [red, green, blue] = color.0.map(|channel| channel as u16);
    let under = [blue, green, red, 255];
    for pixel in bytes_of(pixels).chunks_exact_mut(4) {
        let alpha = pixel[3] as u16;
        for (channel, under) in pixel.iter_mut().zip(under) {
            let sum = *channel as u16 * alpha + under * (255 - alpha);
            *channel = (sum + 1 + (sum >> 8) >> 8) as u8;
        }
        pixel[3] = 255;
    }
}

pub fn bytes_of(pixels: &mut [u32]) -> &mut [u8] {
    unsafe { std::slice::from_raw_parts_mut(pixels.as_mut_ptr().cast(), pixels.len() * 4) }
}

fn half(size: usize) -> usize {
    (size / 2).max(1)
}

fn halve(source: &[u32], width: usize, height: usize, target: &mut [u32]) {
    let new_width = half(width);
    for (y, row) in target.chunks_exact_mut(new_width).enumerate() {
        let top = &source[(y * 2).min(height - 1) * width..][..width];
        let bottom = &source[(y * 2 + 1).min(height - 1) * width..][..width];
        if width == 1 {
            row[0] = average([top[0], top[0], bottom[0], bottom[0]]);
            continue;
        }
        let opaque = top.iter().chain(bottom).fold(u32::MAX, |all, pixel| all & pixel) >> 24 == 255;
        let pairs = row.iter_mut().zip(top.chunks_exact(2).zip(bottom.chunks_exact(2)));
        if opaque {
            pairs.for_each(|(pixel, (top, bottom))| {
                let even = (top[0] & EVEN) + (top[1] & EVEN) + (bottom[0] & EVEN) + (bottom[1] & EVEN) + 0x0002_0002;
                let odd = (top[0] >> 8 & EVEN) + (top[1] >> 8 & EVEN) + (bottom[0] >> 8 & EVEN) + (bottom[1] >> 8 & EVEN) + 0x0002_0002;
                *pixel = (even >> 2 & EVEN) | (odd >> 2 & EVEN) << 8;
            });
        } else {
            pairs.for_each(|(pixel, (top, bottom))| *pixel = average([top[0], top[1], bottom[0], bottom[1]]));
        }
    }
}

fn average(pixels: [u32; 4]) -> u32 {
    let total: u32 = pixels.iter().map(|pixel| pixel >> 24).sum();
    let weight = if total == 0 { 4 } else { total };
    let channel = |shift: u32| {
        let sum: u32 = pixels.iter().map(|pixel| (pixel >> shift & 255) * if total == 0 { 1 } else { pixel >> 24 }).sum();
        (sum + weight / 2) / weight << shift
    };
    (total + 2) / 4 << 24 | channel(16) | channel(8) | channel(0)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_shrunk_texture_keeps_its_smaller_levels() {
        let texture = Texture::new((0..64 * 32).map(|index| 0xFF00_0000 | index).collect(), 64, 32);
        let small = texture.shrunk(16).unwrap();
        assert_eq!((small.levels[0].start, small.levels[0].width, small.levels[0].height), (0, 16, 8));
        assert_eq!(small.pixels[..], texture.pixels[texture.levels[2].start as usize..]);
        assert!(small.shrunk(16).is_none());
    }

    #[test]
    fn both_ways_to_halve_agree() {
        let pixels: Vec<u32> = (0..64u32).map(|i| 0xFF00_0000 | i.wrapping_mul(0x0123_4567) & 0xFF_FFFF).collect();
        let mut quick = vec![0; 16];
        halve(&pixels, 8, 8, &mut quick);
        for y in 0..4 {
            for x in 0..4 {
                let at = |dx: usize, dy: usize| pixels[(y * 2 + dy) * 8 + x * 2 + dx];
                assert_eq!(quick[y * 4 + x], average([at(0, 0), at(1, 0), at(0, 1), at(1, 1)]));
            }
        }
    }

    #[test]
    fn odd_sizes_end_at_one_pixel() {
        let texture = Texture::new(vec![0xFF10_2030; 7 * 3], 7, 3);
        let last = texture.levels.last().unwrap();
        assert_eq!((last.width, last.height), (1, 1));
        assert_eq!(texture.pixels[last.start as usize], 0xFF10_2030);
        assert!(!texture.transparent);
    }
}

mod avatar;
mod font;
mod texture;

use std::io::Cursor;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::Arc;

use fast_image_resize::images::{Image, ImageRef};
use fast_image_resize::{FilterType, PixelType, ResizeAlg, ResizeOptions, Resizer};
use image::metadata::Orientation;
use image::{ColorType, DynamicImage, ImageDecoder, ImageReader, Limits, RgbaImage};

pub const VI_OK: i32 = 0;
pub const VI_INVALID: i32 = 1;
pub const VI_UNSUPPORTED: i32 = 2;
pub const VI_TOO_LARGE: i32 = 3;
pub const VI_FAILED: i32 = 4;
pub const VI_END: i32 = 5;

const BICUBIC: u32 = 0;

#[no_mangle]
pub extern "C" fn vi_version() -> u32 {
    9
}

pub struct Picture {
    decoder: Option<Box<dyn ImageDecoder>>,
    orientation: Orientation,
    width: u32,
    height: u32,
    scaled: bool,
}

impl Picture {
    fn open(input: &'static [u8], max_width: u32, max_bytes: u64) -> Result<Self, i32> {
        let mut decoder = open_reader(input)?.into_decoder().map_err(|_| VI_UNSUPPORTED)?;
        let (mut width, mut height) = decoder.dimensions();
        if width == 0 || height == 0 {
            return Err(VI_INVALID);
        }
        if (width as u64) * (height as u64) * 4 > max_bytes {
            return Err(VI_TOO_LARGE);
        }
        let mut limits = Limits::default();
        limits.max_alloc = Some(max_bytes.saturating_mul(2));
        decoder.set_limits(limits).map_err(|_| VI_TOO_LARGE)?;
        let orientation = decoder.orientation().unwrap_or(Orientation::NoTransforms);
        if matches!(orientation, Orientation::Rotate90 | Orientation::Rotate270 | Orientation::Rotate90FlipH | Orientation::Rotate270FlipH) {
            (width, height) = (height, width);
        }
        let scaled = max_width > 0 && width > max_width;
        if scaled {
            height = ((height as f64) * (max_width as f64) / (width as f64)).round().max(1.0) as u32;
            width = max_width;
        }
        Ok(Self { decoder: Some(Box::new(decoder)), orientation, width, height, scaled })
    }

    fn read(&mut self, output: &mut [u8]) -> Result<(), i32> {
        let decoder = self.decoder.take().ok_or(VI_INVALID)?;
        if self.orientation == Orientation::NoTransforms && !self.scaled {
            match decoder.color_type() {
                ColorType::Rgba8 => {
                    decoder.read_image_boxed(output).map_err(|_| VI_FAILED)?;
                    swap_channels(output);
                    return Ok(());
                }
                ColorType::Rgb8 => {
                    let start = output.len() / 4;
                    decoder.read_image_boxed(&mut output[start..]).map_err(|_| VI_FAILED)?;
                    for (to, from) in (0..output.len()).step_by(4).zip((start..).step_by(3)) {
                        let pixel = [output[from + 2], output[from + 1], output[from], u8::MAX];
                        output[to..to + 4].copy_from_slice(&pixel);
                    }
                    return Ok(());
                }
                _ => {}
            }
        }
        let mut image = DynamicImage::from_decoder(decoder).map_err(|_| VI_FAILED)?;
        image.apply_orientation(self.orientation);
        let image = image.into_rgba8();
        if !self.scaled {
            copy_swapped(image.as_raw(), output);
            return Ok(());
        }
        if resize(&mut Resizer::new(), image.as_raw(), image.dimensions(), output, (self.width, self.height), BICUBIC).is_none() {
            let image = image::imageops::resize(&image, self.width, self.height, image::imageops::FilterType::CatmullRom);
            output.copy_from_slice(image.as_raw());
        }
        swap_channels(output);
        Ok(())
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_decode_open(
    data: *const u8,
    length: usize,
    max_width: u32,
    max_bytes: u64,
    out_width: *mut u32,
    out_height: *mut u32,
    out_picture: *mut *mut Picture,
) -> i32 {
    if data.is_null() || length == 0 || out_width.is_null() || out_height.is_null() || out_picture.is_null() {
        return VI_INVALID;
    }
    *out_picture = std::ptr::null_mut();
    let input: &'static [u8] = std::slice::from_raw_parts(data, length);
    match catch_unwind(AssertUnwindSafe(|| Picture::open(input, max_width, max_bytes))) {
        Ok(Ok(picture)) => {
            *out_width = picture.width;
            *out_height = picture.height;
            *out_picture = Box::into_raw(Box::new(picture));
            VI_OK
        }
        Ok(Err(code)) => code,
        Err(_) => VI_FAILED,
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_decode_read(picture: *mut Picture, pixels: *mut u8, length: usize) -> i32 {
    if picture.is_null() || pixels.is_null() {
        return VI_INVALID;
    }
    let picture = &mut *picture;
    if length as u64 != (picture.width as u64) * (picture.height as u64) * 4 {
        return VI_INVALID;
    }
    let output = std::slice::from_raw_parts_mut(pixels, length);
    match catch_unwind(AssertUnwindSafe(|| picture.read(output))) {
        Ok(Ok(())) => VI_OK,
        Ok(Err(code)) => code,
        Err(_) => VI_FAILED,
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_decode_close(picture: *mut Picture) {
    if !picture.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| drop(Box::from_raw(picture))));
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_free(pixels: *mut u8, length: usize) {
    if pixels.is_null() || length == 0 {
        return;
    }
    drop(Box::from_raw(std::ptr::slice_from_raw_parts_mut(pixels, length)));
}

fn swap_channels(pixels: &mut [u8]) {
    for pixel in pixels.chunks_exact_mut(4) {
        pixel.swap(0, 2);
    }
}

fn copy_swapped(source: &[u8], target: &mut [u8]) {
    for (to, from) in target.chunks_exact_mut(4).zip(source.chunks_exact(4)) {
        to.copy_from_slice(&[from[2], from[1], from[0], from[3]]);
    }
}

fn resize(resizer: &mut Resizer, source: &[u8], from: (u32, u32), output: &mut [u8], to: (u32, u32), filter: u32) -> Option<()> {
    let algorithm = match filter {
        BICUBIC => ResizeAlg::Convolution(FilterType::CatmullRom),
        1 => ResizeAlg::Convolution(FilterType::Lanczos3),
        2 => ResizeAlg::Convolution(FilterType::Bilinear),
        3 => ResizeAlg::Nearest,
        _ => return None,
    };
    let input = ImageRef::new(from.0, from.1, source, PixelType::U8x4).ok()?;
    let mut output = Image::from_slice_u8(to.0, to.1, output, PixelType::U8x4).ok()?;
    resizer.resize(&input, &mut output, &ResizeOptions::new().resize_alg(algorithm).use_alpha(true)).ok()
}

const MAX_EDGE: u32 = 16384;
const MAX_PIXEL_BYTES: u64 = 512 * 1024 * 1024;

unsafe fn give(mut bytes: Vec<u8>, out_bytes: *mut *mut u8, out_length: *mut usize) {
    bytes.shrink_to_fit();
    let mut boxed = bytes.into_boxed_slice();
    *out_length = boxed.len();
    *out_bytes = boxed.as_mut_ptr();
    std::mem::forget(boxed);
}

unsafe fn bgra_pixels<'a>(pixels: *const u8, length: usize, width: u32, height: u32) -> Option<&'a [u8]> {
    if pixels.is_null() || width == 0 || height == 0 || width > MAX_EDGE || height > MAX_EDGE {
        return None;
    }
    let expected = (width as u64) * (height as u64) * 4;
    if expected != length as u64 || expected > MAX_PIXEL_BYTES {
        return None;
    }
    Some(std::slice::from_raw_parts(pixels, length))
}

unsafe fn bgra_image(pixels: *const u8, length: usize, width: u32, height: u32) -> Option<RgbaImage> {
    let source = bgra_pixels(pixels, length, width, height)?;
    let mut data = vec![0; length];
    copy_swapped(source, &mut data);
    RgbaImage::from_raw(width, height, data)
}

#[no_mangle]
pub unsafe extern "C" fn vi_resize_bgra(
    pixels: *const u8,
    length: usize,
    width: u32,
    height: u32,
    new_width: u32,
    new_height: u32,
    filter: u32,
    output: *mut u8,
    output_length: usize,
) -> i32 {
    if output.is_null() || new_width == 0 || new_height == 0 || new_width > MAX_EDGE || new_height > MAX_EDGE || filter > 3 {
        return VI_INVALID;
    }
    let expected = (new_width as u64) * (new_height as u64) * 4;
    if expected > MAX_PIXEL_BYTES {
        return VI_TOO_LARGE;
    }
    if output_length as u64 != expected {
        return VI_INVALID;
    }
    let Some(source) = bgra_pixels(pixels, length, width, height) else {
        return VI_INVALID;
    };
    let output = std::slice::from_raw_parts_mut(output, output_length);
    match catch_unwind(AssertUnwindSafe(|| resize(&mut Resizer::new(), source, (width, height), output, (new_width, new_height), filter))) {
        Ok(Some(())) => VI_OK,
        _ => VI_FAILED,
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_encode_bgra(
    pixels: *const u8,
    length: usize,
    width: u32,
    height: u32,
    format: u32,
    level: u32,
    out_bytes: *mut *mut u8,
    out_length: *mut usize,
) -> i32 {
    if out_bytes.is_null() || out_length.is_null() {
        return VI_INVALID;
    }
    *out_bytes = std::ptr::null_mut();
    *out_length = 0;
    let Some(image) = bgra_image(pixels, length, width, height) else {
        return VI_INVALID;
    };
    let result = catch_unwind(AssertUnwindSafe(|| -> Result<Vec<u8>, i32> {
        let mut output = Vec::new();
        match format {
            0 => {
                let compression = match level {
                    0 => image::codecs::png::CompressionType::Fast,
                    2 => image::codecs::png::CompressionType::Best,
                    _ => image::codecs::png::CompressionType::Default,
                };
                let encoder = image::codecs::png::PngEncoder::new_with_quality(&mut output, compression, image::codecs::png::FilterType::Adaptive);
                image.write_with_encoder(encoder).map_err(|_| VI_FAILED)?;
            }
            1 => {
                let quality = level.clamp(1, 100) as u8;
                let rgb = DynamicImage::ImageRgba8(image).into_rgb8();
                let encoder = image::codecs::jpeg::JpegEncoder::new_with_quality(&mut output, quality);
                rgb.write_with_encoder(encoder).map_err(|_| VI_FAILED)?;
            }
            2 => {
                let encoder = image::codecs::bmp::BmpEncoder::new(&mut output);
                image.write_with_encoder(encoder).map_err(|_| VI_FAILED)?;
            }
            3 => {
                let encoder = image::codecs::webp::WebPEncoder::new_lossless(&mut output);
                image.write_with_encoder(encoder).map_err(|_| VI_FAILED)?;
            }
            4 => {
                let mut encoder = image::codecs::gif::GifEncoder::new(&mut output);
                encoder.encode_frame(image::Frame::new(image)).map_err(|_| VI_FAILED)?;
            }
            _ => return Err(VI_UNSUPPORTED),
        }
        Ok(output)
    }));
    match result {
        Ok(Ok(data)) => {
            give(data, out_bytes, out_length);
            VI_OK
        }
        Ok(Err(code)) => code,
        Err(_) => VI_FAILED,
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_identify(data: *const u8, length: usize, out_width: *mut u32, out_height: *mut u32) -> i32 {
    if data.is_null() || length == 0 || out_width.is_null() || out_height.is_null() {
        return VI_INVALID;
    }
    let input = std::slice::from_raw_parts(data, length);
    let result = catch_unwind(AssertUnwindSafe(|| -> Result<(u32, u32), i32> {
        open_reader(input)?.into_dimensions().map_err(|_| VI_UNSUPPORTED)
    }));
    match result {
        Ok(Ok((width, height))) if width > 0 && height > 0 => {
            *out_width = width;
            *out_height = height;
            VI_OK
        }
        Ok(Ok(_)) => VI_INVALID,
        Ok(Err(code)) => code,
        Err(_) => VI_FAILED,
    }
}

fn open_reader(input: &[u8]) -> Result<ImageReader<Cursor<&[u8]>>, i32> {
    let mut reader = ImageReader::new(Cursor::new(input)).with_guessed_format().map_err(|_| VI_INVALID)?;
    if reader.format().is_none() {
        if input.len() < 18 {
            return Err(VI_UNSUPPORTED);
        }
        reader.set_format(image::ImageFormat::Tga);
    }
    Ok(reader)
}

fn fit_size(width: u32, height: u32, max_width: u32, max_height: u32) -> (u32, u32) {
    if (max_width == 0 || width <= max_width) && (max_height == 0 || height <= max_height) {
        return (width, height);
    }
    let scale_x = if max_width == 0 { f64::MAX } else { max_width as f64 / width as f64 };
    let scale_y = if max_height == 0 { f64::MAX } else { max_height as f64 / height as f64 };
    let scale = scale_x.min(scale_y);
    (((width as f64 * scale).round().max(1.0)) as u32, ((height as f64 * scale).round().max(1.0)) as u32)
}

fn animation_frames(input: Arc<[u8]>, format: image::ImageFormat) -> Option<image::Frames<'static>> {
    use image::AnimationDecoder;
    match format {
        image::ImageFormat::Gif => image::codecs::gif::GifDecoder::new(Cursor::new(input)).ok().map(|decoder| decoder.into_frames()),
        image::ImageFormat::WebP => {
            let decoder = image::codecs::webp::WebPDecoder::new(Cursor::new(input)).ok()?;
            if decoder.has_animation() {
                Some(decoder.into_frames())
            } else {
                None
            }
        }
        image::ImageFormat::Png => {
            let decoder = image::codecs::png::PngDecoder::new(Cursor::new(input)).ok()?;
            if decoder.is_apng().unwrap_or(false) {
                decoder.apng().ok().map(|decoder| decoder.into_frames())
            } else {
                None
            }
        }
        _ => None,
    }
}

fn frame_delay(frame: &image::Frame) -> u32 {
    let (numerator, denominator) = frame.delay().numer_denom_ms();
    numerator.checked_div(denominator).unwrap_or(0)
}

pub struct Animation {
    input: Arc<[u8]>,
    format: image::ImageFormat,
    frames: image::Frames<'static>,
    width: u32,
    height: u32,
    index: u32,
    filter: u32,
    repeat: bool,
    resizer: Resizer,
}

impl Animation {
    fn open(input: &[u8], max_width: u32, max_height: u32, max_bytes: u64, filter: u32, repeat: bool) -> Result<Self, i32> {
        let reader = open_reader(input)?;
        let format = reader.format().ok_or(VI_UNSUPPORTED)?;
        let (source_width, source_height) = reader.into_dimensions().map_err(|_| VI_UNSUPPORTED)?;
        if source_width == 0 || source_height == 0 || source_width > MAX_EDGE || source_height > MAX_EDGE || (source_width as u64) * (source_height as u64) * 4 > max_bytes.min(MAX_PIXEL_BYTES) {
            return Err(VI_TOO_LARGE);
        }
        let (width, height) = fit_size(source_width, source_height, max_width, max_height);
        let input: Arc<[u8]> = input.into();
        let frames = animation_frames(input.clone(), format).ok_or(VI_UNSUPPORTED)?;
        Ok(Self { input, format, frames, width, height, index: 0, filter, repeat, resizer: Resizer::new() })
    }

    fn next(&mut self, output: &mut [u8]) -> Result<(u32, u32), i32> {
        for _ in 0..2 {
            match self.frames.next() {
                Some(Ok(frame)) => {
                    let delay = frame_delay(&frame);
                    let image = frame.into_buffer();
                    if image.dimensions() == (self.width, self.height) {
                        copy_swapped(image.as_raw(), output);
                    } else {
                        resize(&mut self.resizer, image.as_raw(), image.dimensions(), output, (self.width, self.height), self.filter).ok_or(VI_FAILED)?;
                        swap_channels(output);
                    }
                    let index = self.index;
                    self.index += 1;
                    return Ok((delay, index));
                }
                None if !self.repeat => return Err(VI_END),
                Some(Err(_)) if !self.repeat => return Err(VI_FAILED),
                _ => {}
            }
            self.frames = animation_frames(self.input.clone(), self.format).ok_or(VI_FAILED)?;
            self.index = 0;
        }
        Err(VI_FAILED)
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_animation_open(
    data: *const u8,
    length: usize,
    max_width: u32,
    max_height: u32,
    max_bytes: u64,
    filter: u32,
    repeat: u32,
    out_width: *mut u32,
    out_height: *mut u32,
    out_animation: *mut *mut Animation,
) -> i32 {
    if data.is_null() || length == 0 || filter > 3 || out_width.is_null() || out_height.is_null() || out_animation.is_null() {
        return VI_INVALID;
    }
    *out_animation = std::ptr::null_mut();
    let input = std::slice::from_raw_parts(data, length);
    match catch_unwind(AssertUnwindSafe(|| Animation::open(input, max_width, max_height, max_bytes, filter, repeat != 0))) {
        Ok(Ok(animation)) => {
            *out_width = animation.width;
            *out_height = animation.height;
            *out_animation = Box::into_raw(Box::new(animation));
            VI_OK
        }
        Ok(Err(code)) => code,
        Err(_) => VI_FAILED,
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_animation_next(animation: *mut Animation, pixels: *mut u8, length: usize, out_delay: *mut u32, out_index: *mut u32) -> i32 {
    if animation.is_null() || pixels.is_null() || out_delay.is_null() || out_index.is_null() {
        return VI_INVALID;
    }
    let animation = &mut *animation;
    if length as u64 != (animation.width as u64) * (animation.height as u64) * 4 {
        return VI_INVALID;
    }
    let output = std::slice::from_raw_parts_mut(pixels, length);
    match catch_unwind(AssertUnwindSafe(|| animation.next(output))) {
        Ok(Ok((delay, index))) => {
            *out_delay = delay;
            *out_index = index;
            VI_OK
        }
        Ok(Err(code)) => code,
        Err(_) => VI_FAILED,
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_animation_close(animation: *mut Animation) {
    if !animation.is_null() {
        drop(Box::from_raw(animation));
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_encode_gif_frames(
    pixels: *const u8,
    length: usize,
    width: u32,
    height: u32,
    count: u32,
    delay_ms: u32,
    out_bytes: *mut *mut u8,
    out_length: *mut usize,
) -> i32 {
    if pixels.is_null() || out_bytes.is_null() || out_length.is_null() || count == 0 || width == 0 || height == 0 || width > MAX_EDGE || height > MAX_EDGE {
        return VI_INVALID;
    }
    *out_bytes = std::ptr::null_mut();
    *out_length = 0;
    let frame_bytes = (width as u64) * (height as u64) * 4;
    if frame_bytes * (count as u64) != length as u64 || length as u64 > MAX_PIXEL_BYTES {
        return VI_INVALID;
    }
    let result = catch_unwind(AssertUnwindSafe(|| -> Result<Vec<u8>, i32> {
        let mut output = Vec::new();
        {
            let mut encoder = image::codecs::gif::GifEncoder::new(&mut output);
            encoder.set_repeat(image::codecs::gif::Repeat::Infinite).map_err(|_| VI_FAILED)?;
            for index in 0..count as usize {
                let start = index * frame_bytes as usize;
                let image = bgra_image(pixels.add(start), frame_bytes as usize, width, height).ok_or(VI_INVALID)?;
                let delay = image::Delay::from_numer_denom_ms(delay_ms, 1);
                encoder.encode_frame(image::Frame::from_parts(image, 0, 0, delay)).map_err(|_| VI_FAILED)?;
            }
        }
        Ok(output)
    }));
    match result {
        Ok(Ok(data)) => {
            give(data, out_bytes, out_length);
            VI_OK
        }
        Ok(Err(code)) => code,
        Err(_) => VI_FAILED,
    }
}

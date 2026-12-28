use super::convert::Converter;
use super::screen::{surface, Gpu, Picture};
use super::{audio, encoder, Media};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;

const RED: [u8; 3] = [63, 102, 240];
const GREEN: [u8; 3] = [173, 42, 26];
const BLUE: [u8; 3] = [32, 240, 118];
const WHITE: [u8; 3] = [235, 128, 128];
const BLACK: [u8; 3] = [16, 128, 128];

#[test]
fn process_loopback_opens_for_the_captured_process() {
    let _media = Media::start().unwrap();
    assert!(audio::process_loopback_opens(std::process::id(), 48_000));
    assert!(audio::process_loopback_opens(std::process::id(), 44_100));
}

#[test]
fn hardware_encoders_survive_many_restarts() {
    let _media = Media::start().unwrap();
    let Ok(screen) = super::screen::Screen::open(0) else {
        return;
    };
    let gpu = &screen.gpu;
    let mut slot = None;
    let desc = surface(1280, 720, DXGI_FORMAT_B8G8R8A8_UNORM, D3D11_BIND_SHADER_RESOURCE);
    let picture = Picture::fit(&mut slot, gpu, &desc, DXGI_MODE_ROTATION_IDENTITY, 0.0).unwrap();
    for round in 0..30 {
        for hevc in [true, false] {
            let Some(found) = encoder::candidates(gpu, hevc).into_iter().find(|found| !found.software && found.hevc == hevc) else {
                continue;
            };
            let format = encoder::Format { size: (1280, 720), fps: 60, quality: 2, hevc, software: false };
            let mut encoder = encoder::Encoder::start(found.activate, gpu, format).unwrap_or_else(|error| panic!("round {round}: {error}"));
            let mut sent = 0;
            let end = std::time::Instant::now() + std::time::Duration::from_secs(5);
            while sent < 4 + round % 5 && std::time::Instant::now() < end {
                encoder.poll().unwrap();
                if encoder.ready() && encoder.feed(picture, sent * encoder::SECOND / 60, false).unwrap() {
                    sent += 1;
                }
            }
            assert!(sent > 0);
        }
    }
}

fn convert(gpu: &Gpu, rotation: DXGI_MODE_ROTATION, wide: bool, target: (u32, u32), points: &[(u32, u32)]) -> Vec<[u8; 3]> {
    let quadrants = [[1.0, 0.0, 0.0f32], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0], [1.0, 1.0, 1.0]];
    let pixel = |x: u32, y: u32| quadrants[(x >= 64) as usize + 2 * (y >= 36) as usize];
    let pixels: Vec<[f32; 3]> = (0..72).flat_map(|y| (0..128).map(move |x| pixel(x, y))).collect();
    let bytes: Vec<u8> = if wide {
        let half = |value: f32| if value > 0.0 { 0x4100u16 } else { 0 };
        pixels.iter().flat_map(|p| [half(p[0]), half(p[1]), half(p[2]), 0x3c00]).flat_map(u16::to_le_bytes).collect()
    } else {
        pixels.iter().flat_map(|p| [p[2], p[1], p[0], 1.0]).map(|value| (value * 255.0) as u8).collect()
    };
    let format = if wide { DXGI_FORMAT_R16G16B16A16_FLOAT } else { DXGI_FORMAT_B8G8R8A8_UNORM };
    let converter = Converter::new(gpu, target).unwrap();
    let output = converter.target().unwrap();
    let mut slot = None;
    let picture = Picture::fit(&mut slot, gpu, &surface(128, 72, format, D3D11_BIND_SHADER_RESOURCE), rotation, if wide { 0.4 } else { 0.0 }).unwrap();
    let staging = D3D11_TEXTURE2D_DESC {
        Usage: D3D11_USAGE_STAGING,
        CPUAccessFlags: D3D11_CPU_ACCESS_READ.0 as u32,
        ..surface(target.0, target.1, DXGI_FORMAT_NV12, D3D11_BIND_FLAG(0))
    };
    let staging = gpu.texture(&staging).unwrap();
    unsafe {
        gpu.context.UpdateSubresource(&picture.texture, 0, None, bytes.as_ptr() as _, bytes.len() as u32 / 72, 0);
        converter.draw(picture, &output, 0).unwrap();
        gpu.context.CopyResource(&staging, &output);
        let mut map = D3D11_MAPPED_SUBRESOURCE::default();
        gpu.context.Map(&staging, 0, D3D11_MAP_READ, 0, Some(&mut map)).unwrap();
        let read = |x: u32, y: u32| *(map.pData as *const u8).add((y * map.RowPitch + x) as usize);
        let colors = points.iter().map(|&(x, y)| [read(x, y), read(x & !1, target.1 + y / 2), read(x | 1, target.1 + y / 2)]).collect();
        gpu.context.Unmap(&staging, 0);
        colors
    }
}

#[test]
fn colors_survive_scaling_rotation_and_hdr() {
    let gpu = Gpu::new(None).unwrap();
    let near = |found: &[[u8; 3]], wanted: &[[u8; 3]]| {
        let close = found.iter().flatten().zip(wanted.iter().flatten()).all(|(a, b)| a.abs_diff(*b) <= 1);
        assert!(close, "found {found:?} wanted {wanted:?}");
    };
    let corners = |width: u32, height: u32| [(width / 4, height / 4), (width * 3 / 4, height / 4), (width / 4, height * 3 / 4), (width * 3 / 4, height * 3 / 4)];
    for (size, wide) in [((128, 72), false), ((64, 36), false), ((32, 18), true), ((128, 72), true)] {
        near(&convert(&gpu, DXGI_MODE_ROTATION_IDENTITY, wide, size, &corners(size.0, size.1)), &[RED, GREEN, BLUE, WHITE]);
    }
    near(&convert(&gpu, DXGI_MODE_ROTATION_ROTATE90, false, (72, 128), &corners(72, 128)), &[BLUE, RED, WHITE, GREEN]);
    near(&convert(&gpu, DXGI_MODE_ROTATION_ROTATE180, false, (128, 72), &corners(128, 72)), &[WHITE, BLUE, GREEN, RED]);
    near(&convert(&gpu, DXGI_MODE_ROTATION_ROTATE270, false, (72, 128), &corners(72, 128)), &[GREEN, WHITE, RED, BLUE]);
    near(&convert(&gpu, DXGI_MODE_ROTATION_IDENTITY, false, (128, 128), &[(4, 4), (32, 46), (96, 82), (120, 124)]), &[BLACK, RED, WHITE, BLACK]);
}

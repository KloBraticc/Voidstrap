use crate::engine::{Engine, Order};
use crate::gpu::{Gpu, Image};
use windows::Win32::Foundation::HMODULE;
use windows::Win32::Graphics::Direct3D::*;
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;

const SMALL: u32 = 256;
const LARGE: u32 = 1024;
const FRAME_MS: f64 = 1000.0 / 60.0;
const SPEED: u32 = 8;
const TITLE_BAR: [u32; 2] = [3, 31];

type Color = [u8; 4];

struct Rig {
    device: ID3D11Device,
    context: ID3D11DeviceContext,
    engine: Engine,
    target: Image,
    texture: ID3D11Texture2D,
    side: u32,
    corner: [u32; 2],
    frame: Color,
    time: f64,
}

impl Rig {
    fn new(level: D3D_FEATURE_LEVEL, step: usize, side: u32) -> Self {
        Self::framed(level, step, side, [0, 0], [0; 4])
    }

    fn framed(level: D3D_FEATURE_LEVEL, step: usize, side: u32, corner: [u32; 2], frame: Color) -> Self {
        let (mut device, mut context) = (None, None);
        unsafe {
            D3D11CreateDevice(None, D3D_DRIVER_TYPE_WARP, HMODULE::default(), D3D11_CREATE_DEVICE_BGRA_SUPPORT, Some(&[level]), D3D11_SDK_VERSION, Some(&mut device), None, Some(&mut context)).unwrap();
        }
        let (device, context): (ID3D11Device, ID3D11DeviceContext) = (device.unwrap(), context.unwrap());
        let engine = Engine::new(device.clone(), context.clone(), Some(step)).unwrap();
        let gpu = Gpu::new(device.clone(), context.clone(), crate::engine::code!("corner"), 16).unwrap();
        let target = gpu.image(side, side, DXGI_FORMAT_B8G8R8A8_UNORM).unwrap();
        let texture = texture(&device, corner.map(|edge| side + 2 * edge), D3D11_USAGE_DEFAULT, D3D11_BIND_SHADER_RESOURCE.0 as u32, 0);
        Rig { device, context, engine, target, texture, side, corner, frame, time: 1000.0 }
    }

    fn show(&mut self, smoothing: u32, blur: u32, picture: impl Fn(u32, u32) -> Color) {
        let [left, top] = self.corner;
        let (side, width, height) = (self.side, self.side + 2 * left, self.side + 2 * top);
        let pixel = |x: u32, y: u32| if x < side && y < side { picture(x, y) } else { self.frame };
        let pixels: Vec<Color> = (0..width * height).map(|at| pixel((at % width).wrapping_sub(left), (at / width).wrapping_sub(top))).collect();
        unsafe { self.context.UpdateSubresource(&self.texture, 0, None, pixels.as_ptr() as _, width * 4, 0) };
        self.time += FRAME_MS;
        self.repeat(smoothing, blur);
    }

    fn repeat(&mut self, smoothing: u32, blur: u32) {
        let [left, top] = self.corner;
        let order = Order { source: &self.texture, target: &self.target.target, left, top, width: self.side, height: self.side, smoothing, blur, time: self.time };
        self.engine.draw(&order).unwrap();
    }

    fn read(&self) -> Vec<Color> {
        let side = self.side;
        let copy = texture(&self.device, [side; 2], D3D11_USAGE_STAGING, 0, D3D11_CPU_ACCESS_READ.0 as u32);
        let mut map = D3D11_MAPPED_SUBRESOURCE::default();
        unsafe {
            let shown = self.target.target.GetResource().unwrap();
            self.context.CopyResource(&copy, &shown);
            self.context.Map(&copy, 0, D3D11_MAP_READ, 0, Some(&mut map)).unwrap();
            (0..side * side).map(|at| *((map.pData as *const u8).add((at / side * map.RowPitch + at % side * 4) as usize) as *const Color)).collect()
        }
    }
}

fn texture(device: &ID3D11Device, [width, height]: [u32; 2], usage: D3D11_USAGE, bind: u32, access: u32) -> ID3D11Texture2D {
    let desc = D3D11_TEXTURE2D_DESC { Width: width, Height: height, MipLevels: 1, ArraySize: 1, Format: DXGI_FORMAT_B8G8R8A8_UNORM, SampleDesc: DXGI_SAMPLE_DESC { Count: 1, Quality: 0 }, Usage: usage, BindFlags: bind, CPUAccessFlags: access, ..Default::default() };
    let mut made = None;
    unsafe { device.CreateTexture2D(&desc, None, Some(&mut made)).unwrap() };
    made.unwrap()
}

fn gray(value: f32) -> Color {
    let value = (value * 255.0).round() as u8;
    [value, value, value, 255]
}

fn slope(x: f32, y: f32) -> f32 {
    if y < 100.0 + x * 0.13 { 1.0 } else { 0.0 }
}

fn wall(x: u32, y: u32) -> Color {
    let hash = (x / 7).wrapping_mul(2654435761) ^ (y / 7).wrapping_mul(1597334677);
    gray(((hash ^ (hash >> 15)) % 200 + 28) as f32 / 255.0)
}

fn badge(x: u32, y: u32) -> bool {
    (100..156).contains(&x) && (100..130).contains(&y)
}

fn bar(x: u32, y: u32) -> bool {
    (20..84).contains(&x) && (200..212).contains(&y)
}

fn scene(turn: u32, x: u32, y: u32) -> Color {
    if badge(x, y) {
        gray(if (x / 3 + y / 5).is_multiple_of(2) { 1.0 } else { 0.0 })
    } else if bar(x, y) {
        gray(if x % SPEED < SPEED / 2 { 1.0 } else { 0.0 })
    } else {
        wall(x + turn * SPEED, y)
    }
}

fn drawn(side: u32, picture: impl Fn(u32, u32) -> Color) -> Vec<Color> {
    (0..side * side).map(|at| picture(at % side, at / side)).collect()
}

fn worst(seen: &[Color], wanted: &[Color], part: impl Fn(u32, u32) -> bool) -> u8 {
    let side = seen.len().isqrt();
    let inside = |at: usize| part((at % side) as u32, (at / side) as u32);
    (0..seen.len()).filter(|&at| inside(at)).map(|at| seen[at][1].abs_diff(wanted[at][1])).max().unwrap()
}

#[test]
fn every_option_works_on_old_and_new_cards() {
    for level in [D3D_FEATURE_LEVEL_10_0, D3D_FEATURE_LEVEL_11_0] {
        for (step, side) in [(0, SMALL), (1, SMALL), (2, SMALL), (2, LARGE)] {
            let mut rig = Rig::new(level, step, side);
            for smoothing in 0..8 {
                for blur in [0, 100] {
                    for _ in 0..3 {
                        rig.show(smoothing, blur, |_, _| [40, 90, 200, 255]);
                    }
                    assert!(rig.read().iter().all(|pixel| *pixel == [40, 90, 200, 255]), "{smoothing} {blur} {step}");
                }
            }
        }
    }
}

#[test]
fn smooths_slanted_edges() {
    for smoothing in 1..8 {
        let mut rig = Rig::new(D3D_FEATURE_LEVEL_11_0, 0, SMALL);
        for _ in 0..3 {
            rig.show(smoothing, 0, |x, y| gray(slope(x as f32 + 0.5, y as f32 + 0.5)));
        }
        let seen = rig.read();
        let (mut before, mut after) = (0.0, 0.0);
        for at in 0..SMALL * SMALL {
            let (x, y) = ((at % SMALL) as f32, (at / SMALL) as f32);
            let truth = (0..64).map(|n| slope(x + (n % 8) as f32 / 8.0 + 0.06, y + (n / 8) as f32 / 8.0 + 0.06)).sum::<f32>() / 64.0;
            let light = (seen[at as usize][1] as f32 / 255.0).powi(2);
            before += (slope(x + 0.5, y + 0.5) - truth).powi(2);
            after += (light - truth).powi(2);
        }
        let least = if smoothing == 6 { 1.5 } else { 8.0 };
        assert!(before > after * least, "method {smoothing} only went from {before} to {after}");
    }
}

#[test]
fn leaves_straight_shapes_alone() {
    let card = |x: u32, y: u32| gray(if (40..200).contains(&x) && (60..90).contains(&y) { 1.0 } else { 0.1 });
    for smoothing in [3, 4, 7] {
        let mut rig = Rig::new(D3D_FEATURE_LEVEL_11_0, 0, SMALL);
        rig.show(smoothing, 0, card);
        assert!(worst(&rig.read(), &drawn(SMALL, card), |_, _| true) < 40, "method {smoothing}");
    }
}

#[test]
fn blurs_what_moves_and_keeps_the_interface_sharp() {
    let plain: &[fn(u32, u32) -> bool] = &[badge, bar];
    let smooth: &[fn(u32, u32) -> bool] = &[badge];
    for (step, side, smoothing, parts) in [(0, SMALL, 0, plain), (1, SMALL, 0, plain), (2, SMALL, 0, plain), (2, LARGE, 0, plain), (0, SMALL, 7, smooth), (2, LARGE, 7, smooth)] {
        let mut rigs = [200, 0].map(|blur| (Rig::new(D3D_FEATURE_LEVEL_11_0, step, side), blur));
        for turn in 0..16 {
            for (rig, blur) in &mut rigs {
                rig.show(smoothing, *blur, |x, y| scene(turn, x, y));
            }
        }
        let [seen, sharp] = rigs.each_ref().map(|(rig, _)| rig.read());
        let steps = |picture: &[Color]| (41..90).map(|x| (50 * side + x) as usize).map(|at| picture[at][1].abs_diff(picture[at - 1][1]) as u32).sum::<u32>();
        assert!(steps(&seen) * 2 < steps(&sharp), "step {step} left {} of {}", steps(&seen), steps(&sharp));
        for part in parts {
            let inside = (0..side * side).map(|at| (at as usize, at % side, at / side)).filter(|&(_, x, y)| x > 2 && y > 2 && part(x - 2, y - 2) && part(x + 2, y + 2));
            let (all, off) = inside.fold((0, 0), |(all, off), (at, ..)| (all + 1, off + i32::from(seen[at][1].abs_diff(sharp[at][1]) >= 32)));
            assert!(off <= if smoothing == 0 { 0 } else { all / 10 }, "step {step} at {side} with {smoothing}: {off} of {all} are off");
        }
        rigs[0].0.repeat(smoothing, 200);
        assert!(rigs[0].0.read() == seen, "step {step} changes a repeated picture");
    }
}

#[test]
fn leaves_out_the_frame_of_the_window() {
    for (smoothing, blur) in [(0, 0), (4, 0), (7, 0), (0, 200), (4, 200), (7, 200)] {
        let frames = [([0, 0], [0; 4]), (TITLE_BAR, [255, 0, 255, 255]), (TITLE_BAR, [0, 255, 0, 255])];
        let mut rigs = frames.map(|(corner, frame)| Rig::framed(D3D_FEATURE_LEVEL_10_0, 1, SMALL, corner, frame));
        for turn in 0..6 {
            for rig in &mut rigs {
                rig.show(smoothing, blur, |x, y| wall(x + turn * SPEED, y + turn * 3));
            }
        }
        let [usual, framed, other] = rigs.map(|rig| rig.read());
        assert!(framed == other, "{smoothing} {blur} shows the frame");
        let apart = framed.iter().zip(&usual).filter(|(one, two)| one[1].abs_diff(two[1]) > 2).count();
        assert!(apart < usual.len() / 20, "{smoothing} {blur} differs in {apart} places");
    }
}

#[test]
fn a_still_picture_stays_untouched() {
    for (step, side) in [(0, SMALL), (2, LARGE)] {
        let mut rig = Rig::new(D3D_FEATURE_LEVEL_11_0, step, side);
        for _ in 0..6 {
            rig.show(0, 500, |x, y| scene(0, x, y));
        }
        assert_eq!(worst(&rig.read(), &drawn(side, |x, y| scene(0, x, y)), |_, _| true), 0);
    }
}

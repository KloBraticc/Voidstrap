use crate::engine::{code, Frame};
use crate::error::Result;
use crate::gpu::{Gpu, Image, View};
use windows::Win32::Graphics::Direct3D11::ID3D11PixelShader;
use windows::Win32::Graphics::Dxgi::Common::*;

const CELL: u32 = 4;
const LEAST_SIDE: u32 = 16;
const MOST_LEVELS: usize = 5;
const SCAN_RANGE: f32 = 7.0;
const MEMORY: f32 = 0.5;
const FEWEST_ALIKE: f32 = 6.5;

pub struct Shaders {
    measure: ID3D11PixelShader,
    soften: ID3D11PixelShader,
    scan: ID3D11PixelShader,
    follow: ID3D11PixelShader,
    agree: ID3D11PixelShader,
}

impl Shaders {
    pub fn new(gpu: &Gpu) -> Result<Self> {
        Ok(Shaders {
            measure: gpu.shader(code!("measure"))?,
            soften: gpu.shader(code!("soften"))?,
            scan: gpu.shader(code!("scan"))?,
            follow: gpu.shader(code!("follow"))?,
            agree: gpu.shader(code!("agree"))?,
        })
    }
}

pub struct Motion {
    work: [f32; 4],
    reach: [f32; 4],
    raw: Image,
    luma: [Vec<Image>; 2],
    steps: Vec<Image>,
    flow: [Image; 2],
    turn: usize,
    pictures: u32,
    waited: u32,
    span: u32,
}

impl Motion {
    pub fn new(gpu: &Gpu, width: u32, height: u32, pixels: u32) -> Result<Self> {
        let scale = ((width as f32 * height as f32) / pixels as f32).sqrt().max(1.0);
        let (wide, tall) = (width as f32 / scale, height as f32 / scale);
        let (mut w, mut h) = ((wide - 0.01).ceil() as u32, (tall - 0.01).ceil() as u32);
        let grid = |w: u32, h: u32| gpu.image(w.div_ceil(CELL), h.div_ceil(CELL), DXGI_FORMAT_R16G16B16A16_FLOAT);
        let gray = |w: u32, h: u32| gpu.image(w, h, DXGI_FORMAT_R16_UNORM);
        let (raw, flow) = (gray(w, h)?, [grid(w, h)?, grid(w, h)?]);
        let (mut luma, mut steps) = ([Vec::new(), Vec::new()], Vec::new());
        loop {
            for list in &mut luma {
                list.push(gray(w, h)?);
            }
            steps.push(grid(w, h)?);
            (w, h) = (w.div_ceil(2), h.div_ceil(2));
            if steps.len() == MOST_LEVELS || w.min(h) < LEAST_SIDE {
                break;
            }
        }
        let reach = [scale, scale, wide / (flow[0].width * CELL) as f32, tall / (flow[0].height * CELL) as f32];
        Ok(Motion { work: [wide, tall, 1.0 / wide, 1.0 / tall], reach, raw, luma, steps, flow, turn: 0, pictures: 0, waited: 0, span: 1 })
    }

    pub fn reset(&mut self) {
        self.pictures = 0;
        self.waited = 0;
    }

    pub fn known(&self) -> bool {
        self.pictures > 1
    }

    pub fn flow(&self) -> &Image {
        &self.flow[0]
    }

    pub fn reach(&self) -> [f32; 4] {
        let [x, y, u, v] = self.reach;
        [x / self.span as f32, y / self.span as f32, u, v]
    }

    pub fn advance(&mut self, gpu: &Gpu, shaders: &Shaders, frame: &Frame, picture: &View, stride: u32) {
        self.waited += 1;
        if self.known() && self.waited < stride {
            return;
        }
        self.span = self.waited;
        self.waited = 0;
        self.turn ^= 1;
        self.pictures = (self.pictures + 1).min(3);
        let (now, old) = (&self.luma[self.turn], &self.luma[self.turn ^ 1]);
        let mut frame = Frame { work: self.work, reach: self.reach, ..*frame };
        gpu.draw(&shaders.measure, &frame, &[picture], &[&self.raw.target], self.raw.size());
        let [_, _, x, y] = self.raw.size();
        frame.args = [x, y, x * 0.5, y * 0.5];
        gpu.draw(&shaders.soften, &frame, &[&self.raw.read], &[&now[0].target], now[0].size());
        for pair in now.windows(2) {
            let [_, _, x, y] = pair[0].size();
            frame.args = [x * 2.0, y * 2.0, x, y];
            gpu.draw(&shaders.soften, &frame, &[&pair[0].read], &[&pair[1].target], pair[1].size());
        }
        if !self.known() {
            return;
        }
        self.flow.swap(0, 1);
        let [flow, before] = &self.flow;
        let remembers = if self.pictures > 2 { 1.0 } else { 0.0 };
        let top = self.steps.len() - 1;
        for (step, image) in self.steps.iter().enumerate().rev() {
            let above = self.steps.get(step + 1).unwrap_or(image);
            let shader = if step == top { &shaders.scan } else { &shaders.follow };
            let inputs = [&now[step].read, &old[step].read, &above.read, &before.read];
            frame.level = now[step].size();
            frame.grid = image.size();
            frame.args = [(1 << step) as f32, remembers, SCAN_RANGE, 0.0];
            gpu.draw(shader, &frame, if step == top { &inputs[..2] } else { &inputs }, &[&image.target], image.size());
        }
        frame.args = [0.0, remembers, MEMORY, FEWEST_ALIKE];
        gpu.draw(&shaders.agree, &frame, &[&self.steps[0].read, &before.read], &[&flow.target], flow.size());
    }
}

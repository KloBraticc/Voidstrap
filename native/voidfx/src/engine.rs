use crate::clock::{Clock, Tick};
use crate::error::Result;
use crate::gpu::{size, Gpu, Image, Target, View};
use crate::meter::Meter;
use crate::motion::{self, Motion};
use crate::pace::{Detail, Pace, DETAILS};
use crate::settings::{edges, exposure, longest, smoothing, Smoothing};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::*;

macro_rules! code {
    ($name:literal) => {
        include_bytes!(concat!(env!("OUT_DIR"), "/", $name, ".cso"))
    };
}
pub(crate) use code;

const TRACK_MS: f64 = 12.5;
const MOST_SPAN: f64 = 3.0;
const USUAL_MS: f64 = 1000.0 / 60.0;
const SMALL_PICTURE: u32 = 1_000_000;
const FULL_RANGE: f32 = 0.75;
const HALF_RANGE: f32 = 0.3;
const SLOW_HOLD: f32 = 0.15;
const QUICK_HOLD: f32 = 0.34;
const HOLD_MS: f64 = 110.0;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Frame {
    pub screen: [f32; 4],
    pub source: [f32; 4],
    pub work: [f32; 4],
    pub level: [f32; 4],
    pub grid: [f32; 4],
    pub reach: [f32; 4],
    pub args: [f32; 4],
    pub edge: [f32; 4],
    pub blur: [f32; 4],
    pub origin: [f32; 4],
    pub inside: [f32; 4],
}

impl Frame {
    fn read(&mut self, source: [f32; 4], left: f32, top: f32) {
        let [_, _, across, down] = source;
        let [width, height, ..] = self.screen;
        self.source = source;
        self.origin = [left, top, 0.0, 0.0];
        self.inside = [(left + 0.5) * across, (top + 0.5) * down, (left + width - 0.5) * across, (top + height - 0.5) * down];
    }
}

pub struct Order<'a> {
    pub source: &'a ID3D11Texture2D,
    pub target: &'a Target,
    pub left: u32,
    pub top: u32,
    pub width: u32,
    pub height: u32,
    pub smoothing: u32,
    pub blur: u32,
    pub time: f64,
}

struct Shaders {
    plain: ID3D11PixelShader,
    spatial: ID3D11PixelShader,
    temporal: [ID3D11PixelShader; 2],
    temporal_hold: ID3D11PixelShader,
    spread: ID3D11PixelShader,
    hold: ID3D11PixelShader,
    drag: ID3D11PixelShader,
    show: [ID3D11PixelShader; 2],
    survey: ID3D11VertexShader,
    motion: motion::Shaders,
}

struct Past {
    images: [Image; 2],
    ready: bool,
}

struct Trail {
    course: Image,
    kept: Option<[Image; 2]>,
    halved: bool,
    smear: Image,
    ready: bool,
}

struct Work {
    width: u32,
    height: u32,
    step: usize,
    motion: Motion,
    past: Option<Past>,
    trail: Option<Trail>,
    turn: usize,
}

pub struct Engine {
    gpu: Gpu,
    shaders: Shaders,
    meter: Option<Meter>,
    clock: Clock,
    pace: Pace,
    work: Option<Work>,
}

impl Engine {
    pub fn new(device: ID3D11Device, context: ID3D11DeviceContext, step: Option<usize>) -> Result<Self> {
        let gpu = Gpu::new(device, context, code!("corner"), std::mem::size_of::<Frame>() as u32)?;
        let shaders = Shaders {
            plain: gpu.shader(code!("plain"))?,
            spatial: gpu.shader(code!("spatial"))?,
            temporal: [gpu.shader(code!("temporal"))?, gpu.shader(code!("temporal_twice"))?],
            temporal_hold: gpu.shader(code!("temporal_hold"))?,
            spread: gpu.shader(code!("spread"))?,
            hold: gpu.shader(code!("hold"))?,
            drag: gpu.shader(code!("drag"))?,
            show: [gpu.shader(code!("show"))?, gpu.shader(code!("show_spatial"))?],
            survey: gpu.vertex(code!("survey"))?,
            motion: motion::Shaders::new(&gpu)?,
        };
        let (shares, memory) = gpu.memory();
        let pace = step.map_or_else(|| Pace::new(shares, memory), Pace::fixed);
        Ok(Engine { meter: Meter::new(&gpu).ok(), shaders, clock: Clock::default(), pace, work: None, gpu })
    }

    pub fn about(&self) -> String {
        let detail = self.work.as_ref().map_or_else(String::new, |work| format!("detail {} of {}, ", work.step + 1, DETAILS.len()));
        match self.pace.cost() {
            Some(cost) => format!("{detail}{cost:.2} ms a picture"),
            None => format!("{detail}not measured yet"),
        }
    }

    pub fn draw(&mut self, order: &Order) -> Result<()> {
        let mut desc = D3D11_TEXTURE2D_DESC::default();
        unsafe { order.source.GetDesc(&mut desc) };
        let view = self.gpu.view(order.source)?;
        let mut frame = Frame {
            screen: size(order.width, order.height),
            edge: edges(order.smoothing),
            ..Default::default()
        };
        frame.read(size(desc.Width, desc.Height), order.left as f32, order.top as f32);
        let smooth = smoothing(order.smoothing);
        let follows = smooth == Smoothing::Temporal || order.blur > 0;
        let tick = self.clock.tick(order.time);
        let interval = self.clock.interval().unwrap_or(USUAL_MS);
        if let Some(meter) = &mut self.meter {
            if let Some(cost) = meter.take(&self.gpu) {
                self.pace.note(cost, interval as f32, follows);
            }
            meter.begin(&self.gpu);
        }
        self.gpu.begin();
        let drawn = if follows { self.follow(order, smooth, frame, &view, tick, interval) } else { self.pass(order, smooth, &frame, &view) };
        self.gpu.end();
        if let Some(meter) = &mut self.meter {
            meter.end(&self.gpu);
        }
        drawn
    }

    fn pass(&mut self, order: &Order, smooth: Smoothing, frame: &Frame, view: &View) -> Result<()> {
        self.work = None;
        let shader = if smooth == Smoothing::Off { &self.shaders.plain } else { &self.shaders.spatial };
        self.gpu.draw(shader, frame, &[view], &[order.target], frame.screen);
        Ok(())
    }

    fn follow(&mut self, order: &Order, smooth: Smoothing, mut frame: Frame, view: &View, mut tick: Tick, interval: f64) -> Result<()> {
        let (temporal, blurs) = (smooth == Smoothing::Temporal, order.blur > 0);
        let detail = self.pace.detail();
        let fits = self.work.as_ref().is_some_and(|work| work.fits(order, self.pace.step(), temporal, blurs));
        if !fits {
            self.work = Some(Work::new(&self.gpu, self.work.take(), order, self.pace.step(), detail, temporal, blurs)?);
            tick = if tick == Tick::Same { Tick::Restart } else { tick };
        }
        let (Some(work), gpu, shaders) = (self.work.as_mut(), &self.gpu, &self.shaders) else { return Ok(()) };
        if tick == Tick::Restart {
            work.forget();
        }
        let fresh = tick != Tick::Same;
        if fresh {
            let stride = (TRACK_MS / interval).round().clamp(1.0, MOST_SPAN) as u32;
            work.motion.advance(gpu, &shaders.motion, &frame, view, stride);
            work.turn ^= 1;
        }
        let (now, old, known) = (work.turn, work.turn ^ 1, work.motion.known());
        let flow = work.motion.flow();
        frame.reach = work.motion.reach();
        frame.grid = flow.size();
        if let Some(trail) = &work.trail {
            let share = if known { (exposure(order.blur) / interval) as f32 } else { 0.0 };
            frame.blur = [share, longest(order.blur, order.height), detail.taps, detail.spacing];
            frame.args = if trail.halved { [0.0, HALF_RANGE, 1.0, QUICK_HOLD] } else { [0.0, FULL_RANGE, 0.0, ((interval / HOLD_MS) as f32).clamp(SLOW_HOLD, QUICK_HOLD)] };
            if fresh {
                gpu.draw(&shaders.spread, &frame, &[view, &flow.read], &[&trail.course.target], trail.course.size());
            }
        }
        let mut seen = view;
        if let Some(past) = &work.past {
            let (next, last) = (&past.images[now], &past.images[old]);
            if fresh {
                let ready = known && past.ready;
                match &work.trail {
                    Some(trail) if trail.kept.is_none() => {
                        frame.args[0] = f32::from(ready && trail.ready);
                        frame.level = frame.screen;
                        gpu.corner(&shaders.survey);
                        gpu.draw(&shaders.temporal_hold, &frame, &[view, &flow.read, &last.read, &trail.course.read], &[&next.target], frame.screen);
                    }
                    trail => {
                        frame.args[0] = f32::from(ready);
                        let targets = [&next.target, order.target];
                        let count = if trail.is_some() { 1 } else { 2 };
                        gpu.draw(&shaders.temporal[count - 1], &frame, &[view, &flow.read, &last.read], &targets[..count], frame.screen);
                    }
                }
            }
            seen = &next.read;
            frame.read(frame.screen, 0.0, 0.0);
            if !fresh && !blurs {
                gpu.draw(&shaders.plain, &frame, &[seen], &[order.target], frame.screen);
            }
        }
        if let (Some(trail), Some(kept)) = (&work.trail, work.kept()) {
            let (next, last) = (&kept[now], &kept[old]);
            frame.level = next.size();
            gpu.corner(&shaders.survey);
            if fresh {
                if trail.kept.is_some() {
                    frame.args[0] = f32::from(known && trail.ready);
                    gpu.draw(&shaders.hold, &frame, &[seen, &flow.read, &last.read, &trail.course.read], &[&next.target], next.size());
                }
                frame.grid = trail.smear.size();
                gpu.draw(&shaders.drag, &frame, &[seen, &flow.read, &next.read, &trail.course.read], &[&trail.smear.target], trail.smear.size());
            }
            let show = &shaders.show[usize::from(smooth == Smoothing::Spatial)];
            gpu.draw(show, &frame, &[seen, &trail.smear.read, &next.read, &trail.course.read], &[order.target], frame.screen);
        }
        work.mark(true);
        Ok(())
    }
}

impl Work {
    fn new(gpu: &Gpu, old: Option<Work>, order: &Order, step: usize, detail: &Detail, temporal: bool, blurs: bool) -> Result<Self> {
        let (width, height) = (order.width, order.height);
        let old = old.filter(|old| (old.width, old.height) == (width, height));
        let (mut motion, mut past, mut turn) = (None, None, 0);
        if let Some(old) = old {
            turn = old.turn;
            past = old.past.filter(|_| temporal);
            motion = (old.step == step).then_some(old.motion);
        }
        let image = |width: u32, height: u32| gpu.image(width, height, DXGI_FORMAT_R8G8B8A8_UNORM);
        let motion = motion.map_or_else(|| Motion::new(gpu, width, height, detail.track), Ok)?;
        if temporal && past.is_none() {
            past = Some(Past { images: [image(width, height)?, image(width, height)?], ready: false });
        }
        let mut trail = None;
        if blurs {
            let halved = detail.halves && width * height > SMALL_PICTURE;
            let [w, h] = [width, height].map(|side| if halved { side.div_ceil(2) } else { side });
            let course = gpu.image(motion.flow().width, motion.flow().height, DXGI_FORMAT_R10G10B10A2_UNORM)?;
            let kept = if temporal && !halved { None } else { Some([image(w, h)?, image(w, h)?]) };
            trail = Some(Trail { course, kept, halved, smear: image(width.div_ceil(2), height.div_ceil(2))?, ready: false });
        }
        Ok(Work { width, height, step, motion, past, trail, turn })
    }

    fn fits(&self, order: &Order, step: usize, temporal: bool, blurs: bool) -> bool {
        (self.width, self.height, self.step) == (order.width, order.height, step) && self.past.is_some() == temporal && self.trail.is_some() == blurs
    }

    fn kept(&self) -> Option<&[Image; 2]> {
        let own = self.trail.as_ref().and_then(|trail| trail.kept.as_ref());
        own.or(self.past.as_ref().map(|past| &past.images))
    }

    fn forget(&mut self) {
        self.motion.reset();
        self.mark(false);
    }

    fn mark(&mut self, ready: bool) {
        if let Some(past) = &mut self.past {
            past.ready = ready;
        }
        if let Some(trail) = &mut self.trail {
            trail.ready = ready;
        }
    }
}

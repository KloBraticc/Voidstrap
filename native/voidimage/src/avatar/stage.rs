use super::animation::{Act, Animation};
use super::clock::Clock;
use super::crew::Crew;
use super::draw::{Moment, Renderer, Target};
use super::motion::Motion;
use super::replay::{Replay, Still};
use super::scene::Scene;
use super::texture::Texture;
use super::view::{Camera, View};
use super::work;
use std::cell::UnsafeCell;
use std::ffi::c_void;
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::{Arc, Condvar, Mutex, MutexGuard, PoisonError};
use std::time::Instant;

const SIDE_LIMIT: u32 = 900;
const FRAMES: usize = 2;
const PIXELS_PER_THREAD: usize = 90_000;
const MIN_DETAIL: f64 = 0.75;
const HEADROOM: f64 = 1.15;
const SMOOTH_INTERVAL: f64 = 1.0 / 90.0;
const HELD_INTERVAL: f64 = 1.0 / 144.0;
const CALM_INTERVAL: f64 = 1.0 / 32.0;
const REPLAY_INTERVAL: f64 = 1.0 / 24.0;
const LIVELY_INTERVAL: f64 = 1.0 / 36.0;
const STEP_SLACK: f64 = 0.25;
const LONGEST_STEP: f64 = 0.1;
const PHASE_GAIN: f64 = 0.1;
const COST_WINDOW: usize = 15;
const DETAIL_WINDOW: u32 = 3;
const ACT_EASE: f64 = 0.2;

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Listener {
    pub context: *mut c_void,
    ready: unsafe extern "C" fn(*mut c_void),
    failed: unsafe extern "C" fn(*mut c_void, *const u8, usize),
    closed: unsafe extern "C" fn(*mut c_void),
}

unsafe impl Send for Listener {}
unsafe impl Sync for Listener {}

#[repr(C)]
pub struct Shown {
    pub pixels: *const u32,
    pub width: u32,
    pub height: u32,
    pub scene: u32,
}

struct Frame {
    pixels: Vec<u32>,
    width: usize,
    height: usize,
    scene: u32,
}

struct Controls {
    scene: Option<Arc<Scene>>,
    version: u32,
    backdrop: Option<Arc<Texture>>,
    width: u32,
    height: u32,
    active: bool,
    calm: bool,
    still: bool,
    act: Option<(Arc<Animation>, f64)>,
    acts: u32,
    stopped: bool,
    motion: Motion,
    drawn: usize,
    taken: usize,
}

struct Shared {
    listener: Listener,
    controls: Mutex<Controls>,
    bell: Condvar,
    frames: [UnsafeCell<Frame>; FRAMES],
}

unsafe impl Sync for Shared {}
unsafe impl Send for Shared {}

pub struct Stage(Arc<Shared>);

impl Stage {
    pub fn start(listener: Listener, every_frame: bool) -> Option<Stage> {
        let frame = || UnsafeCell::new(Frame { pixels: Vec::new(), width: 0, height: 0, scene: 0 });
        let controls = Controls { scene: None, version: 0, backdrop: None, width: 0, height: 0, active: false, calm: false, still: false, act: None, acts: 0, stopped: false, motion: Motion::new(), drawn: 0, taken: 0 };
        let shared = Arc::new(Shared { listener, controls: Mutex::new(controls), bell: Condvar::new(), frames: [frame(), frame()] });
        let drawing = shared.clone();
        let run = move || {
            let result = catch_unwind(AssertUnwindSafe(|| Painter::new(&drawing, every_frame).run()));
            let listener = drawing.listener;
            if let Err(problem) = result {
                let text = problem.downcast_ref::<&str>().map(|text| (*text).to_owned()).or_else(|| problem.downcast_ref::<String>().cloned()).unwrap_or_default();
                unsafe { (listener.failed)(listener.context, text.as_ptr(), text.len()) };
            }
            unsafe { (listener.closed)(listener.context) };
        };
        std::thread::Builder::new().name("Avatar drawing".to_owned()).spawn(run).ok()?;
        Some(Stage(shared))
    }

    fn change<T>(&self, change: impl FnOnce(&mut Controls) -> T) -> T {
        let result = change(&mut self.0.controls());
        self.0.bell.notify_all();
        result
    }

    pub fn show(&self, scene: Arc<Scene>, aim: bool) -> u32 {
        self.change(|controls| {
            if aim {
                controls.motion.place(scene.yaw);
            }
            controls.scene = Some(scene);
            controls.version += 1;
            controls.version
        })
    }

    pub fn set_backdrop(&self, backdrop: Option<Arc<Texture>>) {
        self.change(|controls| controls.backdrop = backdrop);
    }

    pub fn resize(&self, width: u32, height: u32) {
        let scale = (SIDE_LIMIT as f64 / width.max(height).max(1) as f64).min(1.0);
        self.change(|controls| {
            controls.width = (width as f64 * scale).round() as u32;
            controls.height = (height as f64 * scale).round() as u32;
        });
    }

    pub fn set_active(&self, active: bool, calm: bool) {
        self.change(|controls| {
            controls.active = active;
            controls.calm = calm;
        });
    }

    pub fn set_still(&self, still: bool) {
        self.change(|controls| controls.still = still);
    }

    pub fn play(&self, animation: Arc<Animation>, seconds: f64) {
        self.change(|controls| {
            controls.act = Some((animation, seconds));
            controls.acts += 1;
        });
    }

    pub fn steer(&self, steer: impl FnOnce(&mut Motion, Option<&Scene>)) {
        self.change(|controls| {
            let scene = controls.scene.clone();
            steer(&mut controls.motion, scene.as_deref());
        });
    }

    pub fn take(&self) -> Option<Shown> {
        let controls = self.0.controls();
        if controls.taken == controls.drawn {
            return None;
        }
        let frame = unsafe { &*self.0.frames[controls.taken % FRAMES].get() };
        Some(Shown { pixels: frame.pixels.as_ptr(), width: frame.width as u32, height: frame.height as u32, scene: frame.scene })
    }

    pub fn give_back(&self) {
        self.change(|controls| controls.taken = (controls.taken + 1).min(controls.drawn));
    }
}

impl Drop for Stage {
    fn drop(&mut self) {
        self.change(|controls| controls.stopped = true);
    }
}

impl Shared {
    fn controls(&self) -> MutexGuard<'_, Controls> {
        self.controls.lock().unwrap_or_else(PoisonError::into_inner)
    }
}

struct Job {
    scene: Arc<Scene>,
    version: u32,
    backdrop: Option<Arc<Texture>>,
    camera: Camera,
    size: (u32, u32),
    width: usize,
    height: usize,
    elapsed: f64,
    due: f64,
    slot: usize,
    replays: bool,
}

struct Playing {
    animation: Arc<Animation>,
    seconds: f64,
    time: f64,
}

impl Playing {
    fn act(&self) -> Act<'_> {
        let weight = (self.time.min(self.seconds - self.time) / ACT_EASE).clamp(0.0, 1.0);
        Act { animation: &self.animation, time: self.time, weight: weight * weight * (3.0 - 2.0 * weight) }
    }
}

struct Painter<'a> {
    shared: &'a Shared,
    every_frame: bool,
    clock: Clock,
    renderer: Option<(u32, Renderer)>,
    crew: (usize, Crew),
    last: Option<(u32, Option<*const Texture>, (u32, u32))>,
    replay: Option<(u32, (u32, u32), Option<Replay>)>,
    time: f64,
    animation_time: f64,
    playing: Option<Playing>,
    acts: u32,
    cadence: u32,
    detail: f64,
    vote: f64,
    costs: Vec<f64>,
    windows: u32,
}

impl<'a> Painter<'a> {
    fn new(shared: &'a Shared, every_frame: bool) -> Painter<'a> {
        Painter {
            shared,
            every_frame,
            clock: Clock::new(),
            renderer: None,
            crew: (0, Crew::new(0)),
            last: None,
            replay: None,
            time: 0.0,
            animation_time: 0.0,
            playing: None,
            acts: 0,
            cadence: 1,
            detail: 1.0,
            vote: 1.0,
            costs: Vec::with_capacity(COST_WINDOW),
            windows: 0,
        }
    }

    fn run(&mut self) {
        while let Some(job) = self.plan() {
            let started = Instant::now();
            if !job.replays || !self.replay(&job) {
                self.draw(&job);
                self.adapt(started.elapsed().as_secs_f64());
            }
            let reached = self.clock.wait_until(job.due);
            let late = reached - job.due;
            self.time = if late.abs() > self.clock.period * 0.5 { reached } else { job.due + late * PHASE_GAIN };
            self.shared.controls().drawn += 1;
            unsafe { (self.shared.listener.ready)(self.shared.listener.context) };
        }
    }

    fn plan(&mut self) -> Option<Job> {
        let mut controls = self.shared.controls();
        loop {
            if controls.stopped {
                return None;
            }
            if controls.drawn - controls.taken < FRAMES {
                if let Some(job) = self.next_job(&mut controls) {
                    return Some(job);
                }
                self.time = 0.0;
            }
            controls = self.shared.bell.wait(controls).unwrap_or_else(PoisonError::into_inner);
        }
    }

    fn next_job(&mut self, controls: &mut Controls) -> Option<Job> {
        let scene = controls.scene.clone().filter(|_| controls.active && controls.width > 0 && controls.height > 0)?;
        let backdrop = controls.backdrop.clone();
        let size = (controls.width, controls.height);
        let look = Some((controls.version, backdrop.as_ref().map(Arc::as_ptr), size));
        if self.acts != controls.acts {
            self.acts = controls.acts;
            self.playing = controls.act.take().map(|(animation, seconds)| Playing { animation, seconds, time: 0.0 });
        }
        let lively = self.playing.is_some() || scene.is_animated() && !controls.still;
        if !controls.motion.is_moving() && !lively && self.last == look {
            return None;
        }
        self.last = look;
        self.clock.update();
        let period = self.clock.period;
        let now = self.clock.now();
        if self.time <= 0.0 {
            self.time = now;
        }
        let replays = controls.motion.stands() && self.playing.is_none() && backdrop.is_none();
        let interval = if controls.motion.is_held() {
            HELD_INTERVAL
        } else if replays {
            let is_lively = matches!(&self.replay, Some((_, _, Some(replay))) if replay.is_lively());
            if is_lively { LIVELY_INTERVAL } else { REPLAY_INTERVAL }
        } else if self.playing.is_some() && self.every_frame {
            SMOOTH_INTERVAL
        } else if controls.calm || !self.every_frame && !controls.motion.is_steered() {
            CALM_INTERVAL
        } else if controls.motion.is_steered() {
            HELD_INTERVAL
        } else {
            SMOOTH_INTERVAL
        };
        let mut due = self.time + self.cadence.max(steps(interval, period)) as f64 * period;
        if replays {
            due = self.clock.next_beat(steps(interval, period) as f64 * period);
        } else if due < now {
            due += ((now - due) / period).ceil() * period;
        }
        let elapsed = (due - self.time).clamp(0.0, LONGEST_STEP);
        if !controls.still {
            self.animation_time += elapsed;
        }
        if let Some(playing) = &mut self.playing {
            playing.time += elapsed;
        }
        self.playing.take_if(|playing| playing.time >= playing.seconds);
        let camera = controls.motion.advance(elapsed, &scene, size.1 as f64 / size.0 as f64, backdrop.is_some());
        let detail = if replays { 1.0 } else { self.detail };
        let side = |length: u32| ((length as f64 * detail).round() as usize).max(1);
        Some(Job { scene, version: controls.version, backdrop, camera, size, width: side(size.0), height: side(size.1), elapsed, due, slot: controls.drawn % FRAMES, replays })
    }

    fn replay(&mut self, job: &Job) -> bool {
        let known = self.replay.take().filter(|(version, size, _)| (*version, *size) == (job.version, job.size));
        let Some(mut replay) = known.map_or_else(|| self.begin_replay(job), |(_, _, replay)| replay) else {
            self.replay = Some((job.version, job.size, None));
            return false;
        };
        let (range, amount) = replay.at(self.animation_time);
        let missing: Vec<(usize, f64)> = replay.missing(range.clone()).collect();
        for (index, time) in missing {
            let still = self.record(job, time);
            replay.keep(index, still);
        }
        let frame = unsafe { &mut *self.shared.frames[job.slot].get() };
        frame.pixels.resize(job.width * job.height, 0);
        (frame.width, frame.height, frame.scene) = (job.width, job.height, job.version);
        replay.draw(range, amount, &mut frame.pixels, job.width);
        self.replay = Some((job.version, job.size, Some(replay)));
        true
    }

    fn begin_replay(&mut self, job: &Job) -> Option<Replay> {
        let view = View::new(&job.camera, job.width, job.height, 1, &job.scene);
        let first = self.record(job, 0.0);
        let mut replay = Replay::new(&job.scene, &view, first.size())?;
        replay.keep(0, first);
        Some(replay)
    }

    fn record(&mut self, job: &Job, time: f64) -> Still {
        let mut pixels = vec![0; job.width * job.height];
        self.render(job, &mut pixels, Moment { time, act: None }, 1.0);
        Still::new(&pixels, job.width)
    }

    fn draw(&mut self, job: &Job) {
        let playing = self.playing.take();
        let moment = Moment { time: self.animation_time, act: playing.as_ref().map(Playing::act) };
        let frame = unsafe { &mut *self.shared.frames[job.slot].get() };
        frame.pixels.resize(job.width * job.height, 0);
        (frame.width, frame.height, frame.scene) = (job.width, job.height, job.version);
        self.render(job, &mut frame.pixels, moment, job.elapsed);
        self.playing = playing;
    }

    fn render(&mut self, job: &Job, pixels: &mut [u32], moment: Moment, elapsed: f64) {
        let helpers = (job.size.0 as usize * job.size.1 as usize / PIXELS_PER_THREAD).min(work::threads() - 1);
        if self.crew.0 != helpers {
            self.crew = (helpers, Crew::new(helpers));
        }
        if self.renderer.as_ref().is_none_or(|(version, _)| *version != job.version) {
            self.renderer = Some((job.version, Renderer::new(job.scene.clone())));
        }
        let Some((_, renderer)) = &mut self.renderer else { return };
        let target = Target { pixels, width: job.width, height: job.height };
        renderer.render(target, &job.camera, moment, elapsed, job.backdrop.as_deref(), &mut self.crew.1);
    }

    fn adapt(&mut self, cost: f64) {
        self.costs.push(cost);
        if self.costs.len() < COST_WINDOW {
            return;
        }
        self.costs.sort_by(f64::total_cmp);
        let cost = self.costs[COST_WINDOW / 2] * HEADROOM;
        self.costs.clear();
        let period = self.clock.period;
        let needed = (cost / period).ceil().max(1.0) as u32;
        if needed > self.cadence || cost * HEADROOM < (self.cadence - 1) as f64 * period {
            self.cadence = needed;
        }
        self.windows += 1;
        if self.windows % DETAIL_WINDOW != 0 {
            return;
        }
        let full = cost / (self.detail * self.detail);
        let slot = (period * steps(SMOOTH_INTERVAL, period) as f64).max(DEFAULT_SLOT);
        let mut wanted = (slot / full).sqrt();
        if wanted < MIN_DETAIL {
            wanted = (slot * 2.0 / full).sqrt();
        }
        let wanted = ((wanted * 20.0).floor() / 20.0).clamp(MIN_DETAIL, 1.0);
        if (wanted - self.detail).abs() > 0.06 && (wanted - self.vote).abs() < 0.06 {
            self.detail = wanted;
        }
        self.vote = wanted;
    }
}

const DEFAULT_SLOT: f64 = 1.0 / 75.0;

fn steps(interval: f64, period: f64) -> u32 {
    (interval / period - STEP_SLACK).ceil().max(1.0) as u32
}

#[cfg(test)]
mod tests {
    use super::super::scene::sample;
    use super::*;
    use std::sync::mpsc::{channel, Sender};
    use std::time::Duration;

    enum Event {
        Ready,
        Closed,
    }

    unsafe extern "C" fn ready(context: *mut c_void) {
        let _ = (*(context as *const Sender<Event>)).send(Event::Ready);
    }

    unsafe extern "C" fn failed(_: *mut c_void, _: *const u8, _: usize) {
        panic!("the stage failed");
    }

    unsafe extern "C" fn closed(context: *mut c_void) {
        let sender = Box::from_raw(context as *mut Sender<Event>);
        let _ = sender.send(Event::Closed);
    }

    #[test]
    fn plays_an_emote_once_and_then_stands_still() {
        let (sender, events) = channel::<Event>();
        let context = Box::into_raw(Box::new(sender)) as *mut c_void;
        let stage = Stage::start(Listener { context, ready, failed, closed }, true).unwrap();
        stage.steer(|motion, _| motion.stand(20.0));
        stage.set_still(true);
        stage.show(Arc::new(sample()), true);
        stage.resize(120, 120);
        stage.set_active(true, true);
        let frames = || {
            let mut count = 0;
            while events.recv_timeout(Duration::from_millis(400)).is_ok() {
                count += 1;
                stage.take().unwrap();
                stage.give_back();
            }
            count
        };
        assert_eq!(frames(), 1);
        let emote = Animation { length: 1.0, times: vec![0.0, 1.0], tracks: Default::default() };
        stage.play(Arc::new(emote), 0.5);
        assert!((4..200).contains(&frames()));
    }

    #[test]
    fn shows_frames_waits_for_them_to_be_used_and_closes() {
        let (sender, events) = channel();
        let context = Box::into_raw(Box::new(sender)) as *mut c_void;
        let stage = Stage::start(Listener { context, ready, failed, closed }, true).unwrap();
        let version = stage.show(Arc::new(sample()), true);
        stage.resize(1800, 900);
        assert!(events.recv_timeout(Duration::from_millis(100)).is_err());
        stage.set_active(true, false);
        for _ in 0..FRAMES {
            assert!(matches!(events.recv_timeout(Duration::from_secs(10)), Ok(Event::Ready)));
        }
        assert!(events.recv_timeout(Duration::from_millis(100)).is_err());
        let shown = stage.take().unwrap();
        assert_eq!((shown.width, shown.height, shown.scene), (900, 450, version));
        stage.give_back();
        assert!(matches!(events.recv_timeout(Duration::from_secs(10)), Ok(Event::Ready)));
        drop(stage);
        loop {
            match events.recv_timeout(Duration::from_secs(10)).unwrap() {
                Event::Ready => {}
                Event::Closed => break,
            }
        }
    }
}

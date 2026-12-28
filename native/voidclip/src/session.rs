use crate::error::{Code, Error, Result};
use crate::lock;
use crate::media::{Packet, Track};
use crate::mp4::Recording;
use crate::ring::Ring;
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{sync_channel, Receiver, SyncSender};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

const QUEUED_PACKETS: usize = 4096;
const SLEPT: Duration = Duration::from_secs(5);
const STABLE: Duration = Duration::from_secs(3);
const RESTARTS: u32 = 5;

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct Target {
    pub window: i64,
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct Config {
    pub target: Target,
    pub seconds: u32,
    pub height: u32,
    pub fps: u32,
    pub quality: u32,
    pub hevc: u32,
    pub sound: u32,
    pub microphone: u32,
    pub portal: i32,
    pub node: u32,
    pub sample_rate: u32,
    pub channels: u32,
    pub audio_bitrate: u32,
    pub encoder_preference: u32,
    pub audio_source: u32,
    pub output_volume: u32,
    pub microphone_volume: u32,
    pub output_muted: u32,
    pub microphone_muted: u32,
}

impl Config {
    pub fn audio(&self) -> (u32, u32, u32) {
        let rate = if self.sample_rate == 0 { 48_000 } else { self.sample_rate };
        let channels = if self.channels == 0 { 2 } else { self.channels };
        let bitrate = if self.audio_bitrate == 0 { 160_000 } else { self.audio_bitrate };
        (rate, channels, bitrate)
    }

    pub fn validate_audio(&self) -> Result<()> {
        if self.audio_source > 1 || self.encoder_preference > 2 {
            return Err(Error::new(Code::Internal, "unsupported capture option"));
        }
        if self.output_volume > 200 || self.microphone_volume > 200 || self.output_muted > 1 || self.microphone_muted > 1 {
            return Err(Error::new(Code::Internal, "unsupported audio level"));
        }
        let (rate, channels, bitrate) = self.audio();
        let supported = matches!(rate, 44_100 | 48_000) && matches!(channels, 1 | 2);
        let bitrates = [96_000, 128_000, 160_000, 192_000, 256_000, 320_000];
        if !supported || !bitrates.contains(&bitrate) {
            return Err(Error::new(Code::Internal, format!("unsupported audio format: {rate} Hz, {channels} channels, {bitrate} bps")));
        }
        #[cfg(windows)]
        if channels == 1 && bitrate > 192_000 {
            return Err(Error::new(Code::Internal, "the Windows AAC encoder supports at most 192 kbps for mono audio"));
        }
        #[cfg(unix)]
        if channels == 1 && bitrate == 320_000 {
            return Err(Error::new(Code::Internal, "the FFmpeg AAC encoder cannot reach 320 kbps for mono audio"));
        }
        Ok(())
    }

    pub fn output_gain(&self) -> f32 {
        if self.output_muted != 0 {
            0.0
        } else if self.output_volume == 0 {
            1.0
        } else {
            self.output_volume as f32 / 100.0
        }
    }

    pub fn microphone_gain(&self) -> f32 {
        if self.microphone_muted != 0 {
            0.0
        } else if self.microphone_volume == 0 {
            1.0
        } else {
            self.microphone_volume as f32 / 100.0
        }
    }
}

#[repr(C)]
#[derive(Clone, Copy, Default, Debug)]
pub struct Status {
    pub phase: u32,
    pub error: i32,
    pub recording: u32,
    pub width: u32,
    pub height: u32,
    pub fps: u32,
    pub bitrate: u32,
    pub buffered_ms: u32,
    pub recorded_ms: i64,
    pub recorded_bytes: i64,
    pub buffered_bytes: i64,
}

#[derive(Default)]
struct State {
    target: Target,
    running: bool,
    failure: Option<Code>,
    about: String,
    fps: u32,
    tracks: Vec<Track>,
    reached: Vec<i64>,
    ring: Option<Ring>,
    recorder: Option<Recorder>,
    meter: Meter,
}

#[derive(Default)]
struct Meter {
    since: i64,
    bytes: usize,
    rate: u32,
}

enum Message {
    Tracks(Vec<Track>),
    Packet(Packet),
}

struct Recorder {
    sender: Option<SyncSender<Message>>,
    thread: JoinHandle<Result<()>>,
    tracks: Vec<Track>,
    since: Option<i64>,
    until: i64,
    bytes: u64,
}

struct Clock {
    origin: Instant,
    last: Duration,
}

pub struct Hub {
    clock: Mutex<Clock>,
    stop: AtomicBool,
    key: AtomicBool,
    state: Mutex<State>,
}

impl Hub {
    pub fn new(seconds: u32, target: Target) -> Self {
        let state = State { target, ring: (seconds > 0).then(|| Ring::new(seconds)), ..Default::default() };
        let clock = Clock { origin: Instant::now(), last: Duration::ZERO };
        Hub { clock: Mutex::new(clock), stop: AtomicBool::new(false), key: AtomicBool::new(false), state: Mutex::new(state) }
    }

    pub fn now(&self) -> i64 {
        let mut clock = lock(&self.clock);
        let gap = clock.origin.elapsed().saturating_sub(clock.last);
        if gap > SLEPT {
            clock.origin += gap;
        }
        clock.last = clock.origin.elapsed();
        clock.last.as_micros() as i64
    }

    pub fn stopping(&self) -> bool {
        self.stop.load(Ordering::Relaxed)
    }

    pub fn pause(&self, time: Duration) {
        let end = Instant::now() + time;
        while !self.stopping() && Instant::now() < end {
            thread::sleep(Duration::from_millis(25).min(time));
        }
    }

    pub fn supervise(&self, mut run: impl FnMut(&mut bool) -> Result<()>) -> Result<()> {
        let mut failures = 0;
        while !self.stopping() {
            let began = Instant::now();
            let mut worked = false;
            let Err(error) = run(&mut worked) else {
                continue;
            };
            failures = if worked && began.elapsed() > STABLE { 1 } else { failures + 1 };
            if failures > RESTARTS || error.code == Code::MissingMedia || self.stopping() {
                return Err(error);
            }
            self.pause(Duration::from_millis(125 << failures));
        }
        Ok(())
    }

    pub fn target(&self) -> Target {
        lock(&self.state).target
    }

    pub fn aim(&self, target: Target) {
        lock(&self.state).target = target;
    }

    pub fn recording(&self) -> bool {
        lock(&self.state).recorder.as_ref().is_some_and(|recorder| recorder.sender.is_some() && recorder.since.is_some())
    }

    pub fn about(&self) -> String {
        lock(&self.state).about.clone()
    }

    #[cfg(windows)]
    pub fn wants_key(&self) -> bool {
        self.key.swap(false, Ordering::Relaxed)
    }

    pub fn begin(&self, tracks: Vec<Track>, fps: u32, about: String) {
        let mut state = lock(&self.state);
        state.running = true;
        state.about = about;
        state.fps = fps;
        state.reached.resize(tracks.len(), 0);
        if let Some(ring) = &mut state.ring {
            ring.begin(&tracks);
        }
        if let Some(recorder) = &mut state.recorder {
            if recorder.tracks.is_empty() {
                recorder.tracks = tracks.clone();
                recorder.send(Message::Tracks(tracks.clone()));
            } else if recorder.tracks != tracks {
                recorder.sender = None;
            }
        }
        state.tracks = tracks;
    }

    pub fn push(&self, packet: Packet) {
        let mut state = lock(&self.state);
        let State { tracks, reached, ring, recorder, meter, .. } = &mut *state;
        let Some(track) = tracks.get(packet.track) else {
            return;
        };
        let time = track.micros(packet.dts);
        if time <= reached[packet.track] {
            return;
        }
        reached[packet.track] = time;
        meter.add(time, packet.data.len());
        if let Some(ring) = ring {
            ring.push(packet.clone());
        }
        let Some(recorder) = recorder else {
            return;
        };
        if recorder.since.is_none() && track.video && packet.key {
            recorder.since = Some(time);
        }
        if time >= recorder.until {
            return;
        }
        recorder.bytes += packet.data.len() as u64;
        let sender = recorder.sender.clone();
        drop(state);
        if sender.is_some_and(|sender| sender.send(Message::Packet(packet)).is_err()) {
            if let Some(recorder) = &mut lock(&self.state).recorder {
                recorder.sender = None;
            }
        }
    }

    pub fn fail(&self, error: Error) {
        crate::note(&error);
        let mut state = lock(&self.state);
        state.running = false;
        state.failure = Some(error.code);
        if let Some(recorder) = &mut state.recorder {
            recorder.sender = None;
        }
    }

    pub fn status(&self) -> Status {
        let now = self.now();
        let state = lock(&self.state);
        let video = state.tracks.iter().find(|track| track.video);
        let recorder = state.recorder.as_ref();
        Status {
            phase: if state.failure.is_some() { 3 } else { 1 + state.running as u32 },
            error: state.failure.map_or(0, |code| code as i32),
            recording: recorder.is_some_and(|recorder| recorder.sender.is_some()) as u32,
            width: video.map_or(0, |track| track.width as u32),
            height: video.map_or(0, |track| track.height as u32),
            fps: state.fps,
            bitrate: state.meter.rate,
            buffered_ms: state.ring.as_ref().map_or(0, |ring| ring.length() / 1000) as u32,
            recorded_ms: recorder.and_then(|recorder| recorder.since).map_or(0, |since| (now - since) / 1000),
            recorded_bytes: recorder.map_or(0, |recorder| recorder.bytes) as i64,
            buffered_bytes: state.ring.as_ref().map_or(0, |ring| ring.bytes()) as i64,
        }
    }

    fn settle(&self, target: i64) {
        for _ in 0..100 {
            let state = lock(&self.state);
            if !state.running || state.reached.iter().all(|reached| *reached >= target) {
                return;
            }
            drop(state);
            thread::sleep(Duration::from_millis(10));
        }
    }

    pub fn save(&self, path: &Path, seconds: u32) -> Result<()> {
        let end = self.now();
        self.settle(end);
        let clip = lock(&self.state).ring.as_ref().map(Ring::snapshot);
        clip.ok_or_else(|| Error::new(Code::NotRunning, "the replay buffer is off"))?.save(path, end, seconds)
    }

    pub fn record(&self, path: &Path) -> Result<()> {
        let mut state = lock(&self.state);
        if state.recorder.is_some() {
            return Err(Error::new(Code::Write, "a recording is already running"));
        }
        let recording = Recording::create(path)?;
        let (sender, receiver) = sync_channel(QUEUED_PACKETS);
        let path = PathBuf::from(path);
        let thread = thread::Builder::new().name("voidclip-writer".into()).spawn(move || write(recording, receiver, path))?;
        let mut recorder = Recorder { sender: Some(sender), thread, tracks: state.tracks.clone(), since: None, until: i64::MAX, bytes: 0 };
        if !recorder.tracks.is_empty() {
            recorder.send(Message::Tracks(recorder.tracks.clone()));
        }
        if let Some(group) = state.ring.as_ref().and_then(Ring::latest).filter(|_| cfg!(unix)) {
            recorder.since = Some(group.start);
            recorder.bytes = group.bytes as u64;
            group.packets.iter().for_each(|packet| recorder.send(Message::Packet(packet.clone())));
        }
        state.recorder = Some(recorder);
        self.key.store(true, Ordering::Relaxed);
        Ok(())
    }

    pub fn finish(&self) -> Result<()> {
        let end = self.now();
        let active = lock(&self.state).recorder.as_mut().is_some_and(|recorder| {
            recorder.until = end;
            recorder.sender.is_some()
        });
        if active {
            self.settle(end);
        }
        let recorder = lock(&self.state).recorder.take();
        let Recorder { sender, thread, .. } = recorder.ok_or_else(|| Error::new(Code::NotRunning, "nothing is being recorded"))?;
        drop(sender);
        thread.join().unwrap_or_else(|_| Err(Error::new(Code::Internal, "the writer stopped unexpectedly")))
    }

    pub fn close(&self) {
        self.stop.store(true, Ordering::Relaxed);
    }
}

impl Recorder {
    fn send(&mut self, message: Message) {
        if self.sender.as_ref().is_some_and(|sender| sender.send(message).is_err()) {
            self.sender = None;
        }
    }
}

impl Meter {
    fn add(&mut self, time: i64, bytes: usize) {
        self.bytes += bytes;
        let elapsed = time - self.since;
        if elapsed >= 1_000_000 {
            self.rate = (self.bytes as i64 * 8_000_000 / elapsed) as u32;
            self.since = time;
            self.bytes = 0;
        }
    }
}

fn write(mut recording: Recording, receiver: Receiver<Message>, path: PathBuf) -> Result<()> {
    let result = receiver.into_iter().try_for_each(|message| match message {
        Message::Tracks(tracks) => recording.begin(&tracks),
        Message::Packet(packet) => recording.push(packet),
    });
    let finished = recording.finish();
    if result.is_err() && !path.exists() {
        return result;
    }
    result.and(finished)
}

pub struct Session {
    pub hub: Arc<Hub>,
    thread: Option<JoinHandle<()>>,
}

impl Session {
    pub fn start(config: Config, capture: impl FnOnce(&Arc<Hub>, &Config) -> Result<()> + Send + 'static) -> Result<Self> {
        let hub = Arc::new(Hub::new(config.seconds, config.target));
        let inner = hub.clone();
        let thread = thread::Builder::new().name("voidclip".into()).spawn(move || {
            let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| capture(&inner, &config)));
            let result = result.unwrap_or_else(|_| Err(Error::new(Code::Internal, "the capture stopped unexpectedly")));
            if let Err(error) = result {
                inner.fail(error);
            }
        })?;
        Ok(Session { hub, thread: Some(thread) })
    }
}

impl Drop for Session {
    fn drop(&mut self) {
        let _ = self.hub.finish();
        self.hub.close();
        if let Some(thread) = self.thread.take() {
            let _ = thread.join();
        }
    }
}

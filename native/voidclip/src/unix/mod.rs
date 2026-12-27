mod ffmpeg;

pub use ffmpeg::{setup, still};

use crate::error::{Code, Error, Result};
use crate::media::Track;
use crate::mp4::describe;
use crate::mp4::stream::{Demuxer, Event};
use crate::session::{Config, Hub, Target};
use ffmpeg::{Encoder, Recorder, TICKS};
use std::io::{BufReader, Read};
use std::sync::atomic::{AtomicI64, AtomicUsize, Ordering};
use std::sync::Arc;
use std::thread;
use std::time::{Duration, Instant};

const POLL: Duration = Duration::from_millis(50);
const MOVED: Duration = Duration::from_millis(500);
const STARTUP: i64 = 10_000_000;
const SILENT: i64 = 3_000_000;
const JUMPED: i64 = 3_000_000;
const LARGEST_LOG: usize = 8192;

static CHOICE: [AtomicUsize; 4] = [const { AtomicUsize::new(0) }; 4];

pub fn video_availability() -> (bool, bool, bool, bool) {
    Encoder::availability()
}

struct Capture<'a> {
    hub: &'a Hub,
    config: &'a Config,
    sounds: Vec<(&'static str, f32)>,
    seen: i64,
    rehearsed: bool,
    failure: String,
}

pub fn capture(hub: &Arc<Hub>, config: &Config) -> Result<()> {
    let sounds = [
        (config.sound != 0, "@DEFAULT_MONITOR@", config.output_gain()),
        (config.microphone != 0, "@DEFAULT_SOURCE@", config.microphone_gain()),
    ];
    let sounds = sounds.into_iter().filter(|sound| sound.0).map(|sound| (sound.1, sound.2)).collect();
    let mut capture = Capture { hub, config, sounds, seen: 0, rehearsed: false, failure: String::new() };
    hub.supervise(|worked| capture.run(worked))
}

fn shape(target: &Target) -> (i64, i32, i32) {
    (target.window, target.right - target.left, target.bottom - target.top)
}

impl Capture<'_> {
    fn run(&mut self, worked: &mut bool) -> Result<()> {
        let hub = self.hub;
        let target = hub.target();
        if target.window == 0 && self.config.node == 0 {
            hub.pause(POLL);
            return Ok(());
        }
        let (hevc, portal) = (self.config.hevc != 0, target.window == 0);
        let choice = &CHOICE[hevc as usize + 2 * portal as usize];
        let encoders: Vec<Encoder> = Encoder::all(hevc, !portal)
            .into_iter()
            .filter(|encoder| match self.config.encoder_preference {
                1 => !encoder.software(),
                2 => encoder.software(),
                _ => true,
            })
            .collect();
        let Some(encoder) = encoders.get(choice.load(Ordering::Relaxed)) else {
            choice.store(0, Ordering::Relaxed);
            return Err(Error::new(Code::NoEncoder, &self.failure));
        };
        let status = hub.status();
        let kept = hub.recording().then_some((status.width, status.height));
        let epoch = hub.now();
        let rehearsal = portal && !self.rehearsed;
        let Recorder { processes, video, errors } = ffmpeg::record(self.config, &target, encoder, &self.sounds, kept, rehearsal)?;
        let heard = AtomicI64::new(0);
        let mut moved = None;
        let (ended, log) = thread::scope(|scope| {
            let reader = scope.spawn(|| self.read(video, encoder, epoch, rehearsal, &heard));
            let log = scope.spawn(|| tail(errors));
            while !reader.is_finished() && !hub.stopping() && moved.is_none_or(|since: Instant| since.elapsed() < MOVED) {
                thread::sleep(POLL);
                let last = heard.load(Ordering::Relaxed);
                if hub.now() - last.max(epoch) > if last == 0 { STARTUP } else { SILENT } {
                    break;
                }
                moved = if shape(&hub.target()) == shape(&target) { None } else { moved.or_else(|| Some(Instant::now())) };
            }
            let ended = reader.is_finished();
            drop(processes);
            (reader.join().ok().filter(|_| ended), log.join().unwrap_or_default())
        });
        *worked = heard.load(Ordering::Relaxed) != 0;
        if *worked {
            self.seen = target.window;
        }
        self.rehearsed = rehearsal && *worked;
        if hub.stopping() || self.rehearsed || moved.is_some_and(|since| since.elapsed() >= MOVED) {
            return Ok(());
        }
        let detail = match ended {
            Some(Ok(true)) if !portal => return Ok(()),
            Some(Err(error)) if log.trim().is_empty() => error.detail,
            _ if log.trim().is_empty() => "the recorder stopped responding".into(),
            _ => log.lines().map(str::trim).collect::<Vec<_>>().join(", "),
        };
        if portal && !rehearsal {
            hub.close();
            return Err(Error::new(Code::NoCapture, detail));
        }
        let sounds = self.sounds.len();
        self.sounds.retain(|sound| !log.contains(sound.0) && !log.contains("'pulse'"));
        if self.sounds.len() != sounds {
            return Ok(());
        }
        if log.contains("x11grab") {
            if self.seen == target.window {
                hub.pause(MOVED);
                return Ok(());
            }
            return Err(Error::new(Code::NoCapture, detail));
        }
        if *worked {
            return Err(Error::new(Code::NoEncoder, detail));
        }
        self.failure = format!("{}: {detail}", encoder.name());
        choice.fetch_add(1, Ordering::Relaxed);
        Ok(())
    }

    fn read(&self, video: impl Read, encoder: &Encoder, epoch: i64, rehearsal: bool, heard: &AtomicI64) -> Result<bool> {
        let hub = self.hub;
        let fps = encoder.fps(self.config);
        let mut stream = Demuxer::new(BufReader::with_capacity(1 << 20, video));
        let mut tracks: Vec<Track> = Vec::new();
        while let Some(event) = stream.next()? {
            match event {
                Event::Tracks(found) => {
                    tracks = found.into_iter().map(|track| steady(track, encoder, self.config)).collect::<Result<_>>()?;
                    let size = tracks.iter().find(|track| track.video).map_or((0, 0), |track| (track.width, track.height));
                    if !rehearsal {
                        hub.begin(tracks.clone(), fps, format!("{}, {}x{} at {fps} fps", encoder.name(), size.0, size.1));
                    }
                }
                Event::Packets(packets) => {
                    for mut packet in packets {
                        let track = &tracks[packet.track];
                        let now = hub.now();
                        if track.video {
                            heard.store(now, Ordering::Relaxed);
                        }
                        if rehearsal {
                            if track.video {
                                return Ok(true);
                            }
                            continue;
                        }
                        packet.dts += track.ticks(epoch);
                        if track.micros(packet.dts) - now > JUMPED {
                            return Ok(true);
                        }
                        hub.push(packet);
                    }
                }
            }
        }
        Ok(false)
    }
}

fn steady(mut track: Track, encoder: &Encoder, config: &Config) -> Result<Track> {
    if track.video {
        let setup = describe::setup(&track.description).ok_or_else(|| Error::new(Code::NoEncoder, "the encoder sent no stream header"))?;
        track.description = describe::video(encoder.hevc, track.width, track.height, encoder.matrix(), setup).into();
        track.step = TICKS;
    } else {
        let (sample_rate, channels, bitrate) = config.audio();
        track.description = describe::sound(sample_rate, channels, bitrate).into();
        track.step = track.timescale * 1024 / sample_rate;
    }
    Ok(track)
}

fn tail(mut errors: impl Read) -> String {
    let mut log = Vec::new();
    let mut piece = [0; 1024];
    while let Ok(count @ 1..) = errors.read(&mut piece) {
        log.extend_from_slice(&piece[..count]);
        log.drain(..log.len().saturating_sub(LARGEST_LOG));
    }
    String::from_utf8_lossy(&log).into_owned()
}

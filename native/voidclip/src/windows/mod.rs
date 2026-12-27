mod audio;
mod convert;
mod encoder;
mod screen;
mod still;
mod units;

#[cfg(test)]
mod tests;

pub use still::still;

use crate::error::{Code, Coded, Error, Result};
use crate::media::{fit, limits, Packet, Track};
use crate::mp4::describe;
use crate::session::{Config, Hub};
use encoder::{Candidate, Encoded, Encoder, Format, RetiredEncoder, SECOND};
use screen::Screen;
use std::sync::Arc;
use std::thread;
use std::time::{Duration, Instant};
use windows::Win32::Media::MediaFoundation::{MFShutdown, MFStartup, MFSTARTUP_LITE, MF_VERSION};
use windows::Win32::System::Com::{CoInitializeEx, CoUninitialize, COINIT_MULTITHREADED};
use windows::Win32::System::Threading::{GetCurrentThread, SetThreadPriority, THREAD_PRIORITY_HIGHEST};
use windows::Win32::UI::HiDpi::{SetThreadDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2};
use windows::Win32::Foundation::HWND;
use windows::Win32::UI::WindowsAndMessaging::GetWindowThreadProcessId;

const SILENT: Duration = Duration::from_secs(3);
const TICKS: i64 = 100;

pub fn set_audio_endpoints(output: Option<String>, microphone: Option<String>) {
    audio::set_endpoints(output, microphone);
}

pub struct Media(bool);

pub fn video_availability() -> (bool, bool, bool, bool) {
    let Ok(_media) = Media::start() else {
        return (false, false, false, false);
    };
    encoder::availability()
}

impl Media {
    pub fn start() -> Result<Self> {
        unsafe {
            let initialized = CoInitializeEx(None, COINIT_MULTITHREADED).is_ok();
            let media = Media(initialized);
            MFStartup(MF_VERSION, MFSTARTUP_LITE).code(Code::MissingMedia)?;
            Ok(media)
        }
    }
}

impl Drop for Media {
    fn drop(&mut self) {
        unsafe {
            let _ = MFShutdown();
            if self.0 {
                CoUninitialize();
            }
        }
    }
}

fn prioritize() {
    unsafe {
        let _ = SetThreadPriority(GetCurrentThread(), THREAD_PRIORITY_HIGHEST);
        SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    }
}

pub fn capture(hub: &Arc<Hub>, config: &Config) -> Result<()> {
    let media = Media::start()?;
    let retired = encoder::retired_count();
    prioritize();
    let (game, microphone) = (config.sound != 0, config.microphone != 0);
    let (rate, channels, bitrate) = config.audio();
    let format = audio::Format { rate, channels, bitrate };
    let process = (config.audio_source == 1).then(|| game_process(config.target.window)).flatten();
    let levels = audio::Levels { output: config.output_gain(), microphone: config.microphone_gain() };
    let sound = if game || microphone {
        let hub = hub.clone();
        Some(thread::Builder::new().name("voidclip-sound".into()).spawn(move || {
            let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                let _media = Media::start()?;
                prioritize();
                audio::run(&hub, 1, game, microphone, format, process, levels)
            }))
            .unwrap_or_else(|_| Err(Error::new(Code::Internal, "the audio capture stopped unexpectedly")));
            if let Err(error) = &result {
                hub.fail(error.clone());
            }
            result
        })?)
    } else {
        None
    };
    let mut choice = 0;
    let result = hub.supervise(|worked| session(hub, config, &mut choice, worked));
    hub.close();
    if let Some(sound) = sound {
        let _ = sound.join();
    }
    if encoder::retired_count() != retired {
        std::mem::forget(media);
    }
    result
}

fn game_process(window: i64) -> Option<u32> {
    if window == 0 {
        return None;
    }
    let mut process = 0;
    unsafe {
        GetWindowThreadProcessId(HWND(window as *mut _), Some(&mut process));
    }
    (process != 0).then_some(process)
}

fn session(hub: &Hub, config: &Config, choice: &mut usize, worked: &mut bool) -> Result<()> {
    let mut screen = Screen::open(hub.target().window)?;
    let mut encoder = RetiredEncoder::new(open(&screen, config, *choice)?);
    let Format { size, fps, software, .. } = encoder.format;
    let (rate, channels, bitrate) = config.audio();
    let format = audio::Format { rate, channels, bitrate };
    let tracks = |video| [video].into_iter().chain((config.sound != 0 || config.microphone != 0).then(|| audio::track(format))).collect();
    let interval = 1_000_000 / fps as i64;
    let (limit, _) = limits(config.height, config.fps, software);
    let mut heard = Instant::now();
    let mut index = 0;
    while !hub.stopping() {
        index = (hub.now() * fps as i64 / 1_000_000 + 1).max(index + 1);
        let due = index * 1_000_000 / fps as i64;
        thread::sleep(Duration::from_micros((due - hub.now()).max(0) as u64));
        screen.refresh(hub.target().window)?;
        if fit(screen.size, limit) != size && !hub.recording() {
            return Ok(());
        }
        loop {
            for encoded in encoder.poll()? {
                if !*worked {
                    let about = format!("{}, {}x{} at {fps} fps", encoder.name, size.0, size.1);
                    hub.begin(tracks(describe_video(&encoder, &encoded)?), fps, about);
                    *worked = true;
                }
                heard = Instant::now();
                hub.push(package(encoded, &encoder.format));
            }
            if encoder.ready() || hub.now() > due + interval / 2 {
                break;
            }
            thread::sleep(Duration::from_millis(1));
        }
        match &screen.picture {
            Some(picture) if encoder.ready() => {
                encoder.feed(picture, index * SECOND / fps as i64, hub.wants_key())?;
            }
            Some(_) => {}
            None => heard = Instant::now(),
        }
        if heard.elapsed() > SILENT {
            *choice += !*worked as usize;
            return Err(Error::new(Code::NoEncoder, format!("{} stopped responding", encoder.name)));
        }
    }
    Ok(())
}

fn open(screen: &Screen, config: &Config, choice: usize) -> Result<Encoder> {
    let mut failure = Error::new(Code::NoEncoder, "no video encoder is installed");
    for Candidate { activate, hevc, software } in encoder::candidates(&screen.gpu, config.hevc != 0)
        .into_iter()
        .filter(|candidate| match config.encoder_preference {
            1 => !candidate.software,
            2 => candidate.software,
            _ => true,
        })
        .skip(choice)
    {
        let (limit, fps) = limits(config.height, config.fps, software);
        match Encoder::start(activate, &screen.gpu, Format { size: fit(screen.size, limit), fps, quality: config.quality.min(3) as usize, hevc, software }) {
            Ok(encoder) => return Ok(encoder),
            Err(error) => failure = Error::new(Code::NoEncoder, error.detail),
        }
    }
    Err(failure)
}

fn describe_video(encoder: &Encoder, encoded: &Encoded) -> Result<Track> {
    let Format { size, fps, hevc, .. } = encoder.format;
    let (width, height) = (size.0 as u16, size.1 as u16);
    let inline: Vec<&[u8]> = units::split(&encoded.data).into_iter().filter(|unit| units::is_setup(unit, hevc)).collect();
    let header = encoder.setup();
    let setup = units::setup(hevc, &inline).or_else(|| units::setup(hevc, &units::split(&header)));
    let setup = setup.ok_or_else(|| Error::new(Code::NoEncoder, "the encoder sent no stream header"))?;
    let description = describe::video(hevc, width, height, 1, &setup);
    Ok(Track { video: true, timescale: fps * TICKS as u32, step: TICKS as u32, width, height, description: description.into() })
}

fn package(encoded: Encoded, format: &Format) -> Packet {
    let mut data = Vec::with_capacity(encoded.data.len() + 16);
    for unit in units::split(&encoded.data).into_iter().filter(|unit| units::is_kept(unit, format.hevc)) {
        data.extend_from_slice(&(unit.len() as u32).to_be_bytes());
        data.extend_from_slice(unit);
    }
    let ticks = |time: i64| (time as i128 * (format.fps as i64 * TICKS) as i128 + SECOND as i128 / 2).div_euclid(SECOND as i128) as i64;
    let dts = ticks(encoded.decoded);
    Packet { track: 0, key: encoded.key, dts, cts: (ticks(encoded.shown) - dts) as i32, data: data.into() }
}

use std::io::Write;
use std::process::ChildStdin;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
#[cfg(windows)]
use std::sync::Mutex;
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

pub const SAMPLE_RATE: u32 = 48_000;
const CHANNELS: usize = 2;
const TICK_MS: u64 = 10;
const TICK_FRAMES: usize = (SAMPLE_RATE as usize * TICK_MS as usize) / 1000;
const TICK_SAMPLES: usize = TICK_FRAMES * CHANNELS;
#[cfg(windows)]
const MAX_QUEUE_SAMPLES: usize = SAMPLE_RATE as usize * CHANNELS;
#[cfg(windows)]
const TARGET_FRAMES: usize = SAMPLE_RATE as usize * 60 / 1000;
#[cfg(windows)]
const SLACK_FRAMES: usize = SAMPLE_RATE as usize * 20 / 1000;

pub struct AudioPump {
    stop: Arc<AtomicBool>,
    handle: Option<JoinHandle<()>>,
}

impl AudioPump {
    pub fn start(stdin: ChildStdin, game_audio: bool, microphone: bool) -> Self {
        let stop = Arc::new(AtomicBool::new(false));
        let stop_flag = stop.clone();
        let handle = thread::Builder::new()
            .name("voidclip-audio".into())
            .spawn(move || run_pump(stdin, game_audio, microphone, stop_flag))
            .ok();
        AudioPump { stop, handle }
    }

    pub fn stop(&mut self) {
        self.stop.store(true, Ordering::SeqCst);
        if let Some(h) = self.handle.take() {
            let _ = h.join();
        }
    }
}

impl Drop for AudioPump {
    fn drop(&mut self) {
        self.stop();
    }
}

#[cfg(windows)]
fn run_pump(mut stdin: ChildStdin, game_audio: bool, microphone: bool, stop: Arc<AtomicBool>) {
    use cpal::traits::HostTrait;

    let host = cpal::default_host();
    let game_buf: Arc<Mutex<std::collections::VecDeque<f32>>> =
        Arc::new(Mutex::new(std::collections::VecDeque::with_capacity(MAX_QUEUE_SAMPLES)));
    let mic_buf: Arc<Mutex<std::collections::VecDeque<f32>>> =
        Arc::new(Mutex::new(std::collections::VecDeque::with_capacity(MAX_QUEUE_SAMPLES)));

    let _game_stream = if game_audio {
        host.default_output_device()
            .and_then(|dev| build_input_stream(&dev, game_buf.clone()))
    } else {
        None
    };

    let _mic_stream = if microphone {
        host.default_input_device()
            .and_then(|dev| build_input_stream(&dev, mic_buf.clone()))
    } else {
        None
    };

    let mut mix = vec![0.0f32; TICK_SAMPLES];
    let mut bytes = vec![0u8; TICK_SAMPLES * 4];
    let start = Instant::now();
    let mut frames_written: u64 = 0;
    let mut game_primed = false;
    let mut mic_primed = false;

    while !stop.load(Ordering::Relaxed) {
        let elapsed_ns = start.elapsed().as_nanos();
        let target_frames = ((elapsed_ns * SAMPLE_RATE as u128) / 1_000_000_000) as u64;
        if frames_written + TICK_FRAMES as u64 > target_frames {
            let next_ns = ((frames_written + TICK_FRAMES as u64) as u128 * 1_000_000_000) / SAMPLE_RATE as u128;
            let wait_ns = next_ns.saturating_sub(elapsed_ns) as u64;
            thread::sleep(Duration::from_nanos(wait_ns).min(Duration::from_millis(4)));
            continue;
        }

        while frames_written + TICK_FRAMES as u64 <= target_frames && !stop.load(Ordering::Relaxed) {
            let backlog = (target_frames - frames_written) as usize - TICK_FRAMES;
            mix.fill(0.0);
            if game_audio {
                if let Ok(mut q) = game_buf.lock() {
                    take_elastic(&mut q, &mut game_primed, &mut mix, 1.0, backlog);
                }
            }
            if microphone {
                if let Ok(mut q) = mic_buf.lock() {
                    take_elastic(&mut q, &mut mic_primed, &mut mix, 0.9, backlog);
                }
            }
            for (i, sample) in mix.iter().enumerate() {
                let b = sample.clamp(-1.0, 1.0).to_le_bytes();
                let base = i * 4;
                bytes[base..base + 4].copy_from_slice(&b);
            }
            if stdin.write_all(&bytes).is_err() {
                return;
            }
            frames_written += TICK_FRAMES as u64;
        }
        let _ = stdin.flush();
    }
}

#[cfg(windows)]
fn take_elastic(q: &mut std::collections::VecDeque<f32>, primed: &mut bool, mix: &mut [f32], gain: f32, backlog: usize) {
    let frames = q.len() / CHANNELS;
    if !*primed {
        if frames < TARGET_FRAMES {
            return;
        }
        *primed = true;
    }
    if frames < TICK_FRAMES {
        for (s, v) in mix.iter_mut().zip(q.drain(..)) {
            *s += v * gain;
        }
        *primed = false;
        return;
    }
    let target = TARGET_FRAMES + backlog;
    let ceiling = (target + TARGET_FRAMES * 3).min(MAX_QUEUE_SAMPLES / CHANNELS - TICK_FRAMES);
    if backlog == 0 && frames > ceiling {
        let excess = frames - TARGET_FRAMES;
        q.drain(..excess * CHANNELS);
    }
    let frames = q.len() / CHANNELS;
    let want = if frames > target + SLACK_FRAMES {
        TICK_FRAMES + 1
    } else if frames + SLACK_FRAMES < target && backlog == 0 {
        TICK_FRAMES - 1
    } else {
        TICK_FRAMES
    };
    for o in 0..TICK_FRAMES {
        let i = (o * want) / TICK_FRAMES;
        mix[o * CHANNELS] += q[i * CHANNELS] * gain;
        mix[o * CHANNELS + 1] += q[i * CHANNELS + 1] * gain;
    }
    q.drain(..want * CHANNELS);
}

#[cfg(windows)]
fn build_input_stream(
    device: &cpal::Device,
    queue: Arc<Mutex<std::collections::VecDeque<f32>>>,
) -> Option<cpal::Stream> {
    use cpal::traits::{DeviceTrait, StreamTrait};

    let supported = device
        .default_input_config()
        .or_else(|_| device.default_output_config())
        .ok()?;
    let in_rate = supported.sample_rate().0;
    let in_channels = supported.channels() as usize;
    let config: cpal::StreamConfig = supported.clone().into();

    let mut phase = 0.0f64;
    let mut push_samples = move |data: &[f32]| {
        if in_channels == 0 {
            return;
        }
        let frames = data.len() / in_channels;
        if frames == 0 {
            return;
        }
        if let Ok(mut q) = queue.lock() {
            if in_rate == SAMPLE_RATE {
                for f in 0..frames {
                    let base = f * in_channels;
                    let l = data[base];
                    let r = if in_channels > 1 { data[base + 1] } else { l };
                    while q.len() + 2 > MAX_QUEUE_SAMPLES {
                        q.pop_front();
                        q.pop_front();
                    }
                    q.push_back(l);
                    q.push_back(r);
                }
            } else {
                let step = in_rate as f64 / SAMPLE_RATE as f64;
                while phase < frames as f64 {
                    let base = (phase as usize).min(frames - 1) * in_channels;
                    let l = data[base];
                    let r = if in_channels > 1 { data[base + 1] } else { l };
                    while q.len() + 2 > MAX_QUEUE_SAMPLES {
                        q.pop_front();
                        q.pop_front();
                    }
                    q.push_back(l);
                    q.push_back(r);
                    phase += step;
                }
                phase -= frames as f64;
            }
        }
    };

    let err_fn = move |_err| {};
    let stream = match supported.sample_format() {
        cpal::SampleFormat::F32 => device
            .build_input_stream(
                &config,
                move |data: &[f32], _| push_samples(data),
                err_fn,
                None,
            )
            .ok()?,
        cpal::SampleFormat::I16 => {
            let mut push = push_samples;
            device
                .build_input_stream(
                    &config,
                    move |data: &[i16], _| {
                        let converted: Vec<f32> = data.iter().map(|&x| x as f32 / 32768.0).collect();
                        push(&converted);
                    },
                    err_fn,
                    None,
                )
                .ok()?
        }
        cpal::SampleFormat::U16 => {
            let mut push = push_samples;
            device
                .build_input_stream(
                    &config,
                    move |data: &[u16], _| {
                        let converted: Vec<f32> =
                            data.iter().map(|&x| (x as f32 - 32768.0) / 32768.0).collect();
                        push(&converted);
                    },
                    err_fn,
                    None,
                )
                .ok()?
        }
        cpal::SampleFormat::I32 => {
            let mut push = push_samples;
            device
                .build_input_stream(
                    &config,
                    move |data: &[i32], _| {
                        let converted: Vec<f32> =
                            data.iter().map(|&x| (x as f64 / 2147483648.0) as f32).collect();
                        push(&converted);
                    },
                    err_fn,
                    None,
                )
                .ok()?
        }
        _ => return None,
    };
    stream.play().ok()?;
    Some(stream)
}

#[cfg(not(windows))]
fn run_pump(mut stdin: ChildStdin, _game_audio: bool, _microphone: bool, stop: Arc<AtomicBool>) {
    let bytes = vec![0u8; TICK_SAMPLES * 4];
    let start = Instant::now();
    let mut frames_written: u64 = 0;
    while !stop.load(Ordering::Relaxed) {
        let elapsed_ns = start.elapsed().as_nanos();
        let target_frames = ((elapsed_ns * SAMPLE_RATE as u128) / 1_000_000_000) as u64;
        if frames_written + TICK_FRAMES as u64 > target_frames {
            thread::sleep(Duration::from_millis(4));
            continue;
        }
        while frames_written + TICK_FRAMES as u64 <= target_frames && !stop.load(Ordering::Relaxed) {
            if stdin.write_all(&bytes).is_err() {
                return;
            }
            frames_written += TICK_FRAMES as u64;
        }
        let _ = stdin.flush();
    }
}

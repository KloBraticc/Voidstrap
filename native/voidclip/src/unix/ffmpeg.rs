use crate::error::{Code, Coded, Error, Result};
use crate::media::{fit, largest_rate, limits, Size, QUALITY};
use crate::session::{Config, Target};
use std::fs;
use std::io::{pipe, PipeReader, PipeWriter};
use std::path::{Path, PathBuf};
use std::process::{Child, ChildStdout, Command, Stdio};
use std::sync::Mutex;
use std::thread;
use std::time::{Duration, Instant, SystemTime};

pub const TICKS: u32 = 100;
const LARGEST_WRITER: usize = 6;
const PATIENCE: Duration = Duration::from_secs(15);

static SETUP: Mutex<Option<(PathBuf, PathBuf)>> = Mutex::new(None);

pub fn setup(program: &Path, display: &Path) {
    *crate::lock(&SETUP) = Some((program.into(), display.into()));
}

fn program() -> Result<(Command, PathBuf)> {
    let (program, display) = crate::lock(&SETUP).clone().ok_or_else(|| Error::new(Code::MissingMedia, "FFmpeg is not set up"))?;
    let mut command = Command::new(program);
    command.args(["-hide_banner", "-nostdin", "-nostats", "-xerror", "-loglevel", "error"]);
    Ok((command, display))
}

#[derive(Clone, Debug)]
enum Engine {
    Vaapi(PathBuf),
    Nvenc,
    Software,
}

#[derive(Clone, Debug)]
pub struct Encoder {
    engine: Engine,
    pub hevc: bool,
    direct: bool,
}

impl Encoder {
    pub fn availability() -> (bool, bool, bool, bool) {
        let cards = fs::read_dir("/dev/dri").into_iter().flatten().flatten().any(|entry| entry.path().to_string_lossy().contains("renderD"));
        let nvidia = Path::new("/dev/nvidia0").exists();
        let hardware = cards || nvidia;
        (hardware, true, hardware, false)
    }

    pub fn all(hevc: bool, direct: bool) -> Vec<Encoder> {
        let mut cards: Vec<PathBuf> = fs::read_dir("/dev/dri").into_iter().flatten().flatten().map(|entry| entry.path()).collect();
        cards.retain(|path| path.to_string_lossy().contains("renderD"));
        cards.sort();
        let engines: Vec<Engine> = cards.into_iter().map(Engine::Vaapi).chain([Engine::Nvenc]).collect();
        let mut all = Vec::new();
        for engine in &engines {
            let ways = [true, false].into_iter().filter(|way| direct || !way);
            all.extend(ways.map(|direct| Encoder { engine: engine.clone(), hevc, direct }));
        }
        if !hevc {
            all.push(Encoder { engine: Engine::Software, hevc: false, direct: false });
        }
        all
    }

    pub fn software(&self) -> bool {
        matches!(self.engine, Engine::Software)
    }

    pub fn name(&self) -> &'static str {
        match (&self.engine, self.hevc) {
            (Engine::Vaapi(_), true) => "hevc_vaapi",
            (Engine::Vaapi(_), false) => "h264_vaapi",
            (Engine::Nvenc, true) => "hevc_nvenc",
            (Engine::Nvenc, false) => "h264_nvenc",
            (Engine::Software, _) => "libx264",
        }
    }

    pub fn matrix(&self) -> u16 {
        if matches!(self.engine, Engine::Nvenc) && self.direct { 5 } else { 1 }
    }

    pub fn fps(&self, config: &Config) -> u32 {
        limits(config.height, config.fps, matches!(self.engine, Engine::Software)).1
    }

    fn filter(&self, limit: u32, kept: Option<Size>) -> String {
        let (pad, size) = match kept {
            Some((width, height)) => (format!("setsar=1,pad=aspect={width}/{height}:x=-1:y=-1,"), format!("w={width}:h={height}")),
            None => (String::new(), format!("w=-2:h=trunc(min(ih\\,{limit})/2)*2")),
        };
        let color = "out_color_matrix=bt709:out_range=tv";
        let scale = match (&self.engine, self.direct) {
            (Engine::Vaapi(_), true) => format!("format=bgr0,hwupload,scale_vaapi={size}:format=nv12:{color}"),
            (Engine::Nvenc, true) => format!("format=bgr0,hwupload_cuda,scale_cuda={size}"),
            (Engine::Vaapi(_), false) => format!("scale={size}:in_color_matrix=bt709:{color},format=nv12,hwupload"),
            _ => format!("scale={size}:in_color_matrix=bt709:{color},format=nv12"),
        };
        format!("{pad}{scale},setsar=1")
    }

    fn options(&self, quality: usize, rate: f64) -> Vec<String> {
        let level = QUALITY[quality];
        let cores = thread::available_parallelism().map_or(1, |cores| cores.get());
        let mut options = match self.engine {
            Engine::Vaapi(_) => format!("-rc_mode CQP -qp {level} -bf 0"),
            Engine::Nvenc if self.hevc => format!("-preset p4 -tune hq -rc vbr -cq {} -b:v 0 -spatial-aq 1 -bf 0", level + 3),
            Engine::Nvenc => format!("-preset p4 -tune hq -rc vbr -cq {level} -b:v 0 -spatial-aq 1 -bf 2"),
            Engine::Software => {
                let (preset, gain) = match cores {
                    8.. => ("veryfast", 7),
                    4..8 => ("superfast", 4),
                    _ => ("ultrafast", 2),
                };
                format!("-preset {preset} -crf {} -threads {}", level - gain, (cores / 2).clamp(1, LARGEST_WRITER))
            }
        };
        if !matches!(self.engine, Engine::Vaapi(_)) {
            options += &format!(" -maxrate {rate:.0} -bufsize {:.0}", rate * 2.0);
        }
        if self.hevc {
            options += " -tag:v hvc1";
        }
        if self.matrix() == 1 {
            options += " -colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv";
        }
        options.split(' ').map(String::from).collect()
    }
}

pub struct Processes(Vec<Child>);

impl Drop for Processes {
    fn drop(&mut self) {
        for child in &mut self.0 {
            let _ = child.kill();
            let _ = child.wait();
        }
    }
}

impl Processes {
    fn start(&mut self, mut command: Command, input: Stdio, errors: PipeWriter) -> Result<ChildStdout> {
        let name = command.get_program().to_string_lossy().into_owned();
        let child = command.stdin(input).stdout(Stdio::piped()).stderr(errors).spawn();
        self.0.push(child.map_err(|error| Error::new(Code::MissingMedia, format!("{name}: {error}")))?);
        let output = self.0.last_mut().and_then(|child| child.stdout.take());
        output.ok_or_else(|| Error::new(Code::Internal, "a program has no output"))
    }
}

pub struct Recorder {
    pub processes: Processes,
    pub video: ChildStdout,
    pub errors: PipeReader,
}

pub fn record(config: &Config, target: &Target, encoder: &Encoder, sounds: &[(&str, f32)], kept: Option<Size>, rehearsal: bool) -> Result<Recorder> {
    let software = matches!(encoder.engine, Engine::Software);
    let (limit, fps) = limits(config.height, config.fps, software);
    let quality = config.quality.min(3) as usize;
    let from = ((target.right - target.left).max(2) as u32, (target.bottom - target.top).max(2) as u32);
    let rate = largest_rate(quality, kept.unwrap_or_else(|| fit(from, limit)), fps);
    let (mut command, display) = program()?;
    if let Engine::Vaapi(card) = &encoder.engine {
        command.arg("-vaapi_device").arg(card);
    }
    let mut processes = Processes(Vec::new());
    let (errors, log) = pipe()?;
    let wall = SystemTime::now().duration_since(SystemTime::UNIX_EPOCH).unwrap_or_default();
    let offset = format!("-{}.{:06}", wall.as_secs(), wall.subsec_micros());
    let rate_text = fps.to_string();
    command.args(["-copyts", "-probesize", "32", "-itsoffset", &offset]);
    let mut input = Stdio::null();
    if target.window != 0 {
        command.args(["-f", "x11grab", "-framerate", &rate_text, "-draw_mouse", "0", "-window_id", &target.window.to_string(), "-i"]).arg(display);
    } else if rehearsal {
        let screen = format!("color=size={}x{}:rate={fps},realtime", from.0, from.1);
        command.args(["-use_wallclock_as_timestamps", "1", "-f", "lavfi", "-i", &screen]);
    } else {
        let mut screen = Command::new("gst-launch-1.0");
        screen.args(["-q", "pipewiresrc", &format!("fd={}", config.portal), &format!("path={}", config.node), "do-timestamp=true", "keepalive-time=500"]);
        screen.args(["!", "videoconvert", "!", "videorate", "!", &format!("video/x-raw,format=I420,colorimetry=bt709,framerate={fps}/1")]);
        screen.args(["!", "y4menc", "!", "fdsink", "fd=1", "sync=false"]);
        input = processes.start(screen, Stdio::null(), log.try_clone()?)?.into();
        command.args(["-use_wallclock_as_timestamps", "1", "-f", "yuv4mpegpipe", "-i", "pipe:0"]);
    }
    for (sound, _) in sounds {
        command.args(["-thread_queue_size", "512", "-itsoffset", &offset, "-f", "pulse", "-fragment_size", "3840", "-i", sound]);
    }
    let (sample_rate, channels, audio_bitrate) = config.audio();
    let steady = format!("aresample={sample_rate}:async=1000:first_pts=0");
    match sounds.len() {
        0 => {}
        1 => {
            command.args(["-filter_complex", &format!("[1:a]{steady},volume={:.3}[sound]", sounds[0].1)]);
        }
        _ => {
            command.args(["-filter_complex", &format!("[1:a]{steady},volume={:.3}[a];[2:a]{steady},volume={:.3}[b];[a][b]amix=inputs=2:duration=longest:normalize=0[sound]", sounds[0].1, sounds[1].1)]);
        }
    }
    command.args(["-map", "0:v", "-vf", &encoder.filter(limit, kept), "-r", &rate_text, "-g", &rate_text, "-c:v", encoder.name()]);
    command.args(encoder.options(quality, rate));
    if !sounds.is_empty() {
        command.args(["-map", "[sound]", "-c:a", "aac", "-ar", &sample_rate.to_string(), "-ac", &channels.to_string(), "-b:a", &audio_bitrate.to_string()]);
    }
    command.args(["-video_track_timescale", &(fps * TICKS).to_string(), "-max_interleave_delta", "500000", "-flush_packets", "1"]);
    command.args(["-f", "mp4", "-frag_duration", "1", "-movflags", "empty_moov+delay_moov+default_base_moof", "pipe:1"]);
    let video = processes.start(command, input, log)?;
    Ok(Recorder { processes, video, errors })
}

pub fn still(input: &Path, output: &Path, time_ms: i64, width: u32) -> Result<()> {
    let (mut command, _) = program()?;
    command.args(["-y", "-ss", &format!("{:.3}", time_ms.max(0) as f64 / 1000.0), "-i"]).arg(input);
    command.args(["-an", "-frames:v", "1", "-vf", &format!("scale={}:-2", width.max(16) & !1), "-q:v", "4"]).arg(output);
    let _ = fs::remove_file(output);
    let end = Instant::now() + PATIENCE;
    let mut running = Processes(vec![command.stdin(Stdio::null()).stdout(Stdio::null()).stderr(Stdio::null()).spawn().code(Code::MissingMedia)?]);
    while running.0[0].try_wait()?.is_none() && Instant::now() < end {
        thread::sleep(Duration::from_millis(5));
    }
    if output.exists() { Ok(()) } else { Err(Error::new(Code::BadFile, "no picture could be read")) }
}

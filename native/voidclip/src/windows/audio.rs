use super::encoder::bytes;
use crate::error::{Code, Error, Result};
use crate::media::{Packet, Track, SOUND_BITRATE, SOUND_RATE as RATE};
use crate::mp4::describe;
use crate::session::Hub;
use std::collections::VecDeque;
use std::mem::ManuallyDrop;
use std::thread;
use std::time::{Duration, Instant};
use windows::Win32::Media::Audio::*;
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::{CoCreateInstance, CoTaskMemFree, CLSCTX_ALL};
use windows::Win32::System::Performance::{QueryPerformanceCounter, QueryPerformanceFrequency};

const BLOCK: usize = 1024;
const LATENCY: i64 = RATE as i64 * 15 / 100;
const SLACK: i64 = RATE as i64 / 50;
const RECHECK: Duration = Duration::from_secs(1);

type Frame = [f32; 2];

pub fn track() -> Track {
    Track { video: false, timescale: RATE, step: BLOCK as u32, width: 0, height: 0, description: describe::sound().into() }
}

pub fn run(hub: &Hub, index: usize, game: bool, microphone: bool) -> Result<()> {
    let encoder = Aac::open()?;
    let devices: IMMDeviceEnumerator = unsafe { CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)? };
    let mut inputs: Vec<Input> = [(eRender, game), (eCapture, microphone)].into_iter().filter(|input| input.1).map(|input| Input::new(input.0)).collect();
    let mut position = samples(hub.now() * 10);
    let mut sent = position;
    inputs.iter_mut().for_each(|input| input.start = position);
    while !hub.stopping() {
        thread::sleep(Duration::from_millis(20));
        let origin = counter()? - hub.now() * 10;
        for input in &mut inputs {
            input.refresh(&devices);
            if input.pump(origin).is_err() {
                input.device = None;
            }
        }
        while position + BLOCK as i64 + LATENCY <= samples(hub.now() * 10) {
            let mut mixed = [[0.0; 2]; BLOCK];
            inputs.iter_mut().for_each(|input| input.mix(&mut mixed));
            for data in encoder.encode(&mixed, position)? {
                hub.push(Packet { track: index, key: true, dts: sent, cts: 0, data: data.into() });
                sent += BLOCK as i64;
            }
            position += BLOCK as i64;
        }
    }
    Ok(())
}

fn samples(hundred_nanos: i64) -> i64 {
    (hundred_nanos as i128 * RATE as i128 / 10_000_000) as i64
}

fn counter() -> Result<i64> {
    let (mut count, mut frequency) = (0, 0);
    unsafe {
        QueryPerformanceCounter(&mut count)?;
        QueryPerformanceFrequency(&mut frequency)?;
    }
    Ok((count as i128 * 10_000_000 / frequency.max(1) as i128) as i64)
}

struct Device {
    id: String,
    client: IAudioClient,
    capture: IAudioCaptureClient,
}

struct Input {
    flow: EDataFlow,
    device: Option<Device>,
    checked: Option<Instant>,
    start: i64,
    queue: VecDeque<Frame>,
}

impl Input {
    fn new(flow: EDataFlow) -> Self {
        Input { flow, device: None, checked: None, start: 0, queue: VecDeque::new() }
    }

    fn refresh(&mut self, devices: &IMMDeviceEnumerator) {
        if self.checked.is_some_and(|checked| checked.elapsed() < RECHECK) {
            return;
        }
        self.checked = Some(Instant::now());
        let Ok(found) = (unsafe { devices.GetDefaultAudioEndpoint(self.flow, eConsole) }) else {
            self.device = None;
            return;
        };
        let id = identify(&found);
        if self.device.as_ref().map(|device| &device.id) != Some(&id) {
            self.device = None;
            self.device = Device::open(&found, id, self.flow).ok();
        }
    }

    fn pump(&mut self, origin: i64) -> Result<()> {
        let Some(device) = &self.device else {
            return Ok(());
        };
        unsafe {
            while device.capture.GetNextPacketSize()? > 0 {
                let (mut data, mut count, mut flags, mut time) = (std::ptr::null_mut(), 0, 0, 0);
                device.capture.GetBuffer(&mut data, &mut count, &mut flags, None, Some(&mut time))?;
                let end = self.start + self.queue.len() as i64;
                let timed = flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR.0 as u32 == 0;
                let gap = if timed { samples(time as i64 - origin) - end } else { 0 };
                let gap = if self.queue.is_empty() || gap.abs() > SLACK { gap.min(RATE as i64) } else { 0 };
                self.queue.extend(std::iter::repeat_n([0.0; 2], gap.max(0) as usize));
                let skipped = ((-gap).max(0) as usize).min(count as usize);
                let wanted = count as usize - skipped;
                if flags & AUDCLNT_BUFFERFLAGS_SILENT.0 as u32 != 0 || data.is_null() {
                    self.queue.extend(std::iter::repeat_n([0.0; 2], wanted));
                } else {
                    self.queue.extend(std::slice::from_raw_parts(data as *const Frame, count as usize)[skipped..].iter().copied());
                }
                device.capture.ReleaseBuffer(count)?;
            }
        }
        Ok(())
    }

    fn mix(&mut self, mixed: &mut [Frame; BLOCK]) {
        let ready = self.queue.len().min(BLOCK);
        for (sum, frame) in mixed.iter_mut().zip(self.queue.drain(..ready)) {
            sum[0] += frame[0];
            sum[1] += frame[1];
        }
        self.start += BLOCK as i64;
    }
}

fn identify(device: &IMMDevice) -> String {
    unsafe {
        let Ok(id) = device.GetId() else {
            return String::new();
        };
        let text = id.to_string().unwrap_or_default();
        CoTaskMemFree(Some(id.0 as _));
        text
    }
}

impl Device {
    fn open(device: &IMMDevice, id: String, flow: EDataFlow) -> Result<Self> {
        let format = WAVEFORMATEX {
            wFormatTag: 3,
            nChannels: 2,
            nSamplesPerSec: RATE,
            nAvgBytesPerSec: RATE * 8,
            nBlockAlign: 8,
            wBitsPerSample: 32,
            cbSize: 0,
        };
        let loopback = if flow == eRender { AUDCLNT_STREAMFLAGS_LOOPBACK } else { 0 };
        let flags = loopback | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
        unsafe {
            let client: IAudioClient = device.Activate(CLSCTX_ALL, None)?;
            client.Initialize(AUDCLNT_SHAREMODE_SHARED, flags, 5_000_000, 0, &format, None)?;
            let capture = client.GetService()?;
            client.Start()?;
            Ok(Device { id, client, capture })
        }
    }
}

impl Drop for Device {
    fn drop(&mut self) {
        let _ = unsafe { self.client.Stop() };
    }
}

struct Aac(IMFTransform);

impl Aac {
    fn open() -> Result<Self> {
        let output = MFT_REGISTER_TYPE_INFO { guidMajorType: MFMediaType_Audio, guidSubtype: MFAudioFormat_AAC };
        let kind = |codec, bits: u32, rate: u32| -> Result<IMFMediaType> {
            unsafe {
                let kind = MFCreateMediaType()?;
                kind.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
                kind.SetGUID(&MF_MT_SUBTYPE, codec)?;
                kind.SetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE, bits)?;
                kind.SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, RATE)?;
                kind.SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, 2)?;
                kind.SetUINT32(&MF_MT_AUDIO_AVG_BYTES_PER_SECOND, rate)?;
                Ok(kind)
            }
        };
        unsafe {
            let mut found = std::ptr::null_mut();
            let mut count = 0;
            MFTEnumEx(MFT_CATEGORY_AUDIO_ENCODER, MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER, None, Some(&output), &mut found, &mut count)?;
            let encoders: Vec<IMFActivate> = (0..count as usize).filter_map(|index| (*found.add(index)).take()).collect();
            CoTaskMemFree(Some(found as _));
            let encoder = encoders.first().ok_or_else(|| Error::new(Code::NoEncoder, "no sound encoder"))?;
            let transform: IMFTransform = encoder.ActivateObject()?;
            let input = kind(&MFAudioFormat_PCM, 16, RATE * 4)?;
            input.SetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT, 4)?;
            transform.SetInputType(0, &input, 0)?;
            transform.SetOutputType(0, &kind(&MFAudioFormat_AAC, 16, SOUND_BITRATE / 8)?, 0)?;
            transform.ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)?;
            transform.ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)?;
            Ok(Aac(transform))
        }
    }

    fn encode(&self, block: &[Frame; BLOCK], position: i64) -> Result<Vec<Vec<u8>>> {
        let mut encoded = Vec::new();
        unsafe {
            let buffer = MFCreateMemoryBuffer(BLOCK as u32 * 4)?;
            let mut to = std::ptr::null_mut();
            buffer.Lock(&mut to, None, None)?;
            for (index, sample) in block.as_flattened().iter().enumerate() {
                (to as *mut i16).add(index).write((sample.clamp(-1.0, 1.0) * 32767.0) as i16);
            }
            buffer.Unlock()?;
            buffer.SetCurrentLength(BLOCK as u32 * 4)?;
            let sample = MFCreateSample()?;
            sample.AddBuffer(&buffer)?;
            sample.SetSampleTime(position * 10_000_000 / RATE as i64)?;
            self.0.ProcessInput(0, &sample, 0)?;
            loop {
                let sample = MFCreateSample()?;
                sample.AddBuffer(&MFCreateMemoryBuffer(8192)?)?;
                let mut output = [MFT_OUTPUT_DATA_BUFFER { pSample: ManuallyDrop::new(Some(sample)), ..Default::default() }];
                let result = self.0.ProcessOutput(0, &mut output, &mut 0);
                let [output] = output;
                drop(ManuallyDrop::into_inner(output.pEvents));
                let sample = ManuallyDrop::into_inner(output.pSample);
                match result {
                    Err(error) if error.code() == MF_E_TRANSFORM_NEED_MORE_INPUT => return Ok(encoded),
                    result => result?,
                }
                if let Some(sample) = sample {
                    encoded.push(bytes(&sample.ConvertToContiguousBuffer()?)?);
                }
            }
        }
    }
}

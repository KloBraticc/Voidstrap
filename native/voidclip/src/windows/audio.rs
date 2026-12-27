use super::encoder::bytes;
use crate::error::{Code, Error, Result};
use crate::media::{Packet, Track};
use crate::mp4::describe;
use crate::session::Hub;
use std::collections::VecDeque;
use std::mem::{size_of, ManuallyDrop};
use std::ops::Deref;
use std::pin::Pin;
use std::sync::{Arc, Condvar, Mutex};
use std::thread;
use std::time::{Duration, Instant};
use windows::Win32::Media::Audio::*;
use windows::Win32::Media::MediaFoundation::*;
use windows::core::HRESULT;
use windows::Win32::System::Com::StructuredStorage::{PROPVARIANT, PROPVARIANT_0, PROPVARIANT_0_0, PROPVARIANT_0_0_0};
use windows::Win32::System::Com::{BLOB, CoCreateInstance, CoTaskMemFree, CLSCTX_ALL};
use windows::Win32::System::Performance::{QueryPerformanceCounter, QueryPerformanceFrequency};
use windows::Win32::System::Variant::VT_BLOB;
use windows::core::{implement, HSTRING, IUnknown, Interface, Ref};

const BLOCK: usize = 1024;
const RECHECK: Duration = Duration::from_secs(1);

type Frame = [f32; 2];

static ENDPOINTS: Mutex<(Option<String>, Option<String>)> = Mutex::new((None, None));

pub fn set_endpoints(output: Option<String>, microphone: Option<String>) {
    *ENDPOINTS.lock().unwrap_or_else(|poisoned| poisoned.into_inner()) = (output, microphone);
}

#[implement(IActivateAudioInterfaceCompletionHandler)]
struct ActivationHandler(Arc<(Mutex<bool>, Condvar)>);

impl IActivateAudioInterfaceCompletionHandler_Impl for ActivationHandler_Impl {
    fn ActivateCompleted(&self, _operation: Ref<IActivateAudioInterfaceAsyncOperation>) -> windows::core::Result<()> {
        let (lock, wake) = &*self.0;
        *lock.lock().unwrap() = true;
        wake.notify_one();
        Ok(())
    }
}

unsafe fn activate_process_client(process: u32) -> Result<IAudioClient> {
    let mut parameters = AUDIOCLIENT_ACTIVATION_PARAMS {
        ActivationType: AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK,
        Anonymous: AUDIOCLIENT_ACTIVATION_PARAMS_0 {
            ProcessLoopbackParams: AUDIOCLIENT_PROCESS_LOOPBACK_PARAMS {
                TargetProcessId: process,
                ProcessLoopbackMode: PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE,
            },
        },
    };
    let pinned = Pin::new(&mut parameters);
    let property = PROPVARIANT {
        Anonymous: PROPVARIANT_0 {
            Anonymous: ManuallyDrop::new(PROPVARIANT_0_0 {
                vt: VT_BLOB,
                wReserved1: 0,
                wReserved2: 0,
                wReserved3: 0,
                Anonymous: PROPVARIANT_0_0_0 {
                    blob: BLOB { cbSize: size_of::<AUDIOCLIENT_ACTIVATION_PARAMS>() as u32, pBlobData: std::ptr::from_mut(pinned.get_mut()).cast() },
                },
            }),
        },
    };
    let property = ManuallyDrop::new(property);
    let property = Pin::new(property.deref());
    let ready = Arc::new((Mutex::new(false), Condvar::new()));
    let handler: IActivateAudioInterfaceCompletionHandler = ActivationHandler(ready.clone()).into();
    let operation = ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, &IAudioClient::IID, Some(std::ptr::from_ref(property.get_ref())), &handler)?;
    let (lock, wake) = &*ready;
    let mut completed = lock.lock().unwrap();
    while !*completed {
        completed = wake.wait(completed).unwrap();
    }
    drop(completed);
    let mut client: Option<IUnknown> = None;
    let mut status = HRESULT::default();
    operation.GetActivateResult(&mut status, &mut client)?;
    status.ok()?;
    Ok(client.ok_or_else(|| Error::new(Code::NoCapture, "the game audio client was not created"))?.cast()?)
}

#[derive(Clone, Copy)]
pub struct Format {
    pub rate: u32,
    pub channels: u32,
    pub bitrate: u32,
}

#[derive(Clone, Copy)]
pub struct Levels {
    pub output: f32,
    pub microphone: f32,
}

pub fn track(format: Format) -> Track {
    Track {
        video: false,
        timescale: format.rate,
        step: BLOCK as u32,
        width: 0,
        height: 0,
        description: describe::sound(format.rate, format.channels, format.bitrate).into(),
    }
}

pub fn run(hub: &Hub, index: usize, game: bool, microphone: bool, format: Format, process: Option<u32>, levels: Levels) -> Result<()> {
    let encoder = Aac::open(format)?;
    let devices: IMMDeviceEnumerator = unsafe { CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)? };
    let (output_device, microphone_device) = ENDPOINTS.lock().unwrap_or_else(|poisoned| poisoned.into_inner()).clone();
    let mut inputs: Vec<Input> = Vec::new();
    if game && process.is_some() {
        inputs.push(Input::new("game audio", eRender, format.rate, process, None, levels.output));
    } else if game {
        inputs.push(Input::new("desktop audio", eRender, format.rate, None, output_device, levels.output));
    }
    if microphone {
        inputs.push(Input::new("microphone", eCapture, format.rate, None, microphone_device, levels.microphone));
    }
    let mut position = samples(hub.now() * 10, format.rate);
    let mut sent = position;
    let latency = format.rate as i64 * 15 / 100;
    let mut unavailable_since = None;
    let mut unavailable_detail = String::new();
    inputs.iter_mut().for_each(|input| input.start = position);
    while !hub.stopping() {
        thread::sleep(Duration::from_millis(20));
        let origin = counter()? - hub.now() * 10;
        for input in &mut inputs {
            if let Err(error) = input.refresh(&devices) {
                unavailable_detail = format!("{}: {error}", input.name);
            }
            if let Err(error) = input.pump(origin) {
                input.device = None;
                unavailable_detail = format!("{}: {error}", input.name);
            }
        }
        if inputs.iter().any(|input| input.device.is_some()) {
            unavailable_since = None;
        } else {
            let unavailable = unavailable_since.get_or_insert_with(Instant::now);
            if unavailable.elapsed() >= Duration::from_secs(5) {
                let detail = if unavailable_detail.is_empty() {
                    "no requested audio input could be opened".to_owned()
                } else {
                    format!("no requested audio input could be opened: {unavailable_detail}")
                };
                return Err(Error::new(Code::NoCapture, detail));
            }
        }
        while position + BLOCK as i64 + latency <= samples(hub.now() * 10, format.rate) {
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

fn samples(hundred_nanos: i64, rate: u32) -> i64 {
    (hundred_nanos as i128 * rate as i128 / 10_000_000) as i64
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
    name: &'static str,
    flow: EDataFlow,
    rate: u32,
    process: Option<u32>,
    endpoint: Option<String>,
    gain: f32,
    device: Option<Device>,
    checked: Option<Instant>,
    start: i64,
    queue: VecDeque<Frame>,
}

impl Input {
    fn new(name: &'static str, flow: EDataFlow, rate: u32, process: Option<u32>, endpoint: Option<String>, gain: f32) -> Self {
        Input { name, flow, rate, process, endpoint, gain, device: None, checked: None, start: 0, queue: VecDeque::new() }
    }

    fn refresh(&mut self, devices: &IMMDeviceEnumerator) -> Result<()> {
        if self.checked.is_some_and(|checked| checked.elapsed() < RECHECK) {
            return Ok(());
        }
        self.checked = Some(Instant::now());
        if let Some(process) = self.process {
            if self.device.is_none() {
                self.device = Some(
                    Device::process(process, self.rate)
                        .map_err(|error| Error::new(Code::NoCapture, format!("could not open {}: {error}", self.name)))?,
                );
            }
            return Ok(());
        }
        let found = match &self.endpoint {
            Some(id) => unsafe { devices.GetDevice(&HSTRING::from(id)) },
            None => unsafe { devices.GetDefaultAudioEndpoint(self.flow, eConsole) },
        }
        .map_err(|error| Error::new(Code::NoCapture, format!("could not find {} endpoint: {error}", self.name)))?;
        let id = identify(&found);
        if self.device.as_ref().map(|device| &device.id) != Some(&id) {
            self.device = None;
            self.device = Some(
                Device::open(&found, id, self.flow, self.rate)
                    .map_err(|error| Error::new(Code::NoCapture, format!("could not open {}: {error}", self.name)))?,
            );
        }
        Ok(())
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
                let gap = if timed { samples(time as i64 - origin, self.rate) - end } else { 0 };
                let slack = self.rate as i64 / 50;
                let gap = if self.queue.is_empty() || gap.abs() > slack { gap.min(self.rate as i64) } else { 0 };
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
            sum[0] += frame[0] * self.gain;
            sum[1] += frame[1] * self.gain;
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
    fn open(device: &IMMDevice, id: String, flow: EDataFlow, rate: u32) -> Result<Self> {
        let client: IAudioClient = unsafe { device.Activate(CLSCTX_ALL, None)? };
        Self::configure(client, id, flow, rate)
    }

    fn process(process: u32, rate: u32) -> Result<Self> {
        let client = unsafe { activate_process_client(process)? };
        Self::configure(client, String::new(), eRender, rate)
    }

    fn configure(client: IAudioClient, id: String, flow: EDataFlow, rate: u32) -> Result<Self> {
        let format = WAVEFORMATEX {
            wFormatTag: 3,
            nChannels: 2,
            nSamplesPerSec: rate,
            nAvgBytesPerSec: rate * 8,
            nBlockAlign: 8,
            wBitsPerSample: 32,
            cbSize: 0,
        };
        let loopback = if flow == eRender { AUDCLNT_STREAMFLAGS_LOOPBACK } else { 0 };
        let flags = loopback | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
        unsafe {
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

#[cfg(test)]
pub(super) fn process_loopback_opens(process: u32, rate: u32) -> bool {
    Device::process(process, rate).is_ok()
}

struct Aac {
    transform: IMFTransform,
    format: Format,
}

impl Aac {
    fn open(format: Format) -> Result<Self> {
        let output = MFT_REGISTER_TYPE_INFO { guidMajorType: MFMediaType_Audio, guidSubtype: MFAudioFormat_AAC };
        let kind = |codec, bits: u32, rate: u32| -> Result<IMFMediaType> {
            unsafe {
                let kind = MFCreateMediaType()?;
                kind.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Audio)?;
                kind.SetGUID(&MF_MT_SUBTYPE, codec)?;
                kind.SetUINT32(&MF_MT_AUDIO_BITS_PER_SAMPLE, bits)?;
                kind.SetUINT32(&MF_MT_AUDIO_SAMPLES_PER_SECOND, format.rate)?;
                kind.SetUINT32(&MF_MT_AUDIO_NUM_CHANNELS, format.channels)?;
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
            let input = kind(&MFAudioFormat_PCM, 16, format.rate * format.channels * 2)?;
            input.SetUINT32(&MF_MT_AUDIO_BLOCK_ALIGNMENT, format.channels * 2)?;
            transform.SetInputType(0, &input, 0)?;
            transform.SetOutputType(0, &kind(&MFAudioFormat_AAC, 16, format.bitrate / 8)?, 0)?;
            transform.ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)?;
            transform.ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)?;
            Ok(Aac { transform, format })
        }
    }

    fn encode(&self, block: &[Frame; BLOCK], position: i64) -> Result<Vec<Vec<u8>>> {
        let mut encoded = Vec::new();
        unsafe {
            let buffer = MFCreateMemoryBuffer(BLOCK as u32 * self.format.channels * 2)?;
            let mut to = std::ptr::null_mut();
            buffer.Lock(&mut to, None, None)?;
            let samples = to as *mut i16;
            if self.format.channels == 1 {
                for (index, sample) in block.iter().enumerate() {
                    samples.add(index).write((((sample[0] + sample[1]) * 0.5).clamp(-1.0, 1.0) * 32767.0) as i16);
                }
            } else {
                for (index, sample) in block.as_flattened().iter().enumerate() {
                    samples.add(index).write((sample.clamp(-1.0, 1.0) * 32767.0) as i16);
                }
            }
            buffer.Unlock()?;
            buffer.SetCurrentLength(BLOCK as u32 * self.format.channels * 2)?;
            let sample = MFCreateSample()?;
            sample.AddBuffer(&buffer)?;
            sample.SetSampleTime(position * 10_000_000 / self.format.rate as i64)?;
            sample.SetSampleDuration(BLOCK as i64 * 10_000_000 / self.format.rate as i64)?;
            self.transform.ProcessInput(0, &sample, 0)?;
            loop {
                let sample = MFCreateSample()?;
                sample.AddBuffer(&MFCreateMemoryBuffer(32_768)?)?;
                let mut output = [MFT_OUTPUT_DATA_BUFFER { pSample: ManuallyDrop::new(Some(sample)), ..Default::default() }];
                let result = self.transform.ProcessOutput(0, &mut output, &mut 0);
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

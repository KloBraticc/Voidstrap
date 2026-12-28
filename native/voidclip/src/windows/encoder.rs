use super::convert::Converter;
use super::screen::{surface, Gpu, Picture};
use crate::error::{Code, Error, Result};
use crate::media::{largest_rate, Size, QUALITY};
use std::mem::ManuallyDrop;
use std::thread;
use std::time::{Duration, Instant};
use windows::core::{Interface, GUID, PWSTR};
use windows::Win32::Graphics::Direct3D11::*;
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_NV12;
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::CoTaskMemFree;
use windows::Win32::System::Variant::VARIANT;

pub const SECOND: i64 = 10_000_000;
const KEY_SECONDS: u32 = 1;
const DRAIN: Duration = Duration::from_secs(1);
const WORST: u32 = 48;

#[derive(Clone, Copy)]
pub struct Format {
    pub size: Size,
    pub fps: u32,
    pub quality: usize,
    pub hevc: bool,
    pub software: bool,
}

pub struct Candidate {
    pub activate: IMFActivate,
    pub hevc: bool,
    pub software: bool,
}

pub struct Encoded {
    pub data: Vec<u8>,
    pub key: bool,
    pub shown: i64,
    pub decoded: i64,
}

enum Input {
    Card(IMFVideoSampleAllocatorEx),
    Memory(ID3D11Texture2D, ID3D11Texture2D),
}

pub struct Encoder {
    pub name: String,
    pub format: Format,
    transform: IMFTransform,
    codec: ICodecAPI,
    events: Option<IMFMediaEventGenerator>,
    converter: Converter,
    input: Input,
    output: MFT_OUTPUT_STREAM_INFO,
    wanted: u32,
    governor: Governor,
    activate: IMFActivate,
    gpu: Gpu,
}

struct Governor {
    base: u32,
    current: u32,
    limit: f64,
    since: Instant,
    bytes: usize,
}

impl Governor {
    fn measure(&mut self, bytes: usize) -> Option<u32> {
        self.bytes += bytes;
        let elapsed = self.since.elapsed().as_secs_f64();
        if elapsed < 1.0 {
            return None;
        }
        let excess = 6.0 * (self.bytes as f64 * 8.0 / elapsed / self.limit).log2();
        let level = (self.current as f64 + excess.ceil().max(-1.0)).clamp(self.base as f64, WORST as f64) as u32;
        self.since = Instant::now();
        self.bytes = 0;
        let changed = level != self.current;
        self.current = level;
        changed.then_some(level)
    }
}

pub fn candidates(gpu: &Gpu, hevc: bool) -> Vec<Candidate> {
    let vendor = format!("VEN_{:04X}", gpu.vendor);
    let ours = |activate: &IMFActivate| text(activate, &MFT_ENUM_HARDWARE_VENDOR_ID_Attribute).is_none_or(|found| found.eq_ignore_ascii_case(&vendor));
    let hardware = |hevc| {
        let codec = if hevc { MFVideoFormat_HEVC } else { MFVideoFormat_H264 };
        list(codec, MFT_ENUM_FLAG_HARDWARE).into_iter().filter(ours).map(move |activate| Candidate { activate, hevc, software: false })
    };
    let mut found: Vec<Candidate> = hevc.then(|| hardware(true)).into_iter().flatten().chain(hardware(false)).collect();
    let software = list(MFVideoFormat_H264, MFT_ENUM_FLAG_SYNCMFT);
    found.extend(software.into_iter().map(|activate| Candidate { activate, hevc: false, software: true }));
    found
}

fn list(codec: GUID, kind: MFT_ENUM_FLAG) -> Vec<IMFActivate> {
    let output = MFT_REGISTER_TYPE_INFO { guidMajorType: MFMediaType_Video, guidSubtype: codec };
    let mut found = std::ptr::null_mut();
    let mut count = 0;
    unsafe {
        if MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, kind | MFT_ENUM_FLAG_SORTANDFILTER, None, Some(&output), &mut found, &mut count).is_err() {
            return Vec::new();
        }
        let encoders = (0..count as usize).filter_map(|index| (*found.add(index)).take()).collect();
        CoTaskMemFree(Some(found as _));
        encoders
    }
}

fn text(activate: &IMFActivate, key: &GUID) -> Option<String> {
    let mut value = PWSTR::null();
    let mut length = 0;
    unsafe {
        activate.GetAllocatedString(key, &mut value, &mut length).ok()?;
        let text = value.to_string().ok();
        CoTaskMemFree(Some(value.0 as _));
        text
    }
}

fn pair(high: u32, low: u32) -> u64 {
    (high as u64) << 32 | low as u64
}

pub fn video_type(codec: &GUID, format: &Format) -> Result<IMFMediaType> {
    unsafe {
        let kind = MFCreateMediaType()?;
        kind.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?;
        kind.SetGUID(&MF_MT_SUBTYPE, codec)?;
        kind.SetUINT64(&MF_MT_FRAME_SIZE, pair(format.size.0, format.size.1))?;
        kind.SetUINT64(&MF_MT_FRAME_RATE, pair(format.fps, 1))?;
        kind.SetUINT64(&MF_MT_PIXEL_ASPECT_RATIO, pair(1, 1))?;
        kind.SetUINT32(&MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive.0 as u32)?;
        kind.SetUINT32(&MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709.0 as u32)?;
        kind.SetUINT32(&MF_MT_TRANSFER_FUNCTION, MFVideoTransFunc_709.0 as u32)?;
        kind.SetUINT32(&MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709.0 as u32)?;
        kind.SetUINT32(&MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235.0 as u32)?;
        Ok(kind)
    }
}

impl Encoder {
    pub fn start(activate: IMFActivate, gpu: &Gpu, format: Format) -> Result<Self> {
        let started = unsafe { Self::build(&activate, gpu, format) };
        if started.is_err() {
            let _ = unsafe { activate.ShutdownObject() };
        }
        started
    }

    unsafe fn build(activate: &IMFActivate, gpu: &Gpu, format: Format) -> Result<Self> {
        let transform: IMFTransform = activate.ActivateObject()?;
        let attributes = transform.GetAttributes()?;
        let events = if attributes.GetUINT32(&MF_TRANSFORM_ASYNC).unwrap_or(0) != 0 {
            attributes.SetUINT32(&MF_TRANSFORM_ASYNC_UNLOCK, 1)?;
            Some(transform.cast::<IMFMediaEventGenerator>()?)
        } else {
            None
        };
        let converter = Converter::new(gpu, format.size)?;
        let input = if events.is_some() {
            let mut token = 0;
            let mut manager = None;
            MFCreateDXGIDeviceManager(&mut token, &mut manager)?;
            let manager = manager.ok_or_else(|| Error::new(Code::NoEncoder, "no device manager"))?;
            manager.ResetDevice(&gpu.device, token)?;
            transform.ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, manager.as_raw() as usize)?;
            Input::Card(pool(&manager, &format)?)
        } else {
            let staging = D3D11_TEXTURE2D_DESC { Usage: D3D11_USAGE_STAGING, CPUAccessFlags: D3D11_CPU_ACCESS_READ.0 as u32, ..surface(format.size.0, format.size.1, DXGI_FORMAT_NV12, D3D11_BIND_FLAG(0)) };
            Input::Memory(converter.target()?, gpu.texture(&staging)?)
        };
        let limit = largest_rate(format.quality, format.size, format.fps);
        let codec: ICodecAPI = transform.cast()?;
        let set = |key: &GUID, value: VARIANT| codec.IsSupported(key).and_then(|_| codec.SetValue(key, &value)).is_ok();
        let base = QUALITY[format.quality] + if format.software { 2 } else { 0 };
        let steady = set(&CODECAPI_AVEncCommonRateControlMode, VARIANT::from(eAVEncCommonRateControlMode_Quality.0 as u32)) && level(&codec, base);
        if !steady {
            let _ = set(&CODECAPI_AVEncCommonRateControlMode, VARIANT::from(eAVEncCommonRateControlMode_PeakConstrainedVBR.0 as u32));
            set(&CODECAPI_AVEncCommonMeanBitRate, VARIANT::from((limit * 0.6) as u32));
            set(&CODECAPI_AVEncCommonMaxBitRate, VARIANT::from(limit as u32));
        }
        set(&CODECAPI_AVEncMPVGOPSize, VARIANT::from(format.fps * KEY_SECONDS));
        let kind = video_type(if format.hevc { &MFVideoFormat_HEVC } else { &MFVideoFormat_H264 }, &format)?;
        kind.SetUINT32(&MF_MT_AVG_BITRATE, if steady { limit } else { limit * 0.6 } as u32)?;
        kind.SetUINT32(&MF_MT_MPEG2_PROFILE, if format.hevc { eAVEncH265VProfile_Main_420_8.0 } else { eAVEncH264VProfile_High.0 } as u32)?;
        transform.SetOutputType(0, &kind, 0)?;
        transform.SetInputType(0, &video_type(&MFVideoFormat_NV12, &format)?, 0)?;
        let output = transform.GetOutputStreamInfo(0)?;
        transform.ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0)?;
        transform.ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0)?;
        Ok(Encoder {
            name: text(activate, &MFT_FRIENDLY_NAME_Attribute).unwrap_or_default(),
            format,
            gpu: gpu.clone(),
            activate: activate.clone(),
            transform,
            codec,
            wanted: events.is_none() as u32,
            events,
            converter,
            input,
            output,
            governor: Governor { base, current: base, limit: if steady { limit } else { f64::MAX }, since: Instant::now(), bytes: 0 },
        })
    }

    pub fn feed(&mut self, picture: &Picture, time: i64, key: bool) -> Result<bool> {
        unsafe {
            let sample = match &self.input {
                Input::Card(pool) => {
                    let sample = match pool.AllocateSample() {
                        Err(error) if error.code() == MF_E_SAMPLEALLOCATOR_EMPTY => return Ok(false),
                        sample => sample?,
                    };
                    let buffer = sample.GetBufferByIndex(0)?;
                    let place: IMFDXGIBuffer = buffer.cast()?;
                    let mut texture = std::ptr::null_mut();
                    place.GetResource(&ID3D11Texture2D::IID, &mut texture)?;
                    let texture = ID3D11Texture2D::from_raw(texture);
                    self.converter.draw(picture, &texture, place.GetSubresourceIndex()?)?;
                    buffer.SetCurrentLength(buffer.cast::<IMF2DBuffer>()?.GetContiguousLength()?)?;
                    sample
                }
                Input::Memory(target, staging) => {
                    self.converter.draw(picture, target, 0)?;
                    let sample = MFCreateSample()?;
                    sample.AddBuffer(&self.download(target, staging)?)?;
                    sample
                }
            };
            sample.SetSampleTime(time)?;
            sample.SetSampleDuration(SECOND / self.format.fps as i64)?;
            if key {
                let _ = self.codec.SetValue(&CODECAPI_AVEncVideoForceKeyFrame, &VARIANT::from(1u32));
            }
            self.transform.ProcessInput(0, &sample, 0)?;
        }
        if self.events.is_some() {
            self.wanted -= 1;
        }
        Ok(true)
    }

    unsafe fn download(&self, target: &ID3D11Texture2D, staging: &ID3D11Texture2D) -> Result<IMFMediaBuffer> {
        let (width, height) = (self.format.size.0 as usize, self.format.size.1 as usize);
        let length = width * height * 3 / 2;
        let buffer = MFCreateMemoryBuffer(length as u32)?;
        let mut to = std::ptr::null_mut();
        buffer.Lock(&mut to, None, None)?;
        self.gpu.context.CopyResource(staging, target);
        let mut from = D3D11_MAPPED_SUBRESOURCE::default();
        self.gpu.context.Map(staging, 0, D3D11_MAP_READ, 0, Some(&mut from))?;
        for row in 0..height * 3 / 2 {
            std::ptr::copy_nonoverlapping((from.pData as *const u8).add(row * from.RowPitch as usize), to.add(row * width), width);
        }
        self.gpu.context.Unmap(staging, 0);
        buffer.Unlock()?;
        buffer.SetCurrentLength(length as u32)?;
        Ok(buffer)
    }

    pub fn ready(&self) -> bool {
        self.wanted > 0
    }

    pub fn poll(&mut self) -> Result<Vec<Encoded>> {
        let mut done = Vec::new();
        match self.events.clone() {
            Some(events) => unsafe {
                loop {
                    let event = match events.GetEvent(MF_EVENT_FLAG_NO_WAIT) {
                        Err(error) if error.code() == MF_E_NO_EVENTS_AVAILABLE => break,
                        event => event?,
                    };
                    let kind = MF_EVENT_TYPE(event.GetType()? as i32);
                    if kind == METransformNeedInput {
                        self.wanted += 1;
                    } else if kind == METransformHaveOutput {
                        done.extend(self.take()?);
                    } else if kind == MEError {
                        event.GetStatus()?.ok()?;
                    }
                }
            },
            None => {
                while let Some(encoded) = unsafe { self.take()? } {
                    done.push(encoded);
                }
            }
        }
        if let Some(quality) = self.governor.measure(done.iter().map(|encoded| encoded.data.len()).sum()) {
            level(&self.codec, quality);
        }
        Ok(done)
    }

    unsafe fn take(&mut self) -> Result<Option<Encoded>> {
        let provides = (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES.0 | MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES.0) as u32;
        let own = if self.output.dwFlags & provides == 0 {
            let sample = MFCreateSample()?;
            sample.AddBuffer(&MFCreateMemoryBuffer(self.output.cbSize.max(self.format.size.0 * self.format.size.1 * 3 / 2))?)?;
            Some(sample)
        } else {
            None
        };
        let mut output = [MFT_OUTPUT_DATA_BUFFER { pSample: ManuallyDrop::new(own), ..Default::default() }];
        let result = self.transform.ProcessOutput(0, &mut output, &mut 0);
        let [output] = output;
        drop(ManuallyDrop::into_inner(output.pEvents));
        let sample = ManuallyDrop::into_inner(output.pSample);
        match result {
            Ok(()) => {}
            Err(error) if error.code() == MF_E_TRANSFORM_NEED_MORE_INPUT => return Ok(None),
            Err(error) if error.code() == MF_E_TRANSFORM_STREAM_CHANGE => {
                self.transform.SetOutputType(0, &self.transform.GetOutputAvailableType(0, 0)?, 0)?;
                return Ok(None);
            }
            Err(error) => return Err(error.into()),
        }
        let Some(sample) = sample else {
            return Ok(None);
        };
        let shown = sample.GetSampleTime()?;
        let decoded = sample.GetUINT64(&MFSampleExtension_DecodeTimestamp).map_or(shown, |time| time as i64);
        let key = sample.GetUINT32(&MFSampleExtension_CleanPoint).unwrap_or(0) != 0;
        let data = bytes(&sample.ConvertToContiguousBuffer()?)?;
        Ok(Some(Encoded { data, key, shown, decoded }))
    }

    pub fn setup(&self) -> Vec<u8> {
        unsafe {
            let blob = || -> windows::core::Result<Vec<u8>> {
                let kind = self.transform.GetOutputCurrentType(0)?;
                let mut blob = vec![0; kind.GetBlobSize(&MF_MT_MPEG_SEQUENCE_HEADER)? as usize];
                kind.GetBlob(&MF_MT_MPEG_SEQUENCE_HEADER, &mut blob, None)?;
                Ok(blob)
            };
            blob().unwrap_or_default()
        }
    }
}

impl Encoder {
    unsafe fn drain(&mut self) {
        let _ = self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, 0);
        if self.transform.ProcessMessage(MFT_MESSAGE_COMMAND_DRAIN, 0).is_err() {
            return;
        }
        let Some(events) = self.events.clone() else {
            while let Ok(Some(_)) = self.take() {}
            return;
        };
        let end = Instant::now() + DRAIN;
        while Instant::now() < end {
            let event = match events.GetEvent(MF_EVENT_FLAG_NO_WAIT) {
                Err(error) if error.code() == MF_E_NO_EVENTS_AVAILABLE => {
                    thread::sleep(Duration::from_millis(1));
                    continue;
                }
                Err(_) => return,
                Ok(event) => event,
            };
            let kind = event.GetType().map_or(MEError, |kind| MF_EVENT_TYPE(kind as i32));
            if kind == METransformHaveOutput {
                let _ = self.take();
            } else if kind == METransformDrainComplete || kind == MEError {
                return;
            }
        }
    }
}

impl Drop for Encoder {
    fn drop(&mut self) {
        unsafe {
            self.drain();
            let _ = self.transform.ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
            let _ = self.activate.ShutdownObject();
        }
    }
}

fn level(codec: &ICodecAPI, quality: u32) -> bool {
    let set = |key: &GUID, value: VARIANT| unsafe { codec.IsSupported(key).and_then(|_| codec.SetValue(key, &value)) }.is_ok();
    let all = quality as u64;
    let exact = set(&CODECAPI_AVEncVideoEncodeQP, VARIANT::from(all));
    set(&CODECAPI_AVEncVideoEncodeFrameTypeQP, VARIANT::from(all | all << 16 | all << 32));
    exact || set(&CODECAPI_AVEncCommonQuality, VARIANT::from((100 - quality * 100 / 60).clamp(1, 100)))
}

pub fn bytes(buffer: &IMFMediaBuffer) -> Result<Vec<u8>> {
    let mut start = std::ptr::null_mut();
    let mut length = 0;
    unsafe {
        buffer.Lock(&mut start, None, Some(&mut length))?;
        let data = std::slice::from_raw_parts(start, length as usize).to_vec();
        buffer.Unlock()?;
        Ok(data)
    }
}

unsafe fn pool(manager: &IMFDXGIDeviceManager, format: &Format) -> Result<IMFVideoSampleAllocatorEx> {
    let mut created = Err(Error::new(Code::NoEncoder, "no sample pool"));
    for bind in [D3D11_BIND_RENDER_TARGET | D3D11_BIND_VIDEO_ENCODER, D3D11_BIND_RENDER_TARGET] {
        let mut raw = std::ptr::null_mut();
        MFCreateVideoSampleAllocatorEx(&IMFVideoSampleAllocatorEx::IID, &mut raw)?;
        let pool = IMFVideoSampleAllocatorEx::from_raw(raw);
        pool.SetDirectXManager(manager)?;
        let mut attributes = None;
        MFCreateAttributes(&mut attributes, 3)?;
        if let Some(attributes) = &attributes {
            attributes.SetUINT32(&MF_SA_BUFFERS_PER_SAMPLE, 1)?;
            attributes.SetUINT32(&MF_SA_D3D11_USAGE, D3D11_USAGE_DEFAULT.0 as u32)?;
            attributes.SetUINT32(&MF_SA_D3D11_BINDFLAGS, bind.0 as u32)?;
        }
        created = pool.InitializeSampleAllocatorEx(4, 24, attributes.as_ref(), &video_type(&MFVideoFormat_NV12, format)?).map(|_| pool).map_err(Error::from);
        if created.is_ok() {
            break;
        }
    }
    created
}

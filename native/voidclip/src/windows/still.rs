use super::encoder::{bytes, SECOND};
use super::Media;
use crate::error::{Code, Coded, Error, Result};
use crate::mp4;
use std::path::Path;
use windows::core::{GUID, HSTRING};
use windows::Win32::Foundation::GENERIC_WRITE;
use windows::Win32::Graphics::Imaging::*;
use windows::Win32::Media::MediaFoundation::*;
use windows::Win32::System::Com::StructuredStorage::PROPVARIANT;
use windows::Win32::System::Com::{CoCreateInstance, CLSCTX_ALL};

type Size = (usize, usize);

pub fn still(input: &Path, output: &Path, time_ms: i64, width: u32) -> Result<()> {
    let hidden = mp4::read(input).map_or(0, |movie| movie.lead());
    let _media = Media::start()?;
    let video = MF_SOURCE_READER_FIRST_VIDEO_STREAM.0 as u32;
    unsafe {
        let reader = MFCreateSourceReaderFromURL(&HSTRING::from(input), None).code(Code::BadFile)?;
        let size = |kind: IMFMediaType| kind.GetUINT64(&MF_MT_FRAME_SIZE).map(|size| ((size >> 32) as usize, size as u32 as usize));
        let shown = size(reader.GetNativeMediaType(video, 0).code(Code::BadFile)?)?;
        let kind = MFCreateMediaType()?;
        kind.SetGUID(&MF_MT_MAJOR_TYPE, &MFMediaType_Video)?;
        kind.SetGUID(&MF_MT_SUBTYPE, &MFVideoFormat_NV12)?;
        reader.SetCurrentMediaType(video, None, &kind).code(Code::BadFile)?;
        let wanted = (time_ms.max(0) * 1000 + hidden) * (SECOND / 1_000_000);
        let length = reader.GetPresentationAttribute(MF_SOURCE_READER_MEDIASOURCE.0 as u32, &MF_PD_DURATION).code(Code::BadFile)?;
        let start = wanted.min(i64::try_from(&length)?);
        if start > 0 {
            reader.SetCurrentPosition(&GUID::zeroed(), &PROPVARIANT::from(start))?;
        }
        let mut frame = None;
        loop {
            let (mut flags, mut time, mut sample) = (0, 0, None);
            reader.ReadSample(video, 0, None, Some(&mut flags), Some(&mut time), Some(&mut sample)).code(Code::BadFile)?;
            frame = sample.or(frame);
            if flags & MF_SOURCE_READERF_ENDOFSTREAM.0 as u32 != 0 || frame.is_some() && time + SECOND / 120 >= wanted {
                break;
            }
        }
        let frame = frame.ok_or_else(|| Error::new(Code::BadFile, "no picture found"))?;
        let stored = size(reader.GetCurrentMediaType(video)?)?;
        let pixels = bytes(&frame.ConvertToContiguousBuffer()?)?;
        let width = (width as usize).clamp(2, shown.0.max(2)) & !1;
        let target = (width, (width * shown.1 / shown.0.max(1)).max(2) & !1);
        let small = shrink(&pixels, stored, shown, target).ok_or_else(|| Error::new(Code::BadFile, "unexpected picture size"))?;
        save(output, &small, target)
    }
}

fn shrink(pixels: &[u8], stored: Size, shown: Size, target: Size) -> Option<Vec<u8>> {
    let (luma, chroma) = pixels.split_at_checked(stored.0 * stored.1)?;
    if shown.0 > stored.0 || shown.1 > stored.1 || chroma.len() < stored.0 * stored.1 / 2 {
        return None;
    }
    let average = |plane: &[u8], step: usize, offset: usize, columns: (usize, usize), rows: (usize, usize)| {
        let (mut sum, mut count) = (0, 0);
        for row in rows.0..rows.1.max(rows.0 + 1) {
            for column in columns.0..columns.1.max(columns.0 + 1) {
                sum += plane[row * stored.0 + column * step + offset] as u32;
                count += 1;
            }
        }
        sum as f32 / count as f32
    };
    let mut small = Vec::with_capacity(target.0 * target.1 * 3);
    for y in 0..target.1 {
        for x in 0..target.0 {
            let columns = (x * shown.0 / target.0, (x + 1) * shown.0 / target.0);
            let rows = (y * shown.1 / target.1, (y + 1) * shown.1 / target.1);
            let halves = ((columns.0 / 2, columns.1 / 2), (rows.0 / 2, rows.1 / 2));
            let light = 1.1644 * (average(luma, 1, 0, columns, rows) - 16.0);
            let blue = average(chroma, 2, 0, halves.0, halves.1) - 128.0;
            let red = average(chroma, 2, 1, halves.0, halves.1) - 128.0;
            small.extend([light + 2.1124 * blue, light - 0.2132 * blue - 0.5329 * red, light + 1.7927 * red].map(|value| value.round() as u8));
        }
    }
    Some(small)
}

unsafe fn save(output: &Path, pixels: &[u8], size: Size) -> Result<()> {
    let factory: IWICImagingFactory = CoCreateInstance(&CLSID_WICImagingFactory, None, CLSCTX_ALL)?;
    let (width, height) = (size.0 as u32, size.1 as u32);
    let bitmap = factory.CreateBitmapFromMemory(width, height, &GUID_WICPixelFormat24bppBGR, width * 3, pixels)?;
    let stream = factory.CreateStream()?;
    stream.InitializeFromFilename(&HSTRING::from(output), GENERIC_WRITE.0).code(Code::Write)?;
    let encoder = factory.CreateEncoder(&GUID_ContainerFormatJpeg, std::ptr::null())?;
    encoder.Initialize(&stream, WICBitmapEncoderNoCache)?;
    let (mut target, mut options) = (None, None);
    encoder.CreateNewFrame(&mut target, &mut options)?;
    let target: IWICBitmapFrameEncode = target.ok_or_else(|| Error::new(Code::Write, "no picture encoder"))?;
    target.Initialize(options.as_ref())?;
    target.WriteSource(&bitmap, std::ptr::null())?;
    target.Commit().code(Code::Write)?;
    encoder.Commit().code(Code::Write)
}

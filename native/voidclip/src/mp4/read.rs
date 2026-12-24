use super::{recording, select, write, Chunk, Sample, Table};
use crate::error::{Code, Coded, Error, Result};
use crate::media::Track;
use std::fs::{File, OpenOptions, TryLockError};
use std::io::{Read, Seek, SeekFrom};
use std::ops::Range;
use std::path::Path;

const LARGEST_HEADER: u64 = 256 << 20;

pub struct Movie {
    pub window: Range<i64>,
    tables: Vec<Table>,
    offsets: Vec<Vec<u64>>,
    unfinished: Option<Range<u64>>,
    file: File,
}

impl Movie {
    pub fn repair(self, path: &Path) -> Result<()> {
        let Some(body) = self.unfinished else {
            return Ok(());
        };
        let mut file = OpenOptions::new().read(true).write(true).open(path)?;
        file.set_len(body.end)?;
        recording::seal(&mut file, &self.tables, body)
    }

    #[cfg(windows)]
    pub fn lead(&self) -> i64 {
        self.tables.iter().find(|table| table.track.video).map_or(0, |table| self.window.start - table.shown_at(0)).max(0)
    }

    pub fn cut(self, path: &Path, window: Range<i64>) -> Result<()> {
        let window = self.window.start + window.start.max(0)..(self.window.start + window.end).min(self.window.end);
        let mut parts = Vec::new();
        let mut places = Vec::new();
        for ((table, offsets), picked) in self.tables.iter().zip(&self.offsets).zip(select(&self.tables, &window)) {
            let samples = table.samples[picked.clone()].to_vec();
            places.push(samples.iter().zip(&offsets[picked]).map(|(sample, at)| *at..at + sample.size as u64).collect::<Vec<_>>());
            parts.push(Table { samples, ..Table::new(table.track.clone()) });
        }
        let mut file = self.file;
        let mut buffer = Vec::new();
        write(path, parts, window, move |track, range, out| {
            let mut places = places[track][range].iter().peekable();
            while let Some(place) = places.next() {
                let mut end = place.end;
                while let Some(next) = places.next_if(|next| next.start == end) {
                    end = next.end;
                }
                buffer.resize((end - place.start) as usize, 0);
                file.seek(SeekFrom::Start(place.start))?;
                file.read_exact(&mut buffer).code(Code::BadFile)?;
                out.write_all(&buffer)?;
            }
            Ok(())
        })
    }
}

pub fn read(path: &Path) -> Result<Movie> {
    let mut file = File::open(path).code(Code::BadFile)?;
    if let Err(TryLockError::WouldBlock) = file.try_lock_shared() {
        return Err(Error::new(Code::Busy, "still being recorded"));
    }
    let _ = file.unlock();
    let length = file.metadata()?.len();
    let mut at = 0;
    let mut end = 0;
    let mut head = None;
    let mut fragment = None;
    let mut sources = Vec::new();
    let mut shown = 0;
    while let Some((kind, header, size)) = atom(&mut file, at, length)? {
        let mut body = || -> Result<Vec<u8>> {
            if size > LARGEST_HEADER {
                return Err(broken("oversized header"));
            }
            let mut body = vec![0; (size - header) as usize];
            file.read_exact(&mut body).code(Code::BadFile)?;
            Ok(body)
        };
        match &kind {
            b"moov" => {
                let body = body()?;
                (sources, shown) = tracks(&body, length).ok_or_else(|| broken("bad movie header"))?;
                head = find(&body, &[b"mvex"]).map(|_| at);
                end = at + size;
            }
            b"moof" => fragment = Some((at, body()?)),
            b"mdat" => {
                if let Some((start, body)) = fragment.take() {
                    append(&body, start, &mut sources).ok_or_else(|| broken("bad fragment"))?;
                    end = at + size;
                }
            }
            _ => {}
        }
        at += size;
    }
    let tables: Vec<Table> = sources.into_iter().map(|source| source.table).filter(|table| !table.samples.is_empty()).collect();
    let offsets: Vec<Vec<u64>> = tables.iter().map(Table::offsets).collect();
    let fits = |(table, offsets): (&Table, &Vec<u64>)| {
        table.samples.len() == offsets.len() && table.samples.iter().zip(offsets).all(|(sample, at)| at + sample.size as u64 <= length)
    };
    if tables.is_empty() || !tables.iter().zip(&offsets).all(fits) {
        return Err(broken("media is missing"));
    }
    let window = if head.is_some() || shown == 0 { recording::window(&tables) } else { 0..shown };
    Ok(Movie { window, tables, offsets, unfinished: head.map(|head| head..end), file })
}

fn broken(detail: &str) -> Error {
    Error::new(Code::BadFile, detail)
}

fn atom(file: &mut File, at: u64, length: u64) -> Result<Option<([u8; 4], u64, u64)>> {
    if at + 8 > length {
        return Ok(None);
    }
    let mut header = [0; 16];
    file.seek(SeekFrom::Start(at))?;
    file.read_exact(&mut header[..8]).code(Code::BadFile)?;
    let kind = [header[4], header[5], header[6], header[7]];
    let short = u32::from_be_bytes([header[0], header[1], header[2], header[3]]) as u64;
    let (used, size) = match short {
        0 => (8, length - at),
        1 => {
            if file.read_exact(&mut header[8..]).is_err() {
                return Ok(None);
            }
            (16, header[8..].iter().fold(0, |value, byte| value << 8 | *byte as u64))
        }
        _ => (8, short),
    };
    let complete = size >= used && at.checked_add(size).is_some_and(|end| end <= length);
    Ok(complete.then_some((kind, used, size)))
}

struct Bytes<'a>(&'a [u8]);

impl<'a> Bytes<'a> {
    fn take(&mut self, count: usize) -> Option<&'a [u8]> {
        let (taken, rest) = self.0.split_at_checked(count)?;
        self.0 = rest;
        Some(taken)
    }

    fn u32(&mut self) -> Option<u32> {
        self.take(4)?.try_into().ok().map(u32::from_be_bytes)
    }

    fn u64(&mut self) -> Option<u64> {
        self.take(8)?.try_into().ok().map(u64::from_be_bytes)
    }

    fn sized(&mut self, wide: bool) -> Option<u64> {
        if wide { self.u64() } else { self.u32().map(u64::from) }
    }

    fn table<const N: usize>(&mut self) -> Option<Vec<[u32; N]>> {
        let count = self.u32()? as usize;
        let rows = self.take(count.checked_mul(N * 4)?)?.chunks_exact(N * 4);
        Some(rows.map(|row| std::array::from_fn(|i| u32::from_be_bytes([row[i * 4], row[i * 4 + 1], row[i * 4 + 2], row[i * 4 + 3]]))).collect())
    }
}

pub fn atoms(mut data: &[u8]) -> impl Iterator<Item = (&[u8], &[u8], &[u8])> {
    std::iter::from_fn(move || {
        let size = Bytes(data).u32()? as usize;
        let (whole, rest) = data.split_at_checked(size)?;
        data = rest;
        Some((whole.get(4..8)?, &whole[8..], whole))
    })
}

fn find<'a>(data: &'a [u8], path: &[&[u8; 4]]) -> Option<&'a [u8]> {
    path.iter().try_fold(data, |data, kind| atoms(data).find(|atom| atom.0 == *kind).map(|atom| atom.1))
}

fn full<'a>(data: &'a [u8], path: &[&[u8; 4]]) -> Option<(u8, u32, Bytes<'a>)> {
    let mut body = Bytes(find(data, path)?);
    let head = body.u32()?;
    Some(((head >> 24) as u8, head & 0xff_ffff, body))
}

struct Source {
    id: u32,
    shift: i64,
    defaults: [u32; 3],
    table: Table,
}

fn tracks(moov: &[u8], length: u64) -> Option<(Vec<Source>, i64)> {
    let (version, _, mut header) = full(moov, &[b"mvhd"])?;
    header.take(if version == 1 { 16 } else { 8 })?;
    let scale = header.u32()?.max(1);
    let shown = header.sized(version == 1)? as i128 * 1_000_000 / scale as i128;
    let mut sources = Vec::new();
    for (_, trak, _) in atoms(moov).filter(|atom| atom.0 == b"trak") {
        if let Some(source) = source(trak, scale, length)? {
            sources.push(source);
        }
    }
    for (_, body, _) in atoms(find(moov, &[b"mvex"]).unwrap_or(&[])).filter(|atom| atom.0 == b"trex") {
        let mut body = Bytes(body.get(4..)?);
        let id = body.u32()?;
        body.u32()?;
        let defaults = [body.u32()?, body.u32()?, body.u32()?];
        for source in sources.iter_mut().filter(|source| source.id == id) {
            source.defaults = defaults;
            source.table.track.step = source.table.track.step.max(defaults[0]).max(1);
        }
    }
    Some((sources, shown.clamp(0, i64::MAX as i128) as i64))
}

fn source(trak: &[u8], scale: u32, length: u64) -> Option<Option<Source>> {
    let video = match find(trak, &[b"mdia", b"hdlr"])?.get(8..12)? {
        b"vide" => true,
        b"soun" => false,
        _ => return Some(None),
    };
    let (version, _, mut header) = full(trak, &[b"tkhd"])?;
    header.take(if version == 1 { 16 } else { 8 })?;
    let id = header.u32()?;
    let (version, _, mut header) = full(trak, &[b"mdia", b"mdhd"])?;
    header.take(if version == 1 { 16 } else { 8 })?;
    let timescale = header.u32()?.max(1);
    let stbl = find(trak, &[b"mdia", b"minf", b"stbl"])?;
    let description = atoms(stbl).find(|atom| atom.0 == b"stsd")?.2;
    let side = |at: usize| description.get(at..at + 2).filter(|_| video).map_or(0, |side| u16::from_be_bytes([side[0], side[1]]));
    let mut track = Track { video, timescale, step: 0, width: side(48), height: side(50), description: description.into() };
    let mut shift = 0;
    if let Some((version, _, mut list)) = full(trak, &[b"edts", b"elst"]) {
        for _ in 0..list.u32()? {
            let wide = version == 1;
            let span = list.sized(wide)?;
            let start = if wide { list.u64()? as i64 } else { list.u32()? as i32 as i64 };
            list.u32()?;
            if start >= 0 {
                shift += start;
                break;
            }
            shift -= (span as i128 * timescale as i128 / scale as i128) as i64;
        }
    }
    let samples = samples(stbl, &mut track, shift, length)?;
    let chunks = chunks(stbl, samples.len())?;
    Some(Some(Source { id, shift, defaults: [0; 3], table: Table { track, samples, chunks } }))
}

fn samples(stbl: &[u8], track: &mut Track, shift: i64, length: u64) -> Option<Vec<Sample>> {
    let (_, _, mut sizes) = full(stbl, &[b"stsz"])?;
    let fixed = sizes.u32()?;
    let sizes = if fixed == 0 {
        sizes.table::<1>()?.into_iter().map(|[size]| size).collect()
    } else {
        vec![fixed; sizes.u32()?.min((length / fixed as u64) as u32) as usize]
    };
    let runs = |kind| full(stbl, &[kind]).map_or(Some(Vec::new()), |(_, _, mut body)| body.table::<2>());
    let times = runs(b"stts")?;
    track.step = times.iter().rev().map(|run| run[1]).find(|step| *step > 0).unwrap_or(1);
    let mut steps = times.iter().flat_map(|run| std::iter::repeat_n(run[1], run[0] as usize));
    let delays = runs(b"ctts")?;
    let mut delays = delays.iter().flat_map(|run| std::iter::repeat_n(run[1] as i32, run[0] as usize));
    let keys = full(stbl, &[b"stss"]).map(|(_, _, mut body)| body.table::<1>());
    let mut dts = -shift;
    let mut samples: Vec<Sample> = Vec::with_capacity(sizes.len());
    for size in sizes {
        samples.push(Sample { size, dts, cts: delays.next().unwrap_or(0), key: keys.is_none() });
        dts += steps.next().unwrap_or(track.step) as i64;
    }
    for [key] in keys.unwrap_or(Some(Vec::new()))? {
        if let Some(sample) = samples.get_mut((key as usize).wrapping_sub(1)) {
            sample.key = true;
        }
    }
    Some(samples)
}

fn chunks(stbl: &[u8], samples: usize) -> Option<Vec<Chunk>> {
    let offsets: Vec<u64> = match full(stbl, &[b"co64"]) {
        Some((_, _, mut body)) => body.table::<2>()?.into_iter().map(|[high, low]| (high as u64) << 32 | low as u64).collect(),
        None => full(stbl, &[b"stco"])?.2.table::<1>()?.into_iter().map(|[offset]| offset as u64).collect(),
    };
    let runs = full(stbl, &[b"stsc"])?.2.table::<3>()?;
    let mut chunks = Vec::with_capacity(offsets.len());
    let mut run = 0;
    let mut left = samples;
    for (index, offset) in offsets.into_iter().enumerate() {
        while runs.get(run + 1).is_some_and(|next| next[0] as usize <= index + 1) {
            run += 1;
        }
        let count = (runs.get(run)?[1] as usize).min(left);
        left -= count;
        if count > 0 {
            chunks.push(Chunk { offset, count: count as u32 });
        }
    }
    Some(chunks)
}

fn append(moof: &[u8], at: u64, sources: &mut [Source]) -> Option<()> {
    for (_, traf, _) in atoms(moof).filter(|atom| atom.0 == b"traf") {
        let (_, flags, mut header) = full(traf, &[b"tfhd"])?;
        let id = header.u32()?;
        let Some(source) = sources.iter_mut().find(|source| source.id == id) else {
            continue;
        };
        let base = if flags & 1 != 0 { header.u64()? } else { at };
        if flags & 2 != 0 {
            header.u32()?;
        }
        let mut defaults = source.defaults;
        for (bit, value) in [8, 16, 32].into_iter().zip(&mut defaults) {
            if flags & bit != 0 {
                *value = header.u32()?;
            }
        }
        let table = &mut source.table;
        let mut dts = match full(traf, &[b"tfdt"]) {
            Some((version, _, mut body)) => body.sized(version == 1)? as i64 - source.shift,
            None => table.samples.last().map_or(-source.shift, |last| last.dts + table.track.step as i64),
        };
        let mut offset = base;
        for (_, body, _) in atoms(traf).filter(|atom| atom.0 == b"trun") {
            let mut body = Bytes(body);
            let flags = body.u32()?;
            let count = body.u32()?;
            if flags & 1 != 0 {
                offset = base.checked_add_signed(body.u32()? as i32 as i64)?;
            }
            let mut first = if flags & 4 != 0 { Some(body.u32()?) } else { None };
            table.chunks.push(Chunk { offset, count });
            for _ in 0..count {
                let mut field = |bit: u32, other: u32| if flags & bit != 0 { body.u32() } else { Some(other) };
                let step = field(0x100, defaults[0])?;
                let size = field(0x200, defaults[1])?;
                let mark = field(0x400, first.take().unwrap_or(defaults[2]))?;
                let cts = field(0x800, 0)? as i32;
                if flags & 0x300 == 0 && count > 1 << 20 {
                    return None;
                }
                table.samples.push(Sample { size, dts, cts, key: mark & 0x1_0000 == 0 });
                dts += step as i64;
                offset += size as u64;
                if step > 0 {
                    table.track.step = step;
                }
            }
        }
    }
    Some(())
}

#[cfg(any(unix, test))]
pub mod stream {
    use super::*;
    use crate::media::Packet;
    use std::io::ErrorKind;

    pub enum Event {
        Tracks(Vec<Track>),
        Packets(Vec<Packet>),
    }

    pub struct Demuxer<R> {
        input: R,
        sources: Vec<Source>,
        skipped: u64,
    }

    impl<R: Read> Demuxer<R> {
        pub fn new(input: R) -> Self {
            Demuxer { input, sources: Vec::new(), skipped: 0 }
        }

        pub fn next(&mut self) -> Result<Option<Event>> {
            loop {
                let mut header = [0; 8];
                match self.input.read_exact(&mut header) {
                    Err(error) if error.kind() == ErrorKind::UnexpectedEof => return Ok(None),
                    result => result.code(Code::NoCapture)?,
                }
                let size = u32::from_be_bytes([header[0], header[1], header[2], header[3]]) as u64;
                if size < 8 || size > LARGEST_HEADER {
                    return Err(Error::new(Code::NoCapture, "unexpected stream data"));
                }
                let mut body = vec![0; size as usize - 8];
                self.input.read_exact(&mut body).code(Code::NoCapture)?;
                let bad = || Error::new(Code::NoCapture, "unreadable stream header");
                match &header[4..] {
                    b"moov" => {
                        self.sources = tracks(&body, 0).ok_or_else(bad)?.0;
                        return Ok(Some(Event::Tracks(self.sources.iter().map(|source| source.table.track.clone()).collect())));
                    }
                    b"moof" => {
                        append(&body, 0, &mut self.sources).ok_or_else(bad)?;
                        self.skipped = size + 8;
                    }
                    b"mdat" => return Ok(Some(Event::Packets(self.packets(&body).ok_or_else(bad)?))),
                    _ => {}
                }
            }
        }

        fn packets(&mut self, data: &[u8]) -> Option<Vec<Packet>> {
            let mut packets = Vec::new();
            for (track, source) in self.sources.iter_mut().enumerate() {
                let offsets = source.table.offsets();
                source.table.chunks.clear();
                for (sample, offset) in source.table.samples.drain(..).zip(offsets) {
                    let start = offset.checked_sub(self.skipped)? as usize;
                    let data = data.get(start..start + sample.size as usize)?.into();
                    packets.push(Packet { track, key: sample.key, dts: sample.dts, cts: sample.cts, data });
                }
            }
            Some(packets)
        }
    }
}

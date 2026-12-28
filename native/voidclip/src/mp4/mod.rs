pub mod boxes;
pub mod describe;
mod read;
mod recording;

#[cfg(any(unix, test))]
pub use read::stream;
pub use read::read;
pub use recording::Recording;

use crate::error::{Code, Error, Result};
use crate::media::Track;
use boxes::Boxes;
use std::fs::{self, File};
use std::io::{BufWriter, Write};
use std::ops::Range;
use std::path::Path;

const MOVIE_SCALE: i64 = 1000;
const INTERLEAVE_US: i64 = 500_000;
const DATA_HEADER: usize = 16;

#[derive(Clone, Debug, PartialEq)]
pub struct Sample {
    pub size: u32,
    pub dts: i64,
    pub cts: i32,
    pub key: bool,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Chunk {
    pub offset: u64,
    pub count: u32,
}

#[derive(Clone, Debug)]
pub struct Table {
    pub track: Track,
    pub samples: Vec<Sample>,
    pub chunks: Vec<Chunk>,
}

impl Table {
    pub fn new(track: Track) -> Self {
        Table { track, samples: Vec::new(), chunks: Vec::new() }
    }

    pub fn shown_at(&self, index: usize) -> i64 {
        let sample = &self.samples[index];
        self.track.micros(sample.dts + sample.cts as i64)
    }

    pub fn end(&self) -> i64 {
        let tail = &self.samples[self.samples.len().saturating_sub(8)..];
        let last = tail.iter().map(|sample| sample.dts + sample.cts as i64).max();
        last.map_or(0, |last| self.track.micros(last + self.track.step as i64))
    }

    pub fn offsets(&self) -> Vec<u64> {
        let mut samples = self.samples.iter();
        let mut offsets = Vec::with_capacity(self.samples.len());
        for chunk in &self.chunks {
            let mut at = chunk.offset;
            for sample in samples.by_ref().take(chunk.count as usize) {
                offsets.push(at);
                at += sample.size as u64;
            }
        }
        offsets
    }

    fn duration(&self, index: usize) -> u32 {
        match self.samples.get(index + 1) {
            Some(next) => (next.dts - self.samples[index].dts).clamp(0, u32::MAX as i64) as u32,
            None => self.track.step,
        }
    }
}

pub fn select(tables: &[Table], window: &Range<i64>) -> Vec<Range<usize>> {
    let video = |table: &Table| {
        let count = table.samples.len();
        let mut keys = (0..count).filter(|&i| table.samples[i].key);
        let first = keys.next().unwrap_or(count);
        let start = keys.take_while(|&i| table.shown_at(i) <= window.start).last().unwrap_or(first);
        let end = (start..count).rev().find(|&i| table.shown_at(i) < window.end).map_or(start, |i| i + 1);
        start..end
    };
    let main = tables.iter().find(|table| table.track.video).map(|table| (table, video(table)));
    let begin = main.filter(|(_, range)| !range.is_empty()).map_or(window.start, |(table, range)| table.shown_at(range.start));
    let other = |table: &Table| {
        let ticks = |micros| table.track.ticks(micros);
        let start = table.samples.partition_point(|sample| sample.dts < ticks(begin) - table.track.step as i64 / 2);
        start..table.samples.partition_point(|sample| sample.dts < ticks(window.end)).max(start)
    };
    tables.iter().map(|table| if table.track.video { video(table) } else { other(table) }).collect()
}

pub fn write(
    path: &Path,
    mut tables: Vec<Table>,
    window: Range<i64>,
    mut fetch: impl FnMut(usize, Range<usize>, &mut dyn Write) -> Result<()>,
) -> Result<()> {
    if let Some(folder) = path.parent() {
        fs::create_dir_all(folder)?;
    }
    let (order, total) = interleave(&mut tables);
    tables.retain(|table| !table.samples.is_empty());
    if tables.is_empty() {
        return Err(Error::new(Code::Empty, "nothing to save"));
    }
    let brand = file_type(path.extension().and_then(|value| value.to_str()));
    let mut base = 0;
    let header = loop {
        let header = movie(&tables, &window, base, false);
        let next = (brand.len() + header.len() + DATA_HEADER) as u64;
        if next == base {
            break header;
        }
        base = next;
    };
    let part = path.with_extension("part");
    let written = (|| {
        let mut out = BufWriter::with_capacity(1 << 20, File::create(&part)?);
        out.write_all(&brand)?;
        out.write_all(&header)?;
        out.write_all(&data_header(total + DATA_HEADER as u64))?;
        for (track, range) in order {
            fetch(track, range, &mut out)?;
        }
        out.into_inner().map_err(|error| error.into_error())?;
        Ok(())
    })();
    drop(fetch);
    let saved = written.and_then(|_| Ok(fs::rename(&part, path)?));
    if saved.is_err() {
        let _ = fs::remove_file(&part);
    }
    saved
}

fn interleave(tables: &mut [Table]) -> (Vec<(usize, Range<usize>)>, u64) {
    let mut order = Vec::new();
    let mut offset = 0u64;
    let mut next = vec![0usize; tables.len()];
    let begin = |table: &Table| table.samples.first().map(|sample| table.track.micros(sample.dts));
    let mut limit = tables.iter().filter_map(begin).min().unwrap_or(0);
    while tables.iter().zip(&next).any(|(table, &at)| at < table.samples.len()) {
        limit += INTERLEAVE_US;
        for (index, table) in tables.iter_mut().enumerate() {
            let from = next[index];
            let count = table.samples[from..].iter().take_while(|sample| table.track.micros(sample.dts) < limit).count();
            if count == 0 {
                continue;
            }
            table.chunks.push(Chunk { offset, count: count as u32 });
            offset += table.samples[from..from + count].iter().map(|sample| sample.size as u64).sum::<u64>();
            next[index] = from + count;
            order.push((index, from..from + count));
        }
    }
    (order, offset)
}

fn file_type(extension: Option<&str>) -> Vec<u8> {
    let mut b = Boxes::default();
    b.open(b"ftyp", |b| {
        let (major, brands): (&[u8; 4], Vec<&[u8; 4]>) = match extension.map(str::to_ascii_lowercase).as_deref() {
            Some("mov") => (b"qt  ", vec![b"qt  ", b"isom", b"iso2", b"mp41"]),
            Some("m4v") => (b"M4V ", vec![b"M4V ", b"mp42", b"isom"]),
            _ => (b"isom", vec![b"isom", b"iso2", b"iso5", b"iso6", b"mp41"]),
        };
        b.bytes(major);
        b.u32(0x200);
        for brand in brands {
            b.bytes(brand);
        }
    });
    b.0
}

#[cfg(test)]
mod tests {
    use super::file_type;

    #[test]
    fn file_type_follows_selected_container() {
        assert_eq!(&file_type(None)[8..12], b"isom");
        assert_eq!(&file_type(Some("mp4"))[8..12], b"isom");
        assert_eq!(&file_type(Some("MOV"))[8..12], b"qt  ");
        assert_eq!(&file_type(Some("m4v"))[8..12], b"M4V ");
    }
}

fn data_header(size: u64) -> [u8; DATA_HEADER] {
    let mut header = [0u8; DATA_HEADER];
    header[3] = 1;
    header[4..8].copy_from_slice(b"mdat");
    header[8..].copy_from_slice(&size.to_be_bytes());
    header
}

fn movie(tables: &[Table], window: &Range<i64>, base: u64, fragmented: bool) -> Vec<u8> {
    let length = ((window.end - window.start).max(0) + 500) / 1000;
    let mut b = Boxes::default();
    b.open(b"moov", |b| {
        b.full(b"mvhd", 0, 0, |b| {
            b.zeros(8);
            b.u32(MOVIE_SCALE as u32);
            b.u32(length as u32);
            b.u32(0x0001_0000);
            b.u16(0x0100);
            b.zeros(10);
            b.matrix();
            b.zeros(24);
            b.u32(tables.len() as u32 + 1);
        });
        for (index, table) in tables.iter().enumerate() {
            track(b, table, index as u32 + 1, window, base);
        }
        if fragmented {
            b.open(b"mvex", |b| {
                for (index, table) in tables.iter().enumerate() {
                    b.full(b"trex", 0, 0, |b| {
                        for value in [index as u32 + 1, 1, table.track.step, 0, 0] {
                            b.u32(value);
                        }
                    });
                }
            });
        }
    });
    b.0
}

fn track(b: &mut Boxes, table: &Table, id: u32, window: &Range<i64>, base: u64) {
    let track = &table.track;
    let edits = edits(table, window);
    let shown: i64 = edits.iter().map(|edit| edit.0).sum();
    let media: u64 = (0..table.samples.len()).map(|i| table.duration(i) as u64).sum();
    b.open(b"trak", |b| {
        b.full(b"tkhd", 0, 7, |b| {
            b.zeros(8);
            b.u32(id);
            b.zeros(4);
            b.u32(shown as u32);
            b.zeros(8);
            b.u16(0);
            b.u16(if track.video { 0 } else { 1 });
            b.u16(if track.video { 0 } else { 0x0100 });
            b.zeros(2);
            b.matrix();
            b.u32((track.width as u32) << 16);
            b.u32((track.height as u32) << 16);
        });
        if !edits.is_empty() {
            b.open(b"edts", |b| {
                b.full(b"elst", 0, 0, |b| {
                    b.u32(edits.len() as u32);
                    for (length, start) in &edits {
                        b.u32(*length as u32);
                        b.u32(*start as u32);
                        b.u32(0x0001_0000);
                    }
                });
            });
        }
        b.open(b"mdia", |b| {
            b.full(b"mdhd", 0, 0, |b| {
                b.zeros(8);
                b.u32(track.timescale);
                b.u32(media.min(u32::MAX as u64) as u32);
                b.u16(0x55c4);
                b.zeros(2);
            });
            b.full(b"hdlr", 0, 0, |b| {
                b.zeros(4);
                b.bytes(if track.video { b"vide" } else { b"soun" });
                b.zeros(12);
                b.bytes(if track.video { b"Video\0" } else { b"Audio\0" });
            });
            b.open(b"minf", |b| {
                if track.video {
                    b.full(b"vmhd", 0, 1, |b| b.zeros(8));
                } else {
                    b.full(b"smhd", 0, 0, |b| b.zeros(4));
                }
                b.open(b"dinf", |b| {
                    b.full(b"dref", 0, 0, |b| {
                        b.u32(1);
                        b.full(b"url ", 0, 1, |_| {});
                    });
                });
                b.open(b"stbl", |b| tables(b, table, base));
            });
        });
    });
}

fn edits(table: &Table, window: &Range<i64>) -> Vec<(i64, i64)> {
    let Some(first) = table.samples.first() else {
        return Vec::new();
    };
    let track = &table.track;
    let begins = first.dts + first.cts as i64;
    let start = track.ticks(window.start).max(begins);
    let to_movie = |micros: i64| (micros + 500).div_euclid(1000);
    let gap = to_movie(track.micros(start) - window.start);
    let length = to_movie(window.end.min(table.end()) - window.start) - gap.max(0);
    let mut edits = Vec::new();
    if gap > 0 {
        edits.push((gap, -1));
    }
    edits.push((length.max(1), start - first.dts));
    edits
}

fn tables(b: &mut Boxes, table: &Table, base: u64) {
    b.bytes(&table.track.description);
    let samples = &table.samples;
    b.full(b"stts", 0, 0, |b| b.runs((0..samples.len()).map(|i| table.duration(i))));
    if samples.iter().any(|sample| !sample.key) {
        let keys: Vec<u32> = (1u32..).zip(samples).filter(|(_, sample)| sample.key).map(|(i, _)| i).collect();
        b.full(b"stss", 0, 0, |b| b.list(&keys));
    }
    if samples.iter().any(|sample| sample.cts != 0) {
        b.full(b"ctts", 1, 0, |b| b.runs(samples.iter().map(|sample| sample.cts as u32)));
    }
    b.full(b"stsc", 0, 0, |b| {
        let mut entries = Vec::new();
        for (index, chunk) in table.chunks.iter().enumerate() {
            if entries.last().is_none_or(|&(_, count)| count != chunk.count) {
                entries.push((index as u32 + 1, chunk.count));
            }
        }
        b.u32(entries.len() as u32);
        for (first, count) in entries {
            b.u32(first);
            b.u32(count);
            b.u32(1);
        }
    });
    b.full(b"stsz", 0, 0, |b| {
        b.u32(0);
        b.u32(samples.len() as u32);
        samples.iter().for_each(|sample| b.u32(sample.size));
    });
    let offsets = || table.chunks.iter().map(|chunk| chunk.offset + base);
    if offsets().next_back().unwrap_or(0) > u32::MAX as u64 {
        b.full(b"co64", 0, 0, |b| {
            b.u32(table.chunks.len() as u32);
            offsets().for_each(|offset| b.u64(offset));
        });
    } else {
        b.full(b"stco", 0, 0, |b| {
            b.u32(table.chunks.len() as u32);
            offsets().for_each(|offset| b.u32(offset as u32));
        });
    }
}

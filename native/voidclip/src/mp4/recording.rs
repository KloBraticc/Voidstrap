use super::boxes::Boxes;
use super::{data_header, file_type, movie, Chunk, Sample, Table};
use crate::error::{Code, Error, Result};
use crate::media::{Packet, Track};
use std::fs::{self, File, OpenOptions};
use std::io::{Seek, SeekFrom, Write};
use std::ops::Range;
use std::path::{Path, PathBuf};

const FRAGMENT_US: i64 = 2_000_000;

pub struct Recording {
    path: PathBuf,
    file: File,
    tables: Vec<Table>,
    pending: Vec<Vec<Packet>>,
    base: Option<i64>,
    body: Range<u64>,
    fragments: u32,
}

impl Recording {
    pub fn create(path: &Path) -> Result<Self> {
        if let Some(folder) = path.parent() {
            fs::create_dir_all(folder)?;
        }
        let file = OpenOptions::new().read(true).write(true).create_new(true).open(path)?;
        let _ = file.try_lock();
        Ok(Recording { path: path.into(), file, tables: Vec::new(), pending: Vec::new(), base: None, body: 0..0, fragments: 0 })
    }

    pub fn begin(&mut self, tracks: &[Track]) -> Result<()> {
        if !self.tables.is_empty() {
            return Ok(());
        }
        self.tables = tracks.iter().cloned().map(Table::new).collect();
        self.pending = vec![Vec::new(); tracks.len()];
        let mut head = file_type(self.path.extension().and_then(|value| value.to_str()));
        self.body = head.len() as u64..0;
        head.extend(movie(&self.tables, &(0..0), 0, true));
        self.file.write_all(&head)?;
        self.body.end = head.len() as u64;
        Ok(())
    }

    pub fn push(&mut self, packet: Packet) -> Result<()> {
        let track = &self.tables[packet.track].track;
        if self.base.is_none() && track.video {
            if !packet.key {
                return Ok(());
            }
            let base = track.micros(packet.dts);
            for (table, packets) in self.tables.iter().zip(&mut self.pending) {
                packets.retain(|packet| packet.dts >= table.track.ticks(base));
            }
            self.base = Some(base);
        }
        if self.base.is_some_and(|base| packet.dts < track.ticks(base)) {
            return Ok(());
        }
        let first = self.pending[packet.track].first().map_or(packet.dts, |first| first.dts);
        if track.video && track.micros(packet.dts - first) >= FRAGMENT_US {
            self.flush()?;
        }
        self.pending[packet.track].push(packet);
        Ok(())
    }

    pub fn finish(mut self) -> Result<()> {
        let flushed = self.flush();
        if self.fragments == 0 {
            drop(self.file);
            fs::remove_file(&self.path)?;
            return flushed.and(Err(Error::new(Code::Empty, "nothing was recorded")));
        }
        self.tables.retain(|table| !table.samples.is_empty());
        flushed.and(seal(&mut self.file, &self.tables, self.body))
    }

    fn flush(&mut self) -> Result<()> {
        let Some(base) = self.base.filter(|_| self.pending.iter().any(|packets| !packets.is_empty())) else {
            return Ok(());
        };
        let mut slots = Vec::new();
        let mut size = 0;
        let mut b = Boxes::default();
        b.open(b"moof", |b| {
            b.full(b"mfhd", 0, 0, |b| b.u32(self.fragments + 1));
            for (index, packets) in self.pending.iter().enumerate().filter(|(_, packets)| !packets.is_empty()) {
                let track = &self.tables[index].track;
                b.open(b"traf", |b| {
                    b.full(b"tfhd", 0, 0x02_0000, |b| b.u32(index as u32 + 1));
                    b.full(b"tfdt", 1, 0, |b| b.u64((packets[0].dts - track.ticks(base)) as u64));
                    b.full(b"trun", 1, 0xf01, |b| {
                        b.u32(packets.len() as u32);
                        slots.push((b.0.len(), size));
                        b.u32(0);
                        for (at, packet) in packets.iter().enumerate() {
                            b.u32(packets.get(at + 1).map_or(track.step, |next| (next.dts - packet.dts) as u32));
                            b.u32(packet.data.len() as u32);
                            b.u32(if packet.key { 0x0200_0000 } else { 0x0101_0000 });
                            b.u32(packet.cts as u32);
                            size += packet.data.len() as u32;
                        }
                    });
                });
            }
        });
        let start = b.0.len() as u32 + 8;
        for (slot, offset) in &slots {
            b.patch(*slot, start + offset);
        }
        b.u32(size + 8);
        b.bytes(b"mdat");
        self.pending.iter().flatten().for_each(|packet| b.bytes(&packet.data));
        if let Err(error) = self.file.write_all(&b.0) {
            self.file.set_len(self.body.end)?;
            self.file.seek(SeekFrom::Start(self.body.end))?;
            return Err(error.into());
        }
        let mut offsets = slots.iter().map(|(_, offset)| self.body.end + (start + offset) as u64);
        for (table, packets) in self.tables.iter_mut().zip(&mut self.pending).filter(|(_, packets)| !packets.is_empty()) {
            table.chunks.extend(offsets.next().map(|offset| Chunk { offset, count: packets.len() as u32 }));
            table.samples.extend(packets.drain(..).map(|p| Sample { size: p.data.len() as u32, dts: p.dts, cts: p.cts, key: p.key }));
        }
        self.body.end += b.0.len() as u64;
        self.fragments += 1;
        Ok(())
    }
}

pub fn window(tables: &[Table]) -> Range<i64> {
    let main = tables.iter().find(|table| table.track.video).unwrap_or(&tables[0]);
    main.shown_at(0)..main.end()
}

pub fn seal(file: &mut File, tables: &[Table], body: Range<u64>) -> Result<()> {
    file.seek(SeekFrom::Start(body.end))?;
    if let Err(error) = file.write_all(&movie(tables, &window(tables), 0, false)).and_then(|_| file.sync_data()) {
        file.set_len(body.end)?;
        return Err(error.into());
    }
    file.seek(SeekFrom::Start(body.start))?;
    file.write_all(&data_header(body.end - body.start))?;
    Ok(())
}

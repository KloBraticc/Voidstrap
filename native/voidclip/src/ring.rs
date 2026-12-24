use crate::error::Result;
use crate::media::{Packet, Track};
use crate::mp4::{select, write, Sample, Table};
use std::collections::VecDeque;
use std::path::Path;

const LARGEST: usize = 768 << 20;

pub struct Group {
    pub start: i64,
    pub bytes: usize,
    pub packets: Vec<Packet>,
}

pub struct Ring {
    span: i64,
    end: i64,
    tracks: Vec<Track>,
    groups: VecDeque<Group>,
}

impl Ring {
    pub fn new(seconds: u32) -> Self {
        Ring { span: seconds as i64 * 1_000_000, end: 0, tracks: Vec::new(), groups: VecDeque::new() }
    }

    pub fn begin(&mut self, tracks: &[Track]) {
        if self.tracks != tracks {
            self.tracks = tracks.to_vec();
            self.groups.clear();
        }
    }

    pub fn push(&mut self, packet: Packet) {
        let track = &self.tracks[packet.track];
        if track.video {
            let shown = packet.dts + packet.cts as i64;
            self.end = self.end.max(track.micros(shown + track.step as i64));
            if packet.key {
                self.groups.push_back(Group { start: track.micros(shown), bytes: 0, packets: Vec::new() });
                self.evict();
            }
        }
        if let Some(group) = self.groups.back_mut() {
            group.bytes += packet.data.len();
            group.packets.push(packet);
        }
    }

    fn evict(&mut self) {
        let oldest = self.end - self.span;
        while self.groups.get(1).is_some_and(|next| next.start <= oldest || self.bytes() > LARGEST) {
            self.groups.pop_front();
        }
    }

    pub fn bytes(&self) -> usize {
        self.groups.iter().map(|group| group.bytes).sum()
    }

    pub fn length(&self) -> i64 {
        self.groups.front().map_or(0, |first| self.end - first.start).clamp(0, self.span)
    }

    pub fn latest(&self) -> Option<&Group> {
        self.groups.back()
    }

    pub fn snapshot(&self) -> Clip {
        let packets = self.groups.iter().flat_map(|group| &group.packets).cloned().collect();
        Clip { end: self.end, tracks: self.tracks.clone(), packets }
    }
}

pub struct Clip {
    end: i64,
    tracks: Vec<Track>,
    packets: Vec<Packet>,
}

impl Clip {
    pub fn save(&self, path: &Path, end: i64, seconds: u32) -> Result<()> {
        let end = self.end.min(end);
        let mut window = end - seconds as i64 * 1_000_000..end;
        let mut tables: Vec<Table> = self.tracks.iter().cloned().map(Table::new).collect();
        let mut data = vec![Vec::new(); tables.len()];
        for packet in &self.packets {
            let sample = Sample { size: packet.data.len() as u32, dts: packet.dts, cts: packet.cts, key: packet.key };
            tables[packet.track].samples.push(sample);
            data[packet.track].push(&packet.data);
        }
        if let Some(video) = tables.iter().find(|table| table.track.video && !table.samples.is_empty()) {
            window.start = window.start.max(video.shown_at(0));
        }
        for ((picked, table), data) in select(&tables, &window).into_iter().zip(&mut tables).zip(&mut data) {
            *table = Table { samples: table.samples[picked.clone()].to_vec(), ..Table::new(table.track.clone()) };
            *data = data[picked].to_vec();
        }
        write(path, tables, window, |track, range, out| {
            data[track][range].iter().try_for_each(|data| out.write_all(data)).map_err(Into::into)
        })
    }
}

use super::scene::Scene;
use super::view::View;
use std::ops::Range;

const FAINT_STEP: f64 = 0.8;
const SLOWEST: f64 = 8.0;
const FASTEST: f64 = 36.0;
const SCAN_STEP: f64 = 1.0 / 30.0;
const LONGEST: f64 = 30.0;
const CALM_RATE: f64 = 20.0;
const MOST_BYTES: usize = 16 * 1024 * 1024;
const WHOLE: u32 = 256;
const EVEN: u32 = 0x00FF_00FF;

struct Row {
    first: usize,
    from: usize,
    to: usize,
}

pub struct Still {
    rows: Vec<Row>,
    pixels: Vec<u32>,
}

impl Still {
    pub fn new(picture: &[u32], width: usize) -> Still {
        let mut still = Still { rows: Vec::with_capacity(picture.len() / width), pixels: Vec::new() };
        for line in picture.chunks_exact(width) {
            let first = line.iter().position(|pixel| *pixel != 0).unwrap_or(0);
            let end = line.iter().rposition(|pixel| *pixel != 0).map_or(first, |last| last + 1);
            let from = still.pixels.len();
            still.pixels.extend_from_slice(&line[first..end]);
            still.rows.push(Row { first, from, to: still.pixels.len() });
        }
        still.pixels.shrink_to_fit();
        still
    }

    pub fn size(&self) -> usize {
        std::mem::size_of_val(&self.pixels[..])
    }

    fn lines<'a>(&'a self, picture: &'a mut [u32], width: usize) -> impl Iterator<Item = (&'a mut [u32], &'a [u32])> {
        picture.chunks_exact_mut(width).zip(&self.rows).map(|(line, row)| (&mut line[row.first..row.first + row.to - row.from], &self.pixels[row.from..row.to]))
    }
}

pub struct Replay {
    length: f64,
    stills: Vec<Option<Still>>,
}

impl Replay {
    pub fn new(scene: &Scene, view: &View, picture_bytes: usize) -> Option<Replay> {
        let length = scene.rig.as_ref()?.animation.as_ref()?.length;
        if !(SCAN_STEP..=LONGEST).contains(&length) || !scene.effects.is_empty() {
            return None;
        }
        let wanted = (length * (fastest_point(scene, view, length) / FAINT_STEP).clamp(SLOWEST, FASTEST)).ceil() as usize;
        let count = wanted.min(MOST_BYTES / picture_bytes.max(1));
        (count * 2 > wanted).then(|| Replay { length, stills: (0..count).map(|_| None).collect() })
    }

    pub fn is_lively(&self) -> bool {
        self.stills.len() as f64 > self.length * CALM_RATE
    }

    pub fn at(&self, time: f64) -> (Range<usize>, u32) {
        let place = time.rem_euclid(self.length) / self.length * self.stills.len() as f64;
        let index = (place as usize).min(self.stills.len() - 1);
        (index..index + 2, ((place - index as f64) * WHOLE as f64) as u32)
    }

    pub fn missing(&self, range: Range<usize>) -> impl Iterator<Item = (usize, f64)> + '_ {
        range.map(|index| index % self.stills.len()).filter(|index| self.stills[*index].is_none()).map(|index| (index, self.length * index as f64 / self.stills.len() as f64))
    }

    pub fn keep(&mut self, index: usize, still: Still) {
        self.stills[index] = Some(still);
    }

    pub fn draw(&self, range: Range<usize>, amount: u32, picture: &mut [u32], width: usize) {
        picture.fill(0);
        for (index, weight) in [(range.start, WHOLE - amount), (range.start + 1, amount)] {
            let Some(still) = &self.stills[index % self.stills.len()] else { continue };
            for (line, pixels) in still.lines(picture, width) {
                line.iter_mut().zip(pixels).for_each(|(to, from)| *to += scaled(*from, weight));
            }
        }
    }
}

#[inline(always)]
fn scaled(pixel: u32, weight: u32) -> u32 {
    ((pixel & EVEN) * weight >> 8) & EVEN | ((pixel >> 8 & EVEN) * weight) & !EVEN
}

fn fastest_point(scene: &Scene, view: &View, length: f64) -> f64 {
    let place = |time: f64| -> Vec<(f32, f32)> {
        let pose = scene.pose(time, None);
        scene
            .parts
            .iter()
            .flat_map(|part| {
                let matrix = part.place(&pose);
                let vertices = &scene.vertices[part.vertices.clone()];
                [0, vertices.len() / 3, vertices.len() * 2 / 3].map(|index| vertices.get(index).map_or(matrix.origin, |vertex| matrix.point(vertex.position)))
            })
            .map(|point| view.project(point).map_or((0.0, 0.0), |(x, y, _)| (x, y)))
            .collect()
    };
    let steps = (length / SCAN_STEP).ceil() as usize;
    let mut before = place(0.0);
    let mut fastest = 0.0f32;
    for step in 1..=steps {
        let now = place(length * step as f64 / steps as f64);
        if step < steps {
            fastest = before.iter().zip(&now).map(|(a, b)| (a.0 - b.0).hypot(a.1 - b.1)).fold(fastest, f32::max);
        }
        before = now;
    }
    fastest as f64 * steps as f64 / length
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn blends_two_stills_and_leaves_the_rest_empty() {
        let first = [0, 0xFF80_4020, 0xFF80_4020, 0, 0, 0, 0, 0];
        let second = [0, 0, 0xFF00_0000, 0xFF00_0000, 0, 0, 0, 0];
        let mut replay = Replay { length: 2.0, stills: vec![None, None] };
        assert_eq!(replay.missing(0..2).collect::<Vec<_>>(), [(0, 0.0), (1, 1.0)]);
        replay.keep(0, Still::new(&first, 4));
        replay.keep(1, Still::new(&second, 4));
        let mut picture = [9; 8];
        replay.draw(0..2, 0, &mut picture, 4);
        assert_eq!(picture, first);
        replay.draw(0..2, 128, &mut picture, 4);
        assert_eq!(picture, [0, 0x7F40_2010, 0xFE40_2010, 0x7F00_0000, 0, 0, 0, 0]);
        assert_eq!(replay.at(3.5), (1..3, 128));
        replay.draw(1..3, 256, &mut picture, 4);
        assert_eq!(picture, first);
    }
}

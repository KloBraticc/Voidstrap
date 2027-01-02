use super::draw::{Caster, Chunk, Slots};
use super::lanes::{with_lanes, Floats, Lanes, LANES};
use super::math::Vec3;
use super::scene::Scene;
use super::view::{View, CONTACT_SIZE};
use std::ops::Range;

pub const CONTACT_AREA: usize = CONTACT_SIZE * CONTACT_SIZE;
const CONTACT_REACH: f32 = 1.1;
const EMPTY: f32 = f32::MIN;
const COUNT_UP: Floats = [0.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0];

#[derive(Default)]
pub struct ShadowMap {
    pub size: usize,
    pub depth: Vec<f32>,
    pub sparse: Vec<f32>,
    pub contact: Vec<f32>,
    pub reach: [f32; 4],
    pub contact_reach: [f32; 4],
}

pub struct Maps<'a> {
    depth: Slots<'a, f32>,
    sparse: Slots<'a, f32>,
    size: usize,
}

pub struct Casters<'a> {
    pub scene: &'a Scene,
    pub view: &'a View,
    pub lit: &'a [Vec<f32>; 3],
    pub chunks: &'a [Chunk],
}

impl ShadowMap {
    pub fn resize(&mut self, size: usize) {
        if self.size != size {
            self.size = size;
            self.depth = vec![EMPTY; self.stride() * size];
            self.sparse = vec![EMPTY; self.sparse_stride() * (size / 2)];
            self.contact = vec![0.0; CONTACT_AREA];
        }
    }

    pub fn stride(&self) -> usize {
        self.size + LANES
    }

    pub fn sparse_stride(&self) -> usize {
        self.size / 2 + LANES
    }

    pub fn split(&mut self) -> (Maps<'_>, &mut [f32]) {
        (Maps { size: self.size, depth: Slots::new(&mut self.depth), sparse: Slots::new(&mut self.sparse) }, &mut self.contact)
    }

    pub fn measure_contact(&mut self) {
        let mut reach = [f32::MAX, f32::MAX, f32::MIN, f32::MIN];
        for (index, _) in self.contact.iter().enumerate().filter(|(_, shade)| **shade > 0.0) {
            let (x, y) = ((index % CONTACT_SIZE) as f32 + 0.5, (index / CONTACT_SIZE) as f32 + 0.5);
            reach = [reach[0].min(x), reach[1].min(y), reach[2].max(x), reach[3].max(y)];
        }
        self.contact_reach = reach;
    }

    pub fn contact_at(&self, x: f32, y: f32) -> f32 {
        let (x, y) = (x - 0.5, y - 0.5);
        let limit = (CONTACT_SIZE - 1) as f32;
        if !(0.0..limit).contains(&x) || !(0.0..limit).contains(&y) {
            return 0.0;
        }
        let (left, top) = (x as usize, y as usize);
        let (tx, ty) = (x - left as f32, y - top as f32);
        let slot = top * CONTACT_SIZE + left;
        let row = |slot: usize| self.contact[slot] + (self.contact[slot + 1] - self.contact[slot]) * tx;
        let (above, below) = (row(slot), row(slot + CONTACT_SIZE));
        above + (below - above) * ty
    }
}

with_lanes! {
    pub unsafe fn draw_band(casters: &Casters<'_>, maps: &Maps<'_>, band: usize, rows: Range<usize>) => band_lanes;
    unsafe fn draw_low_parts(casters: &Casters<'_>, lows: &[f32], depth: &mut [f32]) => low_part_lanes;
}

#[inline(always)]
unsafe fn band_lanes<S: Lanes>(casters: &Casters<'_>, maps: &Maps<'_>, band: usize, rows: Range<usize>) {
    let stride = maps.size + LANES;
    let depth = maps.depth.part(rows.start * stride..rows.end * stride);
    depth.fill(EMPTY);
    for chunk in casters.chunks {
        for index in chunk.shadow.iter(band) {
            let caster = &chunk.casters[index as usize];
            let face = &casters.scene.faces[caster.source as usize];
            let texture = if face.cut { casters.scene.parts[face.part as usize].texture } else { None };
            if let Some(texture) = texture {
                let coords = casters.scene.triangles[caster.source as usize].map(|index| casters.scene.vertices[index as usize].coord);
                let texture = &casters.scene.textures[texture];
                fill_depth::<S>(depth, stride, &rows, caster, |w0, w1| {
                    let coord = |axis: usize| coords[0][axis] * w0 + coords[1][axis] * w1 + coords[2][axis] * (1.0 - w0 - w1);
                    texture.casts(coord(0), coord(1))
                });
            } else {
                fill_depth::<S>(depth, stride, &rows, caster, |_, _| true);
            }
        }
    }
    let wide = maps.size / 2 + LANES;
    for row in rows.start.div_ceil(2)..rows.end.div_ceil(2) {
        let source = &depth[(row * 2 - rows.start) * stride..][..maps.size];
        let target = maps.sparse.part(row * wide..(row + 1) * wide);
        target.iter_mut().zip(source.iter().step_by(2)).for_each(|(to, from)| *to = *from);
    }
}

#[inline(always)]
unsafe fn low_part_lanes<S: Lanes>(casters: &Casters<'_>, lows: &[f32], depth: &mut [f32]) {
    let view = casters.view;
    let [xs, ys, zs] = casters.lit;
    for (part, _) in casters.scene.parts.iter().zip(lows).filter(|(_, low)| **low < view.ground + CONTACT_REACH) {
        for triangle in &casters.scene.triangles[part.triangles.clone()] {
            let corners = triangle.map(|index| {
                let index = index as usize;
                view.to_contact(view.from_light(xs[index], ys[index], zs[index]))
            });
            if corners[0].z.max(corners[1].z).max(corners[2].z) > -CONTACT_REACH {
                if let Some(caster) = contact_caster(&corners) {
                    fill_depth::<S>(depth, CONTACT_SIZE + LANES, &(0..CONTACT_SIZE), &caster, |_, _| true);
                }
            }
        }
    }
}

pub unsafe fn draw_contact(casters: &Casters, lows: &[f32], contact: &mut [f32]) {
    let mut depth = vec![EMPTY; (CONTACT_SIZE + LANES) * CONTACT_SIZE];
    draw_low_parts(casters, lows, &mut depth);
    for (to, from) in contact.chunks_exact_mut(CONTACT_SIZE).zip(depth.chunks_exact(CONTACT_SIZE + LANES)) {
        for (to, from) in to.iter_mut().zip(from) {
            let near = (1.0 + from / CONTACT_REACH).clamp(0.0, 1.0);
            *to = near * near;
        }
    }
    let mut spare = vec![0.0; CONTACT_AREA];
    for _ in 0..3 {
        blur(contact, &mut spare);
        blur(&spare, contact);
    }
}

fn blur(source: &[f32], target: &mut [f32]) {
    for (y, row) in source.chunks_exact(CONTACT_SIZE).enumerate() {
        for x in 0..CONTACT_SIZE {
            let before = if x > 0 { row[x - 1] } else { 0.0 };
            let after = if x + 1 < CONTACT_SIZE { row[x + 1] } else { 0.0 };
            target[x * CONTACT_SIZE + y] = (before + row[x] + after) * (1.0 / 3.0);
        }
    }
}

fn contact_caster([a, b, c]: &[Vec3; 3]) -> Option<Caster> {
    let size = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
    let last = CONTACT_SIZE as f32 - 1.0;
    let (left, right) = ((a.x.min(b.x).min(c.x) - 0.5).ceil().max(0.0), (a.x.max(b.x).max(c.x) - 0.5).floor().min(last));
    let (top, bottom) = ((a.y.min(b.y).min(c.y) - 0.5).ceil().max(0.0), (a.y.max(b.y).max(c.y) - 0.5).floor().min(last));
    if left > right || top > bottom || !(1e-7..1e12).contains(&size.abs()) {
        return None;
    }
    let inverse = 1.0 / size;
    let (a0, b0) = ((b.y - c.y) * inverse, (c.x - b.x) * inverse);
    let (a1, b1) = ((c.y - a.y) * inverse, (a.x - c.x) * inverse);
    let (x, y) = (left + 0.5, top + 0.5);
    let c0 = 1.0 + a0 * (x - a.x) + b0 * (y - a.y);
    let c1 = 1.0 + a1 * (x - b.x) + b1 * (y - b.y);
    let (near, next) = (a.z - c.z, b.z - c.z);
    Some(Caster {
        edges: [a0, b0, c0, a1, b1, c1],
        depth: [a0 * near + a1 * next, b0 * near + b1 * next, c.z + c0 * near + c1 * next],
        source: 0,
        low: [left as u16, top as u16],
        high: [right as u16, bottom as u16],
    })
}

#[inline(always)]
unsafe fn fill_depth<S: Lanes>(target: &mut [f32], stride: usize, rows: &Range<usize>, caster: &Caster, casts: impl Fn(f32, f32) -> bool + Copy) {
    let (left, right) = (caster.low[0] as usize, caster.high[0] as usize);
    let (top, bottom) = ((caster.low[1] as usize).max(rows.start), (caster.high[1] as usize).min(rows.end - 1));
    let [a0, b0, c0, a1, b1, c1] = caster.edges;
    let [az, bz, cz] = caster.depth;
    let along = S::load(&COUNT_UP);
    let down = top as i32 as f32 - caster.low[1] as i32 as f32;
    let mut row0 = S::mul_add(along, S::splat(a0), S::splat(c0 + b0 * down));
    let mut row1 = S::mul_add(along, S::splat(a1), S::splat(c1 + b1 * down));
    let mut row_z = S::mul_add(along, S::splat(az), S::splat(cz + bz * down));
    let wide = LANES as f32;
    let (zero, one, empty) = (S::splat(0.0), S::splat(1.0), S::splat(EMPTY));
    for y in top..=bottom {
        let row = (y - rows.start) * stride;
        let (mut w0, mut w1, mut depth) = (row0, row1, row_z);
        for x in (left..=right).step_by(LANES) {
            let slots: &mut Floats = &mut *target[row + x..row + x + LANES].as_mut_ptr().cast();
            let inside = S::at_least(S::min(S::min(w0, w1), one - w0 - w1), zero);
            let mut shown = S::pick(inside, depth, empty);
            if !always(casts) {
                shown = keep_casts::<S>([w0, w1], inside, shown, casts);
            }
            S::store(S::max(S::load(slots), shown), slots);
            (w0, w1, depth) = (w0 + S::splat(a0 * wide), w1 + S::splat(a1 * wide), depth + S::splat(az * wide));
        }
        (row0, row1, row_z) = (row0 + S::splat(b0), row1 + S::splat(b1), row_z + S::splat(bz));
    }
}

#[inline(always)]
fn always<F>(_: F) -> bool {
    std::mem::size_of::<F>() == 0
}

#[inline(always)]
fn keep_casts<S: Lanes>(weights: [S::F; 2], inside: S::M, shown: S::F, casts: impl Fn(f32, f32) -> bool) -> S::F {
    let (mut w0, mut w1, mut kept) = ([0.0; LANES], [0.0; LANES], [0.0f32; LANES]);
    S::store(weights[0], &mut w0);
    S::store(weights[1], &mut w1);
    let bits = S::bits(inside);
    for lane in (0..LANES).filter(|lane| bits >> lane & 1 != 0) {
        kept[lane] = casts(w0[lane], w1[lane]) as i32 as f32;
    }
    S::pick(S::above(S::load(&kept), S::splat(0.0)), shown, S::splat(EMPTY))
}

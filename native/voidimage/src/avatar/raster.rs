use super::draw::{Chunk, Placed, Setup, Slots, FAR};
use super::lanes::{with_lanes, Floats, Integers, Lanes, LANES};
use super::scene::Scene;
use std::cell::RefCell;

pub const TILE: usize = 32;
const SAMPLES: usize = LANES;
const MAX_KINDS: usize = 3;
const SAME_FACING: f32 = 0.92;
const NARROW: usize = 7;
pub const OFFSET_X: Floats = [0.5625, 0.4375, 0.8125, 0.3125, 0.1875, 0.0625, 0.6875, 0.9375];
pub const OFFSET_Y: Floats = [0.3125, 0.6875, 0.5625, 0.1875, 0.8125, 0.4375, 0.9375, 0.0625];
const ALPHA_STEPS: Floats = [7.96875, 135.46875, 71.71875, 199.21875, 39.84375, 167.34375, 231.09375, 103.59375];

#[derive(Clone, Copy)]
pub struct Fragment {
    pub x: f32,
    pub y: f32,
    pub weight: f32,
    pub setup: u32,
    pub pixel: u32,
}

pub struct Tile {
    pub left: usize,
    pub top: usize,
    pub width: usize,
    pub height: usize,
    pub fragments: Vec<Fragment>,
    pub extras: Vec<Fragment>,
    pub open: Box<[u8; TILE * TILE]>,
    pub used: bool,
}

impl Tile {
    pub fn new(left: usize, top: usize, width: usize, height: usize) -> Tile {
        Tile { left, top, width: TILE.min(width - left), height: TILE.min(height - top), fragments: Vec::new(), extras: Vec::new(), open: Box::new([SAMPLES as u8; TILE * TILE]), used: false }
    }
}

pub struct Scenery<'a> {
    pub scene: &'a Scene,
    pub setups: &'a [Setup],
    pub vertices: &'a [Placed],
    pub chunks: &'a [Chunk],
    pub width: usize,
}

#[derive(Clone, Copy)]
#[repr(C, align(64))]
struct Pixel {
    depth: Floats,
    owners: Integers,
}

const EMPTY: Pixel = Pixel { depth: [0.0; SAMPLES], owners: [0; SAMPLES] };

type Scratch = [Pixel; TILE * TILE];

thread_local! {
    static SCRATCH: RefCell<Box<Scratch>> = RefCell::new(Box::new([EMPTY; TILE * TILE]));
}

pub unsafe fn draw_tile(scenery: &Scenery, index: usize, tile: &mut Tile, distance: &Slots<f32>) {
    let used = scenery.chunks.iter().any(|chunk| !chunk.tiles.is_empty(index));
    tile.fragments.clear();
    tile.extras.clear();
    if used {
        SCRATCH.with_borrow_mut(|scratch| fill_tile(scenery, index, tile, scratch, distance));
    } else if tile.used {
        tile.open.fill(SAMPLES as u8);
        for row in 0..tile.height {
            let start = (tile.top + row) * scenery.width + tile.left;
            distance.part(start..start + tile.width).fill(FAR);
        }
    }
    tile.used = used;
}

with_lanes! {
    unsafe fn fill_tile(scenery: &Scenery<'_>, index: usize, tile: &mut Tile, scratch: &mut Scratch, distance: &Slots<'_, f32>) => fill_lanes;
}

#[inline(always)]
unsafe fn fill_lanes<S: Lanes>(scenery: &Scenery<'_>, index: usize, tile: &mut Tile, scratch: &mut Scratch, distance: &Slots<'_, f32>) {
    for row in 0..tile.height {
        scratch[row * TILE..][..tile.width].fill(EMPTY);
    }
    for chunk in scenery.chunks {
        let mut sources = chunk.tiles.iter(index);
        let (mut current, mut next) = (sources.next(), sources.next());
        while let Some(source) = current {
            let after = sources.next();
            if let Some(after) = after {
                S::prefetch(&scenery.setups[after as usize]);
            }
            fill_triangle::<S>(scenery, source as usize, tile, scratch);
            (current, next) = (next, after);
        }
    }
    for row in 0..tile.height {
        let start = (tile.top + row) * scenery.width + tile.left;
        let distances = distance.part(start..start + tile.width);
        for column in 0..tile.width {
            let pixel = row * TILE + column;
            let Pixel { depth, owners } = &scratch[pixel];
            let depth = S::greatest(S::load(depth));
            if depth <= 0.0 {
                tile.open[pixel] = SAMPLES as u8;
                distances[column] = FAR;
                continue;
            }
            distances[column] = 1.0 / depth;
            let (x, y) = ((tile.left + column) as f32, (tile.top + row) as f32);
            let first = owners[0];
            if first != 0 && S::bits(S::same(S::load_int(owners), S::splat_int(first))) == 255 {
                tile.open[pixel] = 0;
                tile.fragments.push(Fragment { x: x + 0.5, y: y + 0.5, weight: 1.0, setup: first as u32 - 1, pixel: pixel as u32 });
                continue;
            }
            tile.open[pixel] = split_pixel::<S>(scenery, owners, [x, y], pixel as u32, &mut tile.fragments, &mut tile.extras);
        }
    }
}

#[derive(Clone, Copy)]
struct Middle {
    x: f32,
    y: f32,
    hits: f32,
}

static MIDDLES: [Middle; 256] = middles();

const fn middles() -> [Middle; 256] {
    let mut table = [Middle { x: 0.0, y: 0.0, hits: 0.0 }; 256];
    let mut mask = 1;
    while mask < table.len() {
        let (mut x, mut y, mut hits, mut sample) = (0.0, 0.0, 0.0, 0);
        while sample < SAMPLES {
            if mask >> sample & 1 != 0 {
                x += OFFSET_X[sample];
                y += OFFSET_Y[sample];
                hits += 1.0;
            }
            sample += 1;
        }
        table[mask] = Middle { x: x / hits, y: y / hits, hits };
        mask += 1;
    }
    table
}

#[inline(always)]
fn split_pixel<S: Lanes>(scenery: &Scenery, owners: &Integers, [x, y]: [f32; 2], pixel: u32, fragments: &mut Vec<Fragment>, extras: &mut Vec<Fragment>) -> u8 {
    let all = S::load_int(owners);
    let covered = 255 ^ S::bits(S::same(all, S::splat_int(0)));
    let mut left = covered;
    let mut kinds = [(0i32, 0u32); SAMPLES];
    let mut count = 0;
    while left != 0 {
        let owner = owners[left.trailing_zeros() as usize];
        let mask = S::bits(S::same(all, S::splat_int(owner)));
        left &= !mask;
        kinds[count] = (owner, mask);
        count += 1;
    }
    let mut found = [Fragment { x, y, weight: 0.0, setup: 0, pixel }; MAX_KINDS];
    let mut used = 0;
    let mut shown = 0;
    for index in 0..count {
        let (owner, mut mask) = kinds[index];
        if mask == 0 {
            continue;
        }
        for (other, more) in &mut kinds[index + 1..count] {
            if *more != 0 && belong_together(scenery, *other as usize - 1, owner as usize - 1) {
                mask |= *more;
                *more = 0;
            }
        }
        let middle = MIDDLES[mask as usize];
        found[used] = Fragment { x: x + middle.x, y: y + middle.y, weight: middle.hits, setup: owner as u32 - 1, pixel };
        used += 1;
        shown |= mask;
        if used == MAX_KINDS {
            break;
        }
    }
    let scale = covered.count_ones() as f32 / (shown.count_ones() * SAMPLES as u32) as f32;
    found.iter_mut().for_each(|fragment| fragment.weight *= scale);
    fragments.push(found[0]);
    extras.extend_from_slice(&found[1..used]);
    (SAMPLES as u32 - covered.count_ones()) as u8
}

#[inline(always)]
fn belong_together(scenery: &Scenery, first: usize, second: usize) -> bool {
    let (a, b) = (&scenery.scene.faces[first], &scenery.scene.faces[second]);
    if a.part != b.part || !a.one_sided && scenery.setups[first].part != scenery.setups[second].part || a.facing.dot(b.facing) < SAME_FACING {
        return false;
    }
    let (x, y) = (a.middle[0] - b.middle[0], a.middle[1] - b.middle[1]);
    let reach = a.reach + b.reach;
    x * x + y * y <= reach * reach
}

#[inline(always)]
unsafe fn cover<S: Lanes>(scratch: &mut Scratch, pixel: usize, weights: [S::F; 2], depth: S::F, owner: S::I) {
    let Pixel { depth: depths, owners } = scratch.get_unchecked_mut(pixel);
    let inside = S::at_least(S::min(S::min(weights[0], weights[1]), S::splat(1.0) - weights[0] - weights[1]), S::splat(0.0));
    let depth = S::keep(depth, inside);
    let known = S::load(depths);
    S::store_int(S::pick_int(S::above(depth, known), owner, S::load_int(owners)), owners);
    S::store(S::max(depth, known), depths);
}

#[inline(always)]
unsafe fn fill_narrow<S: Lanes, const WIDTH: usize>(scratch: &mut Scratch, mut pixel: usize, rows: usize, starts: [S::F; 3], steps: [S::F; 3], downs: [S::F; 3], owner: S::I) {
    let [mut row0, mut row1, mut row_z] = starts;
    for _ in 0..rows {
        let (mut w0, mut w1, mut depth) = (row0, row1, row_z);
        for column in 0..WIDTH {
            cover::<S>(scratch, pixel + column, [w0, w1], depth, owner);
            (w0, w1, depth) = (w0 + steps[0], w1 + steps[1], depth + steps[2]);
        }
        (row0, row1, row_z) = (row0 + downs[0], row1 + downs[1], row_z + downs[2]);
        pixel += TILE;
    }
}

#[inline(always)]
unsafe fn fill_triangle<S: Lanes>(scenery: &Scenery<'_>, source: usize, tile: &Tile, scratch: &mut Scratch) {
    let setup = &scenery.setups[source];
    let (low, high) = ([setup.low[0] as usize, setup.low[1] as usize], [setup.high[0] as usize, setup.high[1] as usize]);
    let (left, right) = (low[0].max(tile.left), high[0].min(tile.left + tile.width - 1));
    let (top, bottom) = (low[1].max(tile.top), high[1].min(tile.top + tile.height - 1));
    if left > right || top > bottom {
        return;
    }
    let narrow = right - left < NARROW && !setup.cut;
    let [a0, b0, c0, a1, b1, c1] = setup.edges;
    let [az, bz, cz] = setup.depth;
    let (shift_x, shift_y) = ((left - low[0]) as i32 as f32, (top - low[1]) as i32 as f32);
    let (offset_x, offset_y) = (S::load(&OFFSET_X), S::load(&OFFSET_Y));
    let mut row0 = S::mul_add(offset_x, S::splat(a0), S::mul_add(offset_y, S::splat(b0), S::splat(c0 + a0 * shift_x + b0 * shift_y)));
    let mut row1 = S::mul_add(offset_x, S::splat(a1), S::mul_add(offset_y, S::splat(b1), S::splat(c1 + a1 * shift_x + b1 * shift_y)));
    let mut row_z = S::mul_add(offset_x, S::splat(az), S::mul_add(offset_y, S::splat(bz), S::splat(cz + az * shift_x + bz * shift_y)));
    let (step0, step1, step_z) = (S::splat(a0), S::splat(a1), S::splat(az));
    let (down0, down1, down_z) = (S::splat(b0), S::splat(b1), S::splat(bz));
    let owner = S::splat_int(source as i32 + 1);
    let mut pixel = (top - tile.top) * TILE + left - tile.left;
    if narrow {
        let rows = bottom + 1 - top;
        let steps = [step0, step1, step_z];
        let downs = [down0, down1, down_z];
        let starts = [row0, row1, row_z];
        match right.saturating_sub(left) {
            0 => fill_narrow::<S, 1>(scratch, pixel, rows, starts, steps, downs, owner),
            1 => fill_narrow::<S, 2>(scratch, pixel, rows, starts, steps, downs, owner),
            2 => fill_narrow::<S, 3>(scratch, pixel, rows, starts, steps, downs, owner),
            3 => fill_narrow::<S, 4>(scratch, pixel, rows, starts, steps, downs, owner),
            4 => fill_narrow::<S, 5>(scratch, pixel, rows, starts, steps, downs, owner),
            5 => fill_narrow::<S, 6>(scratch, pixel, rows, starts, steps, downs, owner),
            _ => fill_narrow::<S, 7>(scratch, pixel, rows, starts, steps, downs, owner),
        }
        return;
    }
    let edges = [(a0, b0, c0 + a0 * shift_x + b0 * shift_y), (a1, b1, c1 + a1 * shift_x + b1 * shift_y)];
    let edges = [edges[0], edges[1], (-a0 - a1, -b0 - b1, 1.0 - edges[0].2 - edges[1].2)];
    for y in top..=bottom {
        let (mut least, mut most) = (0.0f32, (right - left) as i32 as f32);
        for (a, b, c) in edges {
            let best = c + b * (y - top) as i32 as f32 + a.max(0.0) + b.max(0.0) + 1e-3;
            if a > 1e-9 {
                least = least.max(-best / a);
            } else if a < -1e-9 {
                most = most.min(-best / a);
            } else if best < 0.0 {
                most = -1.0;
            }
        }
        if least <= most {
            for column in least as i32 as usize..=most as i32 as usize {
                let along = S::splat(column as i32 as f32);
                let (w0, w1, depth) = (S::mul_add(step0, along, row0), S::mul_add(step1, along, row1), S::mul_add(step_z, along, row_z));
                if setup.cut {
                    let alpha = cut_alpha(scenery, setup, (left + column) as f32 + 0.5, y as f32 + 0.5);
                    let shown = S::above(S::splat(alpha), S::load(&ALPHA_STEPS));
                    cover::<S>(scratch, pixel + column, [S::pick(shown, w0, S::splat(-1.0)), w1], depth, owner);
                } else {
                    cover::<S>(scratch, pixel + column, [w0, w1], depth, owner);
                }
            }
        }
        (row0, row1, row_z) = (row0 + down0, row1 + down1, row_z + down_z);
        pixel += TILE;
    }
}

fn cut_alpha(scenery: &Scenery, setup: &Setup, x: f32, y: f32) -> f32 {
    let scene = scenery.scene;
    let Some(texture) = scene.parts[setup.part as usize >> 1].texture else { return 255.0 };
    let (x, y) = (x - setup.low[0] as f32, y - setup.low[1] as f32);
    let [a0, b0, c0, a1, b1, c1] = setup.edges;
    let (w0, w1) = (a0 * x + b0 * y + c0, a1 * x + b1 * y + c1);
    let corners = scene.triangles[setup.source as usize].map(|index| &scenery.vertices[index as usize].0);
    let weights = [w0.max(0.0) * corners[0][2], w1.max(0.0) * corners[1][2], (1.0 - w0 - w1).max(0.0) * corners[2][2]];
    let inverse = 1.0 / (weights[0] + weights[1] + weights[2]).max(1e-20);
    let coord = |axis: usize| (corners[0][axis] * weights[0] + corners[1][axis] * weights[1] + corners[2][axis] * weights[2]) * inverse;
    scene.textures[texture].alpha(coord(6), coord(7), setup.lod)
}

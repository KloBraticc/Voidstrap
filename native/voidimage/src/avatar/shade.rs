use super::draw::{Placed, Setup, Slots};
use super::lanes::{dot, dot_both, minus, turn_rows, with_lanes, Floats, Integers, Lanes, LANES};
use super::math::{vec3, Vec3};
use super::raster::{Fragment, Tile, TILE};
use super::scene::Scene;
use super::shadow::ShadowMap;
use super::texture::{Level, Texture};
use super::view::{View, CONTACT_SIZE};

const LIGHTS: [[f32; 4]; 3] = [[0.56, 0.33, 0.80, 0.30], [0.58, 0.31, 0.76, 0.33], [0.64, 0.32, 0.70, 0.42]];
const OCCLUSION_RADIUS: f32 = 0.55;
const OCCLUSION_TAPS: usize = 16;
const BACKDROP_RADIUS: f32 = 9.0;
const BACKDROP_TILES: f32 = 4.0;
const PATCH: usize = 16;
const PATCHES: usize = TILE / PATCH + 1;
const BLOCKS: usize = TILE / 2;
const SPARSE_TAPS: usize = 6;
const SOFT_REACH: f32 = 8.0;
const SAMPLES: f32 = LANES as f32;
const NO_FLOATS: Floats = [0.0; LANES];
const WHITE: u32 = u32::MAX;
const ONE_PIXEL: Level = Level { start: 0, width: 1, height: 1 };

const TAPS: [[f32; 2]; OCCLUSION_TAPS] = [
    [0.176_776_7, 0.000_000_0],
    [-0.225_771_5, 0.206_826_5],
    [0.034_555_5, -0.393_771_4],
    [0.284_574_8, 0.371_170_0],
    [-0.522_224_4, -0.092_367_2],
    [0.494_690_3, -0.314_692_7],
    [-0.165_454_0, 0.615_528_2],
    [-0.315_575_2, -0.607_587_3],
    [0.684_648_6, 0.250_012_5],
    [-0.712_247_5, 0.294_029_7],
    [0.343_330_8, -0.733_739_7],
    [0.253_759_0, 0.808_923_0],
    [-0.764_763_1, -0.443_156_2],
    [0.897_125_7, -0.197_270_1],
    [-0.547_471_7, 0.778_797_0],
    [-0.126_534_1, -0.976_083_6],
];

pub struct Shading<'a> {
    pub view: &'a View,
    pub scene: &'a Scene,
    pub setups: &'a [Setup],
    pub vertices: &'a [Placed],
    pub distance: &'a [f32],
    pub shadow: &'a ShadowMap,
    pub backdrop: Option<&'a Texture>,
}

struct Colors([[Floats; TILE * TILE / LANES]; 3]);

impl Colors {
    fn add(&mut self, pixel: usize, color: [f32; 3]) {
        for (channel, value) in self.0.iter_mut().zip(color) {
            channel[pixel / LANES][pixel % LANES] += value;
        }
    }
}

with_lanes! {
    pub unsafe fn shade_tile(shading: &Shading<'_>, tile: &Tile, output: &Slots<'_, u32>) => shade_lanes;
}

#[inline(always)]
unsafe fn shade_lanes<S: Lanes>(shading: &Shading<'_>, tile: &Tile, output: &Slots<'_, u32>) {
    let mut dark = [[0.0f32; BLOCKS]; BLOCKS];
    let on_ground = shade_ground::<S>(shading, tile, &mut dark);
    if !tile.used && !on_ground && shading.backdrop.is_none() {
        for row in 0..tile.height {
            let start = (tile.top + row) * shading.view.width + tile.left;
            output.part(start..start + tile.width).fill(0);
        }
        return;
    }
    let mut colors = Colors([[[0.0; LANES]; TILE * TILE / LANES]; 3]);
    let mut occlusion = [1.0f32; TILE * TILE];
    let batches = tile.fragments.chunks(LANES).map(|batch| (batch, true)).chain(tile.extras.chunks(LANES).map(|batch| (batch, false)));
    for (batch, leads) in batches {
        let shaded = shade_batch::<S>(shading, batch, leads, &mut occlusion);
        for (lane, fragment) in batch.iter().enumerate() {
            colors.add(fragment.pixel as usize, shaded.map(|channel| channel[lane] * fragment.weight));
        }
    }
    let scenery = shading.backdrop.map(|texture| Scenery::new(shading.view, tile, texture));
    let bright = S::splat(255.0);
    let half = S::splat(0.5);
    for row in 0..tile.height {
        let start = (tile.top + row) * shading.view.width + tile.left;
        let pixels = output.part(start..start + tile.width);
        for (group, pixels) in pixels.chunks_mut(LANES).enumerate() {
            let pixel = row * TILE + group * LANES;
            let open: Floats = std::array::from_fn(|lane| tile.open[pixel + lane] as f32 * (1.0 / SAMPLES));
            let open = S::load(&open);
            let mut channels = [S::load(&colors.0[0][pixel / LANES]), S::load(&colors.0[1][pixel / LANES]), S::load(&colors.0[2][pixel / LANES])];
            let mut alpha = bright - open * bright;
            if S::bits(S::above(open, S::splat(0.0))) != 0 {
                let shade: Floats = std::array::from_fn(|lane| dark[row / 2][group * LANES / 2 + lane / 2]);
                let shade = S::load(&shade);
                if let Some(scenery) = &scenery {
                    let light = open * (S::splat(1.0) - shade);
                    let behind = scenery.sample::<S>(row, group * LANES);
                    for (channel, behind) in channels.iter_mut().zip(behind) {
                        *channel = S::mul_add(behind, light, *channel);
                    }
                    alpha = bright;
                } else {
                    alpha = S::mul_add(shade * bright, open, alpha);
                }
            }
            let [red, green, blue] = channels;
            let packed = S::pack(S::min(alpha + half, bright), S::min(red + half, bright), S::min(green + half, bright), S::min(blue + half, bright));
            let mut ready = [0i32; LANES];
            S::store_int(packed, &mut ready);
            pixels.iter_mut().zip(ready).for_each(|(pixel, value)| *pixel = value as u32);
        }
    }
}

#[inline(always)]
fn clamp<S: Lanes>(value: S::F) -> S::F {
    S::min(S::max(value, S::splat(0.0)), S::splat(1.0))
}

#[inline(always)]
fn decode<S: Lanes>(value: S::F) -> S::F {
    let x = value * S::splat(1.0 / 255.0);
    let curve = S::mul_add(x, S::splat(0.750_512_4), S::splat(-1.777_245_4));
    let curve = S::mul_add(curve, x, S::splat(1.769_050_4));
    let curve = S::mul_add(curve, x, S::splat(0.195_015_6));
    x * S::mul_add(curve, x, S::splat(0.066_433_5))
}

#[inline(always)]
fn encode<S: Lanes>(value: S::F) -> S::F {
    let value = S::max(value, S::splat(0.0));
    let knee = S::splat(0.75);
    let bright = S::above(value, knee);
    let value = if S::bits(bright) == 0 { value } else { S::pick(bright, soften::<S>(value - knee), value) };
    let root = S::sqrt(S::sqrt(value));
    let curve = S::mul_add(root, S::splat(-0.136_826_18), S::splat(0.952_576_1));
    let curve = S::mul_add(curve, root, S::splat(0.255_796_43));
    let curve = S::mul_add(curve, root, S::splat(-0.071_761_21));
    S::pick(S::above(value, S::splat(0.003_130_8)), curve, value * S::splat(12.92)) * S::splat(255.0)
}

#[inline(always)]
fn soften<S: Lanes>(over: S::F) -> S::F {
    let over = S::max(over, S::splat(0.0)) * S::splat(4.0);
    let fade = S::mul_add(over, S::splat(1.0 / 120.0), S::splat(1.0 / 24.0));
    let fade = S::mul_add(fade, over, S::splat(1.0 / 6.0));
    let fade = S::mul_add(fade, over, S::splat(0.5));
    let fade = S::mul_add(fade, over, S::splat(1.0));
    let fade = S::mul_add(fade, over, S::splat(1.0));
    S::splat(1.0) - S::div(S::splat(0.25), fade)
}

#[inline(always)]
fn blend_lanes<S: Lanes>(corners: [S::F; 3], weights: [S::F; 3]) -> S::F {
    S::mul_add(corners[0], weights[0], S::mul_add(corners[1], weights[1], corners[2] * weights[2]))
}

#[inline(always)]
unsafe fn shade_batch<S: Lanes>(shading: &Shading<'_>, batch: &[Fragment], leads: bool, occlusions: &mut [f32; TILE * TILE]) -> [Floats; 3] {
    let view = shading.view;
    let scene = shading.scene;
    let mut heads = [&NO_FLOATS; LANES];
    let mut corners = [[&NO_FLOATS; LANES]; 3];
    let (mut px, mut py, mut inner_x, mut inner_y) = ([0.0; LANES], [0.0; LANES], [0.0; LANES], [0.0; LANES]);
    let (mut lod, mut side) = ([0.0; LANES], [1.0; LANES]);
    let mut tint = [[0.0; LANES]; 3];
    let mut textures: [Option<&Texture>; LANES] = [None; LANES];
    for lane in 0..LANES {
        let fragment = &batch[lane.min(batch.len() - 1)];
        let setup = &shading.setups[fragment.setup as usize];
        heads[lane] = &*(setup as *const Setup).cast::<Floats>();
        for (corner, index) in corners.iter_mut().zip(scene.triangles[setup.source as usize]) {
            corner[lane] = &shading.vertices[index as usize].0;
        }
        px[lane] = fragment.x;
        py[lane] = fragment.y;
        inner_x[lane] = fragment.x - setup.low[0] as f32;
        inner_y[lane] = fragment.y - setup.low[1] as f32;
        lod[lane] = setup.lod;
        side[lane] = if setup.part & 1 != 0 { -1.0 } else { 1.0 };
        let part = &scene.parts[setup.part as usize >> 1];
        tint[0][lane] = part.tint.x;
        tint[1][lane] = part.tint.y;
        tint[2][lane] = part.tint.z;
        textures[lane] = part.texture.map(|index| &*scene.textures[index]);
    }
    let (zero, one) = (S::splat(0.0), S::splat(1.0));
    let (px, py, inner_x, inner_y) = (S::load(&px), S::load(&py), S::load(&inner_x), S::load(&inner_y));
    let [a0, b0, c0, a1, b1, c1, _, _] = turn_rows::<S>(heads);
    let (a, b, c) = (turn_rows::<S>(corners[0]), turn_rows::<S>(corners[1]), turn_rows::<S>(corners[2]));
    let w0 = S::mul_add(a0, inner_x, S::mul_add(b0, inner_y, c0));
    let w1 = S::mul_add(a1, inner_x, S::mul_add(b1, inner_y, c1));
    let w2 = S::max(one - w0 - w1, zero);
    let (w0, w1) = (S::max(w0, zero), S::max(w1, zero));
    let whole = w0 + w1 + w2;
    let (w0, w1, w2) = (w0 * a[2], w1 * b[2], w2 * c[2]);
    let inverse = S::div(one, w0 + w1 + w2);
    let weights = [w0, w1, w2];
    let depth = whole * inverse;
    let normal = [blend_lanes::<S>([a[3], b[3], c[3]], weights), blend_lanes::<S>([a[4], b[4], c[4]], weights), blend_lanes::<S>([a[5], b[5], c[5]], weights)];
    let scale = S::div(S::load(&side), S::sqrt(S::max(dot_both::<S>(normal, normal), S::splat(1e-20))));
    let normal = [normal[0] * scale, normal[1] * scale, normal[2] * scale];
    let coords = [blend_lanes::<S>([a[6], b[6], c[6]], weights) * inverse, blend_lanes::<S>([a[7], b[7], c[7]], weights) * inverse];

    let focus = S::splat(1.0 / view.scale);
    let across = (px - S::splat(view.width as f32 * 0.5)) * focus;
    let upward = (S::splat(view.height as f32 * 0.5) - py) * focus;
    let ray = [
        S::mul_add(across, S::splat(view.right.x), S::mul_add(upward, S::splat(view.up.x), S::splat(view.forward.x))),
        S::mul_add(across, S::splat(view.right.y), S::mul_add(upward, S::splat(view.up.y), S::splat(view.forward.y))),
        S::mul_add(across, S::splat(view.right.z), S::mul_add(upward, S::splat(view.up.z), S::splat(view.forward.z))),
    ];
    let world = [S::mul_add(ray[0], depth, S::splat(view.origin.x)), S::mul_add(ray[1], depth, S::splat(view.origin.y)), S::mul_add(ray[2], depth, S::splat(view.origin.z))];
    let reach = S::div(S::splat(-1.0), S::sqrt(dot_both::<S>(ray, ray)));
    let to_eye = [ray[0] * reach, ray[1] * reach, ray[2] * reach];

    let place = [across * depth, upward * depth, depth];
    let facing = [dot::<S>(normal, view.right), dot::<S>(normal, view.up), dot::<S>(normal, view.forward)];
    let mut occlusion = [1.0; LANES];
    if leads {
        S::store(occlude::<S>(shading, px, py, place, facing), &mut occlusion);
        batch.iter().zip(&occlusion).for_each(|(fragment, value)| occlusions[fragment.pixel as usize] = *value);
    } else {
        batch.iter().zip(&mut occlusion).for_each(|(fragment, value)| *value = occlusions[fragment.pixel as usize]);
    }
    let occlusion = S::load(&occlusion);

    let key = clamp::<S>((dot::<S>(normal, view.light) + S::splat(0.2)) * S::splat(1.0 / 1.2));
    let key = if S::bits(S::above(key, zero)) != 0 { key * light_at::<S>(shading, world, normal) } else { key };
    let rise = S::mul_add(normal[1], S::splat(0.5), S::splat(0.5));
    let towards = dot_both::<S>(normal, to_eye);
    let grazing = one - clamp::<S>(towards);
    let rim = grazing * grazing * grazing * clamp::<S>(S::mul_add(dot::<S>(normal, view.rim), S::splat(0.7), S::splat(0.5))) * occlusion;
    let middle = [to_eye[0] + S::splat(view.light.x), to_eye[1] + S::splat(view.light.y), to_eye[2] + S::splat(view.light.z)];
    let shine = clamp::<S>(S::div(dot_both::<S>(normal, middle), S::sqrt(S::max(dot_both::<S>(middle, middle), S::splat(1e-12)))));
    let shine = shine * shine;
    let shine = shine * shine;
    let shine = shine * shine;
    let shine = shine * shine * shine * key * S::splat(0.055);
    let key = key * S::mul_add(occlusion, S::splat(0.45), S::splat(0.55));

    let texels = sample::<S>(&textures, coords, S::load(&lod));
    let mut output = [[0.0; LANES]; 3];
    for (channel, output) in output.iter_mut().enumerate() {
        let [sky, ground, lamp, edge] = LIGHTS[channel];
        let albedo = decode::<S>(texels[channel]) * S::load(&tint[channel]);
        let around = S::mul_add(rise, S::splat(sky - ground), S::splat(ground)) * occlusion;
        let light = S::mul_add(key, S::splat(lamp), around);
        let glow = rim * S::splat(edge) * S::mul_add(albedo, S::splat(0.7), S::splat(0.16));
        let color = S::mul_add(albedo, light, S::mul_add(shine, S::splat(lamp), glow));
        S::store(encode::<S>(color), output);
    }
    output
}

#[inline(always)]
unsafe fn occlude<S: Lanes>(shading: &Shading<'_>, px: S::F, py: S::F, place: [S::F; 3], facing: [S::F; 3]) -> S::F {
    let view = shading.view;
    let (zero, one) = (S::splat(0.0), S::splat(1.0));
    let reach = S::div(S::splat(OCCLUSION_RADIUS * view.scale), place[2]);
    let (width, height) = (S::splat(view.width as f32), S::splat(view.height as f32));
    let (last_x, last_y) = (S::splat((view.width - 1) as f32), S::splat((view.height - 1) as f32));
    let stride = S::splat_int(view.width as i32);
    let focus = S::splat(1.0 / view.scale);
    let (middle_x, middle_y) = (S::splat(0.5 - view.width as f32 * 0.5), S::splat(view.height as f32 * 0.5 - 0.5));
    let fade = S::splat(-1.0 / (OCCLUSION_RADIUS * OCCLUSION_RADIUS * 2.0));
    let mut sum = zero;
    for [tap_x, tap_y] in TAPS {
        let x = S::mul_add(S::splat(tap_x), reach, px);
        let y = S::mul_add(S::splat(tap_y), reach, py);
        let inside = S::both(S::at_least(S::min(x, y), zero), S::both(S::above(width, x), S::above(height, y)));
        let column = S::to_int(S::min(S::max(x, zero), last_x));
        let row = S::to_int(S::min(S::max(y, zero), last_y));
        let distance = S::read(shading.distance.as_ptr(), S::add_int(S::mul_int(row, stride), column));
        let scale = distance * focus;
        let ox = S::mul_add(S::to_float(column) + middle_x, scale, zero - place[0]);
        let oy = S::mul_add(middle_y - S::to_float(row), scale, zero - place[1]);
        let oz = distance - place[2];
        let square = S::mul_add(ox, ox, S::mul_add(oy, oy, oz * oz));
        let weight = S::mul_add(square, fade, one);
        let along = S::mul_add(ox, facing[0], S::mul_add(oy, facing[1], oz * facing[2]));
        let along = S::mul_add(along, S::inverse_root(square + S::splat(1e-4)), S::splat(-0.12));
        let counts = S::both(inside, S::above(S::min(weight, along), zero));
        sum = sum + S::keep(along * weight, counts);
    }
    S::min(S::max(one - sum * S::splat(1.9 / OCCLUSION_TAPS as f32), S::splat(0.15)), one)
}

#[inline(always)]
unsafe fn light_at<S: Lanes>(shading: &Shading<'_>, world: [S::F; 3], normal: [S::F; 3]) -> S::F {
    let view = shading.view;
    let lift = S::splat(view.texel * 2.5);
    let offset = minus::<S>([S::mul_add(normal[0], lift, world[0]), S::mul_add(normal[1], lift, world[1]), S::mul_add(normal[2], lift, world[2])], view.center);
    let texel = S::splat(1.0 / view.texel);
    let middle = S::splat(view.shadow as f32 * 0.5 - 0.5);
    let x = S::mul_add(dot::<S>(offset, view.light_right), texel, middle);
    let y = S::mul_add(dot::<S>(offset, view.light_up), texel, middle);
    let depth = dot::<S>(offset, view.light) + S::splat(view.texel * 1.5);
    let (left, top) = (S::floor(x), S::floor(y));
    let (mut lefts, mut tops) = ([0i32; LANES], [0i32; LANES]);
    S::store_int(S::to_int(left), &mut lefts);
    S::store_int(S::to_int(top), &mut tops);
    let (mut part_x, mut part_y, mut depths) = ([0.0; LANES], [0.0; LANES], [0.0; LANES]);
    S::store(x - left, &mut part_x);
    S::store(y - top, &mut part_y);
    S::store(depth, &mut depths);
    let stride = shading.shadow.stride();
    let last = shading.shadow.size as i32 - 3;
    let columns = (S::load(&[1.0, 1.0, 1.0, 0.0, 1.0, 1.0, 1.0, 0.0]), S::load(&[-1.0, 0.0, 0.0, 1.0, -1.0, 0.0, 0.0, 1.0]));
    let upper = (S::load(&[1.0; LANES]), S::load(&[-1.0, -1.0, -1.0, -1.0, 0.0, 0.0, 0.0, 0.0]));
    let lower = (S::load(&[1.0, 1.0, 1.0, 1.0, 0.0, 0.0, 0.0, 0.0]), S::load(&[0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0]));
    let mut light = [1.0; LANES];
    for lane in 0..LANES {
        let (left, top) = (lefts[lane], tops[lane]);
        if !(1..=last).contains(&left) || !(1..=last).contains(&top) {
            continue;
        }
        let first = shading.shadow.depth.as_ptr().add((top as usize - 1) * stride + left as usize - 1);
        let depth = S::splat(depths[lane]);
        let (tx, ty) = (S::splat(part_x[lane]), S::splat(part_y[lane]));
        let column = S::mul_add(columns.1, tx, columns.0);
        let above = S::keep(S::mul_add(upper.1, ty, upper.0), S::at_least(depth, S::load_pair(first, first.add(stride))));
        let below = S::keep(S::mul_add(lower.1, ty, lower.0), S::at_least(depth, S::load_pair(first.add(stride * 2), first.add(stride * 3))));
        light[lane] = S::sum(column * (above + below)) * (1.0 / 9.0);
    }
    S::load(&light)
}

#[inline(always)]
unsafe fn sample<S: Lanes>(textures: &[Option<&Texture>; LANES], coords: [S::F; 2], lod: S::F) -> [S::F; 3] {
    let mut lods = [0.0; LANES];
    S::store(lod, &mut lods);
    let mut levels = [[ONE_PIXEL; LANES]; 2];
    let mut bases = [[&WHITE as *const u32; LANES]; 2];
    let mut blend = [0.0f32; LANES];
    for lane in 0..LANES {
        let Some(texture) = textures[lane] else { continue };
        let last = texture.levels.len() - 1;
        let lod = lods[lane].clamp(0.0, last as f32);
        let whole = lod as usize;
        blend[lane] = lod - whole as f32;
        for (side, level) in [whole, (whole + 1).min(last)].into_iter().enumerate() {
            let level = texture.levels[level];
            levels[side][lane] = level;
            bases[side][lane] = texture.pixels.as_ptr().add(level.start as usize);
        }
    }
    let limit = S::splat(65536.0);
    let u = S::min(S::max(coords[0], S::splat(0.0) - limit), limit);
    let v = S::min(S::max(coords[1], S::splat(0.0) - limit), limit);
    let (u, v) = (u - S::floor(u), v - S::floor(v));
    let near = sample_level::<S>(&levels[0], &bases[0], u, v);
    if blend.iter().all(|blend| *blend <= 0.02) {
        return near;
    }
    let far = sample_level::<S>(&levels[1], &bases[1], u, v);
    let blend = S::load(&blend);
    [S::mul_add(far[0] - near[0], blend, near[0]), S::mul_add(far[1] - near[1], blend, near[1]), S::mul_add(far[2] - near[2], blend, near[2])]
}

#[inline(always)]
unsafe fn sample_level<S: Lanes>(levels: &[Level; LANES], bases: &[*const u32; LANES], u: S::F, v: S::F) -> [S::F; 3] {
    let widths: Integers = std::array::from_fn(|lane| levels[lane].width as i32);
    let heights: Integers = std::array::from_fn(|lane| levels[lane].height as i32);
    let (widths, heights) = (S::load_int(&widths), S::load_int(&heights));
    let (left, right, tx) = texel_pair::<S>(u, widths);
    let (top, bottom, ty) = texel_pair::<S>(v, heights);
    let (top, bottom) = (S::mul_int(top, widths), S::mul_int(bottom, widths));
    let a = S::fetch(bases, S::add_int(top, left));
    let b = S::fetch(bases, S::add_int(top, right));
    let c = S::fetch(bases, S::add_int(bottom, left));
    let d = S::fetch(bases, S::add_int(bottom, right));
    [mix_texels::<S, 16>([a, b, c, d], tx, ty), mix_texels::<S, 8>([a, b, c, d], tx, ty), mix_texels::<S, 0>([a, b, c, d], tx, ty)]
}

#[inline(always)]
fn texel_pair<S: Lanes>(value: S::F, size: S::I) -> (S::I, S::I, S::F) {
    let at = value * S::to_float(size) - S::splat(0.5);
    let first = S::floor(at);
    let index = S::to_int(first);
    let next = S::min_int(S::add_int(index, S::splat_int(1)), S::add_int(size, S::splat_int(-1)));
    (S::max_int(index, S::splat_int(0)), next, at - first)
}

#[inline(always)]
fn mix_texels<S: Lanes, const SHIFT: i32>(texels: [S::I; 4], tx: S::F, ty: S::F) -> S::F {
    let (a, b) = (S::byte::<SHIFT>(texels[0]), S::byte::<SHIFT>(texels[1]));
    let (c, d) = (S::byte::<SHIFT>(texels[2]), S::byte::<SHIFT>(texels[3]));
    let above = S::mul_add(b - a, tx, a);
    let below = S::mul_add(d - c, tx, c);
    S::mul_add(below - above, ty, above)
}

#[inline(always)]
unsafe fn shade_ground<S: Lanes>(shading: &Shading<'_>, tile: &Tile, dark: &mut [[f32; BLOCKS]; BLOCKS]) -> bool {
    let view = shading.view;
    let drop = view.ground - view.origin.y;
    if drop >= 0.0 {
        return false;
    }
    let mut touched = false;
    let radius = 1.0 / view.ground_radius();
    for (row, line) in dark.iter_mut().enumerate().take(tile.height.div_ceil(2)) {
        let y = (tile.top + row * 2) as f32 + 1.0;
        for start in (0..tile.width.div_ceil(2)).step_by(LANES) {
            let xs: Floats = std::array::from_fn(|lane| (tile.left + (start + lane) * 2) as f32 + 1.0);
            let base = view.ray(view.width as f32 * 0.5, y);
            let across = (S::load(&xs) - S::splat(view.width as f32 * 0.5)) * S::splat(1.0 / view.scale);
            let ray = [S::mul_add(across, S::splat(view.right.x), S::splat(base.x)), S::mul_add(across, S::splat(view.right.y), S::splat(base.y)), S::mul_add(across, S::splat(view.right.z), S::splat(base.z))];
            let falling = S::above(S::splat(-1e-4), ray[1]);
            let length = S::div(S::splat(drop), S::min(ray[1], S::splat(-1e-4)));
            let (x, z) = (S::mul_add(ray[0], length, S::splat(view.origin.x)), S::mul_add(ray[2], length, S::splat(view.origin.z)));
            let (dx, dz) = (x - S::splat(view.center.x), z - S::splat(view.center.z));
            let away = S::mul_add(dx, dx, dz * dz) * S::splat(radius * radius);
            let near = S::bits(S::both(falling, S::above(S::splat(1.0), away)));
            if near == 0 {
                continue;
            }
            let lit = [dx, S::splat(view.ground - view.center.y), dz];
            let light_x = S::mul_add(dot::<S>(lit, view.light_right), S::splat(1.0 / view.texel), S::splat(view.shadow as f32 * 0.5));
            let light_y = S::mul_add(dot::<S>(lit, view.light_up), S::splat(1.0 / view.texel), S::splat(view.shadow as f32 * 0.5));
            let scale = S::splat(view.contact_scale());
            let middle = S::splat(CONTACT_SIZE as f32 * 0.5);
            let (spot_x, spot_z) = (S::mul_add(dx, scale, middle), S::mul_add(dz, scale, middle));
            let near = near & (within::<S>(light_x, light_y, shading.shadow.reach, SOFT_REACH) | within::<S>(spot_x, spot_z, shading.shadow.contact_reach, 1.0));
            if near == 0 {
                continue;
            }
            touched = true;
            let (mut xs, mut zs, mut aways) = ([0.0; LANES], [0.0; LANES], [0.0; LANES]);
            S::store(x, &mut xs);
            S::store(z, &mut zs);
            S::store(away, &mut aways);
            for lane in (0..LANES).filter(|lane| near >> lane & 1 != 0) {
                let Some(value) = line.get_mut(start + lane) else { break };
                let point = vec3(xs[lane], view.ground, zs[lane]);
                let fade = 1.0 - aways[lane];
                let cast = 1.0 - soft_light::<S>(shading, view.to_light(point));
                let spot = view.to_contact(point);
                *value = 1.0 - (1.0 - cast * 0.34 * fade * fade) * (1.0 - shading.shadow.contact_at(spot.x, spot.y) * 0.62 * fade);
            }
        }
    }
    touched
}

#[inline(always)]
fn within<S: Lanes>(x: S::F, y: S::F, [left, top, right, bottom]: [f32; 4], margin: f32) -> u32 {
    let inside_x = S::both(S::above(x, S::splat(left - margin)), S::above(S::splat(right + margin), x));
    let inside_y = S::both(S::above(y, S::splat(top - margin)), S::above(S::splat(bottom + margin), y));
    S::bits(S::both(inside_x, inside_y))
}

#[inline(always)]
unsafe fn soft_light<S: Lanes>(shading: &Shading<'_>, place: Vec3) -> f32 {
    let (x, y) = ((place.x - 0.5) * 0.5, (place.y - 0.5) * 0.5);
    let (left, top) = (x.floor(), y.floor());
    let (tx, ty) = (x - left, y - top);
    let last = (shading.shadow.size / 2 - SPARSE_TAPS) as f32 + 2.0;
    if !(2.0..=last).contains(&left) || !(2.0..=last).contains(&top) {
        return 1.0;
    }
    let (left, top) = (left as usize - 2, top as usize - 2);
    let stride = shading.shadow.sparse_stride();
    let first = shading.shadow.sparse.as_ptr().add(top * stride + left);
    let depth = S::splat(place.z + shading.view.texel * 2.0);
    let columns = S::load(&[1.0 - tx, 1.0, 1.0, 1.0, 1.0, tx, 0.0, 0.0]);
    let mut sum = S::splat(0.0);
    for row in 0..SPARSE_TAPS {
        let weight = match row {
            0 => 1.0 - ty,
            5 => ty,
            _ => 1.0,
        };
        let start = first.add(row * stride);
        sum = sum + S::keep(S::splat(weight), S::at_least(depth, S::load_pair(start, start.add(4))));
    }
    S::sum(sum * columns) * (1.0 / 25.0)
}

#[inline(always)]
fn mirror<S: Lanes>(value: S::F) -> S::F {
    let value = value - S::floor(value * S::splat(0.5)) * S::splat(2.0);
    let value = S::pick(S::above(value, S::splat(1.0)), S::splat(2.0) - value, value);
    S::min(S::max(value, S::splat(0.0)), S::splat(0.999_99))
}

struct Scenery<'a> {
    texture: &'a Texture,
    coords: [[[f32; 2]; PATCHES]; PATCHES],
    lod: f32,
}

impl<'a> Scenery<'a> {
    fn new(view: &View, tile: &Tile, texture: &'a Texture) -> Scenery<'a> {
        let mut coords = [[[0.0; 2]; PATCHES]; PATCHES];
        let radius = view.radius * BACKDROP_RADIUS;
        let turn = std::f32::consts::TAU;
        let offset = view.origin - view.center;
        let mut farthest = 0.01f32;
        for (row, line) in coords.iter_mut().enumerate() {
            for (column, coord) in line.iter_mut().enumerate() {
                let ray = view.ray((tile.left + column * PATCH) as f32, (tile.top + row * PATCH) as f32);
                let a = (ray.x * ray.x + ray.z * ray.z).max(1e-9);
                let b = offset.x * ray.x + offset.z * ray.z;
                let c = offset.x * offset.x + offset.z * offset.z - radius * radius;
                let distance = ((b * b - a * c).max(0.0).sqrt() - b) / a;
                farthest = farthest.max(distance);
                let u = (offset.x + ray.x * distance).atan2(offset.z + ray.z * distance) / turn * BACKDROP_TILES;
                let v = 0.5 - (offset.y + ray.y * distance) / (turn * radius / BACKDROP_TILES);
                *coord = [u, v];
            }
        }
        let first = coords[0][0][0];
        for coord in coords.iter_mut().flatten() {
            coord[0] -= ((coord[0] - first) / BACKDROP_TILES).round() * BACKDROP_TILES;
        }
        let tile_width = turn * radius / BACKDROP_TILES * view.scale / farthest;
        let lod = (texture.levels[0].width as f32 / tile_width).max(1.0).log2();
        Scenery { texture, coords, lod }
    }

    #[inline(always)]
    unsafe fn sample<S: Lanes>(&self, row: usize, column: usize) -> [S::F; 3] {
        let (patch_y, patch_x) = (row / PATCH, column / PATCH);
        let ty = ((row % PATCH) as f32 + 0.5) / PATCH as f32;
        let along: Floats = std::array::from_fn(|lane| ((column % PATCH + lane) as f32 + 0.5) / PATCH as f32);
        let along = S::load(&along);
        let mut ends = [[0.0f32; 2]; 2];
        for (x, end) in ends.iter_mut().enumerate() {
            let (above, below) = (self.coords[patch_y][patch_x + x], self.coords[patch_y + 1][patch_x + x]);
            *end = [above[0] + (below[0] - above[0]) * ty, above[1] + (below[1] - above[1]) * ty];
        }
        let [left, right] = ends;
        let coords = [mirror::<S>(S::mul_add(along, S::splat(right[0] - left[0]), S::splat(left[0]))), mirror::<S>(S::mul_add(along, S::splat(right[1] - left[1]), S::splat(left[1])))];
        sample::<S>(&[Some(self.texture); LANES], coords, S::splat(self.lod))
    }
}

#[cfg(test)]
mod tests {
    use super::super::lanes::Plain;
    use super::super::math::to_linear;
    use super::*;

    fn run(work: impl Fn(PlainF) -> PlainF, value: f32) -> f32 {
        let mut out = [0.0; LANES];
        Plain::store(work(Plain::splat(value)), &mut out);
        out[0]
    }

    type PlainF = <Plain as Lanes>::F;

    #[test]
    fn color_curves_match_the_exact_ones() {
        for step in 0..=255 {
            let value = step as f32;
            let linear = to_linear(value / 255.0);
            assert!((run(encode::<Plain>, run(decode::<Plain>, value).min(0.75)) - run(encode::<Plain>, linear.min(0.75))).abs() < 0.6);
            if linear < 0.75 {
                assert!((run(encode::<Plain>, linear) - value).abs() < 0.2, "{value}");
            }
        }
    }

    #[test]
    fn taps_follow_the_spiral() {
        for (index, [x, y]) in TAPS.into_iter().enumerate() {
            let (sin, cos) = (index as f32 * 2.399_96).sin_cos();
            let length = ((index as f32 + 0.5) / OCCLUSION_TAPS as f32).sqrt();
            assert!((x - cos * length).abs() < 1e-3 && (y - sin * length).abs() < 1e-3, "{index} {} {}", cos * length, sin * length);
        }
    }
}

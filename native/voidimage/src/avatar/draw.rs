use super::animation::Act;
use super::crew::Crew;
use super::lanes::{dot, minus, turn_rows, with_lanes, Floats, Lanes, LANES};
use super::math::Matrix;
use super::raster::{self, Tile, TILE};
use super::scene::{Bend, Scene, Vertex};
use super::shade;
use super::shadow::{self, ShadowMap};
use super::sprites::Particles;
use super::texture::Texture;
use super::view::{Camera, View};
use std::marker::PhantomData;
use std::ops::Range;
use std::sync::Arc;

const LARGE_PICTURE: usize = 480;
const LARGE_SHADOW: usize = 512;
const SMALL_SHADOW: usize = 320;
const VERTEX_CHUNK: usize = 2048;
const TRIANGLE_CHUNK: usize = 2048;
const SHADOW_ROWS: usize = 40;
const CONTACT_PAUSE: f64 = 1.0 / 20.0;
pub const FAR: f32 = 1e9;

#[derive(Clone, Copy)]
#[repr(C, align(32))]
pub struct Placed(pub Floats);

#[derive(Clone, Copy, Default)]
#[repr(C, align(64))]
pub struct Setup {
    pub edges: [f32; 6],
    pub lod: f32,
    pub part: u32,
    pub depth: [f32; 3],
    pub source: u32,
    pub low: [u16; 2],
    pub high: [u16; 2],
    pub cut: bool,
}

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Caster {
    pub edges: [f32; 6],
    pub depth: [f32; 3],
    pub source: u32,
    pub low: [u16; 2],
    pub high: [u16; 2],
}

pub struct Slots<'a, T> {
    first: *mut T,
    count: usize,
    owner: PhantomData<&'a mut [T]>,
}

unsafe impl<T: Send> Sync for Slots<'_, T> {}

impl<'a, T> Slots<'a, T> {
    pub fn new(values: &'a mut [T]) -> Slots<'a, T> {
        Slots { first: values.as_mut_ptr(), count: values.len(), owner: PhantomData }
    }

    #[allow(clippy::mut_from_ref)]
    pub unsafe fn part(&self, range: Range<usize>) -> &mut [T] {
        assert!(range.start <= range.end && range.end <= self.count);
        std::slice::from_raw_parts_mut(self.first.add(range.start), range.len())
    }

    #[allow(clippy::mut_from_ref)]
    pub unsafe fn one(&self, index: usize) -> &mut T {
        &mut self.part(index..index + 1)[0]
    }
}

#[derive(Default)]
pub struct Lists {
    heads: Vec<(u32, u32)>,
    entries: Vec<(u32, u32)>,
}

pub const NOTHING: u32 = u32::MAX;

impl Lists {
    fn clear(&mut self, count: usize) {
        self.heads.clear();
        self.heads.resize(count, (NOTHING, NOTHING));
        self.entries.clear();
    }

    fn add(&mut self, list: usize, value: u32) {
        let entry = self.entries.len() as u32;
        self.entries.push((value, NOTHING));
        let (head, tail) = &mut self.heads[list];
        if *head == NOTHING {
            *head = entry;
        } else {
            self.entries[*tail as usize].1 = entry;
        }
        *tail = entry;
    }

    #[inline(always)]
    pub fn iter(&self, list: usize) -> impl Iterator<Item = u32> + '_ {
        let mut next = self.heads[list].0;
        std::iter::from_fn(move || {
            if next == NOTHING {
                return None;
            }
            let (value, after) = self.entries[next as usize];
            next = after;
            Some(value)
        })
    }

    pub fn is_empty(&self, list: usize) -> bool {
        self.heads[list].0 == NOTHING
    }
}

#[derive(Default)]
pub struct Chunk {
    pub tiles: Lists,
    pub shadow: Lists,
    pub casters: Vec<Caster>,
}

struct VertexJob {
    part: usize,
    range: Range<usize>,
    low: f32,
    lit: [f32; 4],
}

pub struct Renderer {
    scene: Arc<Scene>,
    particles: Particles,
    contact_wait: f64,
    vertex_jobs: Vec<VertexJob>,
    vertices: Vec<Placed>,
    lit: [Vec<f32>; 3],
    setups: Vec<Setup>,
    chunks: Vec<Chunk>,
    shadow: ShadowMap,
    tiles: Vec<Tile>,
    distance: Vec<f32>,
}

pub struct Target<'a> {
    pub pixels: &'a mut [u32],
    pub width: usize,
    pub height: usize,
}

#[derive(Default)]
pub struct Moment<'a> {
    pub time: f64,
    pub act: Option<Act<'a>>,
}

impl Renderer {
    pub fn new(scene: Arc<Scene>) -> Renderer {
        let count = scene.vertices.len();
        let mut vertex_jobs = Vec::new();
        for (part, piece) in scene.parts.iter().enumerate() {
            for start in piece.vertices.clone().step_by(VERTEX_CHUNK) {
                vertex_jobs.push(VertexJob { part, range: start..piece.vertices.end.min(start + VERTEX_CHUNK), low: 0.0, lit: [0.0; 4] });
            }
        }
        let triangles = scene.triangles.len();
        Renderer {
            particles: Particles::new(&scene.effects),
            contact_wait: 0.0,
            vertex_jobs,
            vertices: vec![Placed([0.0; LANES]); count.next_multiple_of(LANES)],
            lit: std::array::from_fn(|_| vec![0.0; count.next_multiple_of(LANES)]),
            setups: vec![Setup::default(); triangles],
            chunks: (0..triangles.div_ceil(TRIANGLE_CHUNK)).map(|_| Chunk::default()).collect(),
            shadow: ShadowMap::default(),
            tiles: Vec::new(),
            distance: Vec::new(),
            scene,
        }
    }

    pub fn render(&mut self, target: Target, camera: &Camera, moment: Moment, elapsed: f64, backdrop: Option<&Texture>, crew: &mut Crew) {
        let Target { pixels, width, height } = target;
        assert!(width > 0 && height > 0 && width <= u16::MAX as usize && height <= u16::MAX as usize && pixels.len() >= width * height);
        let scene = self.scene.clone();
        let size = if width.max(height) > LARGE_PICTURE { LARGE_SHADOW } else { SMALL_SHADOW };
        self.shadow.resize(size);
        let view = View::new(camera, width, height, size, &scene);
        let pose = scene.pose(moment.time, moment.act.as_ref());
        self.place(&scene, &view, &pose, crew);
        let columns = width.div_ceil(TILE);
        let rows = height.div_ceil(TILE);
        if self.distance.len() != width * height {
            self.distance = vec![FAR; width * height];
            self.tiles = (0..columns * rows).map(|index| Tile::new(index % columns * TILE, index / columns * TILE, width, height)).collect();
        }
        let bands = size.div_ceil(SHADOW_ROWS);
        let grid = Grid { columns, tiles: columns * rows, bands };
        self.set_up(&scene, &view, &grid, crew);
        self.contact_wait -= elapsed;
        let touches = self.contact_wait <= 0.0;
        if touches {
            self.contact_wait = CONTACT_PAUSE;
        }
        self.rasterize(&scene, &view, &grid, touches, crew);
        if touches {
            self.shadow.measure_contact();
        }
        let shading = shade::Shading { view: &view, scene: &scene, setups: &self.setups, vertices: &self.vertices, distance: &self.distance, shadow: &self.shadow, backdrop };
        let output = Slots::new(pixels);
        let tiles = &self.tiles;
        crew.run(tiles.len(), &|index| unsafe { shade::shade_tile(&shading, &tiles[index], &output) });
        if !self.particles.is_empty() {
            self.particles.advance(elapsed as f32, &pose);
            self.particles.draw(pixels, &self.distance, &view);
        }
    }

    fn place(&mut self, scene: &Scene, view: &View, pose: &[Matrix], crew: &mut Crew) {
        let matrices: Vec<Matrix> = scene.parts.iter().map(|part| part.place(pose)).collect();
        let [x, y, z] = &mut self.lit;
        let output = Output { vertices: Slots::new(&mut self.vertices), lit: [Slots::new(x), Slots::new(y), Slots::new(z)] };
        let count = self.vertex_jobs.len();
        let jobs = Slots::new(&mut self.vertex_jobs);
        crew.run(count, &|index| unsafe {
            let job = jobs.one(index);
            let bends = scene.parts[job.part].bends.map(|start| start + job.range.start - scene.parts[job.part].vertices.start);
            (job.low, job.lit) = place_vertices(scene, view, pose, &matrices[job.part], bends, job.range.clone(), &output);
        });
    }

    fn set_up(&mut self, scene: &Scene, view: &View, grid: &Grid, crew: &mut Crew) {
        let count = self.chunks.len();
        let chunks = Slots::new(&mut self.chunks);
        let setups = Slots::new(&mut self.setups);
        let stock = Stock { scene, view, grid, vertices: &self.vertices, lit: &self.lit };
        crew.run(count, &|index| unsafe {
            let range = index * TRIANGLE_CHUNK..scene.triangles.len().min((index + 1) * TRIANGLE_CHUNK);
            let first = range.start;
            set_up_triangles(&stock, first, setups.part(range), chunks.one(index));
        });
    }

    fn rasterize(&mut self, scene: &Scene, view: &View, grid: &Grid, touches: bool, crew: &mut Crew) {
        let mut near_ground = vec![f32::MAX; scene.parts.len()];
        for job in &self.vertex_jobs {
            near_ground[job.part] = near_ground[job.part].min(job.low);
        }
        self.shadow.reach = self.vertex_jobs.iter().fold([f32::MAX, f32::MAX, f32::MIN, f32::MIN], |all, job| [all[0].min(job.lit[0]), all[1].min(job.lit[1]), all[2].max(job.lit[2]), all[3].max(job.lit[3])]);
        let casters = shadow::Casters { scene, view, lit: &self.lit, chunks: &self.chunks };
        let (map, contact) = self.shadow.split();
        let contact = Slots::new(contact);
        let distance = Slots::new(&mut self.distance);
        let count = self.tiles.len();
        let tiles = Slots::new(&mut self.tiles);
        let pictures = raster::Scenery { scene, setups: &self.setups, vertices: &self.vertices, chunks: &self.chunks, width: view.width };
        crew.run(1 + grid.bands + count, &|index| unsafe {
            if index == 0 {
                if touches {
                    shadow::draw_contact(&casters, &near_ground, contact.part(0..shadow::CONTACT_AREA));
                }
            } else if index <= grid.bands {
                let band = index - 1;
                shadow::draw_band(&casters, &map, band, band * SHADOW_ROWS..view.shadow.min((band + 1) * SHADOW_ROWS));
            } else {
                let tile = index - 1 - grid.bands;
                raster::draw_tile(&pictures, tile, tiles.one(tile), &distance);
            }
        });
    }
}

struct Output<'a> {
    vertices: Slots<'a, Placed>,
    lit: [Slots<'a, f32>; 3],
}

struct Grid {
    columns: usize,
    tiles: usize,
    bands: usize,
}

with_lanes! {
    unsafe fn place_vertices(scene: &Scene, view: &View, pose: &[Matrix], matrix: &Matrix, bends: Option<usize>, range: Range<usize>, output: &Output<'_>) -> (f32, [f32; 4]) => place_lanes;
}

#[inline(always)]
fn move_lanes<S: Lanes>(matrix: &Matrix, v: [S::F; 3]) -> [S::F; 3] {
    let Matrix { x, y, z, .. } = matrix;
    [
        S::mul_add(v[0], S::splat(x.x), S::mul_add(v[1], S::splat(y.x), v[2] * S::splat(z.x))),
        S::mul_add(v[0], S::splat(x.y), S::mul_add(v[1], S::splat(y.y), v[2] * S::splat(z.y))),
        S::mul_add(v[0], S::splat(x.z), S::mul_add(v[1], S::splat(y.z), v[2] * S::splat(z.z))),
    ]
}

#[inline(always)]
unsafe fn place_lanes<S: Lanes>(scene: &Scene, view: &View, pose: &[Matrix], matrix: &Matrix, bends: Option<usize>, range: Range<usize>, output: &Output<'_>) -> (f32, [f32; 4]) {
    let texel = S::splat(1.0 / view.texel);
    let middle = S::splat(view.shadow as f32 * 0.5);
    let scale = S::splat(view.scale);
    let (half_width, half_height) = (S::splat(view.width as f32 * 0.5), S::splat(view.height as f32 * 0.5));
    let vertices = &scene.vertices[range.clone()];
    let placed = output.vertices.part(range.clone());
    let light = [output.lit[0].part(range.clone()), output.lit[1].part(range.clone()), output.lit[2].part(range.clone())];
    let mut low = S::splat(f32::MAX);
    let (mut least, mut most) = ([low; 2], [S::splat(f32::MIN); 2]);
    let mut rows = [[0.0f32; LANES]; LANES];
    for start in (0..vertices.len()).step_by(LANES) {
        let count = (vertices.len() - start).min(LANES);
        for (lane, row) in rows[..count].iter_mut().enumerate() {
            *row = match bends {
                Some(first) => bend(&vertices[start + lane], &scene.bends[first + start + lane], pose),
                None => *(&vertices[start + lane] as *const Vertex).cast::<Floats>(),
            };
        }
        for lane in count..LANES {
            rows[lane] = rows[0];
        }
        let [px, py, pz, nx, ny, nz, u, v] = turn_rows::<S>([&rows[0], &rows[1], &rows[2], &rows[3], &rows[4], &rows[5], &rows[6], &rows[7]]);
        let (mut point, mut normal) = ([px, py, pz], [nx, ny, nz]);
        if bends.is_none() {
            let [x, y, z] = move_lanes::<S>(matrix, point);
            point = [x + S::splat(matrix.origin.x), y + S::splat(matrix.origin.y), z + S::splat(matrix.origin.z)];
            normal = move_lanes::<S>(matrix, normal);
        }
        low = S::min(low, point[1]);
        let (seen, lit) = (minus::<S>(point, view.origin), minus::<S>(point, view.center));
        let distance = dot::<S>(seen, view.forward);
        let inverse = S::keep(S::div(S::splat(1.0), distance), S::above(distance, S::splat(0.01)));
        let x = S::mul_add(dot::<S>(seen, view.right) * scale, inverse, half_width);
        let y = half_height - dot::<S>(seen, view.up) * scale * inverse;
        let [a, b, c, d, e, f, g, h] = S::turn([x, y, inverse, normal[0], normal[1], normal[2], u, v]);
        for (row, line) in rows.iter_mut().zip([a, b, c, d, e, f, g, h]) {
            S::store(line, row);
        }
        for (slot, row) in placed[start..].iter_mut().zip(&rows) {
            slot.0 = *row;
        }
        let light_x = S::mul_add(dot::<S>(lit, view.light_right), texel, middle);
        let light_y = S::mul_add(dot::<S>(lit, view.light_up), texel, middle);
        least = [S::min(least[0], light_x), S::min(least[1], light_y)];
        most = [S::max(most[0], light_x), S::max(most[1], light_y)];
        S::store(light_x, &mut rows[0]);
        S::store(light_y, &mut rows[1]);
        S::store(dot::<S>(lit, view.light), &mut rows[2]);
        light[0][start..start + count].copy_from_slice(&rows[0][..count]);
        light[1][start..start + count].copy_from_slice(&rows[1][..count]);
        light[2][start..start + count].copy_from_slice(&rows[2][..count]);
    }
    let none = S::splat(0.0);
    let smallest = |value: S::F| -S::greatest(none - value);
    (smallest(low), [smallest(least[0]), smallest(least[1]), S::greatest(most[0]), S::greatest(most[1])])
}

#[inline(always)]
fn bend(vertex: &Vertex, bend: &Bend, pose: &[Matrix]) -> Floats {
    let first = &pose[bend.bones[0] as usize];
    let (mut point, mut normal) = (first.point(vertex.position), first.direction(vertex.normal));
    if bend.weight < 1.0 {
        let second = &pose[bend.bones[1] as usize];
        let (other, turned) = (second.point(bend.position), second.direction(bend.normal));
        point = other + (point - other) * bend.weight;
        normal = turned + (normal - turned) * bend.weight;
    }
    [point.x, point.y, point.z, normal.x, normal.y, normal.z, vertex.coord[0], vertex.coord[1]]
}

with_lanes! {
    unsafe fn set_up_triangles(stock: &Stock<'_>, first: usize, setups: &mut [Setup], chunk: &mut Chunk) => set_up_lanes;
}

struct Stock<'a> {
    scene: &'a Scene,
    view: &'a View,
    grid: &'a Grid,
    vertices: &'a [Placed],
    lit: &'a [Vec<f32>; 3],
}

#[inline(always)]
fn quick_log2(value: f32) -> f32 {
    let bits = value.to_bits();
    let whole = (bits >> 23) as i32 - 127;
    let part = f32::from_bits(bits & 0x007F_FFFF | 0x3F80_0000);
    whole as f32 + (-0.344_845 * part + 2.024_658) * part - 1.674_873
}

#[inline(always)]
fn least<S: Lanes>(values: [S::F; 3]) -> S::F {
    S::min(S::min(values[0], values[1]), values[2])
}

#[inline(always)]
fn most<S: Lanes>(values: [S::F; 3]) -> S::F {
    S::max(S::max(values[0], values[1]), values[2])
}

#[inline(always)]
fn area_of<S: Lanes>(x: [S::F; 3], y: [S::F; 3]) -> S::F {
    (x[1] - x[0]) * (y[2] - y[0]) - (y[1] - y[0]) * (x[2] - x[0])
}

struct Plane<S: Lanes>([S::F; 9]);

impl<S: Lanes> Plane<S> {
    #[inline(always)]
    fn new([x, y, z]: [[S::F; 3]; 3], area: S::F, left: S::F, top: S::F) -> Plane<S> {
        let inverse = S::div(S::splat(1.0), area);
        let (a0, b0) = ((y[1] - y[2]) * inverse, (x[2] - x[1]) * inverse);
        let (a1, b1) = ((y[2] - y[0]) * inverse, (x[0] - x[2]) * inverse);
        let c0 = S::mul_add(a0, left - x[0], S::mul_add(b0, top - y[0], S::splat(1.0)));
        let c1 = S::mul_add(a1, left - x[1], S::mul_add(b1, top - y[1], S::splat(1.0)));
        let (near, next) = (z[0] - z[2], z[1] - z[2]);
        let (az, bz) = (S::mul_add(a0, near, a1 * next), S::mul_add(b0, near, b1 * next));
        let cz = S::mul_add(c0, near, S::mul_add(c1, next, z[2]));
        Plane([a0, b0, c0, a1, b1, c1, az, bz, cz])
    }

    #[inline(always)]
    fn store(self, to: &mut [Floats; 9]) {
        for (value, to) in self.0.into_iter().zip(to) {
            S::store(value, to);
        }
    }
}

#[inline(always)]
unsafe fn read_corners<S: Lanes>(base: *const f32, corners: [S::I; 3]) -> [S::F; 3] {
    [S::read(base, corners[0]), S::read(base, corners[1]), S::read(base, corners[2])]
}

#[inline(always)]
unsafe fn set_up_lanes<S: Lanes>(stock: &Stock<'_>, first: usize, setups: &mut [Setup], chunk: &mut Chunk) {
    let Stock { scene, view, grid, vertices, lit } = stock;
    chunk.tiles.clear(grid.tiles);
    chunk.shadow.clear(grid.bands);
    chunk.casters.clear();
    let (zero, half) = (S::splat(0.0), S::splat(0.5));
    let (width, height) = (S::splat(view.width as f32), S::splat(view.height as f32));
    let shadow_last = S::splat(view.shadow as f32 - 1.0);
    let smallest = S::splat(1e-7);
    let (sample_scale, sample_gap) = (S::splat(8.0), half);
    let triangles = &scene.triangles[first..first + setups.len()];
    let faces = &scene.faces[first..first + setups.len()];
    for start in (0..triangles.len()).step_by(LANES) {
        let count = (triangles.len() - start).min(LANES);
        let mut corners = [[0i32; LANES]; 3];
        let mut one_sided = [0.0f32; LANES];
        for lane in 0..LANES {
            let index = start + lane.min(count - 1);
            let [a, b, c] = triangles[index];
            corners[0][lane] = a as i32;
            corners[1][lane] = b as i32;
            corners[2][lane] = c as i32;
            one_sided[lane] = faces[index].one_sided as i32 as f32;
        }
        let one_sided = S::load(&one_sided);
        let used = (1u32 << count) - 1;
        let places = [S::load_int(&corners[0]), S::load_int(&corners[1]), S::load_int(&corners[2])];
        let (x, y) = (read_corners::<S>(lit[0].as_ptr(), places), read_corners::<S>(lit[1].as_ptr(), places));
        let area = area_of::<S>(x, y);
        let size = S::pick(S::above(one_sided, zero), zero - area, S::max(area, zero - area));
        let (top, bottom) = (S::max(S::ceil(least::<S>(y) - half), zero), S::min(S::floor(most::<S>(y) - half), shadow_last));
        let (left, right) = (S::ceil(least::<S>(x) - half), S::floor(most::<S>(x) - half));
        let casts = S::both(S::above(size, smallest), S::both(S::at_least(bottom, top), S::at_least(right, left)));
        let mut casting = S::bits(casts) & used;
        if casting != 0 {
            let z = read_corners::<S>(lit[2].as_ptr(), places);
            let (left, right) = (S::min(S::max(left, zero), shadow_last), S::max(S::min(right, shadow_last), zero));
            let plane = Plane::<S>::new([x, y, z], area, left + half, top + half);
            let mut values = [[0.0f32; LANES]; 9];
            plane.store(&mut values);
            let mut sides = [[0i32; LANES]; 4];
            for (value, to) in [left, top, right, bottom].into_iter().zip(&mut sides) {
                S::store_int(S::to_int(value), to);
            }
            while casting != 0 {
                let lane = casting.trailing_zeros() as usize;
                casting &= casting - 1;
                let index = chunk.casters.len() as u32;
                chunk.casters.push(Caster {
                    edges: [values[0][lane], values[1][lane], values[2][lane], values[3][lane], values[4][lane], values[5][lane]],
                    depth: [values[6][lane], values[7][lane], values[8][lane]],
                    source: (first + start + lane) as u32,
                    low: [sides[0][lane] as u16, sides[1][lane] as u16],
                    high: [sides[2][lane] as u16, sides[3][lane] as u16],
                });
                for band in sides[1][lane] as usize / SHADOW_ROWS..=sides[3][lane] as usize / SHADOW_ROWS {
                    chunk.shadow.add(band, index);
                }
            }
        }

        let step = S::splat_int(LANES as i32);
        let places = [S::mul_int(places[0], step), S::mul_int(places[1], step), S::mul_int(places[2], step)];
        let base = vertices.as_ptr().cast::<f32>();
        let (x, y) = (read_corners::<S>(base, places), read_corners::<S>(base.add(1), places));
        let z = read_corners::<S>(base.add(2), places);
        let area = area_of::<S>(x, y);
        let size = S::pick(S::above(one_sided, zero), zero - area, S::max(area, zero - area));
        let (left, right) = (least::<S>(x), most::<S>(x));
        let (top, bottom) = (least::<S>(y), most::<S>(y));
        let on_samples = S::both(
            S::at_least(S::floor(right * sample_scale - sample_gap), S::ceil(left * sample_scale - sample_gap)),
            S::at_least(S::floor(bottom * sample_scale - sample_gap), S::ceil(top * sample_scale - sample_gap)),
        );
        let on_screen = S::both(S::both(S::at_least(right, zero), S::at_least(bottom, zero)), S::both(S::above(width, left), S::above(height, top)));
        let in_front = S::both(S::above(least::<S>(z), zero), S::above(size, smallest));
        let mut seen = S::bits(S::both(S::both(on_samples, on_screen), in_front)) & used;
        if seen == 0 {
            continue;
        }
        let (low_x, low_y) = (S::floor(S::max(left, zero)), S::floor(S::max(top, zero)));
        let (high_x, high_y) = (S::min(right, width - S::splat(1.0)), S::min(bottom, height - S::splat(1.0)));
        let plane = Plane::<S>::new([x, y, z], area, low_x, low_y);
        let mut values = [[0.0f32; LANES]; 9];
        plane.store(&mut values);
        let mut inverses = [0.0; LANES];
        S::store(S::div(S::splat(1.0), area), &mut inverses);
        let mut sides = [[0i32; LANES]; 4];
        for (value, to) in [low_x, low_y, high_x, high_y].into_iter().zip(&mut sides) {
            S::store_int(S::to_int(value), to);
        }
        while seen != 0 {
            let lane = seen.trailing_zeros() as usize;
            seen &= seen - 1;
            let index = start + lane;
            let face = &faces[index];
            let source = (first + index) as u32;
            let inverse = inverses[lane];
            let (low, high) = ([sides[0][lane] as usize, sides[1][lane] as usize], [sides[2][lane] as usize, sides[3][lane] as usize]);
            setups[index] = Setup {
                edges: [values[0][lane], values[1][lane], values[2][lane], values[3][lane], values[4][lane], values[5][lane]],
                lod: if face.texels > 0.0 { 0.5 * quick_log2(face.texels * inverse.abs()) - 0.35 } else { 0.0 },
                part: (face.part as u32) << 1 | (inverse > 0.0) as u32,
                depth: [values[6][lane], values[7][lane], values[8][lane]],
                source,
                low: [low[0] as u16, low[1] as u16],
                high: [high[0] as u16, high[1] as u16],
                cut: face.cut,
            };
            for row in low[1] / TILE..=high[1] / TILE {
                for column in low[0] / TILE..=high[0] / TILE {
                    chunk.tiles.add(row * grid.columns + column, source);
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::super::motion;
    use super::super::scene::sample;
    use super::*;

    fn draw(helpers: usize, width: usize, height: usize) -> Vec<u32> {
        let scene = Arc::new(sample());
        let camera = motion::resting_camera(&scene, height as f64 / width as f64);
        let mut pixels = vec![1; width * height];
        Renderer::new(scene).render(Target { pixels: &mut pixels, width, height }, &camera, Moment::default(), 0.0, None, &mut Crew::new(helpers));
        pixels
    }

    #[test]
    fn draws_the_front_and_leaves_the_rest_open() {
        let (width, height) = (151, 97);
        let pixels = draw(0, width, height);
        let middle = pixels[height / 2 * width + width / 2];
        assert_eq!(middle >> 24, 255);
        assert!(middle >> 16 & 255 > middle >> 8 & 255 && middle >> 8 & 255 > middle & 255, "{middle:08X}");
        assert_eq!(pixels[0], 0);
        assert_eq!(pixels[width - 1], 0);
    }

    #[test]
    fn several_threads_draw_the_same_picture() {
        assert!(draw(0, 300, 260) == draw(3, 300, 260));
    }
}

use super::math::{Bounds, Frame, Vec3};
use super::mesh::Mesh;
use super::work::{self, QuickMap};

const NEIGHBORS: usize = 6;
const MINIMUM_MATCHES: usize = 24;
const KEY_SCALE: f64 = 10000.0;
const CELLS: f32 = 20.0;
const CHUNK: usize = 256;

#[derive(Clone, Copy)]
pub struct CagePoint {
    pub position: Vec3,
    pub bone: u16,
}

#[derive(Clone, Copy, Debug)]
pub struct Owner {
    pub first: u16,
    pub second: u16,
    pub weight: f32,
}

pub type Cage = QuickMap<(i32, i32), CagePoint>;

pub fn key(coord: [f32; 2]) -> (i32, i32) {
    let place = |value: f32| (value as f64 * KEY_SCALE).round_ties_even() as i32;
    (place(coord[0]), place(coord[1]))
}

pub fn wrap(clothing: &Mesh, scale: Vec3, reference: &Mesh, origin: &Frame, body: &Cage, fallback: u16) -> Option<(Vec<Vec3>, Vec<Owner>)> {
    let origin = origin.matrix();
    let points: Vec<Vec3> = reference.positions.iter().map(|p| origin.point(*p)).collect();
    let targets: Vec<Option<&CagePoint>> = reference.coords.iter().map(|coord| body.get(&key(*coord))).collect();
    let moves: Vec<Option<Vec3>> = points.iter().zip(&targets).map(|(point, target)| target.map(|target| target.position - *point)).collect();
    let matches = moves.iter().flatten().count();
    if matches < MINIMUM_MATCHES {
        return None;
    }
    let mean = moves.iter().flatten().fold(Vec3::ZERO, |sum, step| sum + *step) * (1.0 / matches as f32);
    let moves: Vec<Vec3> = moves.into_iter().map(|step| step.unwrap_or(mean)).collect();
    let grid = Grid::new(&points);
    let placed = work::map_chunks(clothing.positions.len(), CHUNK, |index| {
        let point = clothing.positions[index].times(scale);
        let mut shift = Vec3::ZERO;
        let mut total = 0.0;
        let mut owners: [Option<(u16, f32)>; 2] = [None; 2];
        for (near, distance) in grid.nearest(point) {
            let weight = 1.0 / (distance + 1e-6);
            shift += moves[near] * weight;
            total += weight;
            let Some(target) = targets[near] else { continue };
            if let Some(slot) = owners.iter_mut().find(|slot| slot.is_none_or(|(bone, _)| bone == target.bone)) {
                *slot = Some((target.bone, slot.map_or(0.0, |(_, sum)| sum) + weight));
            }
        }
        let position = point + if total > 0.0 { shift * (1.0 / total) } else { mean };
        let (first, first_weight) = owners[0].unwrap_or((fallback, 1.0));
        let (second, second_weight) = owners[1].unwrap_or((first, 0.0));
        (position, Owner { first, second, weight: first_weight / (first_weight + second_weight) })
    });
    Some(placed.into_iter().unzip())
}

pub fn grow(body: &mut Cage, inner: &Mesh, inner_origin: &Frame, outer: &Mesh, outer_origin: &Frame) {
    let (inner_origin, outer_origin) = (inner_origin.matrix(), outer_origin.matrix());
    let mut starts: QuickMap<(i32, i32), Vec3> = inner.coords.iter().zip(&inner.positions).map(|(coord, p)| (key(*coord), inner_origin.point(*p))).collect();
    for (coord, position) in outer.coords.iter().zip(&outer.positions) {
        let key = key(*coord);
        if let (Some(start), Some(point)) = (starts.remove(&key), body.get_mut(&key)) {
            point.position += outer_origin.point(*position) - start;
        }
    }
}

pub fn smooth_normals(positions: &[Vec3], source: &Mesh) -> Vec<Vec3> {
    let mut sums: QuickMap<([u32; 3], [u32; 3]), Vec3> = QuickMap::default();
    let corner = |index: u32| (source.positions[index as usize].bits(), source.normals[index as usize].bits());
    for triangle in &source.triangles {
        let [a, b, c] = triangle.map(|index| index as usize);
        let mut face = (positions[b] - positions[a]).cross(positions[c] - positions[a]);
        if face.dot(source.normals[a] + source.normals[b] + source.normals[c]) < 0.0 {
            face = -face;
        }
        for index in triangle {
            *sums.entry(corner(*index)).or_default() += face;
        }
    }
    (0..positions.len())
        .map(|index| {
            let sum = sums.get(&corner(index as u32)).copied().unwrap_or_default();
            if sum.length_squared() < 1e-18 {
                source.normals[index]
            } else {
                sum * (1.0 / sum.length())
            }
        })
        .collect()
}

struct Grid {
    low: Vec3,
    cell: f32,
    size: [i32; 3],
    starts: Vec<u32>,
    points: Vec<(Vec3, u32)>,
}

impl Grid {
    fn new(points: &[Vec3]) -> Grid {
        let mut bounds = Bounds::EMPTY;
        points.iter().for_each(|point| bounds.add(*point));
        let extent = bounds.size();
        let cell = (extent.x.max(extent.y).max(extent.z) / CELLS).max(1e-4);
        let size = [extent.x, extent.y, extent.z].map(|length| (length / cell) as i32 + 1);
        let mut grid = Grid { low: bounds.low, cell, size, starts: vec![0; (size[0] * size[1] * size[2]) as usize + 2], points: vec![(Vec3::ZERO, 0); points.len()] };
        let slots: Vec<usize> = points.iter().map(|point| grid.slot(grid.place(*point))).collect();
        slots.iter().for_each(|slot| grid.starts[slot + 2] += 1);
        for slot in 2..grid.starts.len() {
            grid.starts[slot] += grid.starts[slot - 1];
        }
        for (index, slot) in slots.iter().enumerate() {
            let next = &mut grid.starts[slot + 1];
            grid.points[*next as usize] = (points[index], index as u32);
            *next += 1;
        }
        grid
    }

    fn place(&self, point: Vec3) -> [i32; 3] {
        let offset = point - self.low;
        let axis = |value: f32, size: i32| ((value / self.cell) as i32).clamp(0, size - 1);
        [axis(offset.x, self.size[0]), axis(offset.y, self.size[1]), axis(offset.z, self.size[2])]
    }

    fn slot(&self, cell: [i32; 3]) -> usize {
        ((cell[2] * self.size[1] + cell[1]) * self.size[0] + cell[0]) as usize
    }

    fn nearest(&self, point: Vec3) -> impl Iterator<Item = (usize, f32)> {
        let middle = self.place(point);
        let offset = point - self.low;
        let offset = [offset.x, offset.y, offset.z];
        let mut best = [(u32::MAX, f32::MAX); NEIGHBORS];
        for reach in 0..=*self.size.iter().max().unwrap_or(&1) {
            let low = std::array::from_fn::<i32, 3, _>(|axis| (middle[axis] - reach).max(0));
            let high = std::array::from_fn::<i32, 3, _>(|axis| (middle[axis] + reach).min(self.size[axis] - 1));
            for z in low[2]..=high[2] {
                for y in low[1]..=high[1] {
                    let edge = (z - middle[2]).abs() == reach || (y - middle[1]).abs() == reach;
                    let step = if edge || reach == 0 { 1 } else { reach * 2 };
                    let mut x = if edge { low[0] } else { middle[0] - reach };
                    while x <= high[0] {
                        if x >= low[0] {
                            self.visit([x, y, z], point, &mut best);
                        }
                        x += step;
                    }
                }
            }
            let mut safe = f32::MAX;
            for axis in 0..3 {
                if middle[axis] - reach > 0 {
                    safe = safe.min(offset[axis] - (middle[axis] - reach) as f32 * self.cell);
                }
                if middle[axis] + reach < self.size[axis] - 1 {
                    safe = safe.min((middle[axis] + reach + 1) as f32 * self.cell - offset[axis]);
                }
            }
            if safe == f32::MAX || safe > 0.0 && best[NEIGHBORS - 1].1 < safe * safe {
                break;
            }
        }
        best.into_iter().filter(|(index, _)| *index != u32::MAX).map(|(index, distance)| (index as usize, distance))
    }

    fn visit(&self, cell: [i32; 3], point: Vec3, best: &mut [(u32, f32); NEIGHBORS]) {
        let slot = self.slot(cell);
        for (other, index) in &self.points[self.starts[slot] as usize..self.starts[slot + 1] as usize] {
            let distance = (*other - point).length_squared();
            let closer = |(other, known): (u32, f32)| distance < known || distance == known && *index < other;
            if !closer(best[NEIGHBORS - 1]) {
                continue;
            }
            let mut place = NEIGHBORS - 1;
            while place > 0 && closer(best[place - 1]) {
                best[place] = best[place - 1];
                place -= 1;
            }
            best[place] = (*index, distance);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::super::math::vec3;
    use super::*;

    #[test]
    fn finds_the_same_neighbors_as_a_full_search() {
        let mut seed = 7u32;
        let mut next = || {
            seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
            (seed >> 8) as f32 / 16777216.0
        };
        let points: Vec<Vec3> = (0..900).map(|_| vec3(next() * 4.0, next() * 2.0, next())).collect();
        let grid = Grid::new(&points);
        for _ in 0..300 {
            let point = vec3(next() * 6.0 - 1.0, next() * 4.0 - 1.0, next() * 3.0 - 1.0);
            let mut all: Vec<f32> = points.iter().map(|other| (*other - point).length_squared()).collect();
            all.sort_by(f32::total_cmp);
            let found: Vec<f32> = grid.nearest(point).map(|(_, distance)| distance).collect();
            assert_eq!(found, all[..NEIGHBORS]);
        }
    }
}

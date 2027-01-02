use super::math::{Matrix, Vec3};
use super::mesh::Mesh;
use super::scene::Piece;
use super::work::{self, QuickMap};

const SPACING: f32 = 0.26;
const MAX_PASSES: usize = 6;
const MAX_TRIANGLES: usize = 12000;
const REACH: f32 = 0.24;
const OUTSIDE: f32 = 0.3;
const BODY_MARGIN: f32 = 0.09;
const LAYER_MARGIN: f32 = 0.025;
const CELL: f32 = 0.25;
const SLACK: f32 = 0.02;
const MINIMUM_FACING: f32 = 0.25;
const GROUP_SCALE: f32 = 2048.0;
const CHUNK: usize = 256;
const END: u32 = u32::MAX;

struct Face {
    corner: Vec3,
    first: Vec3,
    second: Vec3,
    normal: Vec3,
    middle: Vec3,
    radius: f32,
}

#[derive(Default)]
struct Cover {
    faces: Vec<Face>,
    cells: QuickMap<u64, u32>,
    entries: Vec<(u32, u32)>,
    bones: Vec<bool>,
}

struct Shape<'a> {
    positions: &'a [Vec3],
    normals: &'a [Vec3],
    triangles: &'a [[u32; 3]],
}

pub fn tuck(pieces: &mut [Piece], body: usize, frames: &[Matrix], inverse: &[Matrix], head: u16) {
    let mut cover = Cover { bones: vec![false; frames.len()], ..Cover::default() };
    for piece in pieces.iter_mut().rev() {
        let Some(skin) = &mut piece.skin else { continue };
        let mesh = &mut piece.mesh;
        let mut positions: Vec<Vec3> = mesh.positions.iter().zip(&skin.owners).map(|(p, owner)| frames[owner.first as usize].point(*p)).collect();
        let normals: Vec<Vec3> = mesh.normals.iter().zip(&skin.owners).map(|(n, owner)| frames[owner.first as usize].direction(*n)).collect();
        if !cover.faces.is_empty() {
            let moves = cover.measure(&Shape { positions: &positions, normals: &normals, triangles: &mesh.triangles }, |index| skin.owners[index].first, LAYER_MARGIN);
            for (index, step) in moves.into_iter().enumerate().filter(|(_, step)| *step != Vec3::ZERO) {
                let owner = skin.owners[index];
                mesh.positions[index] += inverse[owner.first as usize].direction(step);
                skin.positions[index] += inverse[owner.second as usize].direction(step);
                positions[index] += step;
            }
        }
        cover.add(&Shape { positions: &positions, normals: &normals, triangles: &mesh.triangles }, |index| skin.owners[index].first);
    }
    if cover.faces.is_empty() {
        return;
    }
    for piece in &mut pieces[..body] {
        let bone = piece.bone as usize;
        if piece.skin.is_some() || piece.bone == head || !cover.bones[bone] {
            continue;
        }
        let mut mesh = divide(&piece.mesh);
        let positions: Vec<Vec3> = mesh.positions.iter().map(|p| frames[bone].point(*p)).collect();
        let normals: Vec<Vec3> = mesh.normals.iter().map(|n| frames[bone].direction(*n)).collect();
        let moves = cover.measure(&Shape { positions: &positions, normals: &normals, triangles: &mesh.triangles }, |_| piece.bone, BODY_MARGIN);
        if moves.iter().all(|step| *step == Vec3::ZERO) {
            continue;
        }
        for (position, step) in mesh.positions.iter_mut().zip(moves) {
            *position += inverse[bone].direction(step);
        }
        piece.mesh = mesh;
    }
}

fn cell_of(point: Vec3) -> [i32; 3] {
    [point.x, point.y, point.z].map(|value| (value / CELL).floor() as i32)
}

fn cell_key(bone: u16, cell: [i32; 3]) -> u64 {
    let axis = |index: usize| (cell[index] + 0x8000) as u64 & 0xFFFF;
    (bone as u64) << 48 | axis(0) << 32 | axis(1) << 16 | axis(2)
}

impl Cover {
    fn add(&mut self, shape: &Shape, owner: impl Fn(usize) -> u16) {
        for triangle in shape.triangles {
            let [a, b, c] = triangle.map(|index| index as usize);
            let corner = shape.positions[a];
            let first = shape.positions[b] - corner;
            let second = shape.positions[c] - corner;
            let normal = first.cross(second);
            let length = normal.length();
            if length < 1e-9 {
                continue;
            }
            let turned = normal.dot(shape.normals[a] + shape.normals[b] + shape.normals[c]) < 0.0;
            let normal = normal * (if turned { -1.0 } else { 1.0 } / length);
            let middle = corner + (first + second) * (1.0 / 3.0);
            let radius = [a, b, c].iter().map(|index| (middle - shape.positions[*index]).length()).fold(0.0, f32::max);
            let (second_corner, third_corner) = (corner + first, corner + second);
            let low = cell_of(corner.min(second_corner).min(third_corner) - Vec3::splat(SLACK));
            let high = cell_of(corner.max(second_corner).max(third_corner) + Vec3::splat(SLACK));
            let bones = [owner(a), owner(b), owner(c)];
            for (index, bone) in bones.into_iter().enumerate() {
                if bones[..index].contains(&bone) {
                    continue;
                }
                self.bones[bone as usize] = true;
                for x in low[0]..=high[0] {
                    for y in low[1]..=high[1] {
                        for z in low[2]..=high[2] {
                            let head = self.cells.entry(cell_key(bone, [x, y, z])).or_insert(END);
                            self.entries.push((self.faces.len() as u32, *head));
                            *head = self.entries.len() as u32 - 1;
                        }
                    }
                }
            }
            self.faces.push(Face { corner, first, second, normal, middle, radius });
        }
    }

    fn measure(&self, shape: &Shape, owner: impl Fn(usize) -> u16 + Sync, margin: f32) -> Vec<Vec3> {
        let mut known: QuickMap<[i32; 3], u32> = QuickMap::default();
        let mut directions: Vec<Vec3> = Vec::new();
        let mut samples: Vec<usize> = Vec::new();
        let mut groups: Vec<u32> = Vec::with_capacity(shape.positions.len());
        for (index, (position, normal)) in shape.positions.iter().zip(shape.normals).enumerate() {
            let key = [position.x, position.y, position.z].map(|value| (value * GROUP_SCALE).round() as i32);
            let group = *known.entry(key).or_insert_with(|| {
                directions.push(Vec3::ZERO);
                samples.push(index);
                directions.len() as u32 - 1
            });
            directions[group as usize] += normal.normalized();
            groups.push(group);
        }
        directions.iter_mut().for_each(|direction| *direction = if direction.length_squared() < 1e-6 { Vec3::ZERO } else { direction.normalized() });
        let depths = work::map_chunks(directions.len(), CHUNK, |group| {
            let sample = samples[group];
            let position = shape.positions[sample];
            if directions[group] == Vec3::ZERO {
                return f32::NAN;
            }
            let (start, end) = (position - directions[group] * REACH, position + directions[group] * OUTSIDE);
            let (low, high) = (cell_of(start.min(end)), cell_of(start.max(end)));
            let bone = owner(sample);
            let mut depth = f32::NAN;
            for x in low[0]..=high[0] {
                for y in low[1]..=high[1] {
                    for z in low[2]..=high[2] {
                        if let Some(head) = self.cells.get(&cell_key(bone, [x, y, z])) {
                            depth = self.cast(position, directions[group], *head, depth);
                        }
                    }
                }
            }
            depth
        });
        let mut settled = depths.clone();
        for triangle in shape.triangles {
            let corners = triangle.map(|index| groups[index as usize] as usize);
            let lowest = corners.iter().fold(f32::NAN, |low, group| low.min(depths[*group]));
            for group in corners.into_iter().filter(|group| !depths[*group].is_nan()) {
                settled[group] = settled[group].min(lowest);
            }
        }
        groups
            .iter()
            .map(|group| {
                let depth = settled[*group as usize];
                if depth < margin {
                    directions[*group as usize] * (depth - margin).max(-REACH)
                } else {
                    Vec3::ZERO
                }
            })
            .collect()
    }

    fn cast(&self, origin: Vec3, direction: Vec3, head: u32, mut highest: f32) -> f32 {
        let mut next = head;
        while next != END {
            let (index, after) = self.entries[next as usize];
            next = after;
            let face = &self.faces[index as usize];
            let facing = face.normal.dot(direction);
            if facing < MINIMUM_FACING {
                continue;
            }
            let toward = face.middle - origin;
            let along = toward.dot(direction);
            if toward.length_squared() - along * along > face.radius * face.radius {
                continue;
            }
            let distance = (face.corner - origin).dot(face.normal) / facing;
            if !(-REACH..=OUTSIDE).contains(&distance) || distance <= highest {
                continue;
            }
            let point = origin + direction * distance - face.corner;
            let (aa, ab, bb) = (face.first.dot(face.first), face.first.dot(face.second), face.second.dot(face.second));
            let (pa, pb) = (point.dot(face.first), point.dot(face.second));
            let scale = 1.0 / (aa * bb - ab * ab);
            let u = (bb * pa - ab * pb) * scale;
            let v = (aa * pb - ab * pa) * scale;
            if u >= -0.01 && v >= -0.01 && u + v <= 1.01 {
                highest = distance;
            }
        }
        highest
    }
}

fn divide(source: &Mesh) -> Mesh {
    let mut mesh = Mesh { positions: source.positions.clone(), normals: source.normals.clone(), coords: source.coords.clone(), triangles: source.triangles.clone() };
    for _ in 0..MAX_PASSES {
        if mesh.triangles.len() >= MAX_TRIANGLES {
            break;
        }
        let mut middles: QuickMap<(u32, u32), u32> = QuickMap::default();
        let triangles = std::mem::take(&mut mesh.triangles);
        let mut next = Vec::with_capacity(triangles.len() * 2);
        for triangle in &triangles {
            let [mut a, mut b, mut c] = *triangle;
            let mut cut = |from: u32, to: u32| split(&mut mesh, &mut middles, from, to);
            let (mut ab, mut bc, mut ca) = (cut(a, b), cut(b, c), cut(c, a));
            if let (Some(ab), Some(bc), Some(ca)) = (ab, bc, ca) {
                next.extend([[a, ab, ca], [ab, b, bc], [ca, bc, c], [ab, bc, ca]]);
                continue;
            }
            let splits = [ab, bc, ca].iter().flatten().count();
            if splits == 0 {
                next.push(*triangle);
                continue;
            }
            while if splits == 1 { ab.is_none() } else { ca.is_some() } {
                (a, b, c, ab, bc, ca) = (b, c, a, bc, ca, ab);
            }
            match (ab, bc) {
                (Some(ab), None) => next.extend([[a, ab, c], [ab, b, c]]),
                (Some(ab), Some(bc)) => next.extend([[ab, b, bc], [a, ab, bc], [a, bc, c]]),
                _ => next.push(*triangle),
            }
        }
        let done = next.len() == triangles.len();
        mesh.triangles = next;
        if done {
            break;
        }
    }
    mesh
}

fn split(mesh: &mut Mesh, middles: &mut QuickMap<(u32, u32), u32>, from: u32, to: u32) -> Option<u32> {
    let (a, b) = (from as usize, to as usize);
    if (mesh.positions[a] - mesh.positions[b]).length_squared() <= SPACING * SPACING {
        return None;
    }
    Some(*middles.entry((from.min(to), from.max(to))).or_insert_with(|| {
        mesh.positions.push((mesh.positions[a] + mesh.positions[b]) * 0.5);
        mesh.normals.push((mesh.normals[a] + mesh.normals[b]) * 0.5);
        mesh.coords.push([(mesh.coords[a][0] + mesh.coords[b][0]) * 0.5, (mesh.coords[a][1] + mesh.coords[b][1]) * 0.5]);
        mesh.positions.len() as u32 - 1
    }))
}

#[cfg(test)]
mod tests {
    use super::super::math::vec3;
    use super::*;

    #[test]
    fn divides_until_every_edge_is_short() {
        let source = Mesh { positions: vec![Vec3::ZERO, vec3(1.0, 0.0, 0.0), vec3(0.0, 0.7, 0.0)], normals: vec![Vec3::UP; 3], coords: vec![[0.0; 2]; 3], triangles: vec![[0, 1, 2]] };
        let mesh = divide(&source);
        let area = |mesh: &Mesh| mesh.triangles.iter().map(|t| (mesh.positions[t[1] as usize] - mesh.positions[t[0] as usize]).cross(mesh.positions[t[2] as usize] - mesh.positions[t[0] as usize]).z).sum::<f32>();
        assert!((area(&mesh) - area(&source)).abs() < 1e-5);
        for triangle in &mesh.triangles {
            for side in 0..3 {
                assert!((mesh.positions[triangle[side] as usize] - mesh.positions[triangle[(side + 1) % 3] as usize]).length() <= SPACING + 1e-5);
            }
        }
    }
}

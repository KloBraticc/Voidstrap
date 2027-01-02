use super::animation::{Act, Animation};
use super::cage::Owner;
use super::math::{Bounds, Frame, Matrix, Vec3};
use super::mesh::Mesh;
use super::texture::Texture;
use super::work::{self, QuickMap};
use std::collections::HashMap;
use std::ops::Range;
use std::sync::Arc;

pub struct Skin {
    pub owners: Vec<Owner>,
    pub positions: Vec<Vec3>,
    pub normals: Vec<Vec3>,
}

pub struct Piece {
    pub mesh: Mesh,
    pub texture: Option<Arc<Texture>>,
    pub tint: Vec3,
    pub bone: u16,
    pub offset: Matrix,
    pub skin: Option<Skin>,
    pub double_sided: bool,
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum EffectKind {
    Sparkles,
    Fire,
    Smoke,
    Emitter,
}

#[derive(Clone, Debug)]
pub struct Effect {
    pub kind: EffectKind,
    pub bone: u16,
    pub offset: Matrix,
    pub color: Vec3,
}

pub struct Joint {
    pub parent: u16,
    pub child: u16,
    pub before: Frame,
    pub after: Frame,
}

pub struct Rig {
    pub bones: Vec<String>,
    pub joints: Vec<Joint>,
    pub animation: Option<Arc<Animation>>,
}

#[derive(Clone, Copy)]
#[repr(C, align(32))]
pub struct Vertex {
    pub position: Vec3,
    pub normal: Vec3,
    pub coord: [f32; 2],
}

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Bend {
    pub position: Vec3,
    pub normal: Vec3,
    pub weight: f32,
    pub bones: [u16; 2],
}

#[derive(Clone, Copy)]
#[repr(C)]
pub struct Face {
    pub facing: Vec3,
    pub middle: [f32; 2],
    pub reach: f32,
    pub texels: f32,
    pub part: u16,
    pub cut: bool,
    pub one_sided: bool,
}

pub struct Part {
    pub vertices: Range<usize>,
    pub triangles: Range<usize>,
    pub bends: Option<usize>,
    pub bone: u16,
    pub offset: Matrix,
    pub texture: Option<usize>,
    pub tint: Vec3,
}

pub struct Scene {
    pub vertices: Vec<Vertex>,
    pub bends: Vec<Bend>,
    pub triangles: Vec<[u32; 3]>,
    pub faces: Vec<Face>,
    pub parts: Vec<Part>,
    pub textures: Vec<Arc<Texture>>,
    pub rig: Option<Rig>,
    pub effects: Vec<Effect>,
    pub bounds: Bounds,
    pub ground: f32,
    pub yaw: f64,
}

#[derive(Default)]
struct Baked {
    vertices: Vec<Vertex>,
    bends: Vec<Bend>,
    triangles: Vec<[u32; 3]>,
    faces: Vec<Face>,
}

impl Scene {
    pub fn new(pieces: Vec<Piece>, rest: &[Matrix], bounds: Bounds, yaw: f64) -> Scene {
        let baked = work::map(pieces.len(), |index| bake(&pieces[index], rest));
        let total = |count: fn(&Baked) -> usize| baked.iter().map(count).sum::<usize>();
        let vertices = Vec::with_capacity(total(|baked| baked.vertices.len()));
        let bends = Vec::with_capacity(total(|baked| baked.bends.len()));
        let triangles = Vec::with_capacity(total(|baked| baked.triangles.len()));
        let faces = Vec::with_capacity(total(|baked| baked.faces.len()));
        let mut scene = Scene { vertices, bends, triangles, faces, parts: Vec::new(), textures: Vec::new(), rig: None, effects: Vec::new(), bounds, ground: bounds.low.y, yaw };
        let mut known: HashMap<*const Texture, usize> = HashMap::new();
        for (piece, mut baked) in pieces.into_iter().zip(baked) {
            let first = scene.vertices.len();
            let triangles = scene.triangles.len();
            let part = scene.parts.len() as u16;
            baked.faces.iter_mut().for_each(|face| face.part = part);
            scene.triangles.extend(baked.triangles.iter().map(|t| t.map(|index| index + first as u32)));
            scene.faces.append(&mut baked.faces);
            scene.vertices.append(&mut baked.vertices);
            let bends = piece.skin.is_some().then_some(scene.bends.len());
            scene.bends.append(&mut baked.bends);
            let texture = piece.texture.map(|texture| {
                *known.entry(Arc::as_ptr(&texture)).or_insert_with(|| {
                    scene.textures.push(texture);
                    scene.textures.len() - 1
                })
            });
            scene.parts.push(Part {
                vertices: first..scene.vertices.len(),
                triangles: triangles..scene.triangles.len(),
                bends,
                bone: piece.bone,
                offset: piece.offset,
                texture,
                tint: piece.tint,
            });
        }
        scene
    }

    pub fn size(&self) -> usize {
        let textures: usize = self.textures.iter().map(|texture| std::mem::size_of_val(&texture.pixels[..])).sum();
        textures + std::mem::size_of_val(&self.vertices[..]) + std::mem::size_of_val(&self.bends[..]) + std::mem::size_of_val(&self.triangles[..]) + std::mem::size_of_val(&self.faces[..])
    }

    pub fn is_animated(&self) -> bool {
        !self.effects.is_empty() || self.rig.as_ref().is_some_and(|rig| rig.animation.is_some())
    }

    pub fn pose(&self, time: f64, act: Option<&Act>) -> Vec<Matrix> {
        let Some(rig) = &self.rig else { return vec![Matrix::IDENTITY] };
        let moment = rig.animation.as_ref().map(|animation| (animation, animation.moment(time)));
        let act = act.map(|act| (act, act.animation.moment(act.time)));
        let moved = |bone: usize| {
            let name = &rig.bones[bone];
            let idle = moment.and_then(|(animation, moment)| animation.frame(name, moment));
            let acted = act.and_then(|(act, moment)| act.animation.frame(name, moment).map(|frame| (frame, act.weight)));
            acted.map(|(frame, weight)| idle.unwrap_or(Frame::IDENTITY).lerp(&frame, weight)).or(idle)
        };
        let mut world = vec![Frame::IDENTITY; rig.bones.len()];
        world[0] = moved(0).unwrap_or(Frame::IDENTITY);
        for joint in &rig.joints {
            let base = world[joint.parent as usize] * joint.before;
            let base = moved(joint.child as usize).map_or(base, |pose| base * pose);
            world[joint.child as usize] = base * joint.after;
        }
        world.iter().map(Frame::matrix).collect()
    }
}

impl Part {
    pub fn place(&self, pose: &[Matrix]) -> Matrix {
        let bone = pose[self.bone as usize];
        Matrix { x: bone.direction(self.offset.x), y: bone.direction(self.offset.y), z: bone.direction(self.offset.z), origin: bone.point(self.offset.origin) }
    }
}

fn bake(piece: &Piece, rest: &[Matrix]) -> Baked {
    let mesh = &piece.mesh;
    let bone = |index: u32| piece.skin.as_ref().map(|skin| &rest[skin.owners[index as usize].first as usize]);
    let point = |index: u32| bone(index).map_or(mesh.positions[index as usize], |bone| bone.point(mesh.positions[index as usize]));
    let normal = |index: u32| bone(index).map_or(mesh.normals[index as usize], |bone| bone.direction(mesh.normals[index as usize]));
    let face_of = |triangle: &[u32; 3]| {
        let [a, b, c] = triangle.map(point);
        (b - a).cross(c - a)
    };
    let agrees = |triangle: &[u32; 3]| {
        let normals = triangle.iter().fold(Vec3::ZERO, |sum, index| sum + normal(*index));
        face_of(triangle).dot(normals) >= 0.0
    };
    let against = mesh.triangles.iter().filter(|triangle| !agrees(triangle)).count();
    let one_sided = !piece.double_sided && against <= mesh.triangles.len() / 100;
    let mut baked = Baked::default();
    let mut known: QuickMap<[u64; 8], u32> = QuickMap::with_capacity_and_hasher(mesh.positions.len(), Default::default());
    baked.vertices.reserve(mesh.positions.len());
    baked.triangles.reserve(mesh.triangles.len());
    baked.faces.reserve(mesh.triangles.len());
    let size = piece.texture.as_ref().map_or(0.0, |texture| (texture.levels[0].width * texture.levels[0].height) as f32);
    for triangle in &mesh.triangles {
        let face = face_of(triangle);
        if face == Vec3::ZERO {
            continue;
        }
        let turned = !one_sided && !agrees(triangle);
        let corners = if turned { [triangle[0], triangle[2], triangle[1]] } else { *triangle };
        let coords = corners.map(|index| mesh.coords[index as usize]);
        let corners = corners.map(|index| *known.entry(vertex_key(piece, index as usize)).or_insert_with(|| baked.add(piece, index as usize)));
        baked.triangles.push(corners);
        let middle = [0, 1].map(|axis| (coords[0][axis] + coords[1][axis] + coords[2][axis]) / 3.0);
        let reach = coords.iter().map(|coord| (coord[0] - middle[0]).hypot(coord[1] - middle[1])).fold(0.0, f32::max);
        let (first, second) = ([coords[1][0] - coords[0][0], coords[1][1] - coords[0][1]], [coords[2][0] - coords[0][0], coords[2][1] - coords[0][1]]);
        let texels = (first[0] * second[1] - first[1] * second[0]).abs() * size;
        let cut = piece.texture.as_ref().is_some_and(|texture| texture.transparent && !texture.is_opaque(coords));
        let facing = face * (if turned { -1.0 } else { 1.0 } / face.length());
        baked.faces.push(Face { facing, middle, reach, texels, part: 0, cut, one_sided });
    }
    baked
}

impl Baked {
    fn add(&mut self, piece: &Piece, index: usize) -> u32 {
        let mesh = &piece.mesh;
        self.vertices.push(Vertex { position: mesh.positions[index], normal: mesh.normals[index].normalized(), coord: mesh.coords[index] });
        if let Some(skin) = &piece.skin {
            let owner = skin.owners[index];
            self.bends.push(Bend { position: skin.positions[index], normal: skin.normals[index], weight: owner.weight, bones: [owner.first, owner.second] });
        }
        self.vertices.len() as u32 - 1
    }
}

fn vertex_key(piece: &Piece, index: usize) -> [u64; 8] {
    let mesh = &piece.mesh;
    let pair = |a: f32, b: f32| (a.to_bits() as u64) << 32 | b.to_bits() as u64;
    let (p, n, c) = (mesh.positions[index], mesh.normals[index], mesh.coords[index]);
    let mut key = [pair(p.x, p.y), pair(p.z, n.x), pair(n.y, n.z), pair(c[0], c[1]), 0, 0, 0, 0];
    if let Some(skin) = &piece.skin {
        let (owner, p, n) = (skin.owners[index], skin.positions[index], skin.normals[index]);
        key[4] = (owner.first as u64) << 48 | (owner.second as u64) << 32 | owner.weight.to_bits() as u64;
        key[5] = pair(p.x, p.y);
        key[6] = pair(p.z, n.x);
        key[7] = pair(n.y, n.z);
    }
    key
}

pub fn bounds_of(points: impl Iterator<Item = Vec3>) -> Bounds {
    points.fold(Bounds::EMPTY, |mut bounds, point| {
        bounds.add(point);
        bounds
    })
}

#[cfg(test)]
pub fn sample() -> Scene {
    use super::math::vec3;
    let corners = [vec3(-1.0, 0.0, 0.0), vec3(1.0, 0.0, 0.0), vec3(1.0, 2.0, 0.0), vec3(-1.0, 2.0, 0.0)];
    let mesh = Mesh { positions: corners.to_vec(), normals: vec![vec3(0.0, 0.0, 1.0); 4], coords: vec![[0.0, 1.0], [1.0, 1.0], [1.0, 0.0], [0.0, 0.0]], triangles: vec![[0, 1, 2], [0, 2, 3]] };
    let bounds = bounds_of(corners.into_iter());
    let piece = Piece { mesh, texture: None, tint: vec3(0.5, 0.2, 0.1), bone: 0, offset: Matrix::IDENTITY, skin: None, double_sided: false };
    Scene::new(vec![piece], &[], bounds, 0.0)
}

use super::cage::{self, Cage, CagePoint};
use super::clothing::{self, Limb};
use super::loader::{template_uri, Found};
use super::math::{Bounds, Frame, Matrix, Rgb, Vec3};
use super::mesh::Mesh;
use super::outfit::{self, Item, Shape, Worn, HEAD};
use super::scene::{Effect, Joint, Piece, Rig, Scene, Skin};
use super::texture::Texture;
use super::{tuck, work};
use std::collections::HashMap;
use std::sync::Arc;

const MINIMUM_PARTS: usize = 8;
const CLASSIC_MINIMUM_PARTS: usize = 5;
const FRONT: f64 = 180.0;

struct Body {
    bones: Vec<String>,
    shapes: Vec<(u16, Shape)>,
    world: Vec<Option<Frame>>,
    joints: Vec<Joint>,
    scale: Vec3,
    head_scale: Vec3,
    head: u16,
}

struct Workshop<'a> {
    found: &'a Found<'a>,
    body: Body,
    pieces: Vec<Piece>,
    effects: Vec<Effect>,
    bounds: Bounds,
    blended: HashMap<(usize, [u8; 3]), Arc<Texture>>,
}

pub fn scene(found: &Found) -> Option<Scene> {
    let outfit = found.outfit();
    let body = Body::new(found)?;
    let painted = paint(found, &body);
    let mut shop = Workshop { found, body, pieces: Vec::new(), effects: Vec::new(), bounds: Bounds::EMPTY, blended: HashMap::new() };
    shop.build_body(&painted);
    let minimum = if outfit.classic { CLASSIC_MINIMUM_PARTS } else { MINIMUM_PARTS };
    if shop.pieces.len() < minimum || !shop.bounds.is_valid() {
        return None;
    }
    let ground = shop.bounds.low.y;
    let count = shop.pieces.len();
    let mut cage = if outfit.classic { Cage::default() } else { shop.body_cage() };
    let mut items: Vec<&Item> = outfit.items.iter().filter(|item| item.is_accessory() && !item.is_body()).collect();
    items.sort_by_key(|item| item.order);
    for item in items {
        if let Err(problem) = shop.wear(item, &mut cage) {
            found.log(&format!("Accessory {} {problem}", item.id));
        }
    }
    let frames: Vec<Frame> = shop.body.world.iter().map(|frame| frame.unwrap_or(Frame::IDENTITY)).collect();
    let matrices: Vec<Matrix> = frames.iter().map(Frame::matrix).collect();
    if !outfit.classic {
        let inverse: Vec<Matrix> = frames.iter().map(|frame| frame.inverse().matrix()).collect();
        tuck::tuck(&mut shop.pieces, count, &matrices, &inverse, shop.body.head);
    }
    if let Some(side) = outfit.detail {
        shrink(&mut shop.pieces, side);
    }
    let mut scene = Scene::new(shop.pieces, &matrices, shop.bounds, FRONT);
    scene.ground = ground;
    scene.effects = shop.effects;
    scene.rig = Some(Rig { bones: shop.body.bones, joints: shop.body.joints, animation: found.animation() });
    Some(scene)
}

fn shrink(pieces: &mut [Piece], side: u32) {
    let mut shrunk: HashMap<*const Texture, Option<Arc<Texture>>> = HashMap::new();
    for texture in pieces.iter_mut().filter_map(|piece| piece.texture.as_mut()) {
        if let Some(smaller) = shrunk.entry(Arc::as_ptr(texture)).or_insert_with(|| texture.shrunk(side).map(Arc::new)) {
            *texture = smaller.clone();
        }
    }
}

impl Body {
    fn new(found: &Found) -> Option<Body> {
        let outfit = found.outfit();
        let root = if outfit.classic { outfit::R6_ROOT } else { outfit::R15_ROOT };
        let shapes = found.body();
        for item in outfit.items.iter().filter(|item| item.is_body()) {
            match found.item(item.id) {
                Err(problem) => found.log(&format!("Body part {} {problem}", item.id)),
                Ok(model) if !outfit.classic && !item.is_head() && outfit::body_shapes(model).is_empty() => {
                    found.log(&format!("Body part {} ({}) had no usable parts: {}", item.id, item.kind, model.outline(&[])));
                }
                Ok(_) => {}
            }
        }
        let has = |name: &str| shapes.iter().any(|(own, _)| own == name);
        if if outfit.classic { !outfit::R6_PARTS.iter().all(|name| has(name)) } else { !has(root) } {
            return None;
        }
        let mut bones = vec![root.to_owned()];
        bones.extend(shapes.iter().map(|(name, _)| name.clone()).filter(|name| name != root));
        let slot = |name: &str| bones.iter().position(|bone| bone == name);
        let (scale, head_scale) = if outfit.classic {
            (Vec3::ONE, Vec3::ONE)
        } else {
            (Vec3 { x: outfit.scale("width"), y: outfit.scale("height"), z: outfit.scale("depth") }, Vec3::splat(outfit.scale("head")))
        };
        let mut world = vec![None; bones.len()];
        world[0] = Some(Frame::IDENTITY);
        let mut joints = Vec::new();
        let mut join = |parent: &str, child: &str, before: Frame, after: Frame| {
            let (Some(parent), Some(child)) = (slot(parent), slot(child)) else { return };
            let Some(base) = world[parent] else { return };
            let after = after.inverse();
            world[child] = Some(base * before * after);
            joints.push(Joint { parent: parent as u16, child: child as u16, before, after });
        };
        if outfit.classic {
            for (parent, child, before, after) in outfit::classic_joints() {
                join(parent, child, before, after);
            }
        } else {
            for (joint, parent, child) in outfit::R15_JOINTS {
                let attachment = format!("{joint}RigAttachment");
                let find = |name: &str| {
                    let shape = &shapes.iter().find(|(own, _)| own == name)?.1;
                    Some(shape.attachment(&attachment).map(|frame| frame.scaled(if name == HEAD { head_scale } else { scale })))
                };
                match (find(parent), find(child)) {
                    (Some(Some(before)), Some(Some(after))) => join(parent, child, before, after),
                    (Some(_), Some(_)) => found.log(&format!("The {joint} joint is missing on this avatar")),
                    _ => {}
                }
            }
        }
        let head = slot(HEAD).map_or(u16::MAX, |slot| slot as u16);
        let shapes = shapes.into_iter().filter_map(|(name, shape)| Some((bones.iter().position(|bone| *bone == name)? as u16, shape))).collect();
        Some(Body { bones, shapes, world, joints, scale, head_scale, head })
    }

    fn scale_of(&self, bone: u16) -> Vec3 {
        if bone == self.head {
            self.head_scale
        } else {
            self.scale
        }
    }
}

enum Paint {
    Limbs(HashMap<Limb, Arc<Texture>>),
    Classic(Arc<Texture>),
}

impl Paint {
    fn of(&self, part: &str) -> Option<&Arc<Texture>> {
        let limb = outfit::limb_of(part)?;
        match self {
            Paint::Limbs(limbs) => limbs.get(&limb),
            Paint::Classic(texture) => Some(texture),
        }
    }
}

fn paint(found: &Found, body: &Body) -> Paint {
    let outfit = found.outfit();
    let picture = |kind: &str| {
        let item = outfit.items.iter().rev().find(|item| item.kind == kind)?;
        let (class, key) = item.clothing()?;
        let model = found.item(item.id);
        let texture = model.as_ref().ok().and_then(|model| outfit::template(model, class, key)).and_then(|uri| found.texture(Some(&uri)));
        if texture.is_none() {
            let problem = model.map_or_else(|problem| problem, |model| format!("could not be loaded: {}", model.outline(&[])));
            found.log(&format!("Clothing {} ({kind}) {problem}", item.id));
        }
        texture
    };
    let (pants, shirt, graphic) = (picture("Pants"), picture("Shirt"), picture("TShirt"));
    let clothes = clothing::Outfit { pants: pants.map(|texture| &**texture), shirt: shirt.map(|texture| &**texture), graphic: graphic.map(|texture| &**texture) };
    let template = |file: &str| found.mesh(Some(&template_uri(file))).map(|mesh| &**mesh);
    if outfit.classic {
        let colors: Vec<(Limb, Rgb)> = Limb::ALL.iter().map(|limb| (*limb, outfit.color(outfit::limb_color(*limb)))).collect();
        return Paint::Classic(Arc::new(clothing::paint_classic(&colors, &clothes, template)));
    }
    let painted = work::map(Limb::ALL.len(), |index| {
        let limb = Limb::ALL[index];
        let parts = body.shapes.iter().filter(|(bone, _)| outfit::limb_of(&body.bones[*bone as usize]) == Some(limb));
        let own = parts.filter_map(|(_, shape)| found.texture(shape.own_texture.as_deref())).next();
        clothing::paint(limb, outfit.color(outfit::limb_color(limb)), own.map(|texture| &**texture), &clothes, template(limb.template()))
    });
    Paint::Limbs(Limb::ALL.into_iter().zip(painted).filter_map(|(limb, texture)| Some((limb, Arc::new(texture?)))).collect())
}

struct Look {
    texture: Option<Arc<Texture>>,
    tint: Vec3,
}

impl Workshop<'_> {
    fn build_body(&mut self, painted: &Paint) {
        for index in 0..self.body.shapes.len() {
            let (bone, shape) = self.body.shapes[index].clone();
            let Some(frame) = self.body.world[bone as usize] else { continue };
            let name = self.body.bones[bone as usize].clone();
            let (mesh, size, uri) = match self.found.mesh(shape.mesh.as_deref()) {
                Some(mesh) => (Some(mesh), shape.size, shape.texture.as_deref().or(shape.decal.as_deref().filter(|_| bone == self.body.head))),
                None if bone == self.body.head => (self.found.mesh(Some(outfit::DEFAULT_HEAD)), Vec3::ONE, Some(shape.decal.as_deref().unwrap_or(outfit::DEFAULT_FACE))),
                None => (None, Vec3::ONE, None),
            };
            let Some(mesh) = mesh.cloned() else {
                self.found.log(&format!("The {name} part has no mesh"));
                continue;
            };
            let color = self.found.outfit().color(outfit::part_color(&name));
            let look = match painted.of(&name) {
                Some(texture) => Look { texture: Some(texture.clone()), tint: Vec3::ONE },
                None => match self.found.texture(uri).cloned() {
                    Some(texture) => Look { texture: Some(self.blend(&texture, color)), tint: Vec3::ONE },
                    None => Look { texture: None, tint: color.linear() },
                },
            };
            let scale = size.times(self.body.scale_of(bone));
            self.place(&mesh, scale, &frame, look, bone, &frame, shape.double_sided);
        }
    }

    fn blend(&mut self, texture: &Arc<Texture>, color: Rgb) -> Arc<Texture> {
        let key = (Arc::as_ptr(texture) as usize, color.0);
        self.blended.entry(key).or_insert_with(|| if texture.transparent { Arc::new(texture.over(color)) } else { texture.clone() }).clone()
    }

    fn surface(&mut self, shape: &Shape) -> Look {
        let color = shape.color.unwrap_or(Rgb::STONE);
        match self.found.texture(shape.texture.as_deref()).cloned() {
            None => Look { texture: None, tint: color.linear() },
            Some(texture) => {
                let texture = if shape.flat { self.blend(&texture, color) } else { texture };
                Look { texture: Some(texture), tint: shape.tint.unwrap_or(Vec3::ONE) }
            }
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn place(&mut self, source: &Mesh, scale: Vec3, frame: &Frame, look: Look, bone: u16, bone_frame: &Frame, double_sided: bool) {
        let matrix = frame.matrix();
        let positions: Vec<Vec3> = source.positions.iter().map(|position| position.times(scale)).collect();
        positions.iter().for_each(|position| self.bounds.add(matrix.point(*position)));
        let normals = source.normals.iter().map(|normal| normal.over(scale)).collect();
        let mesh = Mesh { positions, normals, coords: source.coords.clone(), triangles: source.triangles.clone() };
        let offset = (bone_frame.inverse() * *frame).matrix();
        self.pieces.push(Piece { mesh, texture: look.texture, tint: look.tint, bone, offset, skin: None, double_sided });
    }

    fn body_cage(&self) -> Cage {
        let mut cage = Cage::default();
        for (bone, shape) in &self.body.shapes {
            let (Some(frame), Some(target)) = (self.body.world[*bone as usize], &shape.target) else { continue };
            let Some(mesh) = self.found.mesh(Some(&target.mesh)) else {
                self.found.log(&format!("The fitting shape for {} could not be read", self.body.bones[*bone as usize]));
                continue;
            };
            let (origin, placed) = (target.origin.matrix(), frame.matrix());
            let scale = shape.stretch.times(self.body.scale_of(*bone));
            for (position, coord) in mesh.positions.iter().zip(&mesh.coords) {
                cage.insert(cage::key(*coord), CagePoint { position: placed.point(origin.point(*position).times(scale)), bone: *bone });
            }
        }
        cage
    }

    fn wear(&mut self, item: &Item, cage: &mut Cage) -> Result<(), String> {
        let model = self.found.item(item.id)?.clone();
        let unknown = || format!("({}) has an unknown layout: {}", item.kind, model.outline(&[]));
        let Worn { shape, point } = outfit::accessory(&model).ok_or_else(unknown)?;
        if !cage.is_empty() && shape.layer.is_some() {
            if self.wear_layer(&shape, cage).is_some() {
                return Ok(());
            }
            self.found.log(&format!("Layered item {} could not be fitted to the body, so it is placed without bending", item.id));
        }
        let (bone, scale, mut frame) = if let Some((name, own)) = &shape.first_attachment {
            let mut holders = self.body.shapes.iter().filter(|(bone, _)| self.body.world[*bone as usize].is_some());
            let (bone, attachment) = holders.find_map(|(bone, shape)| Some((*bone, *shape.attachment(name)?))).ok_or_else(|| format!("attaches to {name}, which this body does not have"))?;
            let scale = self.body.scale_of(bone);
            (bone, scale, attachment.scaled(scale) * own.scaled(scale).inverse())
        } else if let (Some(point), true) = (point, self.body.head != u16::MAX) {
            let scale = self.body.head_scale;
            (self.body.head, scale, Frame::at(0.0, 0.5, 0.0).scaled(scale) * point.scaled(scale).inverse())
        } else {
            return Err(unknown());
        };
        let bone_frame = self.body.world[bone as usize].ok_or_else(unknown)?;
        let mut size = scale;
        if let Some(adjustment) = &item.adjustment {
            let (p, r) = (adjustment.position, adjustment.rotation);
            let radians = |degrees: f32| (degrees as f64).to_radians();
            frame = frame * Frame::at(p.x as f64, p.y as f64, p.z as f64) * Frame::angles(radians(r.x), radians(r.y), radians(r.z));
            size = size.times(adjustment.scale);
        }
        let offset = frame.matrix();
        let frame = bone_frame * frame;
        for (kind, color) in &shape.effects {
            self.effects.push(Effect { kind: *kind, bone, offset, color: *color });
        }
        let mesh = self.found.mesh(shape.mesh.as_deref()).cloned().ok_or_else(|| format!("has no mesh: {}", model.outline(&[])))?;
        let look = self.surface(&shape);
        self.place(&mesh, shape.size.times(size), &frame, look, bone, &bone_frame, shape.double_sided);
        Ok(())
    }

    fn wear_layer(&mut self, shape: &Shape, cage: &mut Cage) -> Option<()> {
        let (outer, inner) = shape.layer.as_ref()?;
        let inner = inner.as_ref()?;
        let mesh = self.found.mesh(shape.mesh.as_deref())?.clone();
        let reference = self.found.mesh(Some(&inner.mesh))?.clone();
        let (positions, owners) = cage::wrap(&mesh, shape.stretch, &reference, &inner.origin, cage, 0)?;
        positions.iter().for_each(|position| self.bounds.add(*position));
        let normals = cage::smooth_normals(&positions, &mesh);
        let inverse: Vec<Matrix> = self.body.world.iter().map(|frame| frame.unwrap_or(Frame::IDENTITY).inverse().matrix()).collect();
        let local = |bone: fn(&cage::Owner) -> u16| -> (Vec<Vec3>, Vec<Vec3>) {
            let places = owners.iter().map(|owner| &inverse[bone(owner) as usize]);
            places.zip(positions.iter().zip(&normals)).map(|(matrix, (position, normal))| (matrix.point(*position), matrix.direction(*normal))).unzip()
        };
        let (first_positions, first_normals) = local(|owner| owner.first);
        let (second_positions, second_normals) = local(|owner| owner.second);
        let look = self.surface(shape);
        self.pieces.push(Piece {
            mesh: Mesh { positions: first_positions, normals: first_normals, coords: mesh.coords.clone(), triangles: mesh.triangles.clone() },
            texture: look.texture,
            tint: look.tint,
            bone: 0,
            offset: Matrix::IDENTITY,
            skin: Some(Skin { owners, positions: second_positions, normals: second_normals }),
            double_sided: shape.double_sided,
        });
        if let Some((outer, mesh)) = outer.as_ref().and_then(|outer| Some((outer, self.found.mesh(Some(&outer.mesh))?))) {
            cage::grow(cage, &reference, &inner.origin, mesh, &outer.origin);
        }
        Some(())
    }
}

use super::clothing::Limb;
use super::math::{vec3, Frame, Rgb, Vec3};
use super::model::Model;
use super::scene::EffectKind;
use std::collections::HashMap;
use std::path::{Path, PathBuf};

pub const HEAD: &str = "Head";
pub const DEFAULT_FACE: &str = "rbxasset://textures/face.png";
pub const ONLINE_FACE: &str = "rbxassetid://144080495";
pub const DEFAULT_HEAD: &str = "rbxasset://avatar/heads/head.mesh";
const MESH: &[&str] = &["MeshId", "MeshID", "MeshContent"];
const TEXTURE: &[&str] = &["TextureID", "TextureId", "TextureContent"];
const SURFACE: &[&str] = &["ColorMap", "ColorMapContent"];
const CAGE: &[&str] = &["CageMeshId", "CageMeshContent"];
const REFERENCE: &[&str] = &["ReferenceMeshId", "ReferenceMeshContent"];
const BODY_KINDS: [&str; 7] = ["Torso", "LeftArm", "RightArm", "LeftLeg", "RightLeg", "DynamicHead", "Head"];
const PREFERRED_FOLDERS: [&str; 2] = ["R15ArtistIntent", "R15Fixed"];
const LOCAL: &str = "rbxasset://";

#[derive(Clone, Debug)]
pub struct Adjustment {
    pub position: Vec3,
    pub rotation: Vec3,
    pub scale: Vec3,
}

#[derive(Clone, Debug)]
pub struct Item {
    pub id: u64,
    pub kind: String,
    pub order: i32,
    pub adjustment: Option<Adjustment>,
}

impl Item {
    pub fn is_body(&self) -> bool {
        BODY_KINDS.contains(&self.kind.as_str())
    }

    pub fn is_head(&self) -> bool {
        matches!(self.kind.as_str(), "DynamicHead" | "Head")
    }

    pub fn is_accessory(&self) -> bool {
        self.kind == "Hat" || self.kind.ends_with("Accessory")
    }

    pub fn clothing(&self) -> Option<(&'static str, &'static str)> {
        match self.kind.as_str() {
            "Shirt" => Some(("Shirt", "ShirtTemplate")),
            "Pants" => Some(("Pants", "PantsTemplate")),
            "TShirt" => Some(("ShirtGraphic", "Graphic")),
            _ => None,
        }
    }
}

#[derive(Default, Debug)]
pub struct Outfit {
    pub classic: bool,
    pub detail: Option<u32>,
    scales: HashMap<String, f32>,
    colors: HashMap<String, Rgb>,
    pub items: Vec<Item>,
}

impl Outfit {
    pub fn read(text: &str) -> Outfit {
        let mut outfit = Outfit::default();
        for line in text.lines() {
            let fields: Vec<&str> = line.split('\t').collect();
            match fields[..] {
                ["classic"] => outfit.classic = true,
                ["detail", side] => outfit.detail = side.parse().ok(),
                ["scale", name, value] => {
                    if let Some(value) = value.parse().ok().filter(|value| (0.1..10.0).contains(value)) {
                        outfit.scales.insert(name.to_owned(), value);
                    }
                }
                ["color", name, value] => {
                    if let (6, Ok(value)) = (value.len(), u32::from_str_radix(value, 16)) {
                        outfit.colors.insert(name.to_owned(), Rgb([(value >> 16) as u8, (value >> 8) as u8, value as u8]));
                    }
                }
                ["item", id, kind, order, ref rest @ ..] => {
                    let Ok(id) = id.parse() else { continue };
                    let numbers: Vec<f32> = rest.iter().filter_map(|value| value.parse().ok()).filter(|value: &f32| value.is_finite()).collect();
                    let triple = |at: usize| vec3(numbers[at], numbers[at + 1], numbers[at + 2]);
                    let adjustment = (numbers.len() == 9).then(|| Adjustment { position: triple(0), rotation: triple(3), scale: triple(6) });
                    outfit.items.push(Item { id, kind: kind.to_owned(), order: order.parse().unwrap_or(0), adjustment });
                }
                _ => {}
            }
        }
        outfit
    }

    pub fn scale(&self, name: &str) -> f32 {
        self.scales.get(name).copied().unwrap_or(1.0)
    }

    pub fn color(&self, name: &str) -> Rgb {
        self.colors.get(name).copied().unwrap_or(Rgb::STONE)
    }

    pub fn wears(&self, kind: &str) -> bool {
        self.items.iter().any(|item| item.kind == kind)
    }

    pub fn face(&self) -> Option<&Item> {
        self.items.iter().find(|item| item.kind == "Face")
    }
}

#[derive(Clone, Debug, PartialEq, Eq, Hash)]
pub enum Source {
    File(PathBuf),
    Asset(u64),
}

impl Source {
    pub fn find(uri: &str, content: &Path) -> Option<Source> {
        if uri.get(..LOCAL.len()).is_some_and(|start| start.eq_ignore_ascii_case(LOCAL)) {
            let relative = uri[LOCAL.len()..].replace('\\', "/");
            let mut path = content.to_path_buf();
            for step in relative.split('/').filter(|step| !step.is_empty() && *step != ".") {
                if step == ".." || step.contains(':') {
                    return None;
                }
                path.push(step);
            }
            return Some(Source::File(path));
        }
        asset_id(uri).map(Source::Asset)
    }
}

pub fn asset_id(uri: &str) -> Option<u64> {
    let lower = uri.to_ascii_lowercase();
    let query = ["?id=", "&id="].iter().filter_map(|key| lower.find(key)).min().and_then(|start| {
        let digits = &lower[start + 4..];
        digits[..digits.find(|c: char| !c.is_ascii_digit()).unwrap_or(digits.len())].parse().ok()
    });
    let tail = || {
        let text = lower.trim_end();
        let digits = &text[text.rfind(|c: char| !c.is_ascii_digit()).map_or(0, |at| at + text[at..].chars().next().map_or(1, char::len_utf8))..];
        if digits.len() >= 3 { digits.parse().ok() } else { None }
    };
    query.or_else(tail).filter(|id| *id > 0)
}

#[derive(Clone, Debug)]
pub struct Cover {
    pub mesh: String,
    pub origin: Frame,
}

#[derive(Clone, Debug)]
pub struct Shape {
    pub mesh: Option<String>,
    pub size: Vec3,
    pub stretch: Vec3,
    pub texture: Option<String>,
    pub own_texture: Option<String>,
    pub decal: Option<String>,
    pub attachments: Vec<(String, Frame)>,
    pub first_attachment: Option<(String, Frame)>,
    pub target: Option<Cover>,
    pub layer: Option<(Option<Cover>, Option<Cover>)>,
    pub color: Option<Rgb>,
    pub tint: Option<Vec3>,
    pub flat: bool,
    pub double_sided: bool,
    pub effects: Vec<(EffectKind, Vec3)>,
}

impl Default for Shape {
    fn default() -> Shape {
        Shape {
            mesh: None,
            size: Vec3::ONE,
            stretch: Vec3::ONE,
            texture: None,
            own_texture: None,
            decal: None,
            attachments: Vec::new(),
            first_attachment: None,
            target: None,
            layer: None,
            color: None,
            tint: None,
            flat: false,
            double_sided: false,
            effects: Vec::new(),
        }
    }
}

impl Shape {
    pub fn read(model: &Model, index: usize) -> Shape {
        let node = &model.nodes[index];
        let text = |node: usize, keys: &[&str]| model.text(node, keys).map(str::to_owned);
        let surface = model.child_of_class(index, "SurfaceAppearance");
        let special = model.child_of_class(index, "SpecialMesh");
        let own_texture = surface.and_then(|surface| text(surface, SURFACE)).or_else(|| text(index, TEXTURE));
        let stretch = match (node.vectors.get("size"), node.vectors.get("InitialSize")) {
            (Some(size), Some(initial)) if initial.x > 1e-6 && initial.y > 1e-6 && initial.z > 1e-6 => size.over(*initial),
            _ => Vec3::ONE,
        };
        let cover = |node: usize, keys: &[&str], origin: &str| {
            let origin = model.nodes[node].frames.get(origin).copied().unwrap_or(Frame::IDENTITY);
            text(node, keys).map(|mesh| Cover { mesh, origin })
        };
        let attachments = node.children.iter().map(|child| &model.nodes[*child]).filter_map(|child| child.frames.get("CFrame").map(|frame| (child, *frame)));
        let mut shape = Shape {
            stretch,
            decal: model.child_of_class(index, "Decal").and_then(|decal| text(decal, &["Texture"])),
            attachments: attachments.clone().map(|(child, frame)| (child.name.clone(), frame)).collect(),
            first_attachment: attachments.clone().find(|(child, _)| &*child.class == "Attachment").map(|(child, frame)| (child.name.clone(), frame)),
            target: model.child_of_class(index, "WrapTarget").and_then(|target| cover(target, CAGE, "CageOrigin")),
            layer: model.child_of_class(index, "WrapLayer").map(|layer| (cover(layer, CAGE, "CageOrigin"), cover(layer, REFERENCE, "ReferenceOrigin"))),
            color: node.vectors.get("Color3uint8").map(|color| Rgb::from_unit(*color)),
            tint: special.and_then(|special| model.nodes[special].vectors.get("VertexColor")).map(|tint| tint.max(Vec3::ZERO)),
            flat: surface.is_some_and(|surface| model.nodes[surface].numbers.get("AlphaMode") == Some(&0.0)),
            double_sided: node.numbers.get("DoubleSided").is_some_and(|value| *value != 0.0),
            effects: read_effects(model, index),
            ..Shape::default()
        };
        if &*node.class == "MeshPart" {
            shape.mesh = text(index, MESH);
            shape.size = stretch;
            shape.texture = own_texture.clone();
        } else if let Some(special) = special {
            shape.mesh = text(special, MESH);
            shape.size = model.nodes[special].vectors.get("Scale").copied().filter(|scale| scale.is_positive()).unwrap_or(Vec3::ONE);
            shape.texture = text(special, TEXTURE);
        }
        shape.own_texture = own_texture;
        shape
    }

    pub fn attachment(&self, name: &str) -> Option<&Frame> {
        self.attachments.iter().find(|(own, _)| own == name).map(|(_, frame)| frame)
    }

    pub fn plain_mesh(mesh: String) -> Shape {
        Shape { mesh: Some(mesh), ..Shape::default() }
    }

    fn with_special(&self, mesh: Option<String>, size: Vec3, texture: Option<String>, tint: Option<Vec3>, moved: Vec<(String, Frame)>) -> Shape {
        let kept = self.attachments.iter().filter(|(name, _)| !moved.iter().any(|(own, _)| own == name)).cloned();
        let attachments = moved.iter().cloned().chain(kept).collect();
        Shape { mesh, size, texture, tint, attachments, target: self.target.clone(), ..Shape::default() }
    }

    pub fn classic_head(&self, model: &Model) -> Option<Shape> {
        let special = model.roots.iter().copied().find(|root| &*model.nodes[*root].class == "SpecialMesh" && model.text(*root, MESH).is_some())?;
        let node = &model.nodes[special];
        let points = node.children.iter().map(|child| &model.nodes[*child]).filter(|child| &*child.class == "Vector3Value");
        let moved = points.filter_map(|child| child.vectors.get("Value").map(|p| (child.name.clone(), Frame::at(p.x as f64, p.y as f64, p.z as f64)))).collect();
        let text = |keys: &[&str]| model.text(special, keys).map(str::to_owned);
        let size = node.vectors.get("Scale").copied().filter(|scale| scale.is_positive()).unwrap_or(Vec3::ONE);
        Some(self.with_special(text(MESH), size, text(TEXTURE), node.vectors.get("VertexColor").map(|tint| tint.max(Vec3::ZERO)), moved))
    }

    pub fn wear_face(&mut self, own_head: bool, face: Option<String>) {
        if !own_head {
            *self = self.with_special(None, Vec3::ONE, None, None, Vec::new());
        }
        self.decal = Some(face.unwrap_or_else(|| DEFAULT_FACE.to_owned()));
    }

    pub fn needs(&self, is_head: bool) -> (Vec<String>, Vec<String>) {
        let covers = self.layer.iter().flat_map(|(outer, inner)| [outer, inner]).flatten().chain(&self.target);
        let mut meshes: Vec<String> = self.mesh.iter().cloned().chain(covers.map(|cover| cover.mesh.clone())).collect();
        let mut pictures: Vec<String> = self.texture.iter().chain(&self.own_texture).cloned().collect();
        if is_head {
            meshes.push(DEFAULT_HEAD.to_owned());
            pictures.push(self.decal.clone().unwrap_or_else(|| DEFAULT_FACE.to_owned()));
        }
        (meshes, pictures)
    }
}

fn read_effects(model: &Model, index: usize) -> Vec<(EffectKind, Vec3)> {
    let read = |node: usize| {
        let node = &model.nodes[node];
        let (kind, key, fallback) = match &*node.class {
            "Sparkles" => (EffectKind::Sparkles, "SparkleColor", Rgb([144, 25, 255])),
            "Fire" => (EffectKind::Fire, "Color", Rgb([236, 139, 70])),
            "Smoke" => (EffectKind::Smoke, "Color", Rgb([120, 120, 120])),
            "ParticleEmitter" => (EffectKind::Emitter, "", Rgb([255, 255, 255])),
            _ => return None,
        };
        let [red, green, blue] = fallback.0.map(|channel| channel as f32 / 255.0);
        let color = node.vectors.get(key).copied().unwrap_or(vec3(red, green, blue));
        Some((kind, color.max(Vec3::ZERO).min(Vec3::ONE)))
    };
    model.below(index).into_iter().filter_map(read).collect()
}

pub const R15_JOINTS: [(&str, &str, &str); 14] = [
    ("Waist", "LowerTorso", "UpperTorso"),
    ("Neck", "UpperTorso", "Head"),
    ("LeftShoulder", "UpperTorso", "LeftUpperArm"),
    ("LeftElbow", "LeftUpperArm", "LeftLowerArm"),
    ("LeftWrist", "LeftLowerArm", "LeftHand"),
    ("RightShoulder", "UpperTorso", "RightUpperArm"),
    ("RightElbow", "RightUpperArm", "RightLowerArm"),
    ("RightWrist", "RightLowerArm", "RightHand"),
    ("LeftHip", "LowerTorso", "LeftUpperLeg"),
    ("LeftKnee", "LeftUpperLeg", "LeftLowerLeg"),
    ("LeftAnkle", "LeftLowerLeg", "LeftFoot"),
    ("RightHip", "LowerTorso", "RightUpperLeg"),
    ("RightKnee", "RightUpperLeg", "RightLowerLeg"),
    ("RightAnkle", "RightLowerLeg", "RightFoot"),
];

pub const R15_ROOT: &str = "LowerTorso";
pub const R6_ROOT: &str = "HumanoidRootPart";
pub const R6_PARTS: [&str; 6] = [HEAD, "Torso", "Left Arm", "Right Arm", "Left Leg", "Right Leg"];

pub fn limb_of(part: &str) -> Option<Limb> {
    match part {
        "UpperTorso" | "LowerTorso" | "Torso" => Some(Limb::Torso),
        "LeftUpperArm" | "LeftLowerArm" | "LeftHand" | "Left Arm" => Some(Limb::LeftArm),
        "RightUpperArm" | "RightLowerArm" | "RightHand" | "Right Arm" => Some(Limb::RightArm),
        "LeftUpperLeg" | "LeftLowerLeg" | "LeftFoot" | "Left Leg" => Some(Limb::LeftLeg),
        "RightUpperLeg" | "RightLowerLeg" | "RightFoot" | "Right Leg" => Some(Limb::RightLeg),
        _ => None,
    }
}

pub fn limb_color(limb: Limb) -> &'static str {
    match limb {
        Limb::Torso => "torsoColor3",
        Limb::LeftArm => "leftArmColor3",
        Limb::RightArm => "rightArmColor3",
        Limb::LeftLeg => "leftLegColor3",
        Limb::RightLeg => "rightLegColor3",
    }
}

pub fn part_color(part: &str) -> &'static str {
    limb_of(part).map_or("headColor3", limb_color)
}

pub fn is_r15_part(name: &str) -> bool {
    name == HEAD || name != "Torso" && !name.contains(' ') && limb_of(name).is_some()
}

pub fn is_bone(name: &str) -> bool {
    name == R6_ROOT || is_r15_part(name) || R6_PARTS.contains(&name)
}

pub fn classic_mesh(part: &str) -> Option<&'static str> {
    Some(match part {
        "Torso" => "rbxasset://avatar/meshes/torso.mesh",
        "Left Arm" => "rbxasset://avatar/meshes/leftarm.mesh",
        "Right Arm" => "rbxasset://avatar/meshes/rightarm.mesh",
        "Left Leg" => "rbxasset://avatar/meshes/leftleg.mesh",
        "Right Leg" => "rbxasset://avatar/meshes/rightleg.mesh",
        _ => return None,
    })
}

pub fn classic_joints() -> [(&'static str, &'static str, Frame, Frame); 6] {
    use std::f64::consts::{FRAC_PI_2, PI};
    let level = |y: f64| Frame::at(0.0, y, 0.0) * Frame::angles(-FRAC_PI_2, 0.0, PI);
    let side = |x: f64, y: f64, turn: f64| Frame::at(x, y, 0.0) * Frame::angles(0.0, turn, 0.0);
    [
        (R6_ROOT, "Torso", level(0.0), level(0.0)),
        ("Torso", HEAD, level(1.0), level(-0.5)),
        ("Torso", "Left Arm", side(-1.0, 0.5, -FRAC_PI_2), side(0.5, 0.5, -FRAC_PI_2)),
        ("Torso", "Right Arm", side(1.0, 0.5, FRAC_PI_2), side(-0.5, 0.5, FRAC_PI_2)),
        ("Torso", "Left Leg", side(-1.0, -1.0, -FRAC_PI_2), side(-0.5, 1.0, -FRAC_PI_2)),
        ("Torso", "Right Leg", side(1.0, -1.0, FRAC_PI_2), side(0.5, 1.0, FRAC_PI_2)),
    ]
}

pub fn body_shapes(model: &Model) -> Vec<(String, Shape)> {
    let folder = PREFERRED_FOLDERS.iter().find_map(|name| model.roots.iter().copied().find(|root| model.nodes[*root].name == *name));
    let candidates = folder.map_or_else(|| model.all(), |folder| model.nodes[folder].children.clone());
    let usable = candidates.into_iter().filter(|index| &*model.nodes[*index].class == "MeshPart" && is_r15_part(&model.nodes[*index].name));
    usable.map(|index| (model.nodes[index].name.clone(), Shape::read(model, index))).collect()
}

pub fn rig_shapes(model: &Model, classic: bool) -> Vec<(String, Shape)> {
    let mut shapes: Vec<(String, Shape)> = Vec::new();
    for root in &model.roots {
        for index in model.below(*root) {
            let node = &model.nodes[index];
            let fits = if classic { &*node.class == "Part" && R6_PARTS.contains(&node.name.as_str()) } else { matches!(&*node.class, "MeshPart" | "Part") && is_r15_part(&node.name) };
            if fits && !shapes.iter().any(|(name, _)| *name == node.name) {
                shapes.push((node.name.clone(), Shape::read(model, index)));
            }
        }
    }
    shapes
}

pub struct Worn {
    pub shape: Shape,
    pub point: Option<Frame>,
}

pub fn accessory(model: &Model) -> Option<Worn> {
    let accessory = model.all().into_iter().find(|index| &*model.nodes[*index].class == "Accessory")?;
    let children = &model.nodes[accessory].children;
    let handle = children.iter().find(|child| model.nodes[**child].name == "Handle").or_else(|| children.iter().find(|child| matches!(&*model.nodes[**child].class, "MeshPart" | "Part")))?;
    Some(Worn { shape: Shape::read(model, *handle), point: model.nodes[accessory].frames.get("AttachmentPoint").copied() })
}

pub fn template(model: &Model, class: &str, key: &str) -> Option<String> {
    let index = model.all().into_iter().find(|index| &*model.nodes[*index].class == class)?;
    model.text(index, &[key]).map(str::to_owned)
}

pub fn idle_animation(model: &Model) -> Option<u64> {
    let all = model.all();
    let named = all.iter().copied().find(|index| model.nodes[*index].name == "idle");
    let group = named.or_else(|| all.iter().find(|index| &*model.nodes[**index].class == "Animation").and_then(|index| model.nodes[*index].parent))?;
    let animation = model.child_of_class(group, "Animation")?;
    asset_id(model.text(animation, &["AnimationId"])?)
}

pub fn classic_meshes(model: &Model) -> Vec<(&'static str, String)> {
    let read = |index: usize| {
        let node = &model.nodes[index];
        let part = *node.numbers.get("BodyPart")? as usize;
        let mesh = *node.numbers.get("MeshId")? as u64;
        (&*node.class == "CharacterMesh" && (1..R6_PARTS.len()).contains(&part) && mesh > 0).then(|| (R6_PARTS[part], format!("rbxassetid://{mesh}")))
    };
    model.all().into_iter().filter_map(read).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn finds_sources() {
        let content = Path::new("content");
        assert_eq!(asset_id("http://www.roblox.com/asset/?version=1&ID=1234"), Some(1234));
        assert_eq!(asset_id("rbxassetid://987654 "), Some(987654));
        assert_eq!(asset_id("rbxassetid://12"), None);
        assert_eq!(asset_id("ünïcödé"), None);
        assert_eq!(Source::find("rbxasset://../secret", content), None);
        assert_eq!(Source::find("rbxasset://C:/secret", content), None);
        assert_eq!(Source::find("rbxasset://textures\\face.png", content), Some(Source::File(content.join("textures").join("face.png"))));
    }

    #[test]
    fn reads_the_outfit() {
        let outfit = Outfit::read("classic\nscale\theight\t0.95\ncolor\theadColor3\tA0B0C0\nitem\t12\tHat\t3\t0\t1\t2\t3\t4\t5\t1\t1\t1\nitem\tx\tHat\t3");
        assert!(outfit.classic);
        assert_eq!(outfit.scale("height"), 0.95);
        assert_eq!(outfit.color("headColor3"), Rgb([0xA0, 0xB0, 0xC0]));
        assert_eq!(outfit.items.len(), 1);
        assert_eq!(outfit.items[0].adjustment.as_ref().unwrap().rotation, vec3(3.0, 4.0, 5.0));
    }
}

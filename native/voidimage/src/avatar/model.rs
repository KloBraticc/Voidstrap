use super::math::{vec3, Frame, Vec3};
use super::reader::{unzigzag, Reader};
use super::work::QuickMap;
use std::collections::HashMap;
use std::sync::Arc;

const MAX_CHUNK: usize = 64 * 1024 * 1024;
const MAX_NODES: usize = 50_000;
const MAGIC: &[u8] = b"<roblox!";
const ZSTD: [u8; 4] = [0x28, 0xB5, 0x2F, 0xFD];

const USED: [&str; 36] = [
    "AlphaMode",
    "AnimationId",
    "AttachmentPoint",
    "BodyPart",
    "CFrame",
    "CageMeshContent",
    "CageMeshId",
    "CageOrigin",
    "Color",
    "Color3uint8",
    "ColorMap",
    "ColorMapContent",
    "DoubleSided",
    "Graphic",
    "InitialSize",
    "MeshContent",
    "MeshID",
    "MeshId",
    "Name",
    "PantsTemplate",
    "ReferenceMeshContent",
    "ReferenceMeshId",
    "ReferenceOrigin",
    "RotationOrder",
    "Scale",
    "ShirtTemplate",
    "SparkleColor",
    "Texture",
    "TextureContent",
    "TextureID",
    "TextureId",
    "Time",
    "Value",
    "ValuesAndTimes",
    "VertexColor",
    "size",
];

#[derive(Debug)]
pub struct Fields<T>(Vec<(&'static str, T)>);

impl<T> Default for Fields<T> {
    fn default() -> Fields<T> {
        Fields(Vec::new())
    }
}

impl<T> Fields<T> {
    pub fn get(&self, name: &str) -> Option<&T> {
        self.0.iter().find(|(own, _)| *own == name).map(|(_, value)| value)
    }

    pub fn insert(&mut self, name: &'static str, value: T) {
        match self.0.iter_mut().find(|(own, _)| *own == name) {
            Some((_, old)) => *old = value,
            None => self.0.push((name, value)),
        }
    }

    pub fn iter(&self) -> impl Iterator<Item = (&'static str, &T)> {
        self.0.iter().map(|(name, value)| (*name, value))
    }
}

pub fn used_name(name: &str) -> Option<&'static str> {
    USED.into_iter().find(|used| *used == name)
}

#[derive(Debug)]
pub struct Node {
    pub class: Arc<str>,
    pub name: String,
    pub parent: Option<usize>,
    pub children: Vec<usize>,
    pub texts: Fields<String>,
    pub vectors: Fields<Vec3>,
    pub frames: Fields<Frame>,
    pub numbers: Fields<f64>,
    pub curve: Vec<u8>,
}

impl Node {
    pub fn new(class: Arc<str>) -> Node {
        Node {
            class,
            name: String::new(),
            parent: None,
            children: Vec::new(),
            texts: Fields::default(),
            vectors: Fields::default(),
            frames: Fields::default(),
            numbers: Fields::default(),
            curve: Vec::new(),
        }
    }
}

#[derive(Default, Debug)]
pub struct Model {
    pub nodes: Vec<Node>,
    pub roots: Vec<usize>,
}

impl Model {
    pub fn read(data: &[u8]) -> Model {
        if data.starts_with(MAGIC) {
            read_binary(data)
        } else {
            super::xml::read_model(data).unwrap_or_default()
        }
    }

    pub fn below(&self, node: usize) -> Vec<usize> {
        let mut found = Vec::new();
        let mut open: Vec<usize> = self.nodes[node].children.iter().rev().copied().collect();
        while let Some(next) = open.pop() {
            found.push(next);
            open.extend(self.nodes[next].children.iter().rev());
        }
        found
    }

    pub fn all(&self) -> Vec<usize> {
        let mut found = self.roots.clone();
        for root in &self.roots {
            found.extend(self.below(*root));
        }
        found
    }

    pub fn child_of_class(&self, node: usize, class: &str) -> Option<usize> {
        self.nodes[node].children.iter().copied().find(|child| *self.nodes[*child].class == *class)
    }

    pub fn text(&self, node: usize, keys: &[&str]) -> Option<&str> {
        keys.iter().find_map(|key| self.nodes[node].texts.get(*key)).map(String::as_str).filter(|value| !value.is_empty())
    }

    pub fn outline(&self, data: &[u8]) -> String {
        if self.roots.is_empty() {
            let start: String = data.iter().take(12).map(|byte| format!("{byte:02X}")).collect();
            return format!("unreadable file starting with {start}");
        }
        let describe = |node: &usize| {
            let node = &self.nodes[*node];
            let mut keys: Vec<&str> = node.texts.iter().filter(|(_, value)| !value.is_empty()).map(|(key, _)| key).collect();
            keys.sort_unstable();
            if keys.is_empty() {
                format!("{} {}", node.class, node.name)
            } else {
                format!("{} {} [{}]", node.class, node.name, keys.join(","))
            }
        };
        self.all().iter().take(30).map(describe).collect::<Vec<_>>().join("; ")
    }

    pub fn connect(mut nodes: Vec<Node>) -> Model {
        let mut roots = Vec::new();
        for index in 0..nodes.len() {
            match nodes[index].parent {
                Some(parent) => nodes[parent].children.push(index),
                None => roots.push(index),
            }
        }
        let mut model = Model { nodes, roots };
        model.cut_loops();
        model
    }

    fn cut_loops(&mut self) {
        let mut reached = vec![false; self.nodes.len()];
        let mut open = self.roots.clone();
        while let Some(next) = open.pop() {
            reached[next] = true;
            open.extend(&self.nodes[next].children);
        }
        for (node, _) in self.nodes.iter_mut().zip(reached).filter(|(_, reached)| !reached) {
            node.children.clear();
        }
    }
}

struct Classes {
    nodes: Vec<Node>,
    by_class: HashMap<u32, (Arc<str>, Vec<usize>)>,
    by_reference: QuickMap<i32, usize>,
}

fn read_binary(data: &[u8]) -> Model {
    let mut classes = Classes { nodes: Vec::new(), by_class: HashMap::new(), by_reference: QuickMap::default() };
    let mut reader = Reader::new(data);
    if reader.take(32).is_none() {
        return Model::default();
    }
    while let Some((kind, body)) = next_chunk(&mut reader) {
        match &kind {
            b"INST" => classes.add(&body),
            b"PROP" => classes.fill(&body),
            b"PRNT" => classes.join(&body),
            b"END\0" => break,
            _ => None,
        };
    }
    Model::connect(classes.nodes)
}

fn next_chunk(reader: &mut Reader) -> Option<([u8; 4], Vec<u8>)> {
    let kind: [u8; 4] = reader.take(4)?.try_into().ok()?;
    let packed = reader.u32()? as usize;
    let size = reader.u32()? as usize;
    reader.take(4)?;
    let stored = reader.take(if packed != 0 { packed } else { size })?;
    if size > MAX_CHUNK || !matches!(&kind, b"INST" | b"PROP" | b"PRNT") {
        return Some((kind, Vec::new()));
    }
    let body = if packed == 0 {
        stored.to_vec()
    } else if stored.starts_with(&ZSTD) {
        unpack_zstd(stored, size)
    } else {
        unpack_lz4(stored, size)
    };
    Some((kind, body))
}

fn unpack_zstd(data: &[u8], size: usize) -> Vec<u8> {
    use std::io::Read;
    let mut output = Vec::with_capacity(size);
    let Ok(decoder) = ruzstd::decoding::StreamingDecoder::new(data) else { return output };
    if decoder.take(size as u64).read_to_end(&mut output).is_err() {
        output.clear();
    }
    output
}

fn unpack_lz4(data: &[u8], size: usize) -> Vec<u8> {
    let mut output = Vec::with_capacity(size);
    let mut reader = Reader::new(data);
    let run = |reader: &mut Reader, short: u8| -> Option<usize> {
        let mut length = short as usize;
        if short == 15 {
            loop {
                let more = reader.u8()?;
                length += more as usize;
                if more != 255 {
                    break;
                }
            }
        }
        Some(length)
    };
    let mut step = || -> Option<()> {
        let token = reader.u8()?;
        let literals = run(&mut reader, token >> 4)?;
        output.extend_from_slice(reader.take(literals)?);
        if reader.left() == 0 {
            return None;
        }
        let back = reader.u16()? as usize;
        let length = run(&mut reader, token & 15)? + 4;
        if back == 0 || back > output.len() || output.len() + length > size {
            return None;
        }
        let start = output.len() - back;
        if back >= length {
            output.extend_from_within(start..start + length);
        } else {
            for i in 0..length {
                output.push(output[start + i]);
            }
        }
        Some(())
    };
    while step().is_some() {}
    output
}

impl Classes {
    fn add(&mut self, body: &[u8]) -> Option<()> {
        let mut reader = Reader::new(body);
        let id = reader.u32()?;
        let class: Arc<str> = reader.text()?.into();
        reader.u8()?;
        let count = reader.u32()? as usize;
        if self.nodes.len() + count > MAX_NODES {
            return None;
        }
        let first = self.nodes.len();
        for (offset, reference) in reader.references(count)?.into_iter().enumerate() {
            self.nodes.push(Node::new(class.clone()));
            self.by_reference.insert(reference, first + offset);
        }
        self.by_class.insert(id, (class, (first..first + count).collect()));
        Some(())
    }

    fn join(&mut self, body: &[u8]) -> Option<()> {
        let mut reader = Reader::new(body);
        reader.u8()?;
        let count = reader.u32()? as usize;
        let children = reader.references(count)?;
        let parents = reader.references(count)?;
        for (child, parent) in children.iter().zip(&parents) {
            if let (Some(child), Some(parent)) = (self.by_reference.get(child), self.by_reference.get(parent)) {
                if child != parent {
                    self.nodes[*child].parent = Some(*parent);
                }
            }
        }
        Some(())
    }

    fn fill(&mut self, body: &[u8]) -> Option<()> {
        let mut reader = Reader::new(body);
        let (class, owners) = self.by_class.get(&reader.u32()?)?;
        let name = used_name(&reader.text()?)?;
        let kind = reader.u8()?;
        let count = owners.len();
        let nodes = &mut self.nodes;
        let mut number = |index: usize, value: f64| {
            nodes[owners[index]].numbers.insert(name, value);
        };
        match kind {
            1 => {
                let is_curve = name == "ValuesAndTimes" && class.ends_with("Curve");
                for owner in owners {
                    let value = reader.block()?;
                    let node = &mut nodes[*owner];
                    if is_curve {
                        node.curve = value.to_vec();
                    } else if name == "Name" {
                        node.name = String::from_utf8_lossy(value).into_owned();
                    } else {
                        node.texts.insert(name, String::from_utf8_lossy(value).into_owned());
                    }
                }
            }
            2 => reader.take(count)?.iter().enumerate().for_each(|(i, value)| number(i, *value as f64)),
            3 => reader.woven(count)?.into_iter().enumerate().for_each(|(i, value)| number(i, unzigzag(value) as f64)),
            4 => reader.woven_floats(count)?.into_iter().enumerate().for_each(|(i, value)| number(i, value as f64)),
            5 => {
                for i in 0..count {
                    number(i, f64::from_le_bytes(reader.take(8)?.try_into().ok()?));
                }
            }
            11 | 18 => reader.woven(count)?.into_iter().enumerate().for_each(|(i, value)| number(i, value as f64)),
            12 | 14 => {
                let (xs, ys, zs) = (reader.woven_floats(count)?, reader.woven_floats(count)?, reader.woven_floats(count)?);
                for (i, owner) in owners.iter().enumerate() {
                    nodes[*owner].vectors.insert(name, vec3(xs[i], ys[i], zs[i]));
                }
            }
            16 => {
                let mut rotations = Vec::with_capacity(count);
                for _ in 0..count {
                    rotations.push(read_rotation(&mut reader)?);
                }
                let (xs, ys, zs) = (reader.woven_floats(count)?, reader.woven_floats(count)?, reader.woven_floats(count)?);
                for (i, owner) in owners.iter().enumerate() {
                    let position = [xs[i] as f64, ys[i] as f64, zs[i] as f64];
                    nodes[*owner].frames.insert(name, Frame { position, rotation: rotations[i] });
                }
            }
            26 => {
                let bytes = reader.take(count * 3)?;
                for (i, owner) in owners.iter().enumerate() {
                    let channel = |offset: usize| bytes[count * offset + i] as f32 / 255.0;
                    nodes[*owner].vectors.insert(name, vec3(channel(0), channel(1), channel(2)));
                }
            }
            27 => {
                let bytes = reader.take(count.checked_mul(8)?)?;
                for i in 0..count {
                    let raw = (0..8).fold(0u64, |value, part| value << 8 | bytes[part * count + i] as u64);
                    number(i, ((raw >> 1) as i64 ^ -((raw & 1) as i64)) as f64);
                }
            }
            34 => {
                let sources = reader.woven(count)?;
                let filled = reader.u32()? as usize;
                let holders = owners.iter().zip(&sources).filter(|(_, source)| **source != 0).map(|(owner, _)| *owner);
                for owner in holders.take(filled) {
                    nodes[owner].texts.insert(name, reader.text()?);
                }
            }
            _ => {}
        }
        Some(())
    }
}

fn read_rotation(reader: &mut Reader) -> Option<[[f64; 3]; 3]> {
    let id = reader.u8()?;
    if id != 0 {
        return Some(named_rotation(id));
    }
    let mut rotation = [[0.0; 3]; 3];
    for value in rotation.iter_mut().flatten() {
        *value = reader.f32()? as f64;
    }
    Some(rotation)
}

fn named_rotation(id: u8) -> [[f64; 3]; 3] {
    let axis = |index: u8| -> [f64; 3] {
        let mut direction = [0.0; 3];
        direction[(index % 3) as usize] = if index < 3 { 1.0 } else { -1.0 };
        direction
    };
    let id = id.wrapping_sub(1);
    let (right, up) = (id / 6, id % 6);
    if id >= 36 || right % 3 == up % 3 {
        return Frame::IDENTITY.rotation;
    }
    let (x, y) = (axis(right), axis(up));
    let z = [x[1] * y[2] - x[2] * y[1], x[2] * y[0] - x[0] * y[2], x[0] * y[1] - x[1] * y[0]];
    [[x[0], y[0], z[0]], [x[1], y[1], z[1]], [x[2], y[2], z[2]]]
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn named_rotations_match_the_known_table() {
        assert_eq!(named_rotation(2), [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]]);
        assert_eq!(named_rotation(3), [[1.0, 0.0, 0.0], [0.0, 0.0, -1.0], [0.0, 1.0, 0.0]]);
        assert_eq!(named_rotation(7), [[0.0, 1.0, 0.0], [1.0, 0.0, 0.0], [0.0, 0.0, -1.0]]);
        assert_eq!(named_rotation(14), [[0.0, 0.0, -1.0], [0.0, 1.0, 0.0], [1.0, 0.0, 0.0]]);
        assert_eq!(named_rotation(20), [[-1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, -1.0]]);
        assert_eq!(named_rotation(35), [[0.0, 0.0, -1.0], [0.0, -1.0, 0.0], [-1.0, 0.0, 0.0]]);
    }

    #[test]
    fn repeats_short_matches() {
        assert_eq!(unpack_lz4(&[0x15, b'a', 1, 0, 0x10, b'b'], 11), b"aaaaaaaaaab");
    }

    #[test]
    fn survives_cut_files() {
        let mut data = MAGIC.to_vec();
        data.extend([0; 40]);
        for length in 0..data.len() {
            Model::read(&data[..length]);
        }
    }
}

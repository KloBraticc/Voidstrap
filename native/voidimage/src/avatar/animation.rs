use super::math::Frame;
use super::model::Model;
use super::outfit;
use super::reader::Reader;
use std::collections::HashMap;

const TICKS_PER_SECOND: f64 = 2400.0;
const SAMPLES_PER_SECOND: f64 = 30.0;
const MAX_SAMPLES: usize = 1800;
const CONSTANT: u8 = 0;
const CUBIC: u8 = 2;
const KEY_SIZE: usize = 14;
const ROTATION_ORDERS: [&str; 6] = ["XYZ", "XZY", "YZX", "YXZ", "ZXY", "ZYX"];

#[derive(Debug, Default)]
pub struct Animation {
    pub length: f64,
    pub times: Vec<f64>,
    pub tracks: HashMap<String, Vec<Frame>>,
}

impl Animation {
    pub fn read(data: &[u8]) -> Option<Animation> {
        let model = Model::read(data);
        read_keyframes(&model).or_else(|| read_curves(&model))
    }

    pub fn moment(&self, time: f64) -> (usize, usize, f64) {
        let last = self.times.len() - 1;
        let length = if self.length > 0.0 { self.length } else { self.times[last] };
        if last == 0 || length <= 0.0 {
            return (0, 0, 0.0);
        }
        let time = time.rem_euclid(length);
        let next = self.times.partition_point(|at| *at < time);
        if next == 0 || next > last {
            let only = next.min(last);
            return (only, only, 0.0);
        }
        let span = self.times[next] - self.times[next - 1];
        (next - 1, next, if span <= 1e-9 { 0.0 } else { (time - self.times[next - 1]) / span })
    }
}

impl Animation {
    pub fn frame(&self, bone: &str, (from, to, amount): (usize, usize, f64)) -> Option<Frame> {
        let track = self.tracks.get(bone)?;
        Some(if from == to { track[from] } else { track[from].lerp(&track[to], amount) })
    }
}

pub struct Act<'a> {
    pub animation: &'a Animation,
    pub time: f64,
    pub weight: f64,
}

fn read_keyframes(model: &Model) -> Option<Animation> {
    let mut moments: Vec<(f64, Vec<(&str, Frame)>)> = Vec::new();
    for (index, node) in model.nodes.iter().enumerate().filter(|(_, node)| &*node.class == "Keyframe") {
        let poses: Vec<(&str, Frame)> = model
            .below(index)
            .into_iter()
            .map(|pose| &model.nodes[pose])
            .filter(|pose| &*pose.class == "Pose" && outfit::is_bone(&pose.name))
            .filter_map(|pose| pose.frames.get("CFrame").map(|frame| (pose.name.as_str(), *frame)))
            .collect();
        if let (Some(time), false) = (node.numbers.get("Time"), poses.is_empty()) {
            moments.push((*time, poses));
        }
    }
    moments.sort_by(|a, b| a.0.total_cmp(&b.0));
    let mut tracks: HashMap<String, Vec<Frame>> = HashMap::new();
    for (moment, (_, poses)) in moments.iter().enumerate() {
        for (name, frame) in poses {
            if !tracks.contains_key(*name) {
                tracks.insert((*name).to_owned(), vec![Frame::IDENTITY; moments.len()]);
            }
            if let Some(track) = tracks.get_mut(*name) {
                track[moment] = *frame;
            }
        }
    }
    let times: Vec<f64> = moments.iter().map(|moment| moment.0).collect();
    Some(Animation { length: *times.last()?, times, tracks })
}

struct Key {
    time: f64,
    mode: u8,
    value: f64,
    left: f64,
    right: f64,
}

#[derive(Default)]
struct Curves {
    position: [Vec<Key>; 3],
    rotation: [Vec<Key>; 3],
    order: usize,
}

fn read_curves(model: &Model) -> Option<Animation> {
    let mut parts: HashMap<&str, Curves> = HashMap::new();
    for curve in model.nodes.iter().filter(|node| !node.curve.is_empty()) {
        let keys = read_keys(&curve.curve)?;
        if keys.is_empty() {
            continue;
        }
        if &*curve.class != "FloatCurve" {
            return None;
        }
        let Some(axis) = ["X", "Y", "Z"].iter().position(|axis| *axis == curve.name) else { continue };
        let Some(group) = curve.parent.map(|group| &model.nodes[group]) else { continue };
        let Some(part) = group.parent.map(|part| model.nodes[part].name.as_str()).filter(|name| outfit::is_bone(name)) else { continue };
        match &*group.class {
            "Vector3Curve" => parts.entry(part).or_default().position[axis] = keys,
            "EulerRotationCurve" => {
                let curves = parts.entry(part).or_default();
                curves.rotation[axis] = keys;
                curves.order = group.numbers.get("RotationOrder").map_or(0, |order| *order as usize).min(ROTATION_ORDERS.len() - 1);
            }
            _ => {}
        }
    }
    let ends = parts.values().flat_map(|part| part.position.iter().chain(&part.rotation)).filter_map(|keys| keys.last());
    let length = ends.map(|key| key.time).reduce(f64::max)?;
    let steps = ((length * SAMPLES_PER_SECOND).ceil() as usize).min(MAX_SAMPLES);
    let times: Vec<f64> = (0..=steps).map(|i| if steps == 0 { 0.0 } else { length * i as f64 / steps as f64 }).collect();
    let tracks = parts.iter().map(|(name, curves)| ((*name).to_owned(), times.iter().map(|time| curves.pose(*time)).collect())).collect();
    Some(Animation { length, times, tracks })
}

impl Curves {
    fn pose(&self, time: f64) -> Frame {
        let position = |axis: usize| value_at(&self.position[axis], time);
        let mut pose = Frame::at(position(0), position(1), position(2));
        for axis in ROTATION_ORDERS[self.order].bytes().map(|name| (name - b'X') as usize) {
            let mut angles = [0.0; 3];
            angles[axis] = value_at(&self.rotation[axis], time);
            pose = pose * Frame::angles(angles[0], angles[1], angles[2]);
        }
        pose
    }
}

fn value_at(keys: &[Key], time: f64) -> f64 {
    let next = keys.partition_point(|key| key.time <= time);
    if next == 0 {
        return keys.first().map_or(0.0, |key| key.value);
    }
    let from = &keys[next - 1];
    let Some(to) = keys.get(next).filter(|_| from.mode != CONSTANT) else { return from.value };
    let span = to.time - from.time;
    let t = (time - from.time) / span;
    if from.mode != CUBIC {
        return from.value + (to.value - from.value) * t;
    }
    let (t2, t3) = (t * t, t * t * t);
    (2.0 * t3 - 3.0 * t2 + 1.0) * from.value + (t3 - 2.0 * t2 + t) * span * from.right + (3.0 * t2 - 2.0 * t3) * to.value + (t3 - t2) * span * to.left
}

fn read_keys(data: &[u8]) -> Option<Vec<Key>> {
    let mut reader = Reader::new(data);
    reader.u32()?;
    let count = reader.u32()? as usize;
    if count == 0 {
        return Some(Vec::new());
    }
    let packed = reader.take(count.checked_mul(KEY_SIZE)?)?;
    reader.take(8)?;
    let mut times = Reader::new(reader.take(count * 4)?);
    if reader.left() != 0 {
        return None;
    }
    let mut keys = Vec::with_capacity(count);
    for key in packed.chunks_exact(KEY_SIZE) {
        let mut values = Reader::new(&key[2..]);
        let mut next = || values.f32().map(|value| value as f64);
        keys.push(Key { time: times.u32()? as f64 / TICKS_PER_SECOND, mode: key[0], value: next()?, left: next()?, right: next()? });
    }
    keys.sort_by(|a, b| a.time.total_cmp(&b.time));
    Some(keys)
}

use super::math::{vec3, Vec3};
use super::mesh::Mesh;
use super::reader::{unzigzag, Reader};

pub const MAGIC: &[u8] = b"DRACO";

const MAX_COUNT: usize = 500_000;
const MAX_COMPONENTS: usize = 4;
const TRIANGLE_MESH: u8 = 1;
const SEQUENTIAL: u8 = 0;
const METADATA: u16 = 0x8000;
const POSITION: u8 = 0;
const NORMAL: u8 = 1;
const COORD: u8 = 3;
const GENERIC: u8 = 4;
const FLOAT: u8 = 9;
const NO_PREDICTION: i8 = -2;
const DIFFERENCE: i8 = 0;
const WRAP: i8 = 1;

struct Attribute {
    kind: u8,
    data_type: u8,
    components: usize,
    coding: u8,
    floats: Vec<f32>,
    integers: Vec<i32>,
}

pub fn decode(data: &[u8]) -> Option<Mesh> {
    let mut reader = Reader::new(data);
    if reader.take(MAGIC.len())? != MAGIC || reader.u8()? != 2 {
        return None;
    }
    let minor = reader.u8()?;
    let (kind, method, flags) = (reader.u8()?, reader.u8()?, reader.u16()?);
    if minor < 2 || kind != TRIANGLE_MESH || method != SEQUENTIAL || flags & METADATA != 0 {
        return None;
    }
    let faces = reader.varint()? as usize;
    let points = reader.varint()? as usize;
    if !(1..=MAX_COUNT).contains(&faces) || !(1..=MAX_COUNT).contains(&points) {
        return None;
    }
    let triangles = read_triangles(&mut reader, faces, points)?;
    let mut attributes = Vec::new();
    for _ in 0..reader.u8()? {
        attributes.extend(read_attributes(&mut reader, points)?);
    }
    let positions = find(&mut attributes, |a| a.kind == POSITION && a.components == 3)?;
    let normals = find(&mut attributes, |a| a.kind == NORMAL && a.components == 3).or_else(|| find(&mut attributes, |a| a.kind == GENERIC && a.data_type == FLOAT && a.components == 3));
    let coords = find(&mut attributes, |a| a.kind == COORD && a.components == 2);
    let triples = |values: Vec<f32>| values.chunks_exact(3).map(|v| vec3(v[0], v[1], v[2])).collect::<Vec<Vec3>>();
    Some(Mesh {
        positions: triples(positions),
        normals: normals.map_or_else(|| vec![Vec3::UP; points], triples),
        coords: coords.map_or_else(|| vec![[0.0; 2]; points], |values| values.chunks_exact(2).map(|v| [v[0], v[1]]).collect()),
        triangles,
    })
}

fn find(attributes: &mut [Attribute], matches: impl Fn(&Attribute) -> bool) -> Option<Vec<f32>> {
    attributes.iter_mut().find(|a| matches(a) && !a.floats.is_empty()).map(|a| std::mem::take(&mut a.floats))
}

fn read_triangles(reader: &mut Reader, faces: usize, points: usize) -> Option<Vec<[u32; 3]>> {
    let count = faces * 3;
    let indices: Vec<u32> = if reader.u8()? == 0 {
        let mut last = 0i32;
        let symbols = read_symbols(reader, count, 1)?;
        symbols.into_iter().map(|symbol| {
            let step = (symbol >> 1) as i32;
            last = last.wrapping_add(if symbol & 1 != 0 { -step } else { step });
            last as u32
        }).collect()
    } else if points < 1 << 8 {
        reader.take(count)?.iter().map(|byte| *byte as u32).collect()
    } else if points < 1 << 16 {
        reader.take(count * 2)?.chunks_exact(2).map(|b| u16::from_le_bytes([b[0], b[1]]) as u32).collect()
    } else if points < 1 << 21 {
        (0..count).map(|_| reader.varint().map(|value| value as u32)).collect::<Option<_>>()?
    } else {
        reader.take(count * 4)?.chunks_exact(4).map(|b| u32::from_le_bytes([b[0], b[1], b[2], b[3]])).collect()
    };
    Some(indices.chunks_exact(3).map(|t| [t[0], t[1], t[2]]).collect())
}

fn read_attributes(reader: &mut Reader, points: usize) -> Option<Vec<Attribute>> {
    let count = reader.varint()? as usize;
    if count > 64 {
        return None;
    }
    let mut attributes = Vec::with_capacity(count);
    for _ in 0..count {
        let (kind, data_type, components) = (reader.u8()?, reader.u8()?, reader.u8()? as usize);
        reader.u8()?;
        reader.varint()?;
        if !(1..=MAX_COMPONENTS).contains(&components) {
            return None;
        }
        attributes.push(Attribute { kind, data_type, components, coding: 0, floats: Vec::new(), integers: Vec::new() });
    }
    for attribute in &mut attributes {
        attribute.coding = reader.u8()?;
    }
    for attribute in &mut attributes {
        let values = points * attribute.components;
        match attribute.coding {
            0 => {
                let bytes = reader.take(values * type_size(attribute.data_type)?)?;
                if attribute.data_type == FLOAT {
                    attribute.floats = bytes.chunks_exact(4).map(|b| super::reader::finite(f32::from_le_bytes([b[0], b[1], b[2], b[3]]))).collect();
                }
            }
            1 | 2 => attribute.integers = read_integers(reader, values, attribute.components)?,
            _ => return None,
        }
    }
    for attribute in attributes.iter_mut().filter(|a| a.coding == 2) {
        let mut low = [0.0; MAX_COMPONENTS];
        for value in &mut low[..attribute.components] {
            *value = reader.f32()?;
        }
        let range = reader.f32()?;
        let bits = reader.u8()?;
        if !(1..=30).contains(&bits) {
            return None;
        }
        let step = range / ((1u32 << bits) - 1) as f32;
        let components = attribute.components;
        attribute.floats = attribute.integers.iter().enumerate().map(|(i, value)| *value as f32 * step + low[i % components]).collect();
    }
    Some(attributes)
}

fn type_size(data_type: u8) -> Option<usize> {
    match data_type {
        1 | 2 | 11 => Some(1),
        3 | 4 => Some(2),
        5 | 6 | 9 => Some(4),
        7 | 8 | 10 => Some(8),
        _ => None,
    }
}

fn read_integers(reader: &mut Reader, count: usize, components: usize) -> Option<Vec<i32>> {
    let prediction = reader.u8()? as i8;
    let transform = if prediction == NO_PREDICTION { WRAP } else { reader.u8()? as i8 };
    if !matches!(prediction, NO_PREDICTION | DIFFERENCE) || transform != WRAP {
        return None;
    }
    let symbols = if reader.u8()? > 0 {
        read_symbols(reader, count, components)?
    } else {
        let size = reader.u8()? as usize;
        if !(1..=4).contains(&size) {
            return None;
        }
        reader.take(count * size)?.chunks_exact(size).map(|bytes| bytes.iter().rev().fold(0, |value, byte| value << 8 | *byte as u32)).collect()
    };
    let mut values: Vec<i32> = symbols.into_iter().map(unzigzag).collect();
    if prediction == DIFFERENCE {
        let (low, high) = (reader.u32()? as i32, reader.u32()? as i32);
        let span = high.checked_sub(low)?.checked_add(1)?;
        for i in 0..values.len() {
            let before = if i < components { 0 } else { values[i - components] };
            let value = before.clamp(low, high.max(low)).wrapping_add(values[i]);
            values[i] = if value > high {
                value.wrapping_sub(span)
            } else if value < low {
                value.wrapping_add(span)
            } else {
                value
            };
        }
    }
    Some(values)
}

fn read_symbols(reader: &mut Reader, count: usize, components: usize) -> Option<Vec<u32>> {
    match reader.u8()? {
        0 => {
            let mut lengths = Symbols::open(reader, 5)?;
            let mut bits = Bits { data: reader.take(reader.left())?, at: 0 };
            let after = bits.data;
            let mut values = Vec::with_capacity(count);
            for _ in 0..count / components {
                let length = lengths.next()?;
                for _ in 0..components {
                    values.push(bits.take(length)?);
                }
            }
            *reader = Reader::new(after.get(bits.at.div_ceil(8)..)?);
            Some(values)
        }
        1 => {
            let bits = reader.u8()? as u32;
            if !(1..=18).contains(&bits) {
                return None;
            }
            let mut symbols = Symbols::open(reader, bits)?;
            (0..count).map(|_| symbols.next()).collect()
        }
        _ => None,
    }
}

struct Bits<'a> {
    data: &'a [u8],
    at: usize,
}

impl Bits<'_> {
    fn take(&mut self, count: u32) -> Option<u32> {
        if count > 32 || self.at + count as usize > self.data.len() * 8 {
            return None;
        }
        let first = self.at / 8;
        let bytes = &self.data[first..self.data.len().min(first + 8)];
        let window = bytes.iter().rev().fold(0u64, |value, byte| value << 8 | *byte as u64);
        let value = window >> (self.at % 8) & ((1u64 << count) - 1);
        self.at += count as usize;
        Some(value as u32)
    }
}

struct Symbols<'a> {
    data: &'a [u8],
    at: usize,
    state: u32,
    precision: u32,
    ranges: Vec<(u32, u32)>,
    lookup: Vec<u32>,
}

impl<'a> Symbols<'a> {
    fn open(reader: &mut Reader<'a>, bits: u32) -> Option<Symbols<'a>> {
        let precision = (bits * 3 / 2).clamp(12, 20);
        let count = reader.varint()? as usize;
        if count == 0 || count / 64 > reader.left() {
            return None;
        }
        let mut shares = Vec::with_capacity(count);
        while shares.len() < count {
            let first = reader.u8()? as u32;
            if first & 3 == 3 {
                shares.resize(shares.len() + (first >> 2) as usize + 1, 0);
                continue;
            }
            let mut share = first >> 2;
            for extra in 0..first & 3 {
                share |= (reader.u8()? as u32) << (8 * (extra + 1) - 2);
            }
            shares.push(share);
        }
        if shares.len() != count {
            return None;
        }
        let mut lookup = Vec::with_capacity(1 << precision);
        let mut ranges = Vec::with_capacity(count);
        for (symbol, share) in shares.into_iter().enumerate() {
            ranges.push((share, lookup.len() as u32));
            if lookup.len() + share as usize > 1 << precision {
                return None;
            }
            lookup.resize(lookup.len() + share as usize, symbol as u32);
        }
        if lookup.len() != 1 << precision {
            return None;
        }
        let size = reader.varint()? as usize;
        let data = reader.take(size)?;
        let extra = (*data.last()? >> 6) as usize;
        let at = data.len().checked_sub(extra + 1)?;
        let tail = data[at..].iter().rev().fold(0u32, |value, byte| value << 8 | *byte as u32);
        let state = (tail & ((1u32 << (extra * 8 + 6)) - 1)) + (4 << precision);
        Some(Symbols { data, at, state, precision, ranges, lookup })
    }

    fn next(&mut self) -> Option<u32> {
        while self.state < 4 << self.precision && self.at > 0 {
            self.at -= 1;
            self.state = self.state << 8 | self.data[self.at] as u32;
        }
        let place = self.state & ((1 << self.precision) - 1);
        let symbol = self.lookup[place as usize];
        let (share, start) = self.ranges[symbol as usize];
        self.state = (self.state >> self.precision).checked_mul(share)?.checked_add(place - start)?;
        Some(symbol)
    }
}

use super::draco;
use super::math::{vec3, Vec3};
use super::reader::{finite, Reader};

const MAX_BYTES: usize = 64 * 1024 * 1024;
const MAX_COUNT: usize = 500_000;
const VERTEX_SIZE: usize = 40;
const SKINNING_SIZE: usize = 8;
const CHUNK_HEADER: usize = 16;
const DRACO_SEARCH: usize = 256;

#[derive(Default, Debug)]
pub struct Mesh {
    pub positions: Vec<Vec3>,
    pub normals: Vec<Vec3>,
    pub coords: Vec<[f32; 2]>,
    pub triangles: Vec<[u32; 3]>,
}

impl Mesh {
    pub fn read(data: &[u8]) -> Option<Mesh> {
        if data.len() > MAX_BYTES {
            return None;
        }
        let line_end = data.iter().take(64).position(|byte| *byte == b'\n')? + 1;
        let version = std::str::from_utf8(&data[..line_end]).ok()?.trim().strip_prefix("version ")?;
        let major: u32 = version.split('.').next()?.parse().ok()?;
        let body = &data[line_end..];
        let packed = body.windows(draco::MAGIC.len()).take(DRACO_SEARCH).position(|part| part == draco::MAGIC);
        let mesh = match (packed, major) {
            (Some(start), _) => read_draco(&body[start..], body),
            (None, 1) => read_text(body, if version.starts_with("1.00") { 0.5 } else { 1.0 }),
            (None, 2..=5) => read_plain(body, major),
            _ => read_chunks(body),
        }?;
        (!mesh.positions.is_empty() && !mesh.triangles.is_empty()).then_some(mesh)
    }

    fn keep_valid(&mut self) {
        let count = self.positions.len() as u32;
        self.triangles.retain(|triangle| triangle.iter().all(|index| *index < count));
    }
}

fn read_text(body: &[u8], scale: f32) -> Option<Mesh> {
    let text = std::str::from_utf8(body).ok()?;
    let mut groups = text.split('[').skip(1).map(|group| {
        let mut values = group.split(']').next().unwrap_or_default().split(',').map(|value| finite(value.trim().parse().unwrap_or(0.0)));
        vec3(values.next().unwrap_or(0.0), values.next().unwrap_or(0.0), values.next().unwrap_or(0.0))
    });
    let mut mesh = Mesh::default();
    while let (Some(position), Some(normal), Some(coord)) = (groups.next(), groups.next(), groups.next()) {
        mesh.positions.push(position * scale);
        mesh.normals.push(normal);
        mesh.coords.push([coord.x, 1.0 - coord.y]);
        if mesh.positions.len() > MAX_COUNT {
            return None;
        }
    }
    mesh.triangles = (0..mesh.positions.len() as u32 / 3).map(|i| [i * 3, i * 3 + 1, i * 3 + 2]).collect();
    Some(mesh)
}

fn read_plain(body: &[u8], major: u32) -> Option<Mesh> {
    let mut header = Reader::new(body);
    let header_size = header.u16()? as usize;
    let first = header.u16()? as usize;
    let (vertex_size, levels, vertices, faces, bones);
    match major {
        2 => {
            vertex_size = first & 255;
            vertices = header.u32()? as usize;
            faces = header.u32()? as usize;
            (levels, bones) = (0, 0);
        }
        3 => {
            vertex_size = first & 255;
            header.u16()?;
            levels = header.u16()?;
            vertices = header.u32()? as usize;
            faces = header.u32()? as usize;
            bones = 0;
        }
        _ => {
            vertex_size = VERTEX_SIZE;
            vertices = header.u32()? as usize;
            faces = header.u32()? as usize;
            levels = header.u16()?;
            bones = header.u16()?;
        }
    }
    if !(12..=256).contains(&header_size) || vertex_size < 32 || !is_sane(vertices) || !is_sane(faces) {
        return None;
    }
    let mut reader = Reader::new(body);
    reader.take(header_size)?;
    let mut mesh = read_vertices(reader.take(vertices * vertex_size)?, vertex_size)?;
    if bones > 0 {
        reader.take(vertices * SKINNING_SIZE)?;
    }
    let indices = reader.take(faces * 12)?;
    let mut used = faces;
    if levels >= 2 {
        if let (Some(0), Some(second)) = (reader.u32(), reader.u32()) {
            if second > 0 && second as usize <= faces {
                used = second as usize;
            }
        }
    }
    mesh.triangles = read_triangles(&indices[..used * 12]);
    mesh.keep_valid();
    Some(mesh)
}

fn read_chunks(body: &[u8]) -> Option<Mesh> {
    let mut reader = Reader::new(find_chunk(body, b"COREMESH")?);
    let vertices = reader.u32()? as usize;
    if !is_sane(vertices) {
        return None;
    }
    let mut mesh = read_vertices(reader.take(vertices * VERTEX_SIZE)?, VERTEX_SIZE)?;
    let faces = reader.u32()? as usize;
    if !is_sane(faces) {
        return None;
    }
    let indices = reader.take(faces * 12)?;
    mesh.triangles = read_triangles(&indices[..finest_faces(body, faces) * 12]);
    mesh.keep_valid();
    Some(mesh)
}

fn read_draco(packed: &[u8], body: &[u8]) -> Option<Mesh> {
    let mut mesh = draco::decode(packed)?;
    let used = finest_faces(body, mesh.triangles.len());
    mesh.triangles.truncate(used);
    mesh.keep_valid();
    Some(mesh)
}

fn finest_faces(body: &[u8], faces: usize) -> usize {
    let read = || {
        let mut levels = Reader::new(find_chunk(body, b"LODS\0\0\0\0")?);
        levels.take(3)?;
        let count = levels.u32()?;
        let (first, next) = (levels.u32()?, levels.u32()? as usize);
        (count >= 2 && first == 0 && next > 0 && next < faces).then_some(next)
    };
    read().unwrap_or(faces)
}

fn find_chunk<'a>(body: &'a [u8], name: &[u8; 8]) -> Option<&'a [u8]> {
    let mut reader = Reader::new(body);
    while reader.left() >= CHUNK_HEADER {
        let found = reader.take(8)?;
        reader.u32()?;
        let chunk = reader.block()?;
        if found == name {
            return Some(chunk);
        }
    }
    None
}

fn is_sane(count: usize) -> bool {
    (1..=MAX_COUNT).contains(&count)
}

fn read_vertices(data: &[u8], size: usize) -> Option<Mesh> {
    let count = data.len() / size;
    let mut mesh = Mesh { positions: Vec::with_capacity(count), normals: Vec::with_capacity(count), coords: Vec::with_capacity(count), triangles: Vec::new() };
    for vertex in data.chunks_exact(size) {
        let mut reader = Reader::new(vertex);
        mesh.positions.push(vec3(reader.f32()?, reader.f32()?, reader.f32()?));
        mesh.normals.push(vec3(reader.f32()?, reader.f32()?, reader.f32()?));
        mesh.coords.push([reader.f32()?, reader.f32()?]);
    }
    Some(mesh)
}

fn read_triangles(data: &[u8]) -> Vec<[u32; 3]> {
    let index = |bytes: &[u8]| u32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]);
    data.chunks_exact(12).map(|face| [index(face), index(&face[4..]), index(&face[8..])]).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_text_meshes() {
        let mesh = Mesh::read(b"version 1.00\n1\n[2,4,6][0,1,0][0.25,0.25,0][0,0,0][0,1,0][0,0,0][2,0,0][0,1,0][1,1,0]").unwrap();
        assert_eq!(mesh.positions[0], vec3(1.0, 2.0, 3.0));
        assert_eq!(mesh.coords[0], [0.25, 0.75]);
        assert_eq!(mesh.triangles, [[0, 1, 2]]);
    }

    #[test]
    fn refuses_damaged_headers() {
        assert!(Mesh::read(b"").is_none());
        assert!(Mesh::read(b"version 7.00\nDRACO").is_none());
        assert!(Mesh::read(b"version 2.00\n\x0c\x00\x24\x0c\xff\xff\xff\xff\x01\x00\x00\x00").is_none());
    }
}

use super::math::{vec3, Bounds, Matrix, Rgb, Vec3};
use super::mesh::Mesh;
use super::reader::finite;
use super::scene::{bounds_of, Piece, Scene};
use super::texture::Texture;
use super::work::{self, QuickMap};
use std::sync::Arc;

const LIGHT_GRAY: Rgb = Rgb([211, 211, 211]);

struct Material {
    name: String,
    color: Rgb,
    map: Option<String>,
}

#[derive(Default)]
struct Group {
    material: String,
    mesh: Mesh,
    known: QuickMap<[i32; 3], u32>,
}

pub fn read(shapes: &str, materials: &str, pictures: &[(&str, &[u8])], bounds: Option<Bounds>, camera: Option<[f32; 2]>) -> Option<Scene> {
    let materials = read_materials(materials);
    let mut maps: Vec<&str> = Vec::new();
    for map in materials.iter().filter_map(|material| material.map.as_deref()) {
        if !maps.contains(&map) {
            maps.push(map);
        }
    }
    let textures = work::map(maps.len(), |index| {
        let named = pictures.iter().find(|(name, _)| *name == maps[index]).or_else(|| pictures.get(index));
        named.and_then(|(_, data)| Texture::decode(data)).map(Arc::new)
    });
    let groups: Vec<Group> = read_shapes(shapes).into_iter().filter(|group| !group.mesh.triangles.is_empty()).collect();
    if groups.is_empty() {
        return None;
    }
    let extent = bounds_of(groups.iter().flat_map(|group| group.mesh.positions.iter().copied()));
    let middle = extent.center();
    let yaw = camera.map_or(180.0, |[x, z]| ((x - middle.x) as f64).atan2((z - middle.z) as f64).to_degrees());
    let pieces = groups
        .into_iter()
        .map(|group| {
            let material = materials.iter().rev().find(|material| material.name == group.material);
            let map = material.and_then(|material| material.map.as_deref());
            let texture = map.and_then(|map| maps.iter().position(|own| *own == map)).and_then(|index| textures[index].clone());
            let tint = if texture.is_some() { Vec3::ONE } else { material.map_or(LIGHT_GRAY, |material| material.color).linear() };
            Piece { mesh: group.mesh, texture, tint, bone: 0, offset: Matrix::IDENTITY, skin: None, double_sided: true }
        })
        .collect();
    let bounds = bounds.filter(|bounds| bounds.size().is_positive()).unwrap_or(extent);
    Some(Scene::new(pieces, &[], bounds, yaw))
}

fn number(text: Option<&str>) -> f32 {
    finite(text.and_then(|text| text.parse().ok()).unwrap_or(0.0))
}

fn read_materials(text: &str) -> Vec<Material> {
    let mut materials: Vec<Material> = Vec::new();
    for line in text.lines() {
        let mut parts = line.split_whitespace();
        match (parts.next(), materials.last_mut()) {
            (Some("newmtl"), _) => {
                if let Some(name) = parts.next() {
                    materials.push(Material { name: name.to_owned(), color: LIGHT_GRAY, map: None });
                }
            }
            (Some("Kd"), Some(material)) => material.color = Rgb::from_unit(vec3(number(parts.next()), number(parts.next()), number(parts.next()))),
            (Some("map_Kd"), Some(material)) => material.map = parts.last().map(str::to_owned),
            _ => {}
        }
    }
    materials
}

fn read_shapes(text: &str) -> Vec<Group> {
    let (mut positions, mut normals, mut coords) = (Vec::new(), Vec::new(), Vec::new());
    let mut groups: Vec<Group> = Vec::new();
    let mut current: Option<usize> = None;
    let mut material = String::new();
    let mut corners = Vec::new();
    for line in text.lines() {
        let mut parts = line.split_whitespace();
        match parts.next() {
            Some("v") => positions.push(vec3(number(parts.next()), number(parts.next()), number(parts.next()))),
            Some("vn") => normals.push(vec3(number(parts.next()), number(parts.next()), number(parts.next()))),
            Some("vt") => coords.push([number(parts.next()), 1.0 - number(parts.next())]),
            Some("usemtl") => {
                material = parts.next().unwrap_or_default().to_owned();
                current = groups.iter().position(|group| group.material == material);
            }
            Some("f") => {
                let index = *current.get_or_insert_with(|| {
                    groups.push(Group { material: material.clone(), ..Group::default() });
                    groups.len() - 1
                });
                let group = &mut groups[index];
                corners.clear();
                for part in parts {
                    let mut fields = part.split('/');
                    let key = [resolve(fields.next(), positions.len()), resolve(fields.next(), coords.len()), resolve(fields.next(), normals.len())];
                    if key[0] < 0 {
                        corners.clear();
                        break;
                    }
                    let mesh = &mut group.mesh;
                    corners.push(*group.known.entry(key).or_insert_with(|| {
                        mesh.positions.push(positions[key[0] as usize]);
                        mesh.coords.push(if key[1] >= 0 { coords[key[1] as usize] } else { [0.0; 2] });
                        mesh.normals.push(if key[2] >= 0 { normals[key[2] as usize] } else { Vec3::UP });
                        mesh.positions.len() as u32 - 1
                    }));
                }
                for pair in corners.windows(2).skip(1) {
                    group.mesh.triangles.push([corners[0], pair[0], pair[1]]);
                }
            }
            _ => {}
        }
    }
    groups
}

fn resolve(text: Option<&str>, count: usize) -> i32 {
    let Some(index) = text.and_then(|text| text.parse::<i64>().ok()).filter(|index| *index != 0) else { return -1 };
    let index = if index > 0 { index - 1 } else { count as i64 + index };
    if (0..count as i64).contains(&index) { index as i32 } else { -1 }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reads_a_render() {
        let shapes = "v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nvt 0 0\nvn 0 0 1\nusemtl a\nf 1/1/1 2/1/1 3/1/1 -1/1/1\nf 9/1/1 1/1/1 2/1/1\n";
        let scene = read(shapes, "newmtl a\nKd 1 0 0\n", &[], None, Some([0.5, 5.0])).unwrap();
        assert_eq!(scene.triangles.len(), 2);
        assert_eq!(scene.vertices.len(), 4);
        assert!(scene.yaw.abs() < 1e-6);
        assert_eq!(scene.parts[0].tint, vec3(1.0, 0.0, 0.0));
        assert!(read("", "", &[], None, None).is_none());
    }
}

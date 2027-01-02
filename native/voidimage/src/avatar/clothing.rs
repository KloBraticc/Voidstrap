use super::lanes::{with_lanes, Lanes, LANES};
use super::math::Rgb;
use super::mesh::Mesh;
use super::texture::Texture;

const DETAIL: f32 = 2.0;
const EDGE: f32 = 1e-4;
const TEMPLATE: [f32; 2] = [585.0, 559.0];
const GRAPHIC_CORNER: [f32; 2] = [231.0, 74.0];
const GRAPHIC_SIZE: f32 = 128.0;
const CLASSIC_SIZE: [usize; 2] = [1024, 512];

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum Limb {
    Torso,
    LeftArm,
    RightArm,
    LeftLeg,
    RightLeg,
}

impl Limb {
    pub const ALL: [Limb; 5] = [Limb::Torso, Limb::LeftArm, Limb::RightArm, Limb::LeftLeg, Limb::RightLeg];

    pub fn template(self) -> &'static str {
        match self {
            Limb::Torso => "R15CompositTorsoBase.mesh",
            Limb::LeftArm | Limb::LeftLeg => "R15CompositLeftArmBase.mesh",
            Limb::RightArm | Limb::RightLeg => "R15CompositRightArmBase.mesh",
        }
    }

    pub fn classic_template(self) -> &'static str {
        match self {
            Limb::Torso => "CompositTorsoBase.mesh",
            Limb::LeftArm => "CompositLeftArmBase.mesh",
            Limb::RightArm => "CompositRightArmBase.mesh",
            Limb::LeftLeg => "CompositLeftLegBase.mesh",
            Limb::RightLeg => "CompositRightLegBase.mesh",
        }
    }

    fn size(self) -> [usize; 2] {
        if self == Limb::Torso {
            [388 * 2, 268 * 2]
        } else {
            [264 * 2, 284 * 2]
        }
    }
}

pub const CLASSIC_PANTS: &str = "CompositPantsTemplate.mesh";
pub const CLASSIC_SHIRT: &str = "CompositShirtTemplate.mesh";
pub const CLASSIC_GRAPHIC: &str = "CompositTShirt.mesh";

#[derive(Default)]
pub struct Outfit<'a> {
    pub pants: Option<&'a Texture>,
    pub shirt: Option<&'a Texture>,
    pub graphic: Option<&'a Texture>,
}

enum Ink<'a> {
    Color(Rgb),
    Picture(&'a Texture),
    Graphic(&'a Texture),
}

struct Canvas {
    pixels: Vec<u32>,
    width: usize,
    height: usize,
}

pub fn paint(limb: Limb, skin: Rgb, own: Option<&Texture>, outfit: &Outfit, template: Option<&Mesh>) -> Option<Texture> {
    let arm = matches!(limb, Limb::LeftArm | Limb::RightArm);
    let torso = limb == Limb::Torso;
    let layers = [
        outfit.pants.filter(|_| !arm).map(Ink::Picture),
        outfit.shirt.filter(|_| torso || arm).map(Ink::Picture),
        outfit.graphic.filter(|_| torso).map(Ink::Graphic),
    ];
    let dressed = layers.iter().any(Option::is_some);
    if !dressed && own.is_none() || dressed && template.is_none() {
        return None;
    }
    let [width, height] = limb.size();
    let mut canvas = Canvas { pixels: vec![skin.packed(); width * height], width, height };
    if let Some(own) = own {
        canvas.cover(own);
    }
    if let Some(template) = template {
        for ink in layers.into_iter().flatten() {
            canvas.draw(template, DETAIL, &ink);
        }
    }
    Some(Texture::new(canvas.pixels, width, height))
}

pub fn paint_classic<'a>(colors: &[(Limb, Rgb)], outfit: &Outfit, template: impl Fn(&str) -> Option<&'a Mesh>) -> Texture {
    let [width, height] = CLASSIC_SIZE;
    let base = colors.iter().find(|(limb, _)| *limb == Limb::Torso).map_or(Rgb::STONE, |(_, color)| *color);
    let mut canvas = Canvas { pixels: vec![base.packed(); width * height], width, height };
    for (limb, color) in colors {
        if let Some(mesh) = template(limb.classic_template()) {
            canvas.draw(mesh, 1.0, &Ink::Color(*color));
        }
    }
    for (picture, file) in [(outfit.pants, CLASSIC_PANTS), (outfit.shirt, CLASSIC_SHIRT), (outfit.graphic, CLASSIC_GRAPHIC)] {
        if let (Some(picture), Some(mesh)) = (picture, template(file)) {
            canvas.draw(mesh, 1.0, &Ink::Picture(picture));
        }
    }
    Texture::new(canvas.pixels, width, height)
}

struct Row<'a> {
    picture: &'a Texture,
    weights: [[f32; 2]; 2],
    coords: [[f32; 2]; 2],
    bounded: bool,
}

impl Canvas {
    fn cover(&mut self, picture: &Texture) {
        let (wide, tall) = (1.0 / self.width as f32, 1.0 / self.height as f32);
        for (y, pixels) in self.pixels.chunks_exact_mut(self.width).enumerate() {
            let row = Row { picture, weights: [[0.3, 0.0]; 2], coords: [[0.5 * wide, wide], [(y as f32 + 0.5) * tall, 0.0]], bounded: false };
            unsafe { blend_row(pixels, &row) };
        }
    }

    fn draw(&mut self, mesh: &Mesh, detail: f32, ink: &Ink) {
        for triangle in &mesh.triangles {
            let corner = |i: usize| {
                let position = mesh.positions[triangle[i] as usize];
                [position.x * detail, self.height as f32 - position.y * detail]
            };
            let [a, b, c] = [corner(0), corner(1), corner(2)];
            let area = (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0]);
            if area.abs() < 1e-6 {
                continue;
            }
            let least = |axis: usize| a[axis].min(b[axis]).min(c[axis]).floor().max(0.0) as usize;
            let most = |axis: usize, size: usize| (a[axis].max(b[axis]).max(c[axis]).ceil() as i64 + 1).clamp(0, size as i64) as usize;
            let coords = triangle.map(|index| mesh.coords[index as usize]);
            let steps = [(c[1] - b[1]) / -area, (a[1] - c[1]) / -area];
            let (left, right) = (least(0), most(0, self.width));
            for y in least(1)..most(1, self.height) {
                let (px, py) = (left as f32 + 0.5, y as f32 + 0.5);
                let first = ((c[0] - b[0]) * (py - b[1]) - (c[1] - b[1]) * (px - b[0])) / area;
                let second = ((a[0] - c[0]) * (py - c[1]) - (a[1] - c[1]) * (px - c[0])) / area;
                let pixels = &mut self.pixels[y * self.width..][left..right.max(left)];
                let (picture, graphic) = match ink {
                    Ink::Color(color) => {
                        for (i, pixel) in pixels.iter_mut().enumerate() {
                            let (w0, w1) = (first + steps[0] * i as f32, second + steps[1] * i as f32);
                            if w0.min(w1).min(1.0 - w0 - w1) >= -EDGE {
                                *pixel = color.packed();
                            }
                        }
                        continue;
                    }
                    Ink::Picture(picture) => (picture, false),
                    Ink::Graphic(picture) => (picture, true),
                };
                let coords = [0, 1].map(|axis| {
                    let base = coords[2][axis];
                    let line = [base + first * (coords[0][axis] - base) + second * (coords[1][axis] - base), steps[0] * (coords[0][axis] - base) + steps[1] * (coords[1][axis] - base)];
                    if graphic {
                        let scale = TEMPLATE[axis] / GRAPHIC_SIZE;
                        [line[0] * scale - GRAPHIC_CORNER[axis] / GRAPHIC_SIZE, line[1] * scale]
                    } else {
                        line
                    }
                });
                let row = Row { picture, weights: [[first, steps[0]], [second, steps[1]]], coords, bounded: graphic };
                unsafe { blend_row(pixels, &row) };
            }
        }
    }
}

with_lanes! {
    unsafe fn blend_row(pixels: &mut [u32], row: &Row<'_>) => blend_row_lanes;
}

#[inline(always)]
unsafe fn blend_row_lanes<S: Lanes>(pixels: &mut [u32], row: &Row<'_>) {
    let level = row.picture.levels[0];
    let bases = [row.picture.pixels.as_ptr(); LANES];
    let (width, height) = (S::splat(level.width as f32), S::splat(level.height as f32));
    let (last_x, last_y) = (S::splat_int(level.width as i32 - 1), S::splat_int(level.height as i32 - 1));
    let stride = S::splat_int(level.width as i32);
    let (zero, one, edge) = (S::splat(0.0), S::splat(1.0), S::splat(-EDGE));
    let steps = S::load(&[0.0, 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0]);
    for (group, pixels) in pixels.chunks_mut(LANES).enumerate() {
        let along = steps + S::splat((group * LANES) as f32);
        let w0 = S::mul_add(along, S::splat(row.weights[0][1]), S::splat(row.weights[0][0]));
        let w1 = S::mul_add(along, S::splat(row.weights[1][1]), S::splat(row.weights[1][0]));
        let mut shown = S::at_least(S::min(S::min(w0, w1), one - w0 - w1), edge);
        if S::bits(shown) == 0 {
            continue;
        }
        let u = S::mul_add(along, S::splat(row.coords[0][1]), S::splat(row.coords[0][0]));
        let v = S::mul_add(along, S::splat(row.coords[1][1]), S::splat(row.coords[1][0]));
        if row.bounded {
            shown = S::both(shown, S::both(S::at_least(S::min(u, v), zero), S::at_least(one, S::max(u, v))));
        }
        let (left, right, tx) = place::<S>(u, width, last_x);
        let (top, bottom, ty) = place::<S>(v, height, last_y);
        let (top, bottom) = (S::mul_int(top, stride), S::mul_int(bottom, stride));
        let a = S::fetch(&bases, S::add_int(top, left));
        let b = S::fetch(&bases, S::add_int(top, right));
        let c = S::fetch(&bases, S::add_int(bottom, left));
        let d = S::fetch(&bases, S::add_int(bottom, right));
        let (near_x, near_y) = (one - tx, one - ty);
        let shares = [S::byte::<24>(a) * near_x * near_y, S::byte::<24>(b) * tx * near_y, S::byte::<24>(c) * near_x * ty, S::byte::<24>(d) * tx * ty];
        let cover = (shares[0] + shares[1] + shares[2] + shares[3]) * S::splat(1.0 / 255.0);
        let mut old = [0i32; LANES];
        old.iter_mut().zip(pixels.iter()).for_each(|(to, from)| *to = *from as i32);
        let under = S::load_int(&old);
        let keep = one - cover;
        let red = mix::<S, 16>([a, b, c, d], shares, under, keep);
        let green = mix::<S, 8>([a, b, c, d], shares, under, keep);
        let blue = mix::<S, 0>([a, b, c, d], shares, under, keep);
        let mut ready = [0i32; LANES];
        S::store_int(S::pick_int(shown, S::pack(S::splat(255.0), red, green, blue), under), &mut ready);
        pixels.iter_mut().zip(ready).for_each(|(pixel, value)| *pixel = value as u32);
    }
}

#[inline(always)]
fn place<S: Lanes>(value: S::F, size: S::F, last: S::I) -> (S::I, S::I, S::F) {
    let at = S::min(S::max(value * size - S::splat(0.5), S::splat(0.0)), S::to_float(last));
    let first = S::to_int(at);
    (first, S::min_int(S::add_int(first, S::splat_int(1)), last), at - S::to_float(first))
}

#[inline(always)]
fn mix<S: Lanes, const SHIFT: i32>(texels: [S::I; 4], shares: [S::F; 4], under: S::I, keep: S::F) -> S::F {
    let first = S::mul_add(S::byte::<SHIFT>(texels[0]), shares[0], S::byte::<SHIFT>(texels[1]) * shares[1]);
    let second = S::mul_add(S::byte::<SHIFT>(texels[2]), shares[2], S::byte::<SHIFT>(texels[3]) * shares[3]);
    let color = S::mul_add(first + second, S::splat(1.0 / 255.0), S::mul_add(S::byte::<SHIFT>(under), keep, S::splat(0.5)));
    S::min(color, S::splat(255.0))
}

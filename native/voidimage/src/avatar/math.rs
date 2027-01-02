use std::ops::{Add, AddAssign, Mul, Neg, Sub};

#[derive(Clone, Copy, Debug, Default, PartialEq)]
#[repr(C)]
pub struct Vec3 {
    pub x: f32,
    pub y: f32,
    pub z: f32,
}

pub const fn vec3(x: f32, y: f32, z: f32) -> Vec3 {
    Vec3 { x, y, z }
}

impl Vec3 {
    pub const ZERO: Vec3 = vec3(0.0, 0.0, 0.0);
    pub const ONE: Vec3 = vec3(1.0, 1.0, 1.0);
    pub const UP: Vec3 = vec3(0.0, 1.0, 0.0);

    pub fn splat(value: f32) -> Vec3 {
        vec3(value, value, value)
    }

    pub fn dot(self, other: Vec3) -> f32 {
        self.x * other.x + self.y * other.y + self.z * other.z
    }

    pub fn cross(self, other: Vec3) -> Vec3 {
        vec3(
            self.y * other.z - self.z * other.y,
            self.z * other.x - self.x * other.z,
            self.x * other.y - self.y * other.x,
        )
    }

    pub fn length_squared(self) -> f32 {
        self.dot(self)
    }

    pub fn length(self) -> f32 {
        self.length_squared().sqrt()
    }

    pub fn normalized(self) -> Vec3 {
        let length = self.length();
        if length > 1e-12 {
            self * (1.0 / length)
        } else {
            Vec3::ZERO
        }
    }

    pub fn times(self, other: Vec3) -> Vec3 {
        vec3(self.x * other.x, self.y * other.y, self.z * other.z)
    }

    pub fn over(self, other: Vec3) -> Vec3 {
        vec3(self.x / other.x, self.y / other.y, self.z / other.z)
    }

    pub fn min(self, other: Vec3) -> Vec3 {
        vec3(self.x.min(other.x), self.y.min(other.y), self.z.min(other.z))
    }

    pub fn max(self, other: Vec3) -> Vec3 {
        vec3(self.x.max(other.x), self.y.max(other.y), self.z.max(other.z))
    }

    pub fn is_positive(self) -> bool {
        self.x > 0.0 && self.y > 0.0 && self.z > 0.0
    }

    pub fn bits(self) -> [u32; 3] {
        [self.x.to_bits(), self.y.to_bits(), self.z.to_bits()]
    }
}

impl Add for Vec3 {
    type Output = Vec3;
    fn add(self, other: Vec3) -> Vec3 {
        vec3(self.x + other.x, self.y + other.y, self.z + other.z)
    }
}

impl AddAssign for Vec3 {
    fn add_assign(&mut self, other: Vec3) {
        *self = *self + other;
    }
}

impl Sub for Vec3 {
    type Output = Vec3;
    fn sub(self, other: Vec3) -> Vec3 {
        vec3(self.x - other.x, self.y - other.y, self.z - other.z)
    }
}

impl Mul<f32> for Vec3 {
    type Output = Vec3;
    fn mul(self, scale: f32) -> Vec3 {
        vec3(self.x * scale, self.y * scale, self.z * scale)
    }
}

impl Neg for Vec3 {
    type Output = Vec3;
    fn neg(self) -> Vec3 {
        vec3(-self.x, -self.y, -self.z)
    }
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Matrix {
    pub x: Vec3,
    pub y: Vec3,
    pub z: Vec3,
    pub origin: Vec3,
}

impl Matrix {
    pub const IDENTITY: Matrix = Matrix { x: vec3(1.0, 0.0, 0.0), y: vec3(0.0, 1.0, 0.0), z: vec3(0.0, 0.0, 1.0), origin: Vec3::ZERO };

    pub fn point(&self, p: Vec3) -> Vec3 {
        self.direction(p) + self.origin
    }

    pub fn direction(&self, d: Vec3) -> Vec3 {
        self.x * d.x + self.y * d.y + self.z * d.z
    }
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Frame {
    pub position: [f64; 3],
    pub rotation: [[f64; 3]; 3],
}

const UPRIGHT: [[f64; 3]; 3] = [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]];

impl Frame {
    pub const IDENTITY: Frame = Frame { position: [0.0; 3], rotation: UPRIGHT };

    pub fn at(x: f64, y: f64, z: f64) -> Frame {
        Frame { position: [x, y, z], rotation: UPRIGHT }
    }

    pub fn angles(x: f64, y: f64, z: f64) -> Frame {
        let (sx, cx) = x.sin_cos();
        let (sy, cy) = y.sin_cos();
        let (sz, cz) = z.sin_cos();
        Frame {
            position: [0.0; 3],
            rotation: [
                [cy * cz, -cy * sz, sy],
                [sx * sy * cz + cx * sz, -sx * sy * sz + cx * cz, -sx * cy],
                [-cx * sy * cz + sx * sz, cx * sy * sz + sx * cz, cx * cy],
            ],
        }
    }

    pub fn inverse(&self) -> Frame {
        let r = &self.rotation;
        let p = &self.position;
        let turned = [[r[0][0], r[1][0], r[2][0]], [r[0][1], r[1][1], r[2][1]], [r[0][2], r[1][2], r[2][2]]];
        let back = |row: &[f64; 3]| -(row[0] * p[0] + row[1] * p[1] + row[2] * p[2]);
        Frame { position: [back(&turned[0]), back(&turned[1]), back(&turned[2])], rotation: turned }
    }

    pub fn scaled(&self, scale: Vec3) -> Frame {
        let p = &self.position;
        Frame { position: [p[0] * scale.x as f64, p[1] * scale.y as f64, p[2] * scale.z as f64], rotation: self.rotation }
    }

    pub fn matrix(&self) -> Matrix {
        let r = &self.rotation;
        let column = |i: usize| vec3(r[0][i] as f32, r[1][i] as f32, r[2][i] as f32);
        let p = &self.position;
        Matrix { x: column(0), y: column(1), z: column(2), origin: vec3(p[0] as f32, p[1] as f32, p[2] as f32) }
    }

    pub fn lerp(&self, to: &Frame, amount: f64) -> Frame {
        let mix = |i: usize| self.position[i] + (to.position[i] - self.position[i]) * amount;
        let rotation = if self.rotation == to.rotation { self.rotation } else { turn(slerp(quaternion(&self.rotation), quaternion(&to.rotation), amount)) };
        Frame { position: [mix(0), mix(1), mix(2)], rotation }
    }
}

impl Mul for Frame {
    type Output = Frame;
    fn mul(self, other: Frame) -> Frame {
        let a = &self.rotation;
        let b = &other.rotation;
        let mut rotation = [[0.0; 3]; 3];
        let mut position = self.position;
        for row in 0..3 {
            for column in 0..3 {
                rotation[row][column] = a[row][0] * b[0][column] + a[row][1] * b[1][column] + a[row][2] * b[2][column];
            }
            position[row] += a[row][0] * other.position[0] + a[row][1] * other.position[1] + a[row][2] * other.position[2];
        }
        Frame { position, rotation }
    }
}

fn quaternion(r: &[[f64; 3]; 3]) -> [f64; 4] {
    let trace = r[0][0] + r[1][1] + r[2][2];
    let q = if trace > 0.0 {
        let s = (trace + 1.0).sqrt() * 2.0;
        [(r[2][1] - r[1][2]) / s, (r[0][2] - r[2][0]) / s, (r[1][0] - r[0][1]) / s, 0.25 * s]
    } else if r[0][0] > r[1][1] && r[0][0] > r[2][2] {
        let s = (1.0 + r[0][0] - r[1][1] - r[2][2]).sqrt() * 2.0;
        [0.25 * s, (r[0][1] + r[1][0]) / s, (r[0][2] + r[2][0]) / s, (r[2][1] - r[1][2]) / s]
    } else if r[1][1] > r[2][2] {
        let s = (1.0 + r[1][1] - r[0][0] - r[2][2]).sqrt() * 2.0;
        [(r[0][1] + r[1][0]) / s, 0.25 * s, (r[1][2] + r[2][1]) / s, (r[0][2] - r[2][0]) / s]
    } else {
        let s = (1.0 + r[2][2] - r[0][0] - r[1][1]).sqrt() * 2.0;
        [(r[0][2] + r[2][0]) / s, (r[1][2] + r[2][1]) / s, 0.25 * s, (r[1][0] - r[0][1]) / s]
    };
    unit(q)
}

fn unit(q: [f64; 4]) -> [f64; 4] {
    let length = q.iter().map(|v| v * v).sum::<f64>().sqrt();
    if length.is_finite() && length > 1e-6 {
        q.map(|v| v / length)
    } else {
        [0.0, 0.0, 0.0, 1.0]
    }
}

fn slerp(from: [f64; 4], to: [f64; 4], amount: f64) -> [f64; 4] {
    let dot: f64 = from.iter().zip(&to).map(|(a, b)| a * b).sum();
    let sign = if dot < 0.0 { -1.0 } else { 1.0 };
    let dot = dot.abs();
    let (a, b) = if dot > 0.9995 {
        (1.0 - amount, amount)
    } else {
        let angle = dot.acos();
        let whole = angle.sin();
        (((1.0 - amount) * angle).sin() / whole, (amount * angle).sin() / whole)
    };
    let mix = |i: usize| from[i] * a + to[i] * b * sign;
    unit([mix(0), mix(1), mix(2), mix(3)])
}

fn turn(q: [f64; 4]) -> [[f64; 3]; 3] {
    let [x, y, z, w] = q;
    [
        [1.0 - 2.0 * (y * y + z * z), 2.0 * (x * y - w * z), 2.0 * (x * z + w * y)],
        [2.0 * (x * y + w * z), 1.0 - 2.0 * (x * x + z * z), 2.0 * (y * z - w * x)],
        [2.0 * (x * z - w * y), 2.0 * (y * z + w * x), 1.0 - 2.0 * (x * x + y * y)],
    ]
}

#[derive(Clone, Copy, Debug)]
pub struct Bounds {
    pub low: Vec3,
    pub high: Vec3,
}

impl Bounds {
    pub const EMPTY: Bounds = Bounds { low: vec3(f32::MAX, f32::MAX, f32::MAX), high: vec3(f32::MIN, f32::MIN, f32::MIN) };

    pub fn add(&mut self, point: Vec3) {
        self.low = self.low.min(point);
        self.high = self.high.max(point);
    }

    pub fn is_valid(&self) -> bool {
        self.high.x >= self.low.x
    }

    pub fn size(&self) -> Vec3 {
        self.high - self.low
    }

    pub fn center(&self) -> Vec3 {
        (self.low + self.high) * 0.5
    }

    pub fn radius(&self) -> f32 {
        (self.size().length() * 0.5).max(0.01)
    }
}

pub fn to_linear(value: f32) -> f32 {
    if value <= 0.04045 {
        value / 12.92
    } else {
        ((value + 0.055) / 1.055).powf(2.4)
    }
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Rgb(pub [u8; 3]);

impl Rgb {
    pub const STONE: Rgb = Rgb([0xA3, 0xA2, 0xA5]);

    pub fn linear(self) -> Vec3 {
        let channel = |i: usize| to_linear(self.0[i] as f32 / 255.0);
        vec3(channel(0), channel(1), channel(2))
    }

    pub fn from_unit(color: Vec3) -> Rgb {
        let channel = |value: f32| (value * 255.0).clamp(0.0, 255.0) as u8;
        Rgb([channel(color.x), channel(color.y), channel(color.z)])
    }

    pub fn packed(self) -> u32 {
        0xFF00_0000 | (self.0[0] as u32) << 16 | (self.0[1] as u32) << 8 | self.0[2] as u32
    }
}

use super::math::{Bounds, Vec3};
use super::scene::Scene;

const SHADOW_SPAN: f32 = 2.2;
const GROUND_SPAN: f32 = 1.6;
pub const CONTACT_SIZE: usize = 64;

#[derive(Clone, Copy, Debug)]
pub struct Camera {
    pub position: Vec3,
    pub look: Vec3,
    pub field: f32,
}

pub struct View {
    pub origin: Vec3,
    pub forward: Vec3,
    pub right: Vec3,
    pub up: Vec3,
    pub light: Vec3,
    pub light_right: Vec3,
    pub light_up: Vec3,
    pub rim: Vec3,
    pub center: Vec3,
    pub radius: f32,
    pub ground: f32,
    pub scale: f32,
    pub width: usize,
    pub height: usize,
    pub shadow: usize,
    pub texel: f32,
}

impl View {
    pub fn new(camera: &Camera, width: usize, height: usize, shadow: usize, scene: &Scene) -> View {
        let forward = camera.look.normalized();
        let right = forward.cross(Vec3::UP).normalized();
        let level = Vec3 { y: 0.0, ..forward }.normalized();
        let light = (right * -0.55 + Vec3::UP * 0.95 - level * 0.85).normalized();
        let light_right = light.cross(Vec3::UP).normalized();
        let bounds: &Bounds = &scene.bounds;
        let radius = bounds.radius();
        View {
            origin: camera.position,
            forward,
            right,
            up: right.cross(forward),
            light,
            light_right,
            light_up: light_right.cross(light),
            rim: (right * 0.7 + Vec3::UP * 0.5 + level * 0.8).normalized(),
            center: bounds.center(),
            radius,
            ground: scene.ground,
            scale: 0.5 / (camera.field.to_radians() * 0.5).tan() * width as f32,
            width,
            height,
            shadow,
            texel: radius * SHADOW_SPAN / shadow as f32,
        }
    }

    pub fn project(&self, point: Vec3) -> Option<(f32, f32, f32)> {
        let offset = point - self.origin;
        let distance = offset.dot(self.forward);
        (distance > 0.01).then(|| {
            let scale = self.scale / distance;
            (self.width as f32 * 0.5 + offset.dot(self.right) * scale, self.height as f32 * 0.5 - offset.dot(self.up) * scale, distance)
        })
    }

    pub fn ray(&self, x: f32, y: f32) -> Vec3 {
        self.forward + self.right * ((x - self.width as f32 * 0.5) / self.scale) + self.up * ((self.height as f32 * 0.5 - y) / self.scale)
    }

    pub fn to_light(&self, point: Vec3) -> Vec3 {
        let offset = point - self.center;
        let middle = self.shadow as f32 * 0.5;
        Vec3 { x: offset.dot(self.light_right) / self.texel + middle, y: offset.dot(self.light_up) / self.texel + middle, z: offset.dot(self.light) }
    }

    pub fn from_light(&self, x: f32, y: f32, depth: f32) -> Vec3 {
        let middle = self.shadow as f32 * 0.5;
        self.center + self.light_right * ((x - middle) * self.texel) + self.light_up * ((y - middle) * self.texel) + self.light * depth
    }

    pub fn contact_scale(&self) -> f32 {
        CONTACT_SIZE as f32 / (self.radius * SHADOW_SPAN)
    }

    pub fn to_contact(&self, point: Vec3) -> Vec3 {
        let scale = self.contact_scale();
        let middle = CONTACT_SIZE as f32 * 0.5;
        Vec3 { x: (point.x - self.center.x) * scale + middle, y: (point.z - self.center.z) * scale + middle, z: (self.ground - point.y).min(0.0) }
    }

    pub fn ground_radius(&self) -> f32 {
        self.radius * GROUND_SPAN
    }
}

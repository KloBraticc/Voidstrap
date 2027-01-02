use super::math::{vec3, Matrix, Vec3};
use super::scene::{Effect, EffectKind};
use super::view::View;

const MAX_PARTICLES: usize = 40;

struct Profile {
    rate: f32,
    life: f32,
    rise: f32,
    spread: f32,
    start: f32,
    end: f32,
    star: bool,
}

impl EffectKind {
    fn profile(self) -> Profile {
        match self {
            EffectKind::Sparkles => Profile { rate: 12.0, life: 1.0, rise: 0.4, spread: 2.2, start: 0.35, end: 0.02, star: true },
            EffectKind::Fire => Profile { rate: 16.0, life: 0.9, rise: 2.5, spread: 0.6, start: 0.9, end: 0.1, star: false },
            EffectKind::Smoke => Profile { rate: 8.0, life: 2.0, rise: 1.2, spread: 0.4, start: 0.5, end: 1.6, star: false },
            EffectKind::Emitter => Profile { rate: 10.0, life: 1.5, rise: 1.0, spread: 0.5, start: 0.5, end: 0.3, star: false },
        }
    }
}

struct Particle {
    position: Vec3,
    velocity: Vec3,
    age: f32,
}

struct Emitter {
    effect: Effect,
    particles: Vec<Particle>,
    pending: f32,
}

pub struct Particles {
    emitters: Vec<Emitter>,
    seed: u32,
}

impl Particles {
    pub fn new(effects: &[Effect]) -> Particles {
        Particles { emitters: effects.iter().map(|effect| Emitter { effect: effect.clone(), particles: Vec::new(), pending: 0.0 }).collect(), seed: 0x9E37_79B9 }
    }

    pub fn is_empty(&self) -> bool {
        self.emitters.is_empty()
    }

    fn spread(&mut self) -> f32 {
        self.seed ^= self.seed << 13;
        self.seed ^= self.seed >> 17;
        self.seed ^= self.seed << 5;
        (self.seed >> 8) as f32 / 8_388_608.0 - 1.0
    }

    pub fn advance(&mut self, elapsed: f32, pose: &[Matrix]) {
        for index in 0..self.emitters.len() {
            let emitter = &mut self.emitters[index];
            let profile = emitter.effect.kind.profile();
            for particle in &mut emitter.particles {
                particle.age += elapsed;
                particle.position += particle.velocity * elapsed;
            }
            emitter.particles.retain(|particle| particle.age < profile.life);
            emitter.pending += elapsed * profile.rate;
            let born = emitter.pending as usize;
            emitter.pending -= born as f32;
            let born = born.min(MAX_PARTICLES - emitter.particles.len());
            let origin = pose[emitter.effect.bone as usize].point(emitter.effect.offset.origin);
            for _ in 0..born {
                let spread = vec3(self.spread(), self.spread(), self.spread());
                let velocity = Vec3::UP * profile.rise + spread * profile.spread;
                self.emitters[index].particles.push(Particle { position: origin + spread * 0.15, velocity, age: 0.0 });
            }
        }
    }

    pub fn draw(&self, pixels: &mut [u32], distance: &[f32], view: &View) {
        for emitter in &self.emitters {
            let profile = emitter.effect.kind.profile();
            for particle in &emitter.particles {
                let size = profile.start + (profile.end - profile.start) * particle.age / profile.life;
                draw_sprite(pixels, distance, view, particle.position, size * 0.5, emitter.effect.color, profile.star);
            }
        }
    }
}

fn draw_sprite(pixels: &mut [u32], distance: &[f32], view: &View, position: Vec3, size: f32, color: Vec3, star: bool) {
    let Some((x, y, depth)) = view.project(position) else { return };
    let half = size * view.scale / depth;
    if half < 0.25 {
        return;
    }
    let range = |middle: f32, size: usize| (middle - half).max(0.0) as usize..((middle + half + 1.0).max(0.0) as usize).min(size);
    for row in range(y, view.height) {
        for column in range(x, view.width) {
            let index = row * view.width + column;
            if distance[index] <= depth {
                continue;
            }
            let glow = glow((column as f32 + 0.5 - x) / half, (row as f32 + 0.5 - y) / half, star) * 255.0;
            if glow < 1.0 {
                continue;
            }
            let old = pixels[index];
            let channel = |shift: u32, strength: f32| ((old >> shift & 255) + (strength * glow) as u32).min(255);
            let (red, green, blue) = (channel(16, color.x), channel(8, color.y), channel(0, color.z));
            let alpha = (old >> 24).max(red).max(green).max(blue);
            pixels[index] = alpha << 24 | red << 16 | green << 8 | blue;
        }
    }
}

fn glow(x: f32, y: f32, star: bool) -> f32 {
    let near = (1.0 - x.hypot(y)).max(0.0);
    let soft = near * near;
    if !star {
        return soft;
    }
    let (x, y) = (x.abs(), y.abs());
    let beam = |thin: f32, long: f32| (1.0 - thin * 9.0).max(0.0) * (1.0 - long).max(0.0);
    (soft * soft + beam(x, y) + beam(y, x)).min(1.0)
}

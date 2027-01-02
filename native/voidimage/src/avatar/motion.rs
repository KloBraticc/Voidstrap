use super::math::{vec3, Vec3};
use super::scene::Scene;
use super::view::Camera;

const PITCH: f64 = 6.0;
const ZOOM: std::ops::RangeInclusive<f64> = 0.3..=1.5;
const FIELD: f64 = 30.0;
const SPIN_SPEED: f64 = 14.0;
const SPIN_EASE: f64 = 0.45;
const FOLLOW_EASE: f64 = 0.035;
const FLING_EASE: f64 = 0.38;
const FLING_FLOOR: f64 = 25.0;
const FLING_LIMIT: f64 = 720.0;
const REST: f64 = 2.5;
const PAN_LIMIT: f32 = 1.4;
const STAND_PITCH: f64 = 4.0;
const STAND_HEIGHT: f32 = 6.6;
const STAND_MARGIN: f32 = 1.13;
const STAND_FLOOR: f32 = 0.06;

#[derive(Clone, Copy)]
struct Place {
    yaw: f64,
    pitch: f64,
    zoom: f64,
    pan: Vec3,
}

impl Place {
    fn at(yaw: f64) -> Place {
        Place { yaw, pitch: PITCH, zoom: 1.0, pan: Vec3::ZERO }
    }
}

pub struct Motion {
    now: Place,
    target: Place,
    velocity: f64,
    fling: f64,
    spin: f64,
    rest: f64,
    held: bool,
    turning: bool,
    stance: Option<f64>,
}

impl Motion {
    pub fn new() -> Motion {
        Motion { now: Place::at(180.0), target: Place::at(180.0), velocity: 0.0, fling: 0.0, spin: 0.0, rest: REST, held: false, turning: true, stance: None }
    }

    pub fn set_turning(&mut self, turning: bool) {
        self.turning = turning;
        self.rest = REST;
    }

    pub fn stand(&mut self, turned: f64) {
        self.stance = Some(turned);
        self.turning = false;
    }

    pub fn stands(&self) -> bool {
        self.stance.is_some() && !self.is_steered()
    }

    pub fn is_held(&self) -> bool {
        self.held
    }

    pub fn is_moving(&self) -> bool {
        self.turning || self.spin.abs() > 0.05 || self.is_steered()
    }

    pub fn is_steered(&self) -> bool {
        self.held
            || self.fling != 0.0
            || (self.target.yaw - self.now.yaw).abs() > 0.02
            || (self.target.pitch - self.now.pitch).abs() > 0.02
            || (self.target.zoom - self.now.zoom).abs() > 0.0005
            || (self.target.pan - self.now.pan).length() > 0.0005
    }

    pub fn place(&mut self, yaw: f64) {
        self.target = match self.stance {
            Some(turned) => Place { pitch: STAND_PITCH, ..Place::at(yaw + turned) },
            None => Place::at(yaw),
        };
        self.now = self.target;
        self.fling = 0.0;
        self.spin = 0.0;
        self.rest = REST;
    }

    pub fn recenter(&mut self, yaw: f64) {
        self.target = Place::at(yaw + ((self.now.yaw - yaw) / 360.0).round() * 360.0);
        self.fling = 0.0;
        self.rest = 0.0;
    }

    pub fn hold(&mut self) {
        self.held = true;
        self.fling = 0.0;
        self.spin = 0.0;
        self.velocity = 0.0;
    }

    pub fn release(&mut self) {
        if !self.held {
            return;
        }
        self.held = false;
        self.rest = 0.0;
        self.fling = if self.velocity.abs() > FLING_FLOOR { self.velocity.clamp(-FLING_LIMIT, FLING_LIMIT) } else { 0.0 };
    }

    pub fn turn(&mut self, yaw: f64, pitch: f64) {
        self.target.yaw += yaw;
        self.target.pitch += pitch;
    }

    pub fn shift(&mut self, right: f64, up: f64, scene: &Scene) {
        let step = scene.bounds.radius() * 2.4 * self.target.zoom as f32;
        let (sin, cos) = self.target.yaw.to_radians().sin_cos();
        self.target.pan += vec3(cos as f32, 0.0, -sin as f32) * (right as f32 * step) + Vec3::UP * (up as f32 * step);
    }

    pub fn zoom(&mut self, factor: f64) {
        self.target.zoom = (self.target.zoom * factor).clamp(*ZOOM.start(), *ZOOM.end());
        self.rest = 0.0;
    }

    pub fn advance(&mut self, elapsed: f64, scene: &Scene, aspect: f64, backdrop: bool) -> Camera {
        let (low, high) = if backdrop { (-18.0, 28.0) } else { (-35.0, 60.0) };
        self.target.pitch = self.target.pitch.clamp(low, high);
        let limit = scene.bounds.radius() * PAN_LIMIT;
        let length = self.target.pan.length();
        if length > limit {
            self.target.pan = self.target.pan * (limit / length);
        }
        let before = self.now.yaw;
        let follow = ease(elapsed, FOLLOW_EASE);
        self.now.yaw += (self.target.yaw - self.now.yaw) * follow;
        self.now.pitch += (self.target.pitch - self.now.pitch) * follow;
        self.now.zoom += (self.target.zoom - self.now.zoom) * follow;
        self.now.pan += (self.target.pan - self.now.pan) * follow as f32;
        if self.held {
            if elapsed > 0.0 {
                self.velocity += ((self.now.yaw - before) / elapsed - self.velocity) * follow;
            }
        } else {
            let step = (self.fling + self.spin) * elapsed;
            self.now.yaw += step;
            self.target.yaw += step;
            self.fling *= 1.0 - ease(elapsed, FLING_EASE);
            if self.fling.abs() < 1.0 {
                self.fling = 0.0;
            }
            let wanted = if self.turning && self.rest >= REST { SPIN_SPEED } else { 0.0 };
            self.spin += (wanted - self.spin) * ease(elapsed, SPIN_EASE);
            self.rest += elapsed;
        }
        let whole = (self.now.yaw / 360.0).floor() * 360.0;
        self.now.yaw -= whole;
        self.target.yaw -= whole;
        if self.stance.is_some() {
            standing_camera(scene, aspect, &self.now)
        } else {
            camera(scene, aspect, &self.now)
        }
    }
}

pub fn resting_camera(scene: &Scene, aspect: f64) -> Camera {
    camera(scene, aspect, &Place::at(scene.yaw))
}

fn ease(elapsed: f64, time: f64) -> f64 {
    1.0 - (-elapsed / time).exp()
}

fn camera(scene: &Scene, aspect: f64, place: &Place) -> Camera {
    let size = scene.bounds.size();
    let wide = (FIELD.to_radians() * 0.5).tan();
    let half_width = (0.5 * size.x.hypot(size.z) as f64).max(0.01);
    let half_height = (0.5 * size.y as f64).max(0.01);
    let distance = ((half_height / (wide * aspect)).max(half_width / wide) * 1.12 + half_width) * place.zoom;
    look_at(scene.bounds.center() + place.pan, distance, place)
}

fn standing_camera(scene: &Scene, aspect: f64, place: &Place) -> Camera {
    let shown = ((scene.bounds.high.y - scene.ground) * STAND_MARGIN).max(STAND_HEIGHT);
    let distance = 0.5 * shown as f64 / ((FIELD.to_radians() * 0.5).tan() * aspect) * place.zoom;
    look_at(vec3(0.0, scene.ground + shown * (0.5 - STAND_FLOOR), 0.0) + place.pan, distance, place)
}

fn look_at(point: Vec3, distance: f64, place: &Place) -> Camera {
    let (yaw_sin, yaw_cos) = place.yaw.to_radians().sin_cos();
    let (pitch_sin, pitch_cos) = place.pitch.to_radians().sin_cos();
    let offset = vec3((yaw_sin * pitch_cos * distance) as f32, (pitch_sin * distance) as f32, (yaw_cos * pitch_cos * distance) as f32);
    Camera { position: point + offset, look: -offset, field: FIELD as f32 }
}

#[cfg(test)]
mod tests {
    use super::super::scene::sample;
    use super::super::view::View;
    use super::*;

    #[test]
    fn a_standing_avatar_fits_from_feet_to_hat() {
        let mut scene = sample();
        for height in [2.0, 9.0] {
            scene.bounds.high.y = height;
            let mut motion = Motion::new();
            motion.stand(24.0);
            motion.place(scene.yaw);
            let camera = motion.advance(0.0, &scene, 0.9, false);
            let view = View::new(&camera, 260, 232, 64, &scene);
            for y in [scene.ground, height] {
                let (_, row, _) = view.project(vec3(0.0, y, 0.0)).unwrap();
                assert!((4.0..228.0).contains(&row), "{height} {y} {row}");
            }
        }
    }

    #[test]
    fn a_fling_ends_and_the_slow_turn_returns() {
        let scene = sample();
        let mut motion = Motion::new();
        motion.place(0.0);
        motion.hold();
        for _ in 0..10 {
            motion.turn(6.0, 0.0);
            motion.advance(1.0 / 60.0, &scene, 1.0, false);
        }
        motion.release();
        assert!(motion.fling > FLING_FLOOR);
        for _ in 0..600 {
            motion.advance(1.0 / 60.0, &scene, 1.0, false);
        }
        assert_eq!(motion.fling, 0.0);
        assert!((motion.spin - SPIN_SPEED).abs() < 0.1);
        motion.set_turning(false);
        for _ in 0..600 {
            motion.advance(1.0 / 60.0, &scene, 1.0, false);
        }
        assert!(!motion.is_moving());
    }
}

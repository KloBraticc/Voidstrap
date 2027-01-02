pub const TEMPORAL: u32 = 7;
const EXPOSURE_MS: f64 = 1000.0 / 48.0;
const LONGEST: f32 = 0.11;
const LONGER: f32 = 0.0004;

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Smoothing {
    Off,
    Spatial,
    Temporal,
}

pub fn smoothing(method: u32) -> Smoothing {
    match method {
        0 => Smoothing::Off,
        TEMPORAL => Smoothing::Temporal,
        _ => Smoothing::Spatial,
    }
}

pub fn edges(method: u32) -> [f32; 4] {
    match method {
        1 => [0.10, 6.0, 0.35, 1.0],
        2 => [0.06, 9.0, 0.50, 0.85],
        3 => [0.09, 8.0, 0.10, 1.0],
        4 => [0.05, 11.0, 0.25, 1.0],
        5 => [0.07, 9.0, 0.35, 0.60],
        6 => [0.10, 2.0, 0.50, 1.0],
        _ => [0.06, 9.0, 0.20, 1.0],
    }
}

pub fn exposure(amount: u32) -> f64 {
    amount as f64 * EXPOSURE_MS / 100.0
}

pub fn longest(amount: u32, height: u32) -> f32 {
    (LONGEST + LONGER * amount as f32) * height as f32
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn a_normal_blur_is_as_long_as_in_a_film() {
        assert!((exposure(100) - 20.83).abs() < 0.01);
        assert_eq!(longest(100, 1080).round(), 162.0);
        assert!(longest(500, 1080) < 1080.0 / 3.0);
    }

    #[test]
    fn every_method_has_its_own_edges() {
        for method in 1..=7 {
            for other in 1..method {
                assert_ne!(edges(method), edges(other));
            }
        }
    }
}

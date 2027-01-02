const LONGEST_GAP_MS: f64 = 250.0;
const SAME_MS: f64 = 0.05;
const GRID_MS: f64 = 5.0;
const PACE: f64 = 0.1;

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum Tick {
    Same,
    Restart,
    Next,
}

#[derive(Default)]
pub struct Clock {
    last: Option<f64>,
    usual: f64,
}

impl Clock {
    pub fn interval(&self) -> Option<f64> {
        (self.usual > 0.0).then_some(self.usual)
    }

    pub fn tick(&mut self, time: f64) -> Tick {
        let gap = self.last.map_or(f64::MAX, |last| time - last);
        if gap.abs() < SAME_MS {
            return Tick::Same;
        }
        self.last = Some(time);
        if !(0.0..LONGEST_GAP_MS).contains(&gap) {
            self.usual = 0.0;
            return Tick::Restart;
        }
        let steady = self.usual > 0.0 && (gap - self.usual).abs() < GRID_MS.max(self.usual * 0.35);
        self.usual = if steady { self.usual + (gap - self.usual) * PACE } else { gap };
        Tick::Next
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn run(clock: &mut Clock, times: &[f64]) -> Vec<Tick> {
        times.iter().map(|&time| clock.tick(time)).collect()
    }

    #[test]
    fn knows_new_repeated_and_late_pictures() {
        let mut clock = Clock::default();
        assert_eq!(run(&mut clock, &[100.0, 116.0, 116.0, 132.0, 900.0, 800.0]), [Tick::Restart, Tick::Next, Tick::Same, Tick::Next, Tick::Restart, Tick::Restart]);
        assert_eq!(clock.interval(), None);
    }

    #[test]
    fn evens_out_the_steps_of_the_display() {
        let mut clock = Clock::default();
        let mut time = 0.0;
        for step in (0..200).map(|turn| if turn % 5 < 2 { 12.5 } else { 8.333 }) {
            time += step;
            clock.tick(time);
        }
        assert!((clock.interval().unwrap() - 10.0).abs() < 0.8);
    }

    #[test]
    fn follows_a_real_change_at_once() {
        let mut clock = Clock::default();
        run(&mut clock, &[0.0, 7.0, 14.0, 21.0, 54.0]);
        assert_eq!(clock.interval(), Some(33.0));
    }
}

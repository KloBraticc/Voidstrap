const HEAVY: f32 = 0.06;
const LIGHT: f32 = 0.015;
const WINDOW_MS: f32 = 1000.0;
const FEWEST: usize = 12;
const PATIENCE_MS: f32 = 10_000.0;
const MOST_PATIENCE_MS: f32 = 320_000.0;

pub struct Detail {
    pub track: u32,
    pub halves: bool,
    pub taps: f32,
    pub spacing: f32,
}

pub const DETAILS: [Detail; 3] = [
    Detail { track: 129_600, halves: false, taps: 28.0, spacing: 3.5 },
    Detail { track: 57_600, halves: false, taps: 20.0, spacing: 4.5 },
    Detail { track: 32_400, halves: true, taps: 14.0, spacing: 5.0 },
];

pub struct Pace {
    step: usize,
    costs: Vec<f32>,
    passed: f32,
    calm: f32,
    patience: f32,
    raised: bool,
    usual: Option<f32>,
    fixed: bool,
}

impl Pace {
    pub fn new(shares_memory: bool, memory: usize) -> Self {
        let step = if shares_memory { 2 } else if memory < 3 << 30 { 1 } else { 0 };
        Pace { step, costs: Vec::new(), passed: 0.0, calm: 0.0, patience: PATIENCE_MS, raised: false, usual: None, fixed: false }
    }

    pub fn fixed(step: usize) -> Self {
        Pace { step: step.min(DETAILS.len() - 1), fixed: true, ..Self::new(false, 0) }
    }

    pub fn step(&self) -> usize {
        self.step
    }

    pub fn cost(&self) -> Option<f32> {
        self.usual
    }

    pub fn detail(&self) -> &'static Detail {
        &DETAILS[self.step]
    }

    pub fn note(&mut self, cost: f32, interval: f32, adapts: bool) {
        self.costs.push(cost);
        self.passed += interval;
        if self.passed < WINDOW_MS || self.costs.len() < FEWEST {
            return;
        }
        self.costs.sort_by(f32::total_cmp);
        let at = |share: usize| self.costs[self.costs.len() * share / 4];
        let (low, usual, high) = (at(1), at(2), at(3));
        let (passed, frame) = (self.passed, self.passed / self.costs.len() as f32);
        self.usual = Some(usual);
        self.costs.clear();
        self.passed = 0.0;
        if self.fixed || !adapts {
            return;
        }
        self.calm = if high < LIGHT * frame { self.calm + passed } else { 0.0 };
        if low > HEAVY * frame && self.step + 1 < DETAILS.len() {
            if self.raised {
                self.patience = (self.patience * 2.0).min(MOST_PATIENCE_MS);
            }
            self.change(self.step + 1, false);
        } else if self.calm > self.patience && self.step > 0 {
            self.change(self.step - 1, true);
        }
    }

    fn change(&mut self, step: usize, raised: bool) {
        self.step = step;
        self.raised = raised;
        self.calm = 0.0;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn run(pace: &mut Pace, cost: impl Fn(usize) -> f32, seconds: f32) -> Vec<usize> {
        let steps = (seconds * 100.0) as usize;
        (0..steps).map(|_| (pace.note(cost(pace.step()), 10.0, true), pace.step()).1).collect()
    }

    #[test]
    fn starts_light_on_weak_cards() {
        assert_eq!([Pace::new(true, 0).step(), Pace::new(false, 2 << 30).step(), Pace::new(false, 8 << 30).step()], [2, 1, 0]);
    }

    #[test]
    fn gets_lighter_when_it_costs_too_much() {
        let mut pace = Pace::new(false, 8 << 30);
        run(&mut pace, |_| 2.0, 2.5);
        assert_eq!(pace.step(), 2);
    }

    #[test]
    fn only_measures_what_has_no_detail() {
        let mut pace = Pace::new(false, 8 << 30);
        (0..300).for_each(|_| pace.note(2.0, 10.0, false));
        assert_eq!((pace.step(), pace.cost()), (0, Some(2.0)));
    }

    #[test]
    fn single_spikes_change_nothing() {
        let mut pace = Pace::new(false, 8 << 30);
        for turn in 0..3000 {
            pace.note(if turn % 3 == 0 { 9.0 } else { 0.2 }, 10.0, true);
        }
        assert_eq!(pace.step(), 0);
    }

    #[test]
    fn gives_up_slowly_on_detail_that_costs_too_much() {
        let mut pace = Pace::new(true, 0);
        let steps = run(&mut pace, |step| [2.0, 0.7, 0.1][step], 600.0);
        let changes = steps.windows(2).filter(|pair| pair[0] != pair[1]).count();
        assert!((2..=12).contains(&changes), "{changes} changes");
    }
}

use std::sync::OnceLock;
use std::time::{Duration, Instant};

const DEFAULT_PERIOD: f64 = 1.0 / 60.0;

pub struct Clock {
    start: Instant,
    pub period: f64,
    until_check: u32,
}

impl Clock {
    pub fn new() -> Clock {
        static START: OnceLock<Instant> = OnceLock::new();
        Clock { start: *START.get_or_init(Instant::now), period: DEFAULT_PERIOD, until_check: 0 }
    }

    pub fn now(&self) -> f64 {
        self.start.elapsed().as_secs_f64()
    }

    pub fn next_beat(&self, interval: f64) -> f64 {
        ((self.now() / interval + 0.5).floor() + 1.0) * interval
    }

    #[cfg(not(windows))]
    pub fn update(&mut self) {
        self.until_check = 0;
    }

    #[cfg(not(windows))]
    pub fn wait_until(&self, due: f64) -> f64 {
        let left = due - self.now();
        if left > 0.0 {
            std::thread::sleep(Duration::from_secs_f64(left));
        }
        self.now()
    }

    #[cfg(windows)]
    pub fn update(&mut self) {
        const CHECK_EVERY: u32 = 120;
        if self.until_check > 0 {
            self.until_check -= 1;
            return;
        }
        self.until_check = CHECK_EVERY;
        if let Some(period) = desktop::refresh_period().filter(|period| (0.001..0.1).contains(period)) {
            self.period = period;
        }
    }

    #[cfg(windows)]
    pub fn wait_until(&self, due: f64) -> f64 {
        const SHORTEST_FLUSH: f64 = 0.0005;
        const HOLLOW_LIMIT: u32 = 4;
        let spare = due - self.now() - self.period * 1.5;
        if spare > 0.0 {
            std::thread::sleep(Duration::from_secs_f64(spare));
        }
        let mut now = self.now();
        let mut hollow = 0;
        loop {
            let before = now;
            let flushed = desktop::flush();
            now = self.now();
            hollow = if flushed && now - before > SHORTEST_FLUSH { 0 } else { hollow + 1 };
            if hollow >= HOLLOW_LIMIT {
                std::thread::sleep(Duration::from_millis(1));
                now = self.now();
            }
            if now >= due - self.period * 0.5 {
                return now;
            }
        }
    }
}

#[cfg(windows)]
mod desktop {
    use std::ffi::c_void;

    const TIMING_SIZE: usize = 292;
    const PERIOD_AT: usize = 12;

    #[link(name = "dwmapi", kind = "raw-dylib")]
    extern "system" {
        fn DwmFlush() -> i32;
        fn DwmGetCompositionTimingInfo(window: *mut c_void, info: *mut u8) -> i32;
    }

    #[link(name = "kernel32", kind = "raw-dylib")]
    extern "system" {
        fn QueryPerformanceFrequency(frequency: *mut i64) -> i32;
    }

    pub fn flush() -> bool {
        unsafe { DwmFlush() == 0 }
    }

    pub fn refresh_period() -> Option<f64> {
        let mut info = [0u8; TIMING_SIZE];
        info[..4].copy_from_slice(&(TIMING_SIZE as u32).to_le_bytes());
        let mut frequency = 0i64;
        unsafe {
            if DwmGetCompositionTimingInfo(std::ptr::null_mut(), info.as_mut_ptr()) != 0 || QueryPerformanceFrequency(&mut frequency) == 0 {
                return None;
            }
        }
        let ticks = u64::from_le_bytes(info[PERIOD_AT..PERIOD_AT + 8].try_into().ok()?);
        Some(ticks as f64 / frequency as f64)
    }
}

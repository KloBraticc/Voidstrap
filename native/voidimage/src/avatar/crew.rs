use std::cell::UnsafeCell;
use std::sync::atomic::{AtomicBool, AtomicU64, AtomicUsize, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::thread::JoinHandle;

const SPINS: usize = 400;
const OPEN: u64 = 1 << 31;
const INSIDE: u64 = OPEN - 1;
const ROUND: u64 = 1 << 32;

type Work<'a> = &'a (dyn Fn(usize) + Sync);

struct Job {
    work: Work<'static>,
    count: usize,
}

struct Desk {
    state: AtomicU64,
    job: UnsafeCell<Job>,
    next: AtomicUsize,
    sleeping: AtomicUsize,
    failed: AtomicBool,
    stopped: AtomicBool,
    lock: Mutex<()>,
    bell: Condvar,
}

unsafe impl Sync for Desk {}
unsafe impl Send for Desk {}

pub struct Crew {
    desk: Arc<Desk>,
    helpers: Vec<JoinHandle<()>>,
}

impl Crew {
    pub fn new(helpers: usize) -> Crew {
        let desk = Arc::new(Desk {
            state: AtomicU64::new(0),
            job: UnsafeCell::new(Job { work: &|_| {}, count: 0 }),
            next: AtomicUsize::new(0),
            sleeping: AtomicUsize::new(0),
            failed: AtomicBool::new(false),
            stopped: AtomicBool::new(false),
            lock: Mutex::new(()),
            bell: Condvar::new(),
        });
        let start = |index: usize| {
            let desk = desk.clone();
            std::thread::Builder::new().name(format!("Avatar drawing {}", index + 1)).spawn(move || desk.serve()).ok()
        };
        let helpers = (0..helpers).filter_map(start).collect();
        Crew { desk, helpers }
    }

    pub fn run(&mut self, count: usize, work: Work) {
        if self.helpers.is_empty() || count < 2 {
            (0..count).for_each(work);
            return;
        }
        let desk = &*self.desk;
        unsafe {
            *desk.job.get() = Job { work: std::mem::transmute::<Work, Work<'static>>(work), count };
        }
        desk.next.store(0, Ordering::Relaxed);
        let round = (desk.state.load(Ordering::Relaxed) / ROUND).wrapping_add(1) % ROUND;
        desk.state.store(round * ROUND | OPEN, Ordering::SeqCst);
        if desk.sleeping.load(Ordering::SeqCst) > 0 {
            drop(desk.lock.lock());
            desk.bell.notify_all();
        }
        struct Close<'a>(&'a Desk);
        impl Drop for Close<'_> {
            fn drop(&mut self) {
                self.0.state.fetch_and(!OPEN, Ordering::AcqRel);
                let mut spins = 0;
                while self.0.state.load(Ordering::Acquire) & INSIDE != 0 {
                    spins += 1;
                    if spins < SPINS {
                        std::hint::spin_loop();
                    } else {
                        std::thread::yield_now();
                    }
                }
            }
        }
        let close = Close(desk);
        desk.take_tasks(work, count);
        drop(close);
        if desk.failed.swap(false, Ordering::AcqRel) {
            panic!("a drawing task failed");
        }
    }
}

impl Drop for Crew {
    fn drop(&mut self) {
        self.desk.stopped.store(true, Ordering::SeqCst);
        drop(self.desk.lock.lock());
        self.desk.bell.notify_all();
        for helper in self.helpers.drain(..) {
            let _ = helper.join();
        }
    }
}

impl Desk {
    fn take_tasks(&self, work: Work, count: usize) {
        loop {
            let index = self.next.fetch_add(1, Ordering::Relaxed);
            if index >= count {
                return;
            }
            work(index);
        }
    }

    fn serve(&self) {
        let mut done = 0;
        while let Some(state) = self.wait(done) {
            done = state / ROUND;
            if state & OPEN == 0 || self.state.compare_exchange(state, state + 1, Ordering::AcqRel, Ordering::Relaxed).is_err() {
                if state & OPEN != 0 {
                    done = done.wrapping_sub(1);
                }
                continue;
            }
            let job = unsafe { &*self.job.get() };
            let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| self.take_tasks(job.work, job.count)));
            if result.is_err() {
                self.next.store(usize::MAX / 2, Ordering::Relaxed);
                self.failed.store(true, Ordering::Release);
            }
            self.state.fetch_sub(1, Ordering::AcqRel);
        }
    }

    fn wait(&self, done: u64) -> Option<u64> {
        let fresh = || {
            let state = self.state.load(Ordering::SeqCst);
            (state / ROUND != done).then_some(state)
        };
        for _ in 0..SPINS {
            if let Some(state) = fresh() {
                return Some(state);
            }
            std::hint::spin_loop();
        }
        let mut guard = self.lock.lock().unwrap_or_else(|poisoned| poisoned.into_inner());
        self.sleeping.fetch_add(1, Ordering::SeqCst);
        let state = loop {
            if self.stopped.load(Ordering::SeqCst) {
                break None;
            }
            if let Some(state) = fresh() {
                break Some(state);
            }
            guard = self.bell.wait(guard).unwrap_or_else(|poisoned| poisoned.into_inner());
        };
        self.sleeping.fetch_sub(1, Ordering::SeqCst);
        state
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn runs_every_task_once_over_many_rounds() {
        let mut crew = Crew::new(3);
        for round in 0..3000 {
            let count = 1 + round % 23;
            let seen: Vec<AtomicUsize> = (0..count).map(|_| AtomicUsize::new(0)).collect();
            crew.run(count, &|index| {
                seen[index].fetch_add(1, Ordering::Relaxed);
            });
            assert!(seen.iter().all(|times| times.load(Ordering::Relaxed) == 1));
            if round % 500 == 0 {
                std::thread::sleep(std::time::Duration::from_millis(2));
            }
        }
    }

    #[test]
    fn a_failing_task_does_not_hang() {
        let mut crew = Crew::new(2);
        let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| crew.run(64, &|index| assert!(index != 40))));
        assert!(result.is_err());
        let total = AtomicUsize::new(0);
        crew.run(10, &|_| {
            total.fetch_add(1, Ordering::Relaxed);
        });
        assert_eq!(total.load(Ordering::Relaxed), 10);
    }
}

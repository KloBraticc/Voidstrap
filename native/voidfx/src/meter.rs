use crate::error::Result;
use crate::gpu::{made, Gpu};
use windows::Win32::Graphics::Direct3D11::*;

const SLOTS: usize = 6;

struct Slot {
    clock: ID3D11Query,
    from: ID3D11Query,
    until: ID3D11Query,
}

pub struct Meter {
    slots: Vec<Slot>,
    sent: usize,
    read: usize,
    open: bool,
}

impl Meter {
    pub fn new(gpu: &Gpu) -> Result<Self> {
        let query = |kind| -> Result<ID3D11Query> {
            let mut query = None;
            unsafe { gpu.device.CreateQuery(&D3D11_QUERY_DESC { Query: kind, MiscFlags: 0 }, Some(&mut query))? };
            made(query)
        };
        let slot = |_| Ok(Slot { clock: query(D3D11_QUERY_TIMESTAMP_DISJOINT)?, from: query(D3D11_QUERY_TIMESTAMP)?, until: query(D3D11_QUERY_TIMESTAMP)? });
        Ok(Meter { slots: (0..SLOTS).map(slot).collect::<Result<_>>()?, sent: 0, read: 0, open: false })
    }

    pub fn begin(&mut self, gpu: &Gpu) {
        self.open = self.sent - self.read < SLOTS;
        if self.open {
            let slot = &self.slots[self.sent % SLOTS];
            unsafe {
                gpu.context.Begin(&slot.clock);
                gpu.context.End(&slot.from);
            }
        }
    }

    pub fn end(&mut self, gpu: &Gpu) {
        if self.open {
            let slot = &self.slots[self.sent % SLOTS];
            unsafe {
                gpu.context.End(&slot.until);
                gpu.context.End(&slot.clock);
            }
            self.sent += 1;
            self.open = false;
        }
    }

    pub fn take(&mut self, gpu: &Gpu) -> Option<f32> {
        while self.read < self.sent {
            let slot = &self.slots[self.read % SLOTS];
            let clock: D3D11_QUERY_DATA_TIMESTAMP_DISJOINT = answer(gpu, &slot.clock)?;
            let (from, until): (u64, u64) = (answer(gpu, &slot.from)?, answer(gpu, &slot.until)?);
            self.read += 1;
            if !clock.Disjoint.as_bool() && clock.Frequency > 0 && until > from {
                return Some(((until - from) as f64 * 1000.0 / clock.Frequency as f64) as f32);
            }
        }
        None
    }
}

fn answer<T: Default + PartialEq>(gpu: &Gpu, query: &ID3D11Query) -> Option<T> {
    let mut data = T::default();
    let asked = unsafe { gpu.context.GetData(query, Some(&mut data as *mut T as _), std::mem::size_of::<T>() as u32, D3D11_ASYNC_GETDATA_DONOTFLUSH.0 as u32) };
    (asked.is_ok() && data != T::default()).then_some(data)
}

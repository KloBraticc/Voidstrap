#[derive(Clone)]
pub struct Reader<'a> {
    data: &'a [u8],
    at: usize,
}

impl<'a> Reader<'a> {
    pub fn new(data: &'a [u8]) -> Reader<'a> {
        Reader { data, at: 0 }
    }

    pub fn left(&self) -> usize {
        self.data.len() - self.at
    }

    pub fn take(&mut self, count: usize) -> Option<&'a [u8]> {
        let end = self.at.checked_add(count).filter(|end| *end <= self.data.len())?;
        let part = &self.data[self.at..end];
        self.at = end;
        Some(part)
    }

    pub fn u8(&mut self) -> Option<u8> {
        self.take(1).map(|b| b[0])
    }

    pub fn u16(&mut self) -> Option<u16> {
        self.take(2).map(|b| u16::from_le_bytes([b[0], b[1]]))
    }

    pub fn u32(&mut self) -> Option<u32> {
        self.take(4).map(|b| u32::from_le_bytes([b[0], b[1], b[2], b[3]]))
    }

    pub fn f32(&mut self) -> Option<f32> {
        self.u32().map(|bits| finite(f32::from_bits(bits)))
    }

    pub fn varint(&mut self) -> Option<u64> {
        let mut value = 0u64;
        for shift in (0..64).step_by(7) {
            let byte = self.u8()?;
            value |= ((byte & 127) as u64) << shift;
            if byte < 128 {
                return Some(value);
            }
        }
        None
    }

    pub fn block(&mut self) -> Option<&'a [u8]> {
        let length = self.u32()? as usize;
        self.take(length)
    }

    pub fn text(&mut self) -> Option<String> {
        self.block().map(|bytes| String::from_utf8_lossy(bytes).into_owned())
    }

    pub fn woven(&mut self, count: usize) -> Option<Vec<u32>> {
        let bytes = self.take(count.checked_mul(4)?)?;
        Some((0..count).map(|i| u32::from_be_bytes([bytes[i], bytes[count + i], bytes[count * 2 + i], bytes[count * 3 + i]])).collect())
    }

    pub fn woven_floats(&mut self, count: usize) -> Option<Vec<f32>> {
        Some(self.woven(count)?.into_iter().map(|bits| finite(f32::from_bits(bits.rotate_right(1)))).collect())
    }

    pub fn references(&mut self, count: usize) -> Option<Vec<i32>> {
        let mut last = 0i32;
        Some(
            self.woven(count)?
                .into_iter()
                .map(|value| {
                    last = last.wrapping_add(unzigzag(value));
                    last
                })
                .collect(),
        )
    }
}

pub fn unzigzag(value: u32) -> i32 {
    (value >> 1) as i32 ^ -((value & 1) as i32)
}

pub fn finite(value: f32) -> f32 {
    if value.is_finite() {
        value
    } else {
        0.0
    }
}

use super::reader::Reader;
use std::path::Path;

const MAGIC: &[u8] = b"AVP2";
const MAX_SIDE: u32 = 2048;
const MAX_FILE: u64 = 64 * 1024 * 1024;
const MAX_RUN: u8 = 62;

pub struct Snapshot {
    pub pixels: Vec<u32>,
    pub width: u32,
    pub height: u32,
}

impl Snapshot {
    pub fn read(path: &Path) -> Option<Snapshot> {
        if std::fs::metadata(path).ok()?.len() > MAX_FILE {
            return None;
        }
        Snapshot::unpack(&std::fs::read(path).ok()?)
    }

    pub fn write(&self, path: &Path) -> std::io::Result<()> {
        if let Some(folder) = path.parent() {
            std::fs::create_dir_all(folder)?;
        }
        let mut name = path.file_name().unwrap_or_default().to_owned();
        name.push(format!(".{}.tmp", std::process::id()));
        let partial = path.with_file_name(name);
        std::fs::write(&partial, self.pack()).and_then(|()| std::fs::rename(&partial, path)).inspect_err(|_| {
            let _ = std::fs::remove_file(&partial);
        })
    }

    fn pack(&self) -> Vec<u8> {
        let mut output = MAGIC.to_vec();
        output.extend(self.width.to_le_bytes());
        output.extend(self.height.to_le_bytes());
        let mut seen = [0u32; 64];
        let mut last = 0u32;
        let mut run = 0u8;
        for pixel in &self.pixels {
            if *pixel == last {
                run += 1;
                if run == MAX_RUN {
                    output.push(0xC0 | (run - 1));
                    run = 0;
                }
                continue;
            }
            if run > 0 {
                output.push(0xC0 | (run - 1));
                run = 0;
            }
            let slot = slot_of(*pixel);
            let step = |shift: u32| (pixel >> shift) as u8 as i8 as i32 - (last >> shift) as u8 as i8 as i32;
            let [red, green, blue] = [step(16) as i8, step(8) as i8, step(0) as i8];
            let (near_red, near_blue) = (red.wrapping_sub(green), blue.wrapping_sub(green));
            if seen[slot] == *pixel {
                output.push(slot as u8);
            } else if pixel >> 24 != last >> 24 {
                output.push(0xFF);
                output.extend(pixel.to_le_bytes());
            } else if [red, green, blue].iter().all(|step| (-2..2).contains(step)) {
                output.push(0x40 | ((red + 2) as u8) << 4 | ((green + 2) as u8) << 2 | (blue + 2) as u8);
            } else if (-32..32).contains(&green) && (-8..8).contains(&near_red) && (-8..8).contains(&near_blue) {
                output.push(0x80 | (green + 32) as u8);
                output.push(((near_red + 8) as u8) << 4 | (near_blue + 8) as u8);
            } else {
                output.push(0xFE);
                output.extend(&pixel.to_le_bytes()[..3]);
            }
            seen[slot] = *pixel;
            last = *pixel;
        }
        if run > 0 {
            output.push(0xC0 | (run - 1));
        }
        output
    }

    fn unpack(data: &[u8]) -> Option<Snapshot> {
        let mut reader = Reader::new(data);
        if reader.take(MAGIC.len())? != MAGIC {
            return None;
        }
        let (width, height) = (reader.u32()?, reader.u32()?);
        if !(1..=MAX_SIDE).contains(&width) || !(1..=MAX_SIDE).contains(&height) {
            return None;
        }
        let count = (width * height) as usize;
        let mut pixels = Vec::with_capacity(count);
        let mut seen = [0u32; 64];
        let mut last = 0u32;
        while pixels.len() < count {
            let code = reader.u8()?;
            let shifted = |red: u8, green: u8, blue: u8| {
                let channel = |shift: u32, step: u8| ((last >> shift) as u8).wrapping_add(step) as u32;
                last & 0xFF00_0000 | channel(16, red) << 16 | channel(8, green) << 8 | channel(0, blue)
            };
            last = match code {
                0xFF => reader.u32()?,
                0xFE => {
                    let bytes = reader.take(3)?;
                    last & 0xFF00_0000 | u32::from_le_bytes([bytes[0], bytes[1], bytes[2], 0])
                }
                0xC0.. => {
                    let run = ((code & 63) as usize + 1).min(count - pixels.len());
                    pixels.extend(std::iter::repeat_n(last, run));
                    continue;
                }
                0x80.. => {
                    let green = (code & 63).wrapping_sub(32);
                    let more = reader.u8()?;
                    shifted((more >> 4).wrapping_sub(8).wrapping_add(green), green, (more & 15).wrapping_sub(8).wrapping_add(green))
                }
                0x40.. => shifted((code >> 4 & 3).wrapping_sub(2), (code >> 2 & 3).wrapping_sub(2), (code & 3).wrapping_sub(2)),
                _ => seen[code as usize],
            };
            seen[slot_of(last)] = last;
            pixels.push(last);
        }
        Some(Snapshot { pixels, width, height })
    }
}

fn slot_of(pixel: u32) -> usize {
    (pixel.wrapping_mul(0x9E37_79B1) >> 26) as usize
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn comes_back_the_same() {
        let mut seed = 1u32;
        let pixels: Vec<u32> = (0..96 * 64u32)
            .map(|i| {
                seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                match i / 700 {
                    0 => 0,
                    1 | 2 => seed,
                    3 => 0xFF00_0000 | (i % 7) * 0x0001_0101,
                    4 => 0xFF20_3040u32.wrapping_add((seed >> 24) % 20 * 0x0001_0101),
                    5 => 0xFF20_3040,
                    _ => (seed >> 28) * 0x1111_1111,
                }
            })
            .collect();
        let snapshot = Snapshot { pixels, width: 96, height: 64 };
        let packed = snapshot.pack();
        assert_eq!(Snapshot::unpack(&packed).unwrap().pixels, snapshot.pixels);
        for length in (0..packed.len()).step_by(37) {
            assert!(Snapshot::unpack(&packed[..length]).is_none());
        }
    }
}

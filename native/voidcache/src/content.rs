use std::io::{self, Read, Seek, SeekFrom};

const SAMPLE: usize = 8192;
const SAMPLES: u64 = 4;
const DENSE_BITS_PER_BYTE: f64 = 7.9;

const PACKED_FORMATS: [&[u8]; 16] = [
    b"\x89PNG",
    b"\xff\xd8\xff",
    b"GIF8",
    b"\x1a\x45\xdf\xa3",
    b"PK\x03\x04",
    b"\x1f\x8b",
    b"\x28\xb5\x2f\xfd",
    b"wOFF",
    b"wOF2",
    b"OggS",
    b"ID3",
    b"fLaC",
    b"7z\xbc\xaf\x27\x1c",
    b"\xfd7zXZ",
    b"BZh",
    b"Rar!",
];

pub fn is_packed(source: &mut (impl Read + Seek), length: u64) -> io::Result<bool> {
    let mut sample = Vec::with_capacity(SAMPLE);
    source.by_ref().take(SAMPLE as u64).read_to_end(&mut sample)?;
    if has_packed_format(&sample) {
        return Ok(true);
    }
    for index in 1..=SAMPLES {
        if bits_per_byte(&sample) < DENSE_BITS_PER_BYTE {
            return Ok(false);
        }
        if length <= SAMPLE as u64 * index {
            break;
        }
        source.seek(SeekFrom::Start((length - SAMPLE as u64) / SAMPLES * index))?;
        sample.clear();
        source.by_ref().take(SAMPLE as u64).read_to_end(&mut sample)?;
    }
    Ok(bits_per_byte(&sample) >= DENSE_BITS_PER_BYTE)
}

fn has_packed_format(head: &[u8]) -> bool {
    PACKED_FORMATS.iter().any(|format| head.starts_with(format))
        || (head.starts_with(b"RIFF") && head.get(8..12) == Some(b"WEBP"))
        || head.get(4..8) == Some(b"ftyp")
}

fn bits_per_byte(sample: &[u8]) -> f64 {
    let mut counts = [0u32; 256];
    for &byte in sample {
        counts[byte as usize] += 1;
    }
    let total = sample.len() as f64;
    counts
        .iter()
        .filter(|&&count| count > 0)
        .map(|&count| {
            let share = count as f64 / total;
            -share * share.log2()
        })
        .sum()
}

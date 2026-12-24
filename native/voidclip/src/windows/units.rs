use crate::mp4::boxes::Boxes;

pub fn split(data: &[u8]) -> Vec<&[u8]> {
    let mut starts: Vec<(usize, usize)> = Vec::new();
    let mut at = 0;
    while let Some(found) = data.get(at..).and_then(|rest| rest.windows(3).position(|bytes| bytes == [0, 0, 1])) {
        let start = at + found;
        starts.push((start, start + 3));
        at = start + 3;
    }
    let ends = starts.iter().skip(1).map(|next| next.0).chain([data.len()]);
    starts.iter().zip(ends).map(|(start, end)| trim(&data[start.1..end])).filter(|unit| !unit.is_empty()).collect()
}

fn trim(unit: &[u8]) -> &[u8] {
    &unit[..unit.iter().rposition(|byte| *byte != 0).map_or(0, |last| last + 1)]
}

pub fn is_setup(unit: &[u8], hevc: bool) -> bool {
    if hevc { matches!(unit[0] >> 1 & 63, 32..=34) } else { matches!(unit[0] & 31, 7 | 8) }
}

pub fn is_kept(unit: &[u8], hevc: bool) -> bool {
    !is_setup(unit, hevc) && if hevc { unit[0] >> 1 & 63 != 35 } else { !matches!(unit[0] & 31, 9 | 12) }
}

fn plain(unit: &[u8]) -> Vec<u8> {
    let mut plain: Vec<u8> = Vec::with_capacity(unit.len());
    for (at, byte) in unit.iter().enumerate() {
        if *byte != 3 || at < 2 || unit[at - 2..at] != [0, 0] {
            plain.push(*byte);
        }
    }
    plain
}

pub fn setup(hevc: bool, units: &[&[u8]]) -> Option<Vec<u8>> {
    let kind = |unit: &&&[u8]| if hevc { unit[0] >> 1 & 63 } else { unit[0] & 31 };
    let of = |wanted: u8| units.iter().filter(|unit| kind(unit) == wanted).copied().collect::<Vec<_>>();
    let main = plain(of(if hevc { 33 } else { 7 }).first()?);
    let picture = of(if hevc { 34 } else { 8 });
    picture.first()?;
    let profile = main.get(if hevc { 3..15 } else { 1..4 })?;
    let mut b = Boxes::default();
    let list = |b: &mut Boxes, units: &[&[u8]]| {
        for unit in units {
            b.u16(unit.len() as u16);
            b.bytes(unit);
        }
    };
    b.bytes(&[1]);
    b.bytes(profile);
    if hevc {
        b.bytes(&[0xf0, 0, 0xfc, 0xfd, 0xf8, 0xf8, 0, 0, 0x0f, 3]);
        for kind in [32, 33, 34] {
            let units = of(kind);
            b.bytes(&[0x80 | kind]);
            b.u16(units.len() as u16);
            list(&mut b, &units);
        }
    } else {
        let sequence = of(7);
        b.bytes(&[0xff, 0xe0 | sequence.len() as u8]);
        list(&mut b, &sequence);
        b.bytes(&[picture.len() as u8]);
        list(&mut b, &picture);
        if profile[0] >= 100 {
            b.bytes(&[0xfd, 0xf8, 0xf8, 0]);
        }
    }
    Some(b.0)
}

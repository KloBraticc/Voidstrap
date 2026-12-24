use super::boxes::Boxes;
use crate::media::{SOUND_BITRATE, SOUND_RATE};

pub fn sound() -> Vec<u8> {
    let mut b = Boxes::default();
    b.full(b"stsd", 0, 0, |b| {
        b.u32(1);
        b.open(b"mp4a", |b| {
            b.zeros(6);
            b.u16(1);
            b.zeros(8);
            b.u16(2);
            b.u16(16);
            b.zeros(4);
            b.u32(SOUND_RATE << 16);
            b.full(b"esds", 0, 0, |b| {
                b.bytes(&[3, 25, 0, 0, 0, 4, 17, 0x40, 0x15, 0, 0, 0]);
                b.u32(SOUND_BITRATE);
                b.u32(SOUND_BITRATE);
                b.bytes(&[5, 2]);
                b.bytes(&[0x11, 0x90]);
                b.bytes(&[6, 1, 2]);
            });
        });
    });
    b.0
}

pub fn video(hevc: bool, width: u16, height: u16, matrix: u16, setup: &[u8]) -> Vec<u8> {
    let mut b = Boxes::default();
    b.full(b"stsd", 0, 0, |b| {
        b.u32(1);
        b.open(if hevc { b"hvc1" } else { b"avc1" }, |b| {
            b.zeros(6);
            b.u16(1);
            b.zeros(16);
            b.u16(width);
            b.u16(height);
            b.u32(72 << 16);
            b.u32(72 << 16);
            b.zeros(4);
            b.u16(1);
            b.zeros(32);
            b.u16(24);
            b.u16(0xffff);
            b.open(if hevc { b"hvcC" } else { b"avcC" }, |b| b.bytes(setup));
            b.open(b"colr", |b| {
                b.bytes(b"nclx");
                b.u16(1);
                b.u16(1);
                b.u16(matrix);
                b.bytes(&[0]);
            });
        });
    });
    b.0
}

#[cfg(unix)]
pub fn setup(description: &[u8]) -> Option<&[u8]> {
    super::read::atoms(description.get(102..)?).find(|atom| matches!(atom.0, b"avcC" | b"hvcC")).map(|atom| atom.1)
}

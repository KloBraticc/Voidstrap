use crate::media::{Packet, Track};
use crate::mp4::{read, stream, Recording};
use crate::ring::Ring;
use std::fs;
use std::path::PathBuf;

const FPS: i64 = 60;

#[test]
fn capabilities_describe_the_compiled_options() {
    let capabilities = crate::vc_capabilities();
    assert_eq!(capabilities & 0b111, 0b111);
    assert_ne!(capabilities & (1 << 4), 0);
    assert_ne!(capabilities & (1 << 5), 0);
    assert_ne!(capabilities & (1 << 7), 0);
    assert_ne!(capabilities & (1 << 10), 0);
    #[cfg(windows)]
    assert_ne!(capabilities & (1 << 6), 0);
    #[cfg(not(windows))]
    assert_eq!(capabilities & (1 << 6), 0);
}

fn folder(name: &str) -> PathBuf {
    let folder = std::env::temp_dir().join(format!("voidclip-{}-{name}", std::process::id()));
    fs::create_dir_all(&folder).unwrap();
    folder
}

fn description(kind: &[u8; 4]) -> Vec<u8> {
    let mut entry = vec![0; 60];
    entry[3] = 60;
    entry[4..8].copy_from_slice(b"stsd");
    entry[15] = 1;
    entry[19] = 44;
    entry[20..24].copy_from_slice(kind);
    entry[48..52].copy_from_slice(&[7, 128, 4, 56]);
    entry
}

fn tracks() -> Vec<Track> {
    vec![
        Track { video: true, timescale: 6000, step: 100, width: 1920, height: 1080, description: description(b"avc1").into() },
        Track { video: false, timescale: 48000, step: 1024, width: 0, height: 0, description: description(b"mp4a").into() },
    ]
}

fn packets(seconds: i64, reordered: bool) -> Vec<Packet> {
    let mut all = Vec::new();
    for frame in 0..seconds * FPS {
        let cts = if !reordered { 0 } else { [200, 400, 100, 100][(frame % 4) as usize] };
        let data = vec![(frame % 251) as u8; 50 + (frame % 37) as usize].into();
        all.push(Packet { track: 0, key: frame % 120 == 0, dts: 600_000 + frame * 100, cts, data });
    }
    for block in 0..seconds * 48000 / 1024 {
        all.push(Packet { track: 1, key: true, dts: 4_800_100 + block * 1024, cts: 0, data: vec![(block % 249) as u8; 20].into() });
    }
    let tracks = tracks();
    all.sort_by_key(|packet| tracks[packet.track].micros(packet.dts));
    all
}

#[test]
fn clips_keep_the_exact_length() {
    let folder = folder("clip");
    for reordered in [false, true] {
        let mut ring = Ring::new(10);
        ring.begin(&tracks());
        packets(31, reordered).into_iter().for_each(|packet| ring.push(packet));
        assert_eq!(ring.length(), 10_000_000);
        let clip = ring.snapshot();
        let path = folder.join("clip.mp4");
        clip.save(&path, i64::MAX, 5).unwrap();
        let movie = read(&path).unwrap();
        assert_eq!(movie.window, 0..5_000_000);
        let shorter = folder.join("shorter.mp4");
        read(&path).unwrap().cut(&shorter, 1_500_000..3_000_000).unwrap();
        assert_eq!(read(&shorter).unwrap().window, 0..1_500_000);
        movie.cut(&path, 4_000_000..9_000_000).unwrap();
        assert_eq!(read(&path).unwrap().window, 0..1_000_000);
    }
    fs::remove_dir_all(folder).unwrap();
}

#[test]
fn recordings_survive_a_crash() {
    let folder = folder("crash");
    for reordered in [false, true] {
        let path = folder.join(format!("{reordered}.mp4"));
        let mut recording = Recording::create(&path).unwrap();
        recording.begin(&tracks()).unwrap();
        let sent = packets(9, reordered);
        sent.iter().cloned().for_each(|packet| recording.push(packet).unwrap());
        let crashed = folder.join("crashed.mp4");
        drop(recording);
        let mut bytes = fs::read(&path).unwrap();
        bytes.extend_from_slice(b"\0\0\0\x40moof\0\0");
        fs::write(&crashed, &bytes).unwrap();
        let movie = read(&crashed).unwrap();
        assert_eq!(movie.window.end - movie.window.start, 8_000_000);
        movie.repair(&crashed).unwrap();
        let repaired = read(&crashed).unwrap();
        assert_eq!(repaired.window, 0..8_000_000);
        repaired.cut(&folder.join("cut.mp4"), 0..2_000_000).unwrap();

        let mut stream = stream::Demuxer::new(&bytes[..bytes.len() - 10]);
        let mut received = Vec::new();
        while let Some(event) = stream.next().unwrap() {
            match event {
                stream::Event::Tracks(found) => assert_eq!(found.iter().map(|track| track.width).collect::<Vec<_>>(), [1920, 0]),
                stream::Event::Packets(packets) => received.extend(packets),
            }
        }
        for (track, base) in [(0, 600_000), (1, 4_800_000)] {
            let sent = sent.iter().filter(|packet| packet.track == track);
            let received: Vec<_> = received.iter().filter(|packet| packet.track == track).collect();
            assert!(received.len() > 300);
            assert!(received.iter().zip(sent).all(|(a, b)| a.data == b.data && a.dts + base == b.dts && a.cts == b.cts && a.key == b.key));
        }
    }
    fs::remove_dir_all(folder).unwrap();
}

#[test]
fn finished_recordings_are_complete() {
    let folder = folder("finish");
    let path = folder.join("done.mp4");
    let mut recording = Recording::create(&path).unwrap();
    recording.begin(&tracks()).unwrap();
    packets(9, true).into_iter().for_each(|packet| recording.push(packet).unwrap());
    recording.finish().unwrap();
    assert_eq!(read(&path).unwrap().window, 0..9_000_000);
    let mut empty = Recording::create(&folder.join("empty.mp4")).unwrap();
    empty.begin(&tracks()).unwrap();
    assert!(empty.finish().is_err());
    assert!(!folder.join("empty.mp4").exists());
    fs::write(&path, b"\0\0\0\x18ftypisom\0\0\0\0garbage and nothing else").unwrap();
    assert!(read(&path).is_err());
    fs::remove_dir_all(folder).unwrap();
}

#[test]
fn quicktime_and_m4v_clips_reopen_and_trim() {
    let folder = folder("variants");
    for extension in ["mov", "m4v"] {
        let mut ring = Ring::new(5);
        ring.begin(&tracks());
        packets(3, false).into_iter().for_each(|packet| ring.push(packet));
        let path = folder.join(format!("clip.{extension}"));
        ring.snapshot().save(&path, i64::MAX, 2).unwrap();
        assert_eq!(&fs::read(&path).unwrap()[8..12], if extension == "mov" { b"qt  " } else { b"M4V " });
        let movie = read(&path).unwrap();
        assert_eq!(movie.window, 0..2_000_000);
        let cut = folder.join(format!("cut.{extension}"));
        movie.cut(&cut, 500_000..1_500_000).unwrap();
        assert_eq!(read(&cut).unwrap().window, 0..1_000_000);
    }
    fs::remove_dir_all(folder).unwrap();
}

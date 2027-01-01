use std::fs;
use std::path::PathBuf;
use std::sync::atomic::AtomicBool;
use std::time::{Duration, SystemTime};
use voidcache::{compress_folder, Report, DONE, FAILED, STOPPED, UNSUPPORTED};

fn folder(name: &str) -> PathBuf {
    let path = std::env::temp_dir().join(format!("voidcache-{name}-{}", std::process::id()));
    let _ = fs::remove_dir_all(&path);
    fs::create_dir_all(path.join("inner")).unwrap();
    path
}

fn noise(length: usize) -> Vec<u8> {
    let mut state = 0x9E37_79B9_7F4A_7C15u64;
    (0..length)
        .map(|_| {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            state as u8
        })
        .collect()
}

fn later() -> SystemTime {
    SystemTime::now() + Duration::from_secs(600)
}

#[test]
fn contents_and_times_stay_the_same() {
    let root = folder("same");
    let text = b"{\"name\":\"a saved list\"},".repeat(20_000);
    let files = [
        ("list.json", text.clone()),
        ("inner/picture.bin", [b"\x89PNG".to_vec(), text.clone()].concat()),
        ("inner/noise.bin", noise(200_000)),
        ("inner/small.txt", b"small".to_vec()),
        ("empty", Vec::new()),
    ];
    for (name, contents) in &files {
        fs::write(root.join(name), contents).unwrap();
    }
    let times: Vec<_> = files.iter().map(|(name, _)| fs::metadata(root.join(name)).unwrap().modified().unwrap()).collect();

    let mut first = Report::default();
    let status = compress_folder(&root, later(), 4, &AtomicBool::new(false), &mut first);
    assert!(status == DONE || status == UNSUPPORTED);
    if status == DONE {
        assert_eq!((first.files, first.compressed, first.busy), (5, 1, 0));
        let mut second = Report::default();
        assert_eq!(compress_folder(&root, later(), 4, &AtomicBool::new(false), &mut second), DONE);
        assert_eq!((second.compressed, second.already_compressed), (0, 1));
    }
    for ((name, contents), time) in files.iter().zip(times) {
        let path = root.join(name);
        assert_eq!(&fs::read(&path).unwrap(), contents);
        assert_eq!(fs::metadata(&path).unwrap().modified().unwrap(), time);
        fs::write(&path, b"changed").unwrap();
        assert_eq!(fs::read(&path).unwrap(), b"changed");
    }
    fs::remove_dir_all(root).unwrap();
}

#[test]
fn fresh_files_wait() {
    let root = folder("fresh");
    fs::write(root.join("list.json"), b"text ".repeat(20_000)).unwrap();
    let mut report = Report::default();
    compress_folder(&root, SystemTime::now(), 4, &AtomicBool::new(false), &mut report);
    assert_eq!(report.compressed, 0);
    fs::remove_dir_all(root).unwrap();
}

#[test]
fn a_missing_folder_or_a_stop_changes_nothing() {
    let root = folder("stop");
    fs::write(root.join("list.json"), b"text ".repeat(20_000)).unwrap();
    let mut report = Report::default();
    let status = compress_folder(&root, later(), 4, &AtomicBool::new(true), &mut report);
    assert!(status == STOPPED || status == UNSUPPORTED);
    assert_eq!(report.compressed, 0);
    fs::remove_dir_all(&root).unwrap();
    assert_eq!(compress_folder(&root, later(), 4, &AtomicBool::new(false), &mut report), FAILED);
}

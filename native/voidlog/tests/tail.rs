use std::io::Write;
use std::time::{Duration, Instant};
use voidlog::{voidlog_close, voidlog_open, voidlog_stop, voidlog_wait, Next, Tail};

const MARKERS: &[&str] = &["[FLog::Output] ! Joining game", "[FLog::Network] serverId:", "\"type\":\"game_loaded\"", "[ExpChat/mountClientApp (Trace)] - Player "];

const SHORT_MARKERS: &[&str] = &["abc", "serverId:", "9"];

struct Random(u64);

impl Random {
    fn next(&mut self) -> u64 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        self.0
    }

    fn below(&mut self, limit: u64) -> u64 {
        self.next() % limit
    }
}

fn reference(data: &[u8], markers: &[&str]) -> Vec<Vec<u8>> {
    let mut lines = Vec::new();
    let mut current = Vec::new();
    let mut index = 0;
    while index < data.len() {
        let byte = data[index];
        if byte == b'\n' || byte == b'\r' {
            lines.push(std::mem::take(&mut current));
            if byte == b'\r' && data.get(index + 1) == Some(&b'\n') {
                index += 1;
            }
        } else {
            current.push(byte);
        }
        index += 1;
    }
    lines
        .into_iter()
        .filter(|line| markers.iter().any(|marker| line.windows(marker.len()).any(|window| window == marker.as_bytes())))
        .collect()
}

fn generate(random: &mut Random, lines: usize) -> Vec<u8> {
    let mut data = Vec::new();
    for _ in 0..lines {
        let length = match random.below(20) {
            0 => 70_000 + random.below(70_000) as usize,
            1 => 0,
            _ => random.below(300) as usize,
        };
        let alphabet: &[u8] = b" abcdefghij[]:\"0123456789\xc3\xa9";
        let mut line: Vec<u8> = (0..length).map(|_| alphabet[random.below(alphabet.len() as u64) as usize]).collect();
        if random.below(4) == 0 {
            let marker = MARKERS[random.below(MARKERS.len() as u64) as usize].as_bytes();
            let at = random.below(line.len() as u64 + 1) as usize;
            line.splice(at..at, marker.iter().copied());
        }
        data.extend_from_slice(&line);
        data.extend_from_slice(match random.below(10) {
            0 => b"\r\n",
            1 => b"\r",
            _ => b"\n",
        });
    }
    data
}

fn drain(tail: &mut Tail, found: &mut Vec<Vec<u8>>) {
    loop {
        match tail.poll().unwrap() {
            Next::Line(line) => found.push(line.to_vec()),
            Next::Idle => return,
            Next::Restarted => panic!("unexpected restart"),
        }
    }
}

#[test]
fn matches_reference_with_live_appends() {
    let directory = std::env::temp_dir().join(format!("voidlog-test-{}", std::process::id()));
    std::fs::create_dir_all(&directory).unwrap();
    for seed in 1..=40u64 {
        let markers = if seed % 4 == 0 { SHORT_MARKERS } else { MARKERS };
        let mut random = Random(seed.wrapping_mul(0x9E37_79B9_7F4A_7C15));
        let data = generate(&mut random, 400);
        let path = directory.join(format!("log-{seed}.log"));
        let mut file = std::fs::File::create(&path).unwrap();
        let mut tail = Tail::open(path.to_str().unwrap(), markers).unwrap();
        let mut found = Vec::new();
        let mut written = 0;
        while written < data.len() {
            let step = 1 + random.below(90_000) as usize;
            let end = (written + step).min(data.len());
            file.write_all(&data[written..end]).unwrap();
            file.flush().unwrap();
            written = end;
            drain(&mut tail, &mut found);
        }
        let expected = reference(&data, markers);
        assert_eq!(found.len(), expected.len(), "seed {seed}");
        assert!(found == expected, "seed {seed}");
    }
    std::fs::remove_dir_all(&directory).unwrap();
}

#[test]
fn waits_for_line_end_and_restarts_after_truncation() {
    let path = std::env::temp_dir().join(format!("voidlog-restart-{}.log", std::process::id()));
    let mut file = std::fs::File::create(&path).unwrap();
    let mut tail = Tail::open(path.to_str().unwrap(), MARKERS).unwrap();
    file.write_all(b"noise\n[FLog::Network] serverId: abc").unwrap();
    let mut found = Vec::new();
    drain(&mut tail, &mut found);
    assert!(found.is_empty());
    file.write_all(b"-def\n").unwrap();
    drain(&mut tail, &mut found);
    assert_eq!(found, vec![b"[FLog::Network] serverId: abc-def".to_vec()]);
    drop(file);
    let mut file = std::fs::File::create(&path).unwrap();
    file.write_all(b"\"type\":\"game_loaded\"\n").unwrap();
    assert!(matches!(tail.poll().unwrap(), Next::Restarted));
    let mut after = Vec::new();
    drain(&mut tail, &mut after);
    assert_eq!(after, vec![b"\"type\":\"game_loaded\"".to_vec()]);
    drop(tail);
    drop(file);
    std::fs::remove_file(&path).unwrap();
}

fn open_new(name: &str) -> (std::path::PathBuf, std::fs::File, Tail) {
    let path = std::env::temp_dir().join(format!("voidlog-{name}-{}.log", std::process::id()));
    let file = std::fs::File::create(&path).unwrap();
    let tail = Tail::open(path.to_str().unwrap(), MARKERS).unwrap();
    (path, file, tail)
}

#[test]
fn notices_a_new_log_that_is_already_longer() {
    let (path, mut file, mut tail) = open_new("longer");
    file.write_all(b"2026-12-30T01:00:00Z first session\n[FLog::Network] serverId: one\n").unwrap();
    let mut found = Vec::new();
    drain(&mut tail, &mut found);
    drop(file);
    let mut file = std::fs::File::create(&path).unwrap();
    let noise = "nothing to see here\n".repeat(5000);
    file.write_all(format!("2026-12-30T02:00:00Z second session\n[FLog::Network] serverId: two\n{noise}").as_bytes()).unwrap();
    assert!(matches!(tail.poll().unwrap(), Next::Restarted));
    drain(&mut tail, &mut found);
    assert_eq!(found, vec![b"[FLog::Network] serverId: one".to_vec(), b"[FLog::Network] serverId: two".to_vec()]);
    std::fs::remove_file(&path).unwrap();
}

#[test]
fn long_lines_arrive_whole_or_are_skipped() {
    let (path, mut file, mut tail) = open_new("long");
    let mut found = Vec::new();
    let fitting = [b"[FLog::Network] serverId: ".to_vec(), vec![b'x'; 3_000_000]].concat();
    for piece in fitting.chunks(70_000) {
        file.write_all(piece).unwrap();
        drain(&mut tail, &mut found);
    }
    assert!(found.is_empty());
    file.write_all(b"\n").unwrap();
    drain(&mut tail, &mut found);
    assert!(found == [fitting]);
    found.clear();
    for _ in 0..90 {
        file.write_all(&[b'y'; 70_000]).unwrap();
        drain(&mut tail, &mut found);
    }
    file.write_all(b"[FLog::Network] serverId: end of the long line\n[FLog::Network] serverId: next\n").unwrap();
    drain(&mut tail, &mut found);
    assert_eq!(found, vec![b"[FLog::Network] serverId: next".to_vec()]);
    std::fs::remove_file(&path).unwrap();
}

#[test]
fn almost_markers_are_ignored() {
    let (path, mut file, mut tail) = open_new("almost");
    for marker in MARKERS {
        for cut in 1..marker.len() {
            file.write_all(format!("{} {}\n{}\n", &marker[cut..], &marker[..cut], &marker[..marker.len() - 1]).as_bytes()).unwrap();
        }
        file.write_all(format!("{}{marker}\r\n", &marker[1..]).as_bytes()).unwrap();
    }
    let mut found = Vec::new();
    drain(&mut tail, &mut found);
    assert_eq!(found, MARKERS.iter().map(|marker| format!("{}{marker}", &marker[1..]).into_bytes()).collect::<Vec<_>>());
    std::fs::remove_file(&path).unwrap();
}

#[test]
fn waiting_returns_lines_at_once_and_can_be_stopped() {
    let (path, mut file, _) = open_new("wait");
    let name = path.to_str().unwrap();
    let markers = MARKERS.join("\n");
    let handle = unsafe { voidlog_open(name.as_ptr(), name.len(), markers.as_ptr(), markers.len()) } as usize;
    assert_ne!(handle, 0);
    let wait = |capacity: usize, timeout: u32| {
        let mut buffer = vec![0; capacity];
        let mut length = 0;
        let status = unsafe { voidlog_wait(handle as *mut _, 5, timeout, buffer.as_mut_ptr(), capacity, &mut length) };
        (status, length, buffer)
    };
    assert_eq!(wait(64, 20).0, 0);
    let writer = std::thread::spawn(move || {
        std::thread::sleep(Duration::from_millis(50));
        file.write_all(b"noise\n[FLog::Network] serverId: abc\n").unwrap();
        file
    });
    let started = Instant::now();
    let (status, length, _) = wait(4, 20_000);
    assert_eq!((status, length), (3, 29));
    assert!(started.elapsed() < Duration::from_secs(10));
    let (status, length, buffer) = wait(64, 0);
    assert_eq!((status, &buffer[..length]), (1, b"[FLog::Network] serverId: abc".as_slice()));
    let file = writer.join().unwrap();
    let stopper = std::thread::spawn(move || {
        std::thread::sleep(Duration::from_millis(50));
        unsafe { voidlog_stop(handle as *const _) };
    });
    let started = Instant::now();
    assert_eq!(wait(64, 20_000).0, 0);
    assert!(started.elapsed() < Duration::from_secs(10));
    stopper.join().unwrap();
    unsafe { voidlog_close(handle as *mut _) };
    drop(file);
    std::fs::remove_file(&path).unwrap();
}

#[test]
fn a_replaced_log_keeps_its_own_time() {
    let (path, mut file, mut tail) = open_new("replaced");
    file.write_all(b"first\n").unwrap();
    drop(file);
    drain(&mut tail, &mut Vec::new());
    let before = tail.modified().unwrap();
    std::fs::remove_file(&path).unwrap();
    std::thread::sleep(Duration::from_millis(60));
    std::fs::write(&path, b"[FLog::Network] serverId: other file\n").unwrap();
    let replaced = std::fs::metadata(&path).unwrap().modified().unwrap().duration_since(std::time::UNIX_EPOCH).unwrap();
    assert!(matches!(tail.poll().unwrap(), Next::Idle));
    assert_eq!(tail.modified().unwrap(), before);
    assert!(replaced.as_millis() as i64 > before);
    std::fs::remove_file(&path).unwrap();
}

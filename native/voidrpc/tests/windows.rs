#![cfg(windows)]

use std::ffi::c_void;
use std::fs::File;
use std::io::{Read, Write};
use std::os::windows::io::{AsRawHandle, FromRawHandle};
use std::ptr::null_mut;
use std::time::{Duration, Instant};

const PIPE: i32 = 9;
const PIPE_ACCESS_DUPLEX: u32 = 3;
const BUFFER: u32 = 4096;

#[link(name = "kernel32")]
extern "system" {
    fn CreateNamedPipeW(name: *const u16, access: u32, mode: u32, instances: u32, output: u32, input: u32, timeout: u32, security: *mut c_void) -> *mut c_void;
    fn ConnectNamedPipe(pipe: *mut c_void, overlapped: *mut c_void) -> i32;
}

fn listen() -> File {
    let name: Vec<u16> = format!(r"\\.\pipe\discord-ipc-{PIPE}").encode_utf16().chain([0]).collect();
    let pipe = unsafe { CreateNamedPipeW(name.as_ptr(), PIPE_ACCESS_DUPLEX, 0, 1, BUFFER, BUFFER, 0, null_mut()) };
    assert_ne!(pipe as isize, -1, "{}", std::io::Error::last_os_error());
    unsafe { File::from_raw_handle(pipe) }
}

fn open() -> (File, voidrpc::Connection) {
    let server = listen();
    let connection = voidrpc::Connection::open(PIPE).expect("connects");
    unsafe { ConnectNamedPipe(server.as_raw_handle(), null_mut()) };
    (server, connection)
}

fn frame(opcode: u32, data: &[u8]) -> Vec<u8> {
    let mut bytes = opcode.to_le_bytes().to_vec();
    bytes.extend_from_slice(&(data.len() as u32).to_le_bytes());
    bytes.extend_from_slice(data);
    bytes
}

fn wait(what: &str, mut ready: impl FnMut() -> bool) {
    let deadline = Instant::now() + Duration::from_secs(5);
    while !ready() {
        assert!(Instant::now() < deadline, "{what}");
        std::thread::sleep(Duration::from_millis(1));
    }
}

fn wait_frame(connection: &voidrpc::Connection) -> voidrpc::Frame {
    let mut found = None;
    wait("no frame arrived", || {
        found = connection.read();
        found.is_some()
    });
    found.unwrap()
}

#[test]
fn talks_both_ways_and_closes_cleanly() {
    let (mut server, connection) = open();
    assert_eq!(connection.pipe, PIPE);
    std::thread::sleep(Duration::from_millis(50));
    assert!(connection.write(0, b"{\"v\":1}"));
    let mut received = [0; 15];
    server.read_exact(&mut received).unwrap();
    assert_eq!(received.as_slice(), frame(0, b"{\"v\":1}"));

    let ready = frame(1, b"ready");
    server.write_all(&ready[..5]).unwrap();
    std::thread::sleep(Duration::from_millis(20));
    server.write_all(&ready[5..]).unwrap();
    let largest = vec![7; voidrpc::MAX_FRAME];
    server.write_all(&[frame(1, b"one"), frame(3, b""), frame(1, &largest)].concat()).unwrap();
    assert_eq!(wait_frame(&connection).data, b"ready");
    assert_eq!(wait_frame(&connection).data, b"one");
    assert_eq!(wait_frame(&connection).opcode, 3);
    assert_eq!(wait_frame(&connection).data, largest);
    drop(server);
    wait("close was not noticed", || !connection.is_connected());
    assert!(!connection.write(1, b"late"));
    drop(connection);

    let (server, connection) = open();
    let started = Instant::now();
    let largest = vec![0; voidrpc::MAX_FRAME];
    assert!((0..8).any(|_| !connection.write(1, &largest)), "a stuck reader was never noticed");
    assert!(!connection.is_connected());
    assert!(started.elapsed() < Duration::from_secs(4));
    drop(connection);
    drop(server);

    let (server, connection) = open();
    std::thread::sleep(Duration::from_millis(50));
    let started = Instant::now();
    drop(connection);
    assert!(started.elapsed() < Duration::from_millis(500));
    drop(server);
}

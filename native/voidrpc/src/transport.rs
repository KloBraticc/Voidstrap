#[cfg(unix)]
use std::io::{self, Read, Write};
use std::time::Duration;

const WRITE_TIMEOUT: Duration = Duration::from_secs(1);

#[cfg(unix)]
pub struct Stream(std::os::unix::net::UnixStream);

#[cfg(unix)]
impl Stream {
    pub fn connect(path: &str) -> Option<Stream> {
        let stream = std::os::unix::net::UnixStream::connect(path).ok()?;
        stream.set_write_timeout(Some(WRITE_TIMEOUT)).ok()?;
        Some(Stream(stream))
    }

    pub fn probe(path: &str) -> bool {
        std::os::unix::net::UnixStream::connect(path).is_ok()
    }

    pub fn try_clone(&self) -> io::Result<Stream> {
        self.0.try_clone().map(Stream)
    }

    pub fn shutdown(&self) {
        let _ = self.0.shutdown(std::net::Shutdown::Both);
    }
}

#[cfg(unix)]
impl Read for Stream {
    fn read(&mut self, buffer: &mut [u8]) -> io::Result<usize> {
        self.0.read(buffer)
    }
}

#[cfg(unix)]
impl Write for Stream {
    fn write(&mut self, buffer: &[u8]) -> io::Result<usize> {
        self.0.write(buffer)
    }

    fn flush(&mut self) -> io::Result<()> {
        self.0.flush()
    }
}

#[cfg(windows)]
pub use windows::Stream;

#[cfg(windows)]
mod windows {
    use super::WRITE_TIMEOUT;
    use std::ffi::c_void;
    use std::fs::{File, OpenOptions};
    use std::io::{self, Read, Write};
    use std::os::windows::fs::OpenOptionsExt;
    use std::os::windows::io::{AsRawHandle, FromRawHandle, OwnedHandle};
    use std::ptr::{null, null_mut};
    use std::sync::Arc;

    type Handle = *mut c_void;

    const FILE_FLAG_OVERLAPPED: u32 = 0x4000_0000;
    const ERROR_IO_PENDING: i32 = 997;
    const WAIT_OBJECT_0: u32 = 0;
    const INFINITE: u32 = u32::MAX;

    #[repr(C)]
    struct Overlapped {
        internal: usize,
        internal_high: usize,
        offset: u64,
        event: Handle,
    }

    #[link(name = "kernel32")]
    extern "system" {
        fn CreateEventW(attributes: *const c_void, manual: i32, signaled: i32, name: *const u16) -> Handle;
        fn SetEvent(event: Handle) -> i32;
        fn ReadFile(file: Handle, buffer: *mut u8, size: u32, read: *mut u32, overlapped: *mut Overlapped) -> i32;
        fn WriteFile(file: Handle, buffer: *const u8, size: u32, written: *mut u32, overlapped: *mut Overlapped) -> i32;
        fn WaitForMultipleObjects(count: u32, handles: *const Handle, all: i32, milliseconds: u32) -> u32;
        fn CancelIoEx(file: Handle, overlapped: *const Overlapped) -> i32;
        fn GetOverlappedResult(file: Handle, overlapped: *const Overlapped, transferred: *mut u32, wait: i32) -> i32;
    }

    fn create_event() -> io::Result<OwnedHandle> {
        let event = unsafe { CreateEventW(null(), 1, 0, null()) };
        if event.is_null() {
            return Err(io::Error::last_os_error());
        }
        Ok(unsafe { OwnedHandle::from_raw_handle(event) })
    }

    pub struct Stream {
        file: Arc<File>,
        stop: Arc<OwnedHandle>,
        done: OwnedHandle,
    }

    impl Stream {
        pub fn connect(path: &str) -> Option<Stream> {
            let file = OpenOptions::new().read(true).write(true).custom_flags(FILE_FLAG_OVERLAPPED).open(path).ok()?;
            Some(Stream { file: Arc::new(file), stop: Arc::new(create_event().ok()?), done: create_event().ok()? })
        }

        pub fn probe(path: &str) -> bool {
            std::path::Path::new(path).exists()
        }

        pub fn try_clone(&self) -> io::Result<Stream> {
            Ok(Stream { file: self.file.clone(), stop: self.stop.clone(), done: create_event()? })
        }

        pub fn shutdown(&self) {
            unsafe { SetEvent(self.stop.as_raw_handle()) };
        }

        fn transfer(&self, timeout: u32, start: impl FnOnce(Handle, *mut Overlapped) -> i32) -> io::Result<usize> {
            let file = self.file.as_raw_handle();
            let mut overlapped = Overlapped { internal: 0, internal_high: 0, offset: 0, event: self.done.as_raw_handle() };
            let overlapped = &raw mut overlapped;
            if start(file, overlapped) == 0 {
                let error = io::Error::last_os_error();
                if error.raw_os_error() != Some(ERROR_IO_PENDING) {
                    return Err(error);
                }
                let events = [self.done.as_raw_handle(), self.stop.as_raw_handle()];
                if unsafe { WaitForMultipleObjects(2, events.as_ptr(), 0, timeout) } != WAIT_OBJECT_0 {
                    unsafe { CancelIoEx(file, overlapped) };
                }
            }
            let mut transferred = 0;
            if unsafe { GetOverlappedResult(file, overlapped, &mut transferred, 1) } == 0 {
                return Err(io::Error::last_os_error());
            }
            Ok(transferred as usize)
        }
    }

    impl Read for Stream {
        fn read(&mut self, buffer: &mut [u8]) -> io::Result<usize> {
            let size = buffer.len().min(u32::MAX as usize) as u32;
            self.transfer(INFINITE, |file, overlapped| unsafe { ReadFile(file, buffer.as_mut_ptr(), size, null_mut(), overlapped) })
        }
    }

    impl Write for Stream {
        fn write(&mut self, buffer: &[u8]) -> io::Result<usize> {
            let size = buffer.len().min(u32::MAX as usize) as u32;
            self.transfer(WRITE_TIMEOUT.as_millis() as u32, |file, overlapped| unsafe { WriteFile(file, buffer.as_ptr(), size, null_mut(), overlapped) })
        }

        fn flush(&mut self) -> io::Result<()> {
            Ok(())
        }
    }
}

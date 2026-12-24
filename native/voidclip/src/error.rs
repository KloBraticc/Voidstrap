use std::fmt::{self, Display};
use std::io::{self, ErrorKind};

#[repr(i32)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Code {
    Internal = 1,
    NotRunning = 2,
    Empty = 3,
    DiskFull = 4,
    Write = 5,
    BadFile = 6,
    NoCapture = 7,
    NoEncoder = 8,
    MissingMedia = 9,
    Busy = 10,
}

#[derive(Clone, Debug)]
pub struct Error {
    pub code: Code,
    pub detail: String,
}

pub type Result<T> = std::result::Result<T, Error>;

impl Error {
    pub fn new(code: Code, detail: impl Display) -> Self {
        Error { code, detail: detail.to_string() }
    }
}

impl Display for Error {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "{:?}: {}", self.code, self.detail)
    }
}

impl From<io::Error> for Error {
    fn from(error: io::Error) -> Self {
        let full = matches!(error.kind(), ErrorKind::StorageFull | ErrorKind::QuotaExceeded | ErrorKind::FileTooLarge);
        Error::new(if full { Code::DiskFull } else { Code::Write }, error)
    }
}

#[cfg(windows)]
impl From<windows::core::Error> for Error {
    fn from(error: windows::core::Error) -> Self {
        Error::new(Code::Internal, format!("{} (0x{:08X})", error.message(), error.code().0))
    }
}

pub trait Coded<T> {
    fn code(self, code: Code) -> Result<T>;
}

impl<T, E: Display> Coded<T> for std::result::Result<T, E> {
    fn code(self, code: Code) -> Result<T> {
        self.map_err(|error| Error::new(code, error))
    }
}

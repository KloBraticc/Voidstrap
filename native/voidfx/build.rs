use std::env;
use std::fs;
use std::path::PathBuf;

const SHADERS: &str = include_str!("src/shaders/list.txt");

fn main() {
    println!("cargo:rerun-if-changed=build.rs");
    println!("cargo:rerun-if-changed=src/shaders");
    let folder = PathBuf::from(env::var_os("OUT_DIR").expect("OUT_DIR is set by cargo"));
    let jobs: Vec<_> = SHADERS.lines().filter(|line| !line.trim().is_empty()).map(Job::read).collect();
    let next = std::sync::atomic::AtomicUsize::new(0);
    let workers = std::thread::available_parallelism().map_or(1, |count| count.get().div_ceil(2));
    std::thread::scope(|scope| {
        for _ in 0..workers {
            scope.spawn(|| {
                while let Some(job) = jobs.get(next.fetch_add(1, std::sync::atomic::Ordering::Relaxed)) {
                    let code = compiler::compile(job);
                    fs::write(folder.join(format!("{}.cso", job.name)), code).expect("the shader could not be stored");
                }
            });
        }
    });
}

struct Job {
    name: String,
    entry: String,
    profile: String,
    source: String,
}

impl Job {
    fn read(line: &str) -> Self {
        let mut words = line.split_whitespace();
        let mut word = || words.next().unwrap_or_else(|| panic!("incomplete shader line: {line}")).to_owned();
        let (name, entry, profile, files) = (word(), word(), word(), word());
        let defines = words.map(|define| format!("#define {}\n", define.replacen('=', " ", 1)));
        let sources = files.split('+').map(|file| fs::read_to_string(format!("src/shaders/{file}.hlsl")).unwrap_or_else(|error| panic!("{file}.hlsl: {error}")));
        let source = defines.chain(sources).collect();
        Self { name, entry, profile, source }
    }
}

#[cfg(not(windows))]
mod compiler {
    pub fn compile(job: &super::Job) -> Vec<u8> {
        let _ = (&job.entry, &job.profile, &job.source);
        Vec::new()
    }
}

#[cfg(windows)]
mod compiler {
    use std::ffi::{c_char, c_void, CString};
    use std::ptr::{null, null_mut};

    const OPTIMIZE: u32 = 1 << 15;
    const STRICT: u32 = 1 << 11;
    const STRIP_ALL: u32 = 7;

    #[repr(C)]
    struct Blob {
        table: *const Table,
    }

    #[repr(C)]
    struct Table {
        query: usize,
        add: usize,
        release: unsafe extern "system" fn(*mut Blob) -> u32,
        data: unsafe extern "system" fn(*mut Blob) -> *const u8,
        size: unsafe extern "system" fn(*mut Blob) -> usize,
    }

    type Compile = unsafe extern "system" fn(*const c_void, usize, *const c_char, *const c_void, *mut c_void, *const c_char, *const c_char, u32, u32, *mut *mut Blob, *mut *mut Blob) -> i32;
    type Strip = unsafe extern "system" fn(*const c_void, usize, u32, *mut *mut Blob) -> i32;

    #[link(name = "kernel32")]
    extern "system" {
        fn LoadLibraryA(name: *const c_char) -> *mut c_void;
        fn GetProcAddress(library: *mut c_void, name: *const c_char) -> *const c_void;
    }

    unsafe fn take(blob: *mut Blob) -> Vec<u8> {
        if blob.is_null() {
            return Vec::new();
        }
        let table = &*(*blob).table;
        let bytes = std::slice::from_raw_parts((table.data)(blob), (table.size)(blob)).to_vec();
        (table.release)(blob);
        bytes
    }

    pub fn compile(job: &super::Job) -> Vec<u8> {
        unsafe {
            let library = LoadLibraryA(c"d3dcompiler_47.dll".as_ptr());
            assert!(!library.is_null(), "d3dcompiler_47.dll is missing");
            let compile: Compile = std::mem::transmute(GetProcAddress(library, c"D3DCompile".as_ptr()));
            let strip: Strip = std::mem::transmute(GetProcAddress(library, c"D3DStripShader".as_ptr()));
            let [name, entry, profile] = [&job.name, &job.entry, &job.profile].map(|text| CString::new(text.as_str()).expect("names have no zero"));
            let (mut code, mut notes) = (null_mut(), null_mut());
            let source = job.source.as_bytes();
            let result = compile(source.as_ptr() as _, source.len(), name.as_ptr(), null(), null_mut(), entry.as_ptr(), profile.as_ptr(), OPTIMIZE | STRICT, 0, &mut code, &mut notes);
            let (code, notes) = (take(code), take(notes));
            assert!(result >= 0, "{}: {}", job.name, String::from_utf8_lossy(&notes));
            let mut stripped = null_mut();
            let result = strip(code.as_ptr() as _, code.len(), STRIP_ALL, &mut stripped);
            assert!(result >= 0, "{} could not be stripped", job.name);
            take(stripped)
        }
    }
}

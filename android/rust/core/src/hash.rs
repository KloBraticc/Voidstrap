use std::io::Read;
use std::path::Path;

pub trait Digest {
    fn update(&mut self, data: &[u8]);
    fn finish(self) -> Vec<u8>;
}

#[derive(Default)]
pub struct Sha1(sha1::Sha1);

impl Sha1 {
    pub fn new() -> Sha1 {
        Sha1::default()
    }
}

impl Digest for Sha1 {
    fn update(&mut self, data: &[u8]) {
        sha1::Digest::update(&mut self.0, data);
    }

    fn finish(self) -> Vec<u8> {
        sha1::Digest::finalize(self.0).to_vec()
    }
}

#[derive(Default)]
pub struct Md5(md5::Md5);

impl Md5 {
    pub fn new() -> Md5 {
        Md5::default()
    }
}

impl Digest for Md5 {
    fn update(&mut self, data: &[u8]) {
        md5::Digest::update(&mut self.0, data);
    }

    fn finish(self) -> Vec<u8> {
        md5::Digest::finalize(self.0).to_vec()
    }
}

pub fn file<D: Digest>(mut d: D, path: &Path, prefix: &[u8]) -> Option<Vec<u8>> {
    let mut f = std::fs::File::open(path).ok()?;
    d.update(prefix);
    let mut buf = vec![0u8; 65536];
    loop {
        match f.read(&mut buf) {
            Ok(0) => return Some(d.finish()),
            Ok(n) => d.update(&buf[..n]),
            Err(_) => return None,
        }
    }
}

pub fn hex(b: &[u8]) -> String {
    b.iter().map(|x| format!("{x:02x}")).collect()
}

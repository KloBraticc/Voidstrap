use crate::Outcome;
use std::fs::Metadata;
use std::io;
use std::path::Path;

pub fn supports(_: &Path) -> bool {
    false
}

pub fn prepare_folder(_: &Path) {}

pub fn is_link(_: &Metadata) -> bool {
    false
}

pub fn is_managed(_: &Metadata) -> bool {
    false
}

pub fn compress(_: &Path, _: u64) -> io::Result<Outcome> {
    Ok(Outcome::Unsupported)
}

pub fn lower_priority() {}

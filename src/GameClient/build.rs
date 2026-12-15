use std::path::PathBuf;

const SOURCES: &[&str] = &[
    "src/platform.c",
    "src/place.c",
    "src/rbxl.c",
    "src/mesh.c",
    "src/raster.c",
    "src/scene.c",
    "src/character.c",
    "src/image.c",
    "src/lcompile.c",
    "src/lvm.c",
    "src/llib.c",
    "third_party/zstd/zstddeclib.c",
];

fn main() {
    let manifest = PathBuf::from(std::env::var("CARGO_MANIFEST_DIR").unwrap());
    let root = manifest.join("..").join("..").join("external").join("VoidRender");
    let mut build = cc::Build::new();
    build
        .std("c11")
        .include(root.join("include"))
        .include(root.join("src"))
        .define("VR_BUILD_DLL", None)
        .opt_level(2)
        .warnings(false);
    for source in SOURCES {
        let path = root.join(source);
        println!("cargo:rerun-if-changed={}", path.display());
        build.file(path);
    }
    let target_os = std::env::var("CARGO_CFG_TARGET_OS").unwrap_or_default();
    let env = std::env::var("CARGO_CFG_TARGET_ENV").unwrap_or_default();
    if env == "msvc" {
        build.flag("/utf-8");
    } else {
        build.flag("-fvisibility=hidden");
    }
    build.compile("voidrender");
    if target_os != "windows" {
        println!("cargo:rustc-link-lib=m");
        println!("cargo:rustc-link-lib=pthread");
    }
    println!("cargo:rerun-if-changed=build.rs");
}

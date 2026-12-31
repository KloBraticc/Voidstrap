mod pack;
#[path = "src/unpack.rs"]
mod unpack;

use std::env;
use std::fs;
use std::path::{Path, PathBuf};
use std::process::Command;

fn main() {
    println!("cargo:rerun-if-env-changed=VOIDSTRAP_LAUNCHER_PAYLOAD");
    println!("cargo:rerun-if-env-changed=VOIDSTRAP_VERSION");
    println!("cargo:rerun-if-env-changed=VOIDSTRAP_DOTNET_MAJOR");
    println!("cargo:rerun-if-env-changed=VOIDSTRAP_RC");
    println!("cargo:rerun-if-changed=voidstrap.manifest");

    let features = env::var("CARGO_CFG_TARGET_FEATURE").unwrap_or_default();
    assert!(
        features.split(',').any(|feature| feature == "crt-static"),
        "the launcher must not depend on VCRUNTIME140.dll, run cargo inside native/voidlauncher so native/.cargo/config.toml applies"
    );

    let manifest_dir = PathBuf::from(env::var("CARGO_MANIFEST_DIR").unwrap());
    let out_dir = PathBuf::from(env::var("OUT_DIR").unwrap());
    let payload = PathBuf::from(env::var("VOIDSTRAP_LAUNCHER_PAYLOAD").expect("VOIDSTRAP_LAUNCHER_PAYLOAD must point at the published Voidstrap.exe"));
    let version = env::var("VOIDSTRAP_VERSION").unwrap_or_else(|_| "0.0.0.0".into());
    let major = env::var("VOIDSTRAP_DOTNET_MAJOR").unwrap_or_else(|_| "10".into());

    println!("cargo:rustc-env=VOIDSTRAP_DOTNET_MAJOR={}", major);
    let icon = manifest_dir.join("..").join("..").join("src").join("Voidstrap.App").join("favicon (1).ico");
    let resources = compress(&payload, &icon, &out_dir, &version);

    let manifest = manifest_dir.join("voidstrap.manifest");
    let mut parts: Vec<String> = version.split('.').map(|part| part.parse::<u16>().unwrap_or(0).to_string()).collect();
    parts.resize(4, "0".into());
    let numeric = parts.join(",");

    let script = format!(
        "1 ICON \"{icon}\"\n\
1 24 \"{manifest}\"\n\
{resources}\
1 VERSIONINFO\n\
FILEVERSION {numeric}\n\
PRODUCTVERSION {numeric}\n\
FILEFLAGSMASK 0x3fL\n\
FILEFLAGS 0x0L\n\
FILEOS 0x40004L\n\
FILETYPE 0x1L\n\
FILESUBTYPE 0x0L\n\
BEGIN\n\
  BLOCK \"StringFileInfo\"\n\
  BEGIN\n\
    BLOCK \"040904b0\"\n\
    BEGIN\n\
      VALUE \"CompanyName\", \"Voidstrap\"\n\
      VALUE \"FileDescription\", \"Voidstrap\"\n\
      VALUE \"FileVersion\", \"{version}\"\n\
      VALUE \"InternalName\", \"Voidstrap\"\n\
      VALUE \"OriginalFilename\", \"Voidstrap.exe\"\n\
      VALUE \"ProductName\", \"Voidstrap\"\n\
      VALUE \"ProductVersion\", \"{version}\"\n\
    END\n\
  END\n\
  BLOCK \"VarFileInfo\"\n\
  BEGIN\n\
    VALUE \"Translation\", 0x409, 1200\n\
  END\n\
END\n",
        icon = rc_path(&icon),
        manifest = rc_path(&manifest),
    );

    let rc_file = out_dir.join("voidlauncher.rc");
    let res_file = out_dir.join("voidlauncher.res");
    fs::write(&rc_file, script).unwrap();
    let status = Command::new(find_rc())
        .arg("/nologo")
        .arg("/fo")
        .arg(&res_file)
        .arg(&rc_file)
        .status()
        .expect("rc.exe could not be started, install the Windows SDK or set VOIDSTRAP_RC");
    assert!(status.success(), "rc.exe failed to compile the launcher resources");
    println!("cargo:rustc-link-arg-bins={}", res_file.display());
}

fn compress(path: &Path, icon: &Path, out: &Path, version: &str) -> String {
    println!("cargo:rerun-if-changed={}", path.display());
    println!("cargo:rerun-if-changed={}", icon.display());
    let payload = fs::read(path).expect("the launcher payload could not be read");
    let known = icon_pictures(&fs::read(icon).expect("the launcher icon could not be read"));
    let packed = pack::pack(&payload, &known);
    assert!(
        unpack::unpack(&packed, payload.len(), &known).is_some_and(|unpacked| unpacked == payload),
        "the packed payload does not unpack to the same file"
    );
    println!("cargo:rustc-env=VOIDSTRAP_PAYLOAD_DIR={version}-{:016x}", unpack::fnv1a(packed.iter().chain(&known)));
    println!("cargo:rustc-env=VOIDSTRAP_PAYLOAD_LEN={}", payload.len());
    let compressed = out.join("payload.compressed");
    fs::write(&compressed, packed).expect("could not write compressed payload");
    format!("101 RCDATA \"{}\"\n", rc_path(&compressed))
}

fn icon_pictures(icon: &[u8]) -> Vec<u8> {
    let number = |at: usize| u32::from_le_bytes(icon[at..at + 4].try_into().unwrap()) as usize;
    let count = u16::from_le_bytes([icon[4], icon[5]]) as usize;
    (0..count)
        .map(|index| 6 + index * 16)
        .flat_map(|entry| &icon[number(entry + 12)..number(entry + 12) + number(entry + 8)])
        .copied()
        .collect()
}

fn rc_path(path: &Path) -> String {
    fs::canonicalize(path)
        .unwrap_or_else(|_| path.to_path_buf())
        .display()
        .to_string()
        .trim_start_matches(r"\\?\")
        .replace('\\', "\\\\")
}

fn find_rc() -> PathBuf {
    if let Ok(rc) = env::var("VOIDSTRAP_RC") {
        return PathBuf::from(rc);
    }
    let program_files = env::var("ProgramFiles(x86)").unwrap_or_else(|_| r"C:\Program Files (x86)".into());
    let bin = Path::new(&program_files).join("Windows Kits").join("10").join("bin");
    let mut kits: Vec<PathBuf> = fs::read_dir(&bin)
        .map(|entries| entries.filter_map(|entry| entry.ok().map(|entry| entry.path())).collect())
        .unwrap_or_default();
    kits.sort();
    kits.into_iter()
        .rev()
        .map(|kit| kit.join("x64").join("rc.exe"))
        .find(|rc| rc.exists())
        .unwrap_or_else(|| PathBuf::from("rc.exe"))
}

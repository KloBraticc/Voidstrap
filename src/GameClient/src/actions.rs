use crate::bridge;
use serde_json::Value;
use std::path::Path;
use std::process::Command;

fn voidstrap() -> Option<Command> {
    let path = &bridge::get().voidstrap_path;
    if path.is_empty() || !Path::new(path).exists() {
        log(&format!("Voidstrap was not found at {path}"));
        return None;
    }
    let mut command = Command::new(path);
    if let Some(parent) = Path::new(path).parent() {
        command.current_dir(parent);
    }
    Some(command)
}

pub fn log(message: &str) {
    let path = bridge::directory().join("GameClient.log");
    let line = format!("{} {}\n", unix_seconds(), message);
    if let Ok(mut file) = std::fs::OpenOptions::new().create(true).append(true).open(path) {
        use std::io::Write;
        let _ = file.write_all(line.as_bytes());
    }
}

fn unix_seconds() -> u64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|duration| duration.as_secs())
        .unwrap_or(0)
}

pub fn launch_place(place_id: i64, job_id: Option<&str>) -> bool {
    if place_id <= 0 {
        return false;
    }
    let mut url = format!("roblox://experiences/start?placeId={place_id}");
    if let Some(job) = job_id.filter(|job| is_guid(job)) {
        url.push_str("&gameInstanceId=");
        url.push_str(job);
    }
    let Some(mut command) = voidstrap() else {
        return false;
    };
    match command.arg("-player").arg(&url).spawn() {
        Ok(_) => {
            log(&format!("Launching place {place_id}"));
            true
        }
        Err(error) => {
            log(&format!("Launching place {place_id} failed: {error}"));
            false
        }
    }
}

fn is_guid(value: &str) -> bool {
    value.len() == 36 && value.chars().all(|character| character.is_ascii_hexdigit() || character == '-')
}

pub fn open_menu() -> bool {
    let Some(mut command) = voidstrap() else {
        return false;
    };
    match command.arg("-menu").spawn() {
        Ok(_) => true,
        Err(error) => {
            log(&format!("Opening the menu failed: {error}"));
            false
        }
    }
}

pub fn set_setting(name: &str, value: Value) -> bool {
    let path = &bridge::get().settings_path;
    if path.is_empty() {
        return false;
    }
    match crate::settings_io::set_value(Path::new(path), name, value) {
        Ok(()) => true,
        Err(error) => {
            log(&format!("Saving the setting {name} failed: {error}"));
            false
        }
    }
}

pub fn native_mode_value() -> Value {
    bridge::get()
        .settings
        .iter()
        .find(|entry| entry.name == "LauncherUiMode")
        .and_then(|entry| entry.options.first())
        .map(|option| option.value.clone())
        .unwrap_or(Value::from(0))
}

pub fn switch_to_native() -> bool {
    if !set_setting("LauncherUiMode", native_mode_value()) {
        return false;
    }
    open_menu()
}

pub fn switch_account(user_id: i64) -> bool {
    let Some(mut command) = voidstrap() else {
        return false;
    };
    match command.arg("-switchaccount").arg(user_id.to_string()).arg("-menu").spawn() {
        Ok(_) => true,
        Err(error) => {
            log(&format!("Switching the account failed: {error}"));
            false
        }
    }
}

pub fn open_view(view: &str) -> bool {
    let Some(mut command) = voidstrap() else {
        return false;
    };
    match command.arg("-menu").arg(view).spawn() {
        Ok(_) => true,
        Err(error) => {
            log(&format!("Opening the {view} view failed: {error}"));
            false
        }
    }
}

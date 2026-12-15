use serde::{Deserialize, Serialize};
use std::sync::Mutex;

#[derive(Serialize, Deserialize, Clone, PartialEq)]
#[serde(rename_all = "camelCase", default)]
pub struct ClientState {
    pub onboarding_completed: bool,
    pub onboarding_step: usize,
    pub tour_completed: bool,
    pub native_hint_dismissed: bool,
    pub fullscreen: bool,
    pub window_width: f64,
    pub window_height: f64,
    pub selected_place_id: i64,
    pub servers_mode: bool,
    pub light_theme: bool,
}

impl Default for ClientState {
    fn default() -> Self {
        Self {
            onboarding_completed: false,
            onboarding_step: 0,
            tour_completed: false,
            native_hint_dismissed: false,
            fullscreen: true,
            window_width: 1280.0,
            window_height: 760.0,
            selected_place_id: 0,
            servers_mode: false,
            light_theme: false,
        }
    }
}

static STATE: Mutex<Option<ClientState>> = Mutex::new(None);

fn path() -> std::path::PathBuf {
    crate::bridge::directory().join("GameClientState.json")
}

pub fn load() -> ClientState {
    let state = std::fs::read_to_string(path())
        .ok()
        .and_then(|text| serde_json::from_str::<ClientState>(&text).ok())
        .unwrap_or_default();
    *STATE.lock().unwrap() = Some(state.clone());
    state
}

pub fn get() -> ClientState {
    STATE.lock().unwrap().clone().unwrap_or_default()
}

pub fn update(change: impl FnOnce(&mut ClientState)) {
    let mut guard = STATE.lock().unwrap();
    let mut state = guard.clone().unwrap_or_default();
    let before = state.clone();
    change(&mut state);
    if state == before {
        return;
    }
    *guard = Some(state.clone());
    drop(guard);
    if let Ok(text) = serde_json::to_string_pretty(&state) {
        let _ = crate::settings_io::write_atomic(&path(), text.as_bytes());
    }
}

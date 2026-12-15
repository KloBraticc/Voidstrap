use serde::Deserialize;
use serde_json::Value;
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::{Mutex, OnceLock};

#[derive(Deserialize, Default, Clone)]
#[serde(rename_all = "camelCase", default)]
pub struct Bridge {
    pub version: u32,
    pub language: String,
    pub group_separator: String,
    pub right_to_left: bool,
    pub strings: HashMap<String, String>,
    pub place_path: String,
    pub avatar: Option<AvatarFiles>,
    pub user: Option<UserInfo>,
    pub recent_games: Vec<RecentGame>,
    pub accounts: Vec<AccountEntry>,
    pub settings: Vec<SettingEntry>,
    pub languages: Vec<LanguageOption>,
    pub locales: HashMap<String, LocaleData>,
    pub settings_path: String,
    pub voidstrap_path: String,
}

#[derive(Deserialize, Default, Clone, PartialEq)]
#[serde(rename_all = "camelCase", default)]
pub struct AvatarFiles {
    pub obj_path: String,
    pub mtl_path: String,
    pub texture_path: String,
}

#[derive(Deserialize, Default, Clone, PartialEq)]
#[serde(rename_all = "camelCase", default)]
pub struct UserInfo {
    pub id: i64,
    pub name: String,
    pub display_name: String,
    pub headshot_url: String,
    pub premium: bool,
}

#[derive(Deserialize, Default, Clone, PartialEq)]
#[serde(rename_all = "camelCase", default)]
pub struct AccountEntry {
    pub id: i64,
    pub name: String,
    pub display_name: String,
    pub headshot_url: String,
    pub current: bool,
}

#[derive(Deserialize, Default, Clone, PartialEq)]
#[serde(rename_all = "camelCase", default)]
pub struct RecentGame {
    pub place_id: i64,
    pub universe_id: i64,
    pub job_id: String,
    pub name: String,
    pub icon_url: String,
    pub playing: Option<i64>,
}

#[derive(Deserialize, Default, Clone, PartialEq)]
#[serde(rename_all = "camelCase", default)]
pub struct SettingOption {
    pub value: Value,
    pub label: String,
}

#[derive(Deserialize, Default, Clone, PartialEq)]
#[serde(rename_all = "camelCase", default)]
pub struct SettingEntry {
    pub name: String,
    #[serde(rename = "type")]
    pub kind: String,
    pub value: Value,
    pub options: Vec<SettingOption>,
    pub title: String,
    pub description: String,
    pub localized: bool,
    pub group: String,
    pub group_title: String,
    pub group_description: String,
}

#[derive(Deserialize, Default, Clone, PartialEq)]
#[serde(rename_all = "camelCase", default)]
pub struct LanguageOption {
    pub code: String,
    pub name: String,
}

#[derive(Deserialize, Default, Clone, PartialEq)]
#[serde(rename_all = "camelCase", default)]
pub struct LocaleData {
    pub group_separator: String,
    pub right_to_left: bool,
    pub strings: HashMap<String, String>,
    pub settings: HashMap<String, SettingText>,
}

#[derive(Deserialize, Default, Clone, PartialEq)]
#[serde(rename_all = "camelCase", default)]
pub struct SettingText {
    pub title: String,
    pub description: String,
    pub group: String,
    pub group_title: String,
    pub group_description: String,
    pub options: Vec<String>,
}

static BRIDGE: OnceLock<Bridge> = OnceLock::new();
static LANGUAGE: Mutex<String> = Mutex::new(String::new());

pub fn language() -> String {
    let current = LANGUAGE.lock().unwrap().clone();
    if current.is_empty() { get().language.clone() } else { current }
}

pub fn set_language(code: &str) {
    *LANGUAGE.lock().unwrap() = code.to_string();
}

fn locale() -> Option<&'static LocaleData> {
    let bridge = get();
    let code = language();
    bridge.locales.get(&code).or_else(|| bridge.locales.iter().find(|(key, _)| key.eq_ignore_ascii_case(&code)).map(|(_, value)| value))
}

pub fn setting_text(name: &str) -> Option<&'static SettingText> {
    locale().and_then(|locale| locale.settings.get(name))
}

pub fn option_label(entry: &SettingEntry, index: usize) -> String {
    setting_text(&entry.name)
        .and_then(|text| text.options.get(index))
        .filter(|label| !label.is_empty())
        .cloned()
        .or_else(|| entry.options.get(index).map(|option| option.label.clone()))
        .unwrap_or_default()
}

impl SettingEntry {
    pub fn localized_title(&self) -> String {
        let text = setting_text(&self.name).map(|text| text.title.clone()).filter(|title| !title.is_empty());
        let title = text.unwrap_or_else(|| self.title.clone());
        if title.is_empty() { self.name.clone() } else { title }
    }

    pub fn localized_description(&self) -> String {
        setting_text(&self.name).map(|text| text.description.clone()).filter(|value| !value.is_empty()).unwrap_or_else(|| self.description.clone())
    }

    pub fn localized_group(&self) -> (String, String) {
        match setting_text(&self.name).filter(|text| !text.group.is_empty()) {
            Some(text) => (text.group_title.clone(), text.group_description.clone()),
            None => (self.group_title.clone(), self.group_description.clone()),
        }
    }
}
static BRIDGE_PATH: OnceLock<PathBuf> = OnceLock::new();

pub fn load(path: &Path) -> Result<(), String> {
    let text = std::fs::read_to_string(path).map_err(|error| error.to_string())?;
    let text = text.trim_start_matches('\u{feff}');
    let bridge: Bridge = serde_json::from_str(text).map_err(|error| error.to_string())?;
    let _ = BRIDGE_PATH.set(path.to_path_buf());
    let _ = BRIDGE.set(bridge);
    Ok(())
}

pub fn get() -> &'static Bridge {
    BRIDGE.get_or_init(Bridge::default)
}

pub fn directory() -> PathBuf {
    BRIDGE_PATH
        .get()
        .and_then(|path| path.parent().map(Path::to_path_buf))
        .unwrap_or_else(|| std::env::temp_dir())
}

pub fn t(key: &str) -> String {
    locale()
        .and_then(|locale| locale.strings.get(key))
        .filter(|value| !value.is_empty())
        .or_else(|| get().strings.get(key).filter(|value| !value.is_empty()))
        .cloned()
        .unwrap_or_default()
}

pub fn tf(key: &str, args: &[&str]) -> String {
    let mut text = t(key);
    for (index, arg) in args.iter().enumerate() {
        text = text.replace(&format!("{{{index}}}"), arg);
    }
    text
}

pub fn format_count(value: i64) -> String {
    let separator = locale().map(|locale| locale.group_separator.clone()).unwrap_or_else(|| get().group_separator.clone());
    let digits = value.unsigned_abs().to_string();
    let mut out = String::new();
    for (index, character) in digits.chars().enumerate() {
        if index > 0 && (digits.len() - index) % 3 == 0 {
            out.push_str(&separator);
        }
        out.push(character);
    }
    if value < 0 {
        out.insert(0, '-');
    }
    out
}

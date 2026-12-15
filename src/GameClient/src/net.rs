use std::sync::OnceLock;
use std::time::Duration;

fn client() -> Option<&'static reqwest::blocking::Client> {
    static CLIENT: OnceLock<Option<reqwest::blocking::Client>> = OnceLock::new();
    CLIENT
        .get_or_init(|| reqwest::blocking::Client::builder().timeout(Duration::from_secs(10)).user_agent("Voidstrap").build().ok())
        .as_ref()
}

pub fn live_players(universe_id: i64) -> Option<i64> {
    let url = format!("https://games.roblox.com/v1/games?universeIds={universe_id}");
    let response = client()?.get(url).send().ok()?;
    if !response.status().is_success() {
        return None;
    }
    let value: serde_json::Value = response.json().ok()?;
    value.get("data")?.as_array()?.first()?.get("playing")?.as_i64()
}

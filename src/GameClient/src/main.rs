#![cfg_attr(all(not(debug_assertions), target_os = "windows"), windows_subsystem = "windows")]

mod actions;
mod bridge;
mod client_state;
mod icons;
mod net;
mod render;
mod settings_io;
mod theme;
mod ui;

use freya::prelude::*;
use freya::winit::window::Fullscreen;
use std::path::PathBuf;

fn bridge_path() -> Option<PathBuf> {
    let mut args = std::env::args().skip(1);
    while let Some(arg) = args.next() {
        if arg == "--bridge" {
            return args.next().map(PathBuf::from);
        }
    }
    None
}

fn main() {
    let Some(path) = bridge_path() else {
        eprintln!("VoidstrapClient --bridge <GameClientBridge.json>");
        std::process::exit(2);
    };
    if let Err(error) = bridge::load(&path) {
        eprintln!("{error}");
        std::process::exit(1);
    }
    let state = client_state::load();
    theme::set_light(state.light_theme);
    let fullscreen = true;
    client_state::update(|state| state.fullscreen = fullscreen);
    let (width, height) = (state.window_width.max(960.), state.window_height.max(600.));
    let window = WindowConfig::new_app(ui::ClientApp)
        .with_title("Voidstrap")
        .with_app_id("voidstrap-client")
        .with_icon(LaunchConfig::window_icon(icons::LOGO_PNG))
        .with_size(width, height)
        .with_min_size(960., 600.)
        .with_decorations(false)
        .with_transparency(false)
        .with_background(Color::from_rgb(0x11, 0x17, 0x1C))
        .with_window_attributes(move |attributes, _| attributes.with_fullscreen(if fullscreen { Some(Fullscreen::Borderless(None)) } else { None }));
    let config = LaunchConfig::new()
        .with_window(window)
        .with_font("Poppins", &include_bytes!("../assets/fonts/Poppins-Regular.ttf")[..])
        .with_font("Poppins", &include_bytes!("../assets/fonts/Poppins-Medium.ttf")[..])
        .with_font("Poppins", &include_bytes!("../assets/fonts/Poppins-SemiBold.ttf")[..])
        .with_font("Poppins", &include_bytes!("../assets/fonts/Poppins-Bold.ttf")[..])
        .with_default_font("Poppins");
    launch(config);
}

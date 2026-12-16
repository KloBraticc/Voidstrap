pub mod cards;
pub mod navbar;
pub mod onboarding;
pub mod pages;
pub mod scene;
pub mod settings_tab;
pub mod tour;
pub mod widgets;

use crate::bridge::{self, t};
use crate::client_state;
use crate::render::{PointerKind, Renderer};
use crate::theme;
use freya::prelude::*;
use freya::winit::window::{Fullscreen, ResizeDirection};
use serde_json::Value;
use std::collections::HashMap;
use std::rc::Rc;

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Tab {
    Play,
    Library,
    Settings,
}

impl Tab {
    pub const ALL: [Tab; 3] = [Tab::Play, Tab::Library, Tab::Settings];

    pub fn label(self) -> String {
        t(match self {
            Tab::Play => "GameClient.Tab.Play",
            Tab::Library => "GameClient.Tab.Library",
            Tab::Settings => "GameClient.Tab.Settings",
        })
    }
}

#[derive(Clone, Copy, PartialEq, Eq)]
pub enum SceneCursor {
    Default,
    Grab,
    Grabbing,
}

#[derive(Clone)]
pub struct Ctx {
    pub tab: State<Tab>,
    pub fullscreen: State<bool>,
    pub reduced_motion: State<bool>,
    pub light: State<bool>,
    pub solid: State<bool>,
    pub scale: State<f32>,
    pub onboarding: State<bool>,
    pub tour: State<Option<usize>>,
    pub hint: State<bool>,
    pub servers_mode: State<bool>,
    pub selected: State<i64>,
    pub settings: State<HashMap<String, Value>>,
    pub cursor: State<SceneCursor>,
    pub account_menu: State<bool>,
    pub language: State<String>,
    pub maximized: State<bool>,
    pub renderer: Option<Rc<Renderer>>,
}

impl Ctx {
    pub fn set_setting(&self, name: &str, value: Value) {
        if crate::actions::set_setting(name, value.clone()) {
            let mut settings = self.settings;
            settings.write().insert(name.to_string(), value);
        }
    }
}

pub fn option_value(name: &str, index: usize) -> Option<Value> {
    bridge::get().settings.iter().find(|entry| entry.name == name).and_then(|entry| entry.options.get(index)).map(|option| option.value.clone())
}

static FULLSCREEN_APPLIED: std::sync::atomic::AtomicBool = std::sync::atomic::AtomicBool::new(false);

pub fn set_fullscreen(fullscreen: bool) {
    Platform::get().with_window(Platform::window_id(), move |window| {
        window.set_resizable(!fullscreen);
        let monitor = window.current_monitor().or_else(|| window.primary_monitor());
        window.set_fullscreen(if fullscreen { Some(Fullscreen::Borderless(monitor.clone())) } else { None });
        if fullscreen {
            if let Some(monitor) = monitor {
                window.set_outer_position(monitor.position());
                let _ = window.request_inner_size(monitor.size());
            }
        }
        #[cfg(target_os = "windows")]
        {
            use freya::winit::platform::windows::{CornerPreference, WindowExtWindows};
            window.set_undecorated_shadow(!fullscreen);
            window.set_corner_preference(if fullscreen { CornerPreference::DoNotRound } else { CornerPreference::Round });
            use freya::winit::raw_window_handle::{HasWindowHandle, RawWindowHandle};
            if let Ok(handle) = window.window_handle() {
                if let RawWindowHandle::Win32(handle) = handle.as_raw() {
                    crate::win_fullscreen::apply(handle.hwnd.get(), fullscreen);
                    FULLSCREEN_APPLIED.store(true, std::sync::atomic::Ordering::Relaxed);
                }
            }
        }
        #[cfg(not(target_os = "windows"))]
        FULLSCREEN_APPLIED.store(true, std::sync::atomic::Ordering::Relaxed);
        window.focus_window();
    });
    client_state::update(|state| state.fullscreen = fullscreen);
}

pub fn quit() {
    Platform::get().exit();
}

fn edge(position: Position, width: Size, height: Size, cursor: CursorIcon, direction: ResizeDirection) -> Rect {
    rect()
        .position(position)
        .width(width)
        .height(height)
        .layer(Layer::Overlay)
        .cursor(cursor)
        .on_pointer_down(move |event: Event<PointerEventData>| {
            event.stop_propagation();
            Platform::get().with_window(Platform::window_id(), move |window| {
                let _ = window.drag_resize_window(direction);
            });
        })
}

#[derive(PartialEq)]
struct ResizeEdges;

impl Component for ResizeEdges {
    fn render(&self) -> impl IntoElement {
        const EDGE: f32 = 5.;
        const CORNER: f32 = 12.;
        rect()
            .position(Position::new_absolute().top(0.).left(0.))
            .width(Size::fill())
            .height(Size::fill())
            .layer(Layer::Overlay)
            .child(edge(Position::new_absolute().top(0.).left(CORNER).right(CORNER), Size::fill(), Size::px(EDGE), CursorIcon::NResize, ResizeDirection::North))
            .child(edge(Position::new_absolute().bottom(0.).left(CORNER).right(CORNER), Size::fill(), Size::px(EDGE), CursorIcon::SResize, ResizeDirection::South))
            .child(edge(Position::new_absolute().top(CORNER).left(0.).bottom(CORNER), Size::px(EDGE), Size::fill(), CursorIcon::WResize, ResizeDirection::West))
            .child(edge(Position::new_absolute().top(CORNER).right(0.).bottom(CORNER), Size::px(EDGE), Size::fill(), CursorIcon::EResize, ResizeDirection::East))
            .child(edge(Position::new_absolute().top(0.).left(0.), Size::px(CORNER), Size::px(CORNER), CursorIcon::NwResize, ResizeDirection::NorthWest))
            .child(edge(Position::new_absolute().top(0.).right(0.), Size::px(CORNER), Size::px(CORNER), CursorIcon::NeResize, ResizeDirection::NorthEast))
            .child(edge(Position::new_absolute().bottom(0.).left(0.), Size::px(CORNER), Size::px(CORNER), CursorIcon::SwResize, ResizeDirection::SouthWest))
            .child(edge(Position::new_absolute().bottom(0.).right(0.), Size::px(CORNER), Size::px(CORNER), CursorIcon::SeResize, ResizeDirection::SouthEast))
    }
}

pub struct ClientApp;

impl App for ClientApp {
    fn render(&self) -> impl IntoElement {
        let saved = client_state::get();
        let ctx = use_provide_context(|| {
            let bridge = bridge::get();
            let settings: HashMap<String, Value> = bridge.settings.iter().map(|entry| (entry.name.clone(), entry.value.clone())).collect();
            let reduced = settings.get("GameClientReducedMotion").and_then(Value::as_bool).unwrap_or(false);
            let solid = settings.get("GameClientCardStyle").is_some_and(|value| Some(value) == option_value("GameClientCardStyle", 1).as_ref());
            let scale = settings.get("GameClientScale").and_then(Value::as_f64).unwrap_or(1.0) as f32;
            let renderer = if bridge.place_path.is_empty() {
                None
            } else {
                let avatar = bridge.avatar.as_ref().filter(|avatar| !avatar.obj_path.is_empty()).map(|avatar| (avatar.obj_path.clone(), if avatar.mtl_path.is_empty() { avatar.texture_path.clone() } else { avatar.mtl_path.clone() }));
                Some(Rc::new(Renderer::start(bridge.place_path.clone(), avatar)))
            };
            Ctx {
                tab: State::create(Tab::Play),
                fullscreen: State::create(saved.fullscreen),
                reduced_motion: State::create(reduced),
                light: State::create(saved.light_theme),
                solid: State::create(solid),
                scale: State::create(scale.clamp(0.8, 1.25)),
                onboarding: State::create(!saved.onboarding_completed),
                tour: State::create(if saved.onboarding_completed && !saved.tour_completed { Some(0) } else { None }),
                hint: State::create(saved.onboarding_completed && saved.tour_completed && !saved.native_hint_dismissed),
                servers_mode: State::create(saved.servers_mode),
                selected: State::create(saved.selected_place_id),
                settings: State::create(settings),
                cursor: State::create(SceneCursor::Default),
                account_menu: State::create(false),
                language: State::create(bridge::language()),
                maximized: State::create(false),
                renderer,
            }
        });
        let language = ctx.language.read().clone();
        let light = *ctx.light.read();
        let solid = *ctx.solid.read();
        theme::set_light(light);
        theme::set_solid(solid);
        let scale = *ctx.scale.read();
        use_side_effect_with_deps(&scale.to_bits(), move |bits| {
            Platform::get().current_window().set_custom_scale_factor(f32::from_bits(*bits) as f64);
        });
        let tab = *ctx.tab.read();
        let onboarding = *ctx.onboarding.read();
        let tour = *ctx.tour.read();
        let hint = *ctx.hint.read();
        let cursor = *ctx.cursor.read();
        let scene_input = tab == Tab::Play && !onboarding;
        let renderer_down = ctx.renderer.clone();
        let renderer_move = ctx.renderer.clone();
        let renderer_up = ctx.renderer.clone();
        let scale_factor = *Platform::get().current_window().scale_factor.read() as f32;
        let root_size = *Platform::get().current_window().root_size.read();
        let mut maximized = ctx.maximized;
        let fullscreen_sync = ctx.fullscreen;
        use_side_effect_with_deps(&(root_size.width.to_bits(), root_size.height.to_bits()), move |_| {
            if *fullscreen_sync.peek() && !FULLSCREEN_APPLIED.load(std::sync::atomic::Ordering::Relaxed) {
                set_fullscreen(true);
            }
            Platform::get().with_window(Platform::window_id(), move |window| {
                let value = window.is_maximized();
                if *maximized.peek() != value {
                    maximized.set(value);
                }
            });
        });
        let fullscreen = *ctx.fullscreen.read();
        let resizable = !fullscreen && !*ctx.maximized.read();
        rect()
            .width(Size::fill())
            .height(Size::fill())
            .background(theme::page())
            .font_family(theme::FONT)
            .color(theme::text())
            .cursor(match cursor {
                SceneCursor::Default => CursorIcon::Default,
                SceneCursor::Grab => CursorIcon::Grab,
                SceneCursor::Grabbing => CursorIcon::Grabbing,
            })
            .on_pointer_down(move |event: Event<PointerEventData>| {
                if !scene_input || event.button() != Some(MouseButton::Left) {
                    return;
                }
                if let Some(renderer) = &renderer_down {
                    let point = event.global_location();
                    renderer.pointer(PointerKind::Down, point.x as f32 * scale_factor, point.y as f32 * scale_factor);
                }
            })
            .on_global_pointer_move(move |event: Event<PointerEventData>| {
                if !scene_input {
                    return;
                }
                if let Some(renderer) = &renderer_move {
                    let point = event.global_location();
                    if point.x >= 0. && point.y >= 0. {
                        renderer.pointer(PointerKind::Move, point.x as f32 * scale_factor, point.y as f32 * scale_factor);
                    }
                }
            })
            .on_global_pointer_up(move |event: Event<PointerEventData>| {
                if let Some(renderer) = &renderer_up {
                    if renderer.shared.dragging.load(std::sync::atomic::Ordering::Relaxed) {
                        let point = event.global_location();
                        renderer.pointer(PointerKind::Up, point.x as f32 * scale_factor, point.y as f32 * scale_factor);
                    }
                }
            })
            .child(scene::SceneLayer)
            .child(
                rect()
                    .key((light, solid, language))
                    .position(Position::new_absolute().top(0.).left(0.))
                    .width(Size::fill())
                    .height(Size::fill())
                    .child(scene::Shades)
                    .maybe(tab == Tab::Play, |element| element.child(cards::PlayLayer))
                    .maybe(tab != Tab::Play, |element| element.child(pages::PagePanel))
                    .maybe(hint && tab == Tab::Play && !onboarding && tour.is_none(), |element| element.child(cards::NativeHint))
                    .child(navbar::Navbar)
                    .maybe(*ctx.account_menu.read() && !onboarding, |element| element.child(navbar::AccountMenu))
                    .maybe(tour.is_some() && !onboarding, |element| element.child(tour::Tour))
                    .maybe(onboarding, |element| element.child(onboarding::Onboarding))
                    .maybe(resizable, |element| element.child(ResizeEdges)),
            )
    }
}


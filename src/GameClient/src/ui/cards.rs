use super::navbar::avatar;
use super::widgets::{Button, ButtonStyle, Segmented, border, card, icon, text};
use super::{Ctx, Tab};
use crate::bridge::{self, RecentGame, format_count, t, tf};
use crate::icons::Icon;
use crate::{actions, client_state, theme};
use freya::prelude::*;
use std::sync::atomic::Ordering;
use std::time::Duration;

const RECENT_ICONS: usize = 6;
const PLAY_CARD_WIDTH: f32 = 384.;

pub fn visible_games(servers: bool) -> Vec<RecentGame> {
    bridge::get()
        .recent_games
        .iter()
        .filter(|game| !servers || game.job_id.len() == 36)
        .cloned()
        .collect()
}

#[derive(PartialEq)]
pub struct PlayLayer;

impl Component for PlayLayer {
    fn render(&self) -> impl IntoElement {
        rect()
            .position(Position::new_absolute().top(0.).left(0.))
            .width(Size::fill())
            .height(Size::fill())
            .padding(24.)
            .main_align(Alignment::End)
            .child(
        rect()
            .width(Size::fill())
            .horizontal()
            .content(Content::Flex)
            .cross_align(Alignment::End)
            .child(
                rect()
                    .width(Size::flex(1.))
                    .horizontal()
                    .spacing(12.)
                    .cross_align(Alignment::End)
                    .child(FpsCard)
                    .child(ProfileCard),
            )
            .child(PlayCard),
            )
    }
}

#[derive(PartialEq)]
struct FpsCard;

impl Component for FpsCard {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut sample = use_state(|| (0u32, 0u32));
        use_hook({
            let renderer = ctx.renderer.clone();
            move || {
                spawn(async move {
                    loop {
                        timer(Duration::from_millis(500)).await;
                        let Some(renderer) = &renderer else {
                            continue;
                        };
                        let next = (renderer.shared.fps_tenths.load(Ordering::Relaxed), renderer.shared.frame_micros.load(Ordering::Relaxed));
                        if *sample.peek() != next {
                            sample.set(next);
                        }
                    }
                });
            }
        });
        let (fps, micros) = sample();
        let fps_text = format!("{}", (fps as f32 / 10.).round() as u32);
        let frame_ms = format!("{:.1}", micros as f32 / 1000.);
        card()
            .width(Size::px(168.))
            .height(Size::px(112.))
            .padding(16.)
            .main_align(Alignment::Center)
            .spacing(4.)
            .child(
                rect()
                    .horizontal()
                    .cross_align(Alignment::Center)
                    .spacing(6.)
                    .child(icon(Icon::Gauge, 14., theme::secondary()))
                    .child(text(t("GameClient.Fps"), 12., theme::secondary()).font_weight(FontWeight::MEDIUM)),
            )
            .child(label().text(fps_text).font_size(30.).font_weight(FontWeight::BOLD).color(theme::text()).font_tabular())
            .child(text(tf("GameClient.FrameTime", &[&frame_ms]), 11.5, theme::secondary()).font_tabular())
    }
}

#[derive(PartialEq)]
struct ProfileCard;

impl Component for ProfileCard {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut menu = ctx.account_menu;
        let user = bridge::get().user.clone();
        let premium = user.as_ref().is_some_and(|user| user.premium);
        let (name, handle, headshot) = match &user {
            Some(user) => (
                if user.display_name.is_empty() { user.name.clone() } else { user.display_name.clone() },
                format!("@{}", user.name),
                user.headshot_url.clone(),
            ),
            None => (t("GameClient.NotSignedIn"), String::new(), String::new()),
        };
        let mut hovered = use_state(|| false);
        card()
            .width(Size::px(280.))
            .height(Size::px(112.))
            .padding(16.)
            .background(if hovered() { theme::elevated() } else { theme::card() })
            .horizontal()
            .content(Content::Flex)
            .spacing(12.)
            .cross_align(Alignment::Center)
            .cursor(CursorIcon::Pointer)
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| {
                let open = !*menu.peek();
                menu.set(open);
            })
            .child(avatar(&headshot, 48.))
            .child(
                rect()
                    .width(Size::flex(1.))
                    .spacing(2.)
                    .child(text(t("GameClient.Account"), 11.5, theme::secondary()))
                    .child(text(name, 15., theme::text()).font_weight(FontWeight::SEMI_BOLD))
                    .maybe(!handle.is_empty(), |element| element.child(text(handle.clone(), 12., theme::secondary()))),
            )
            .maybe(premium, |element| element.child(super::navbar::premium_pill()))
            .child(icon(Icon::External, 14., if hovered() { theme::text() } else { theme::secondary() }))
    }
}

#[derive(PartialEq)]
pub struct PlayCard;

impl Component for PlayCard {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let servers = *ctx.servers_mode.read();
        let mut servers_state = ctx.servers_mode;
        let selected_state = ctx.selected;
        let mut tab = ctx.tab;
        let games = visible_games(servers);
        let selected_id = *selected_state.read();
        let selected = games.iter().find(|game| game.place_id == selected_id).cloned().or_else(|| games.first().cloned());
        let mut players = use_state(|| None::<i64>);
        let mut notice = use_state(|| false);
        let universe = selected.as_ref().map(|game| game.universe_id).unwrap_or(0);
        let initial = selected.as_ref().and_then(|game| game.playing);
        use_side_effect_with_deps(&universe, move |universe| {
            players.set(initial);
            let universe = *universe;
            if universe <= 0 {
                return;
            }
            spawn(async move {
                loop {
                    if let Some(count) = thread(move || crate::net::live_players(universe)).await {
                        if *players.peek() != Some(count) {
                            players.set(Some(count));
                        }
                    }
                    timer(Duration::from_secs(60)).await;
                }
            });
        });
        let launching = notice();
        let play_game = selected.clone();
        let mut recent = rect().horizontal().spacing(8.);
        for game in games.iter().take(RECENT_ICONS) {
            recent = recent.child(RecentIcon { game: game.clone(), active: Some(game.place_id) == selected.as_ref().map(|game| game.place_id) });
        }
        card()
            .width(Size::px(PLAY_CARD_WIDTH))
            .padding(16.)
            .spacing(14.)
            .child(Segmented {
                items: vec![t("GameClient.Experiences"), t("GameClient.Servers")],
                selected: if servers { 1 } else { 0 },
                on_select: EventHandler::new(move |index: usize| {
                    let value = index == 1;
                    servers_state.set(value);
                    client_state::update(|state| state.servers_mode = value);
                }),
            })
            .child(match &selected {
                Some(game) => game_row(game, players()),
                None => rect()
                    .width(Size::fill())
                    .height(Size::px(72.))
                    .center()
                    .corner_radius(theme::RADIUS)
                    .background(theme::hover())
                    .child(text(t("GameClient.NoGame"), 13., theme::secondary())),
            })
            .child(
                Button::new(
                    if launching { tf("GameClient.Launching", &[&play_game.as_ref().map(|game| game.name.clone()).unwrap_or_default()]) } else { t("GameClient.Play") },
                    ButtonStyle::Accent,
                    EventHandler::new(move |_| {
                        if let Some(game) = &play_game {
                            let job = if servers { Some(game.job_id.as_str()) } else { None };
                            if actions::launch_place(game.place_id, job) {
                                notice.set(true);
                                spawn(async move {
                                    timer(Duration::from_secs(6)).await;
                                    notice.set(false);
                                });
                            }
                        }
                    }),
                )
                .leading(Icon::Play)
                .height(52.)
                .font_size(16.)
                .width(Size::fill())
                .enabled(selected.is_some()),
            )
            .child(
                rect()
                    .width(Size::fill())
                    .spacing(8.)
                    .child(
                        rect()
                            .width(Size::fill())
                            .horizontal()
                            .content(Content::Flex)
                            .cross_align(Alignment::Center)
                            .child(text(t("GameClient.Recent"), 12., theme::secondary()).font_weight(FontWeight::MEDIUM).width(Size::flex(1.)))
                            .child(AllLink { label: tf("GameClient.AllGames", &[&games.len().to_string()]), on_press: EventHandler::new(move |_| tab.set(Tab::Library)) }),
                    )
                    .child(recent),
            )
    }
}

fn game_row(game: &RecentGame, players: Option<i64>) -> Rect {
    rect()
        .width(Size::fill())
        .horizontal()
        .content(Content::Flex)
        .spacing(12.)
        .cross_align(Alignment::Center)
        .child(game_icon(&game.icon_url, 64., theme::RADIUS))
        .child(
            rect()
                .width(Size::flex(1.))
                .spacing(4.)
                .child(label().text(game.name.clone()).font_size(16.).font_weight(FontWeight::SEMI_BOLD).color(theme::text()).max_lines(2).text_overflow(TextOverflow::Ellipsis))
                .maybe(players.is_some(), |element| {
                    element.child(
                        rect()
                            .horizontal()
                            .spacing(6.)
                            .cross_align(Alignment::Center)
                            .child(rect().width(Size::px(7.)).height(Size::px(7.)).corner_radius(4.).background(theme::live()))
                            .child(text(tf("GameClient.PlayerCount", &[&format_count(players.unwrap_or(0))]), 12., theme::secondary()).font_tabular()),
                    )
                }),
        )
}

pub fn game_icon(url: &str, size: f32, radius: f32) -> Rect {
    let mut frame = rect()
        .width(Size::px(size))
        .height(Size::px(size))
        .corner_radius(radius)
        .overflow(Overflow::Clip)
        .background(theme::hover())
        .border(border());
    if let Ok(url) = Url::parse(url) {
        frame = frame.child(ImageViewer::new(url).width(Size::fill()).height(Size::fill()).image_cover(ImageCover::Center).aspect_ratio(AspectRatio::Max));
    }
    frame
}

#[derive(PartialEq)]
struct RecentIcon {
    game: RecentGame,
    active: bool,
}

impl Component for RecentIcon {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut selected = ctx.selected;
        let mut hovered = use_state(|| false);
        let place = self.game.place_id;
        let name = self.game.name.clone();
        rect()
            .padding(2.)
            .corner_radius(theme::RADIUS)
            .border(Border::new().fill(if self.active { theme::accent() } else if hovered() { theme::border() } else { Color::TRANSPARENT }).width(2.).alignment(BorderAlignment::Inner))
            .cursor(CursorIcon::Pointer)
            .a11y_role(AccessibilityRole::Button)
            .a11y_alt(name.clone())
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| {
                selected.set(place);
                client_state::update(|state| state.selected_place_id = place);
            })
            .child(game_icon(&self.game.icon_url, 46., theme::RADIUS_SM))
            .maybe(hovered(), |element| {
                element.child(
                    rect()
                        .position(Position::new_absolute().bottom(56.).left(0.))
                        .layer(Layer::Overlay)
                        .padding((6., 10.))
                        .corner_radius(theme::RADIUS_SM)
                        .background(theme::elevated())
                        .border(border())
                        .child(label().text(name.clone()).font_size(12.).color(theme::text()).max_lines(1)),
                )
            })
    }
}

#[derive(PartialEq)]
struct AllLink {
    label: String,
    on_press: EventHandler<()>,
}

impl Component for AllLink {
    fn render(&self) -> impl IntoElement {
        let mut hovered = use_state(|| false);
        let on_press = self.on_press.clone();
        rect()
            .padding((3., 10.))
            .corner_radius(12.)
            .background(if hovered() { theme::hover() } else { Color::TRANSPARENT })
            .cursor(CursorIcon::Pointer)
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| on_press.call(()))
            .child(text(self.label.clone(), 12., if hovered() { theme::text() } else { theme::accent_text() }).font_weight(FontWeight::MEDIUM))
    }
}

#[derive(PartialEq)]
pub struct NativeHint;

impl Component for NativeHint {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut hint = ctx.hint;
        card()
            .position(Position::new_absolute().top(theme::NAVBAR_HEIGHT + 12.).left(24.))
            .width(Size::px(330.))
            .padding(16.)
            .spacing(12.)
            .child(
                rect()
                    .horizontal()
                    .content(Content::Flex)
                    .cross_align(Alignment::Center)
                    .child(label().text(t("GameClient.NativeHint.Title")).font_size(14.).font_weight(FontWeight::SEMI_BOLD).color(theme::text()).width(Size::flex(1.)))
                    .child(super::widgets::IconButton {
                        icon: Icon::Close,
                        tooltip: t("GameClient.Close"),
                        on_press: EventHandler::new(move |_| {
                            hint.set(false);
                            client_state::update(|state| state.native_hint_dismissed = true);
                        }),
                        dot: false,
                    }),
            )
            .child(
                rect()
                    .horizontal()
                    .spacing(8.)
                    .child(Button::new(
                        t("GameClient.NativeHint.Keep"),
                        ButtonStyle::Outline,
                        EventHandler::new(move |_| {
                            hint.set(false);
                            client_state::update(|state| state.native_hint_dismissed = true);
                        }),
                    ))
                    .child(Button::new(
                        t("GameClient.NativeHint.UseNative"),
                        ButtonStyle::Accent,
                        EventHandler::new(move |_| {
                            client_state::update(|state| state.native_hint_dismissed = true);
                            if actions::switch_to_native() {
                                super::quit();
                            }
                        }),
                    )),
            )
    }
}

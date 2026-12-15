use super::widgets::{IconButton, border, text};
use super::{Ctx, Tab};
use crate::bridge::{self, t};
use crate::icons::{Icon, LOGO_PNG};
use crate::{actions, theme};
use freya::animation::*;
use freya::prelude::*;

#[derive(PartialEq)]
pub struct Navbar;

impl Component for Navbar {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let fullscreen = *ctx.fullscreen.read();
        let mut fullscreen_state = ctx.fullscreen;
        let mut tabs = rect().horizontal().height(Size::fill()).cross_align(Alignment::Center).spacing(6.);
        for tab in Tab::ALL {
            tabs = tabs.child(TabButton { tab });
        }
        rect()
            .position(Position::new_absolute().top(0.).left(0.))
            .width(Size::fill())
            .height(Size::px(theme::NAVBAR_HEIGHT))
            .layer(Layer::Relative(5))
            .on_pointer_down(|event: Event<PointerEventData>| event.stop_propagation())
            .child(
                rect()
                    .position(Position::new_absolute().top(0.).left(0.))
                    .width(Size::fill())
                    .height(Size::fill())
                    .window_drag(),
            )
            .child(
                rect()
                    .width(Size::fill())
                    .height(Size::fill())
                    .horizontal()
                    .content(Content::Flex)
                    .cross_align(Alignment::Center)
                    .padding((0., 24.))
                    .child(
                        rect()
                            .width(Size::flex(1.))
                            .horizontal()
                            .cross_align(Alignment::Center)
                            .spacing(10.)
                            .child(ImageViewer::new(("logo", LOGO_PNG)).width(Size::px(28.)).height(Size::px(28.)))
                            .child(label().text("VOIDSTRAP").font_size(17.).font_weight(FontWeight::BOLD).letter_spacing(2.5).color(theme::text())),
                    )
                    .child(tabs)
                    .child(
                        rect()
                            .width(Size::flex(1.))
                            .horizontal()
                            .main_align(Alignment::End)
                            .cross_align(Alignment::Center)
                            .spacing(4.)
                            .child(IconButton { icon: Icon::Bell, tooltip: t("GameClient.Notifications"), on_press: EventHandler::new(|_| { actions::open_view("notifications"); }), dot: false })
                            .child(IconButton { icon: Icon::Window, tooltip: t("GameClient.OpenNative"), on_press: EventHandler::new(|_| { actions::open_view("home"); }), dot: false })
                            .child(ProfileChip)
                            .child(rect().width(Size::px(1.)).height(Size::px(22.)).margin((0., 6.)).background(theme::border()))
                            .child(IconButton {
                                icon: if fullscreen { Icon::Minimize } else { Icon::Maximize },
                                tooltip: if fullscreen { t("GameClient.ExitFullscreen") } else { t("GameClient.Fullscreen") },
                                on_press: EventHandler::new(move |_| {
                                    let next = !*fullscreen_state.peek();
                                    fullscreen_state.set(next);
                                    super::set_fullscreen(next);
                                }),
                                dot: false,
                            })
                            .child(IconButton { icon: Icon::Close, tooltip: t("GameClient.Close"), on_press: EventHandler::new(|_| super::quit()), dot: false }),
                    ),
            )
    }
}

#[derive(PartialEq)]
struct TabButton {
    tab: Tab,
}

impl Component for TabButton {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut current = ctx.tab;
        let active = *current.read() == self.tab;
        let mut hovered = use_state(|| false);
        let tab = self.tab;
        let reduced = *ctx.reduced_motion.read();
        let underline = use_animation_with_dependencies(&(active, reduced), |conf, (active, reduced)| {
            conf.on_creation(OnCreation::Finish);
            conf.on_change(OnChange::Rerun);
            let (from, to) = if *active { (0., 1.) } else { (1., 0.) };
            AnimNum::new(from, to).time(if *reduced { 0 } else { 200 }).ease(Ease::Out).function(Function::Cubic)
        });
        let progress = underline.get().value();
        rect()
            .height(Size::fill())
            .padding((0., 14.))
            .main_align(Alignment::Center)
            .cross_align(Alignment::Center)
            .cursor(CursorIcon::Pointer)
            .a11y_role(AccessibilityRole::Tab)
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| {
                if *current.peek() != tab {
                    current.set(tab);
                }
            })
            .child(
                label()
                    .text(self.tab.label())
                    .font_size(14.)
                    .font_weight(if active { FontWeight::SEMI_BOLD } else { FontWeight::MEDIUM })
                    .color(if active || hovered() { theme::text() } else { theme::secondary() })
                    .max_lines(1),
            )
            .child(
                rect()
                    .position(Position::new_absolute().bottom(12.).left(0.).right(0.))
                    .width(Size::fill())
                    .height(Size::px(2.))
                    .main_align(Alignment::Center)
                    .horizontal()
                    .child(rect().width(Size::percent(progress * 70.)).height(Size::fill()).corner_radius(1.).background(theme::accent())),
            )
    }
}

#[derive(PartialEq)]
struct ProfileChip;

impl Component for ProfileChip {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut tab = ctx.tab;
        let mut hovered = use_state(|| false);
        let user = bridge::get().user.clone();
        let name = user.as_ref().map(|user| if user.display_name.is_empty() { user.name.clone() } else { user.display_name.clone() }).unwrap_or_else(|| t("GameClient.NotSignedIn"));
        let headshot = user.as_ref().map(|user| user.headshot_url.clone()).unwrap_or_default();
        rect()
            .horizontal()
            .height(Size::px(38.))
            .padding((0., 10., 0., 4.))
            .spacing(8.)
            .cross_align(Alignment::Center)
            .corner_radius(19.)
            .background(if hovered() { theme::hover() } else { Color::TRANSPARENT })
            .cursor(CursorIcon::Pointer)
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| tab.set(Tab::Settings))
            .child(avatar(&headshot, 30.))
            .child(text(name, 13., theme::text()).font_weight(FontWeight::MEDIUM).max_width(Size::px(140.)))
    }
}

pub fn avatar(url: &str, size: f32) -> Rect {
    let mut frame = rect()
        .width(Size::px(size))
        .height(Size::px(size))
        .corner_radius(size / 2.)
        .overflow(Overflow::Clip)
        .background(theme::hover())
        .border(border())
        .center();
    match Url::parse(url) {
        Ok(url) if !url.as_str().is_empty() => {
            frame = frame.child(ImageViewer::new(url).width(Size::fill()).height(Size::fill()).image_cover(ImageCover::Center).aspect_ratio(AspectRatio::Max));
        }
        _ => {
            frame = frame.child(super::widgets::icon(Icon::User, size * 0.55, theme::secondary()));
        }
    }
    frame
}

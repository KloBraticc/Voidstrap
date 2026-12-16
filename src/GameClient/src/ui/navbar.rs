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
        let maximized = *ctx.maximized.read();
        let mut maximized_state = ctx.maximized;
        let mut tabs = rect().horizontal().height(Size::fill()).cross_align(Alignment::Center).spacing(4.);
        for tab in Tab::ALL {
            tabs = tabs.child(TabButton { tab });
        }
        rect()
            .position(Position::new_absolute().top(0.).left(0.))
            .width(Size::fill())
            .height(Size::px(theme::NAVBAR_HEIGHT))
            .layer(Layer::Relative(5))
            .on_pointer_down(|event: Event<PointerEventData>| event.stop_propagation())
            .maybe(!fullscreen, |element| {
                element.child(
                    rect()
                        .position(Position::new_absolute().top(0.).left(0.))
                        .width(Size::fill())
                        .height(Size::fill())
                        .window_drag(),
                )
            })
            .child(
                rect()
                    .width(Size::fill())
                    .height(Size::fill())
                    .horizontal()
                    .content(Content::Flex)
                    .cross_align(Alignment::Center)
                    .padding((0., 28.))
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
                                icon: Icon::WinMinimize,
                                tooltip: t("Ui.TitleBar.Minimize"),
                                on_press: EventHandler::new(|_| {
                                    Platform::get().with_window(Platform::window_id(), |window| window.set_minimized(true));
                                }),
                                dot: false,
                            })
                            .maybe(!fullscreen, |element| {
                                element.child(IconButton {
                                    icon: if maximized { Icon::WinRestore } else { Icon::WinMaximize },
                                    tooltip: if maximized { t("Ui.TitleBar.Restore") } else { t("Ui.TitleBar.Maximize") },
                                    on_press: EventHandler::new(move |_| {
                                        let next = !*maximized_state.peek();
                                        maximized_state.set(next);
                                        Platform::get().with_window(Platform::window_id(), move |window| window.set_maximized(next));
                                    }),
                                    dot: false,
                                })
                            })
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
            .height(Size::px(36.))
            .padding((0., 16.))
            .main_align(Alignment::Center)
            .cross_align(Alignment::Center)
            .corner_radius(10.)
            .background(theme::mix(if hovered() { theme::hover() } else { Color::TRANSPARENT }, theme::hover(), progress))
            .border(Border::new().fill(theme::mix(Color::TRANSPARENT, theme::border(), progress)).width(1.).alignment(BorderAlignment::Inner))
            .cursor(CursorIcon::Pointer)
            .a11y_role(AccessibilityRole::Tab)
            .a11y_alt(self.tab.label())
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
                    .font_size(15.)
                    .font_weight(if active { FontWeight::MEDIUM } else { FontWeight::NORMAL })
                    .color(if active || hovered() { theme::text() } else { theme::secondary() })
                    .max_lines(1),
            )
    }
}

#[derive(PartialEq)]
struct ProfileChip;

impl Component for ProfileChip {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut menu = ctx.account_menu;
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
            .a11y_role(AccessibilityRole::Button)
            .a11y_alt(t("GameClient.Account"))
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| {
                let open = !*menu.peek();
                menu.set(open);
            })
            .child(avatar(&headshot, 30.))
            .child(text(name, 13., theme::text()).font_weight(FontWeight::MEDIUM).max_width(Size::px(140.)))
    }
}

pub fn premium_pill() -> Rect {
    rect()
        .padding((2., 8.))
        .corner_radius(8.)
        .background(theme::accent().with_a(0x33))
        .child(text(t("GameClient.Premium"), 10.5, theme::text()).font_weight(FontWeight::SEMI_BOLD))
}

fn display_name(display: &str, name: &str) -> String {
    if display.is_empty() { name.to_string() } else { display.to_string() }
}

#[derive(PartialEq)]
pub struct AccountMenu;

impl Component for AccountMenu {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut menu = ctx.account_menu;
        let data = bridge::get();
        let user = data.user.clone();
        let others: Vec<_> = data.accounts.iter().filter(|account| !account.current && Some(account.id) != user.as_ref().map(|user| user.id)).cloned().collect();
        let header = match &user {
            Some(user) => rect()
                .horizontal()
                .content(Content::Flex)
                .spacing(12.)
                .padding(14.)
                .cross_align(Alignment::Center)
                .child(avatar(&user.headshot_url, 44.))
                .child(
                    rect()
                        .width(Size::flex(1.))
                        .spacing(2.)
                        .child(text(display_name(&user.display_name, &user.name), 15., theme::text()).font_weight(FontWeight::SEMI_BOLD))
                        .child(text(format!("@{}", user.name), 12., theme::secondary())),
                )
                .maybe(user.premium, |element| element.child(premium_pill())),
            None => rect().padding(14.).child(text(t("GameClient.NotSignedIn"), 14., theme::text())),
        };
        let mut list = rect().width(Size::fill()).padding((0., 6., 6., 6.)).spacing(2.);
        for account in others {
            list = list.child(AccountRow { id: account.id, name: display_name(&account.display_name, &account.name), handle: account.name.clone(), headshot: account.headshot_url.clone() });
        }
        rect()
            .position(Position::new_absolute().top(0.).left(0.))
            .width(Size::fill())
            .height(Size::fill())
            .layer(Layer::Overlay)
            .on_press(move |_| menu.set(false))
            .child(
                super::widgets::card()
                    .background(theme::elevated())
                    .position(Position::new_absolute().top(theme::NAVBAR_HEIGHT - 4.).right(24.))
                    .width(Size::px(300.))
                    .on_press(|event: Event<PressEventData>| event.stop_propagation())
                    .child(header)
                    .child(rect().width(Size::fill()).height(Size::px(1.)).background(theme::border()))
                    .maybe(data.accounts.len() > 1, |element| {
                        element
                            .child(rect().padding((10., 14., 4., 14.)).child(text(t("GameClient.Account.Switch"), 11.5, theme::secondary())))
                            .child(list)
                            .child(rect().width(Size::fill()).height(Size::px(1.)).background(theme::border()))
                    })
                    .child(MenuLink { label: t("GameClient.Account.Manage") }),
            )
    }
}

#[derive(PartialEq)]
struct AccountRow {
    id: i64,
    name: String,
    handle: String,
    headshot: String,
}

impl Component for AccountRow {
    fn render(&self) -> impl IntoElement {
        let mut hovered = use_state(|| false);
        let mut busy = use_state(|| false);
        let id = self.id;
        rect()
            .width(Size::fill())
            .horizontal()
            .content(Content::Flex)
            .spacing(10.)
            .padding((8., 8.))
            .corner_radius(theme::RADIUS_SM)
            .cross_align(Alignment::Center)
            .background(if hovered() { theme::hover() } else { Color::TRANSPARENT })
            .cursor(CursorIcon::Pointer)
            .a11y_role(AccessibilityRole::Button)
            .a11y_alt(self.name.clone())
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| {
                if *busy.peek() {
                    return;
                }
                busy.set(true);
                if actions::switch_account(id) {
                    super::quit();
                } else {
                    busy.set(false);
                }
            })
            .child(avatar(&self.headshot, 32.))
            .child(
                rect()
                    .width(Size::flex(1.))
                    .child(text(self.name.clone(), 13.5, theme::text()).font_weight(FontWeight::MEDIUM))
                    .child(text(format!("@{}", self.handle), 11.5, theme::secondary())),
            )
    }
}

#[derive(PartialEq)]
struct MenuLink {
    label: String,
}

impl Component for MenuLink {
    fn render(&self) -> impl IntoElement {
        let mut hovered = use_state(|| false);
        rect()
            .width(Size::fill())
            .padding(6.)
            .child(
                rect()
                    .width(Size::fill())
                    .horizontal()
                    .content(Content::Flex)
                    .padding((10., 8.))
                    .corner_radius(theme::RADIUS_SM)
                    .cross_align(Alignment::Center)
                    .background(if hovered() { theme::hover() } else { Color::TRANSPARENT })
                    .cursor(CursorIcon::Pointer)
                    .a11y_role(AccessibilityRole::Button)
                    .a11y_alt(self.label.clone())
                    .on_pointer_enter(move |_| hovered.set(true))
                    .on_pointer_leave(move |_| hovered.set(false))
                    .on_press(|_| {
                        actions::open_view("home");
                    })
                    .child(text(self.label.clone(), 13., theme::text()).width(Size::flex(1.)))
                    .child(icon_external()),
            )
    }
}

fn icon_external() -> impl IntoElement {
    super::widgets::icon(Icon::External, 14., theme::secondary())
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

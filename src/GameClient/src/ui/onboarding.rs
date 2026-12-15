use super::widgets::{Button, ButtonStyle, Segmented, Slider, Toggle, border, text};
use super::{Ctx, option_value};
use crate::bridge::{self, t};
use crate::icons::{Icon, LOGO_PNG};
use crate::{actions, client_state, theme};
use freya::animation::*;
use freya::prelude::*;
use serde_json::Value;

const STEPS: usize = 5;

#[derive(PartialEq)]
pub struct Onboarding;

impl Component for Onboarding {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut step = use_state(|| client_state::get().onboarding_step.min(STEPS - 1));
        let mut direction = use_state(|| 1f32);
        let reduced = *ctx.reduced_motion.read();
        let current = step();
        let slide = use_animation_with_dependencies(&(current, reduced), |conf, (_, reduced)| {
            conf.on_creation(OnCreation::Run);
            conf.on_change(OnChange::Rerun);
            AnimNum::new(0., 1.).time(if *reduced { 0 } else { theme::STEP_MS }).ease(Ease::Out).function(Function::Cubic)
        });
        let progress = slide.get().value();
        let offset = (1. - progress) * theme::STEP_SLIDE * direction();
        let mut onboarding = ctx.onboarding;
        let mut tour = ctx.tour;
        let mut finish = move || {
            client_state::update(|state| {
                state.onboarding_completed = true;
                state.onboarding_step = 0;
            });
            onboarding.set(false);
            if !client_state::get().tour_completed {
                tour.set(Some(0));
            }
        };
        let mut go = move |next: usize| {
            let from = *step.peek();
            direction.set(if next >= from { 1. } else { -1. });
            step.set(next);
            client_state::update(|state| state.onboarding_step = next);
        };
        let mut dots = rect().horizontal().spacing(8.).cross_align(Alignment::Center);
        for index in 0..STEPS {
            let active = index == current;
            dots = dots.child(
                rect()
                    .width(Size::px(if active { 22. } else { 8. }))
                    .height(Size::px(8.))
                    .corner_radius(4.)
                    .background(if active { theme::accent() } else { theme::border_strong() }),
            );
        }
        let last = current == STEPS - 1;
        rect()
            .position(Position::new_absolute().top(0.).left(0.))
            .width(Size::fill())
            .height(Size::fill())
            .layer(Layer::Overlay)
            .center()
            .background(theme::scrim())
            .on_pointer_down(|event: Event<PointerEventData>| event.stop_propagation())
            .child(
                rect()
                    .width(Size::px(620.))
                    .height(Size::px(500.))
                    .corner_radius(theme::RADIUS_LG)
                    .background(theme::elevated())
                    .border(border())
                    .shadow(Shadow::new().y(24.).blur(64.).color(theme::shadow(0xA0)))
                    .content(Content::Flex)
                    .overflow(Overflow::Clip)
                    .child(
                        rect()
                            .width(Size::fill())
                            .height(Size::flex(1.))
                            .padding(36.)
                            .offset_x(offset)
                            .opacity(progress)
                            .child(step_content(current, &ctx)),
                    )
                    .child(rect().width(Size::fill()).height(Size::px(1.)).background(theme::border()))
                    .child(
                        rect()
                            .width(Size::fill())
                            .height(Size::px(72.))
                            .padding((0., 24.))
                            .horizontal()
                            .content(Content::Flex)
                            .cross_align(Alignment::Center)
                            .child(
                                rect()
                                    .width(Size::flex(1.))
                                    .horizontal()
                                    .spacing(6.)
                                    .maybe(!last, |element| element.child(Button::new(t("GameClient.Skip"), ButtonStyle::Ghost, EventHandler::new(move |_| finish()))))
                                    .maybe(current > 0, |element| element.child(Button::new(t("GameClient.Back"), ButtonStyle::Outline, EventHandler::new(move |_| go(current - 1))))),
                            )
                            .child(dots)
                            .child(
                                rect()
                                    .width(Size::flex(1.))
                                    .horizontal()
                                    .main_align(Alignment::End)
                                    .child(Button::new(
                                        if last { t("GameClient.Done") } else { t("GameClient.Next") },
                                        ButtonStyle::Accent,
                                        EventHandler::new(move |_| {
                                            if last {
                                                finish();
                                            } else {
                                                go(current + 1);
                                            }
                                        }),
                                    )),
                            ),
                    ),
            )
    }
}

fn heading(title: String, body: String) -> Rect {
    rect()
        .width(Size::fill())
        .spacing(8.)
        .child(label().text(title).font_size(26.).font_weight(FontWeight::BOLD).color(theme::text()))
        .child(paragraph().span(Span::new(body).font_size(14.).color(theme::secondary())).width(Size::fill()))
}

fn step_content(step: usize, ctx: &Ctx) -> Element {
    match step {
        0 => rect()
            .width(Size::fill())
            .height(Size::fill())
            .spacing(22.)
            .main_align(Alignment::Center)
            .child(ImageViewer::new(("logo", LOGO_PNG)).width(Size::px(72.)).height(Size::px(72.)))
            .child(heading(t("GameClient.Onboarding.WelcomeTitle"), t("GameClient.Onboarding.Welcome")))
            .into_element(),
        1 => rect()
            .width(Size::fill())
            .height(Size::fill())
            .spacing(18.)
            .child(heading(t("GameClient.Onboarding.LanguageTitle"), t("GameClient.Onboarding.Language")))
            .child(LanguageList)
            .into_element(),
        2 => {
            let mut reduced = ctx.reduced_motion;
            let context = ctx.clone();
            rect()
                .width(Size::fill())
                .height(Size::fill())
                .spacing(26.)
                .child(heading(t("GameClient.Onboarding.MotionTitle"), t("GameClient.Onboarding.Motion")))
                .child(
                    rect()
                        .width(Size::fill())
                        .padding(16.)
                        .corner_radius(theme::RADIUS)
                        .background(theme::hover())
                        .border(border())
                        .horizontal()
                        .content(Content::Flex)
                        .cross_align(Alignment::Center)
                        .child(text(t("GameClient.Onboarding.MotionTitle"), 14., theme::text()).font_weight(FontWeight::MEDIUM).width(Size::flex(1.)))
                        .child(Toggle {
                            value: *reduced.read(),
                            reduced_motion: *reduced.read(),
                            label: t("GameClient.Onboarding.MotionTitle"),
                            on_change: EventHandler::new(move |value: bool| {
                                reduced.set(value);
                                context.set_setting("GameClientReducedMotion", Value::Bool(value));
                            }),
                        }),
                )
                .into_element()
        }
        3 => look_step(ctx),
        _ => rect()
            .width(Size::fill())
            .height(Size::fill())
            .spacing(22.)
            .main_align(Alignment::Center)
            .child(
                rect()
                    .width(Size::px(64.))
                    .height(Size::px(64.))
                    .corner_radius(32.)
                    .center()
                    .background(theme::accent())
                    .child(super::widgets::icon(Icon::Check, 30., theme::on_accent())),
            )
            .child(heading(t("GameClient.Onboarding.DoneTitle"), t("GameClient.Onboarding.Done")))
            .into_element(),
    }
}

fn look_step(ctx: &Ctx) -> Element {
    let mut light = ctx.light;
    let mut solid = ctx.solid;
    let mut scale = ctx.scale;
    let solid_now = *solid.read();
    let scale_now = *scale.read();
    let style_context = ctx.clone();
    let scale_context = ctx.clone();
    let style_card = move |index: usize, title: String| StyleCard {
        title,
        glass: index == 0,
        active: (index == 1) == solid_now,
        on_press: EventHandler::new({
            let context = style_context.clone();
            move |_| {
                let value = index == 1;
                solid.set(value);
                if let Some(option) = option_value("GameClientCardStyle", index) {
                    context.set_setting("GameClientCardStyle", option);
                }
            }
        }),
    };
    rect()
        .width(Size::fill())
        .height(Size::fill())
        .spacing(16.)
        .child(heading(t("GameClient.Onboarding.LookTitle"), t("GameClient.Onboarding.Look")))
        .child(Segmented {
            items: vec![t("GameClient.Theme.Dark"), t("GameClient.Theme.Light")],
            selected: if *light.read() { 1 } else { 0 },
            on_select: EventHandler::new(move |index: usize| {
                let value = index == 1;
                light.set(value);
                client_state::update(|state| state.light_theme = value);
            }),
        })
        .child(
            rect()
                .width(Size::fill())
                .horizontal()
                .content(Content::Flex)
                .spacing(12.)
                .child(style_card(0, t("GameClient.Style.Glass")))
                .child(style_card(1, t("GameClient.Style.Solid"))),
        )
        .child(
            rect()
                .width(Size::fill())
                .horizontal()
                .content(Content::Flex)
                .cross_align(Alignment::Center)
                .spacing(14.)
                .child(text(t("GameClient.Scale"), 13., theme::text()).font_weight(FontWeight::MEDIUM))
                .child(
                    rect().width(Size::flex(1.)).child(Slider {
                        value: scale_now,
                        min: 0.8,
                        max: 1.25,
                        on_change: EventHandler::new(move |value: f32| {
                            let rounded = (value * 20.).round() / 20.;
                            if (*scale.peek() - rounded).abs() > f32::EPSILON {
                                scale.set(rounded);
                                scale_context.set_setting("GameClientScale", Value::from(rounded as f64));
                            }
                        }),
                    }),
                )
                .child(text(format!("{}%", (scale_now * 100.).round() as i32), 13., theme::secondary()).font_tabular().width(Size::px(44.))),
        )
        .into_element()
}

#[derive(PartialEq)]
struct StyleCard {
    title: String,
    glass: bool,
    active: bool,
    on_press: EventHandler<()>,
}

impl Component for StyleCard {
    fn render(&self) -> impl IntoElement {
        let mut hovered = use_state(|| false);
        let on_press = self.on_press.clone();
        let preview = if self.glass { Color::from_argb(0x8C, 0x19, 0x16, 0x24) } else { Color::from_rgb(0x19, 0x16, 0x24) };
        rect()
            .width(Size::flex(1.))
            .height(Size::px(96.))
            .corner_radius(theme::RADIUS)
            .overflow(Overflow::Clip)
            .border(Border::new().fill(if self.active { theme::accent() } else if hovered() { theme::secondary() } else { theme::border() }).width(2.).alignment(BorderAlignment::Inner))
            .background(LinearGradient::new().angle(135.).stop((theme::accent_pressed(), 0.)).stop((theme::BACKGROUND, 100.)))
            .cursor(CursorIcon::Pointer)
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| on_press.call(()))
            .padding(12.)
            .main_align(Alignment::End)
            .child(
                rect()
                    .width(Size::fill())
                    .padding((8., 12.))
                    .corner_radius(theme::RADIUS_SM)
                    .background(preview)
                    .border(Border::new().fill(Color::from_argb(0x1A, 0xFF, 0xFF, 0xFF)).width(1.).alignment(BorderAlignment::Inner))
                    .child(label().text(self.title.clone()).font_size(13.).font_weight(FontWeight::SEMI_BOLD).color(Color::from_rgb(0xEE, 0xEA, 0xF8))),
            )
    }
}

#[derive(PartialEq)]
pub struct LanguageList;

impl Component for LanguageList {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let bridge = bridge::get();
        let current = ctx.language.read().clone();
        let mut list = rect().width(Size::fill()).spacing(4.);
        for language in &bridge.languages {
            list = list.child(LanguageRow { code: language.code.clone(), name: language.name.clone(), active: language.code.eq_ignore_ascii_case(&current) });
        }
        rect()
            .width(Size::fill())
            .height(Size::fill())
            .corner_radius(theme::RADIUS)
            .border(border())
            .overflow(Overflow::Clip)
            .child(ScrollView::new().width(Size::fill()).height(Size::fill()).child(rect().padding(6.).width(Size::fill()).child(list)))
    }
}

#[derive(PartialEq)]
struct LanguageRow {
    code: String,
    name: String,
    active: bool,
}

impl Component for LanguageRow {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut language = ctx.language;
        let mut hovered = use_state(|| false);
        let code = self.code.clone();
        let active = self.active;
        rect()
            .width(Size::fill())
            .height(Size::px(38.))
            .padding((0., 12.))
            .horizontal()
            .content(Content::Flex)
            .cross_align(Alignment::Center)
            .corner_radius(theme::RADIUS_SM)
            .background(if active { theme::accent_soft(0x2E) } else if hovered() { theme::hover() } else { Color::TRANSPARENT })
            .cursor(CursorIcon::Pointer)
            .a11y_role(AccessibilityRole::Button)
            .a11y_alt(self.name.clone())
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| {
                if active {
                    return;
                }
                actions::set_setting("Locale", Value::String(code.clone()));
                bridge::set_language(&code);
                language.set(code.clone());
            })
            .child(text(self.name.clone(), 13.5, theme::text()).width(Size::flex(1.)))
            .maybe(active, |element| element.child(super::widgets::icon(Icon::Check, 16., theme::accent_text())))
    }
}

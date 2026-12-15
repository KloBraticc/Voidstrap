use super::widgets::{Button, ButtonStyle, Toggle, border, icon, text};
use super::Ctx;
use crate::bridge::{self, SettingEntry, t};
use crate::icons::Icon;
use crate::{actions, theme};
use freya::prelude::*;
use serde_json::Value;

const MAX_ADVANCED: usize = 400;

fn matches(entry: &SettingEntry, query: &str) -> bool {
    query.is_empty() || entry.title.to_lowercase().contains(query) || entry.name.to_lowercase().contains(query) || entry.description.to_lowercase().contains(query)
}

#[derive(PartialEq)]
pub struct SettingsTab;

impl Component for SettingsTab {
    fn render(&self) -> impl IntoElement {
        let search = use_state(String::new);
        let mut advanced_open = use_state(|| false);
        let query = search.read().trim().to_lowercase();
        let entries = &bridge::get().settings;
        let primary: Vec<&SettingEntry> = entries.iter().filter(|entry| entry.localized && matches(entry, &query)).collect();
        let advanced: Vec<&SettingEntry> = entries.iter().filter(|entry| !entry.localized && matches(entry, &query)).collect();
        let show_advanced = advanced_open() || !query.is_empty();
        let mut list = rect().width(Size::fill()).spacing(6.);
        for entry in &primary {
            list = list.child(SettingRow { entry: (*entry).clone() });
        }
        if !advanced.is_empty() {
            list = list.child(
                rect()
                    .width(Size::fill())
                    .padding((18., 4., 6., 4.))
                    .horizontal()
                    .cross_align(Alignment::Center)
                    .spacing(8.)
                    .cursor(CursorIcon::Pointer)
                    .on_press(move |_| {
                        let next = !*advanced_open.peek();
                        advanced_open.set(next);
                    })
                    .child(text(t("GameClient.Settings.Advanced"), 13., theme::secondary()).font_weight(FontWeight::SEMI_BOLD))
                    .child(text(advanced.len().to_string(), 12., theme::secondary()))
                    .child(rect().rotate(if show_advanced { 0. } else { -90. }).child(icon(Icon::ChevronDown, 14., theme::secondary()))),
            );
            if show_advanced {
                for entry in advanced.iter().take(MAX_ADVANCED) {
                    list = list.child(SettingRow { entry: (*entry).clone() });
                }
            }
        }
        if primary.is_empty() && advanced.is_empty() {
            list = list.child(rect().width(Size::fill()).padding(40.).center().child(text(t("GameClient.NoResults"), 14., theme::secondary())));
        }
        rect()
            .width(Size::fill())
            .height(Size::fill())
            .content(Content::Flex)
            .child(
                rect()
                    .width(Size::fill())
                    .padding((24., 28., 12., 28.))
                    .horizontal()
                    .content(Content::Flex)
                    .cross_align(Alignment::Center)
                    .spacing(12.)
                    .child(label().text(t("GameClient.Tab.Settings")).font_size(24.).font_weight(FontWeight::BOLD).color(theme::text()).width(Size::flex(1.)))
                    .child(
                        rect()
                            .width(Size::px(280.))
                            .child(
                                Input::new(search)
                                    .placeholder(t("GameClient.Search"))
                                    .width(Size::fill())
                                    .leading(icon(Icon::Search, 15., theme::secondary()))
                                    .theme_colors(input_colors())
                                    .theme_layout(InputLayoutThemePartial::default().corner_radius(CornerRadius::new_all(theme::RADIUS))),
                            ),
                    )
                    .child(Button::new(t("GameClient.NativeHint.UseNative"), ButtonStyle::Outline, EventHandler::new(|_| {
                        if actions::switch_to_native() {
                            super::quit();
                        }
                    }))),
            )
            .child(ScrollView::new().width(Size::fill()).height(Size::flex(1.)).child(rect().width(Size::fill()).padding((4., 28., 28., 28.)).child(list)))
    }
}

pub fn input_colors() -> InputColorsThemePartial {
    InputColorsThemePartial::default()
        .background(theme::hover())
        .focus_background(theme::pressed())
        .border_fill(theme::border())
        .focus_border_fill(theme::accent())
        .color(theme::text())
        .placeholder_color(theme::secondary())
}

#[derive(PartialEq)]
struct SettingRow {
    entry: SettingEntry,
}

impl Component for SettingRow {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let name = self.entry.name.clone();
        let current = ctx.settings.read().get(&name).cloned().unwrap_or(self.entry.value.clone());
        let control: Element = match self.entry.kind.as_str() {
            "bool" => {
                let context = ctx.clone();
                let key = name.clone();
                Toggle {
                    value: current.as_bool().unwrap_or(false),
                    reduced_motion: *ctx.reduced_motion.read(),
                    on_change: EventHandler::new(move |value: bool| {
                        context.set_setting(&key, Value::Bool(value));
                        if key == "GameClientReducedMotion" {
                            let mut reduced = context.reduced_motion;
                            reduced.set(value);
                        }
                    }),
                }
                .into_element()
            }
            "enum" => Dropdown { name: name.clone(), entry: self.entry.clone(), current: current.clone() }.into_element(),
            "int" | "double" | "string" => ValueInput { name: name.clone(), kind: self.entry.kind.clone(), current: current.clone() }.into_element(),
            _ => text(current.to_string(), 13., theme::secondary()).into_element(),
        };
        let title = if self.entry.title.is_empty() { self.entry.name.clone() } else { self.entry.title.clone() };
        rect()
            .width(Size::fill())
            .padding((12., 16.))
            .corner_radius(theme::RADIUS)
            .background(theme::hover())
            .border(border())
            .horizontal()
            .content(Content::Flex)
            .cross_align(Alignment::Center)
            .spacing(16.)
            .child(
                rect()
                    .width(Size::flex(1.))
                    .spacing(2.)
                    .child(text(title, 14., theme::text()).font_weight(FontWeight::MEDIUM))
                    .maybe(!self.entry.description.is_empty(), |element| {
                        element.child(paragraph().span(Span::new(self.entry.description.clone()).font_size(12.).color(theme::secondary())).width(Size::fill()).max_lines(2))
                    }),
            )
            .child(control)
    }
}

#[derive(PartialEq)]
struct ValueInput {
    name: String,
    kind: String,
    current: Value,
}

impl Component for ValueInput {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let initial = match &self.current {
            Value::String(value) => value.clone(),
            other => other.to_string(),
        };
        let value = use_state(|| initial);
        let kind = self.kind.clone();
        let name = self.name.clone();
        let submit = move |raw: String| {
            let parsed = match kind.as_str() {
                "int" => raw.trim().parse::<i64>().ok().map(Value::from),
                "double" => raw.trim().replace(',', ".").parse::<f64>().ok().filter(|value| value.is_finite()).map(Value::from),
                _ => Some(Value::String(raw)),
            };
            if let Some(parsed) = parsed {
                ctx.set_setting(&name, parsed);
            }
        };
        let numeric = self.kind != "string";
        rect().width(Size::px(if numeric { 120. } else { 220. })).child(
            Input::new(value)
                .width(Size::fill())
                .text_align(if numeric { TextAlign::End } else { TextAlign::Start })
                .on_validate(move |validator: InputValidator| {
                    if numeric {
                        let text = validator.text().clone();
                        validator.set_valid(text.chars().all(|character| character.is_ascii_digit() || matches!(character, '-' | '.' | ',')));
                    }
                })
                .on_submit(submit)
                .theme_colors(input_colors())
                .theme_layout(InputLayoutThemePartial::default().corner_radius(CornerRadius::new_all(theme::RADIUS_SM))),
        )
    }
}

#[derive(PartialEq)]
struct Dropdown {
    name: String,
    entry: SettingEntry,
    current: Value,
}

impl Component for Dropdown {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut open = use_state(|| false);
        let mut hovered = use_state(|| false);
        let selected = self.entry.options.iter().find(|option| option.value == self.current).map(|option| option.label.clone()).unwrap_or_else(|| self.current.to_string());
        let mut menu = rect()
            .position(Position::new_absolute().top(40.).right(0.))
            .layer(Layer::Overlay)
            .min_width(Size::px(200.))
            .max_height(Size::px(280.))
            .padding(4.)
            .corner_radius(theme::RADIUS)
            .background(theme::elevated())
            .border(border())
            .shadow(Shadow::new().y(8.).blur(24.).color(Color::from_argb(0x80, 0, 0, 0)));
        let mut items = rect().width(Size::fill()).spacing(2.);
        for option in &self.entry.options {
            items = items.child(DropdownItem {
                label: option.label.clone(),
                active: option.value == self.current,
                value: option.value.clone(),
                name: self.name.clone(),
                on_done: EventHandler::new(move |_| open.set(false)),
            });
        }
        menu = menu.child(ScrollView::new().width(Size::fill()).max_height(Size::px(272.)).child(items));
        let _ = &ctx;
        rect()
            .child(
                rect()
                    .height(Size::px(34.))
                    .min_width(Size::px(160.))
                    .padding((0., 10., 0., 12.))
                    .horizontal()
                    .content(Content::Flex)
                    .cross_align(Alignment::Center)
                    .spacing(8.)
                    .corner_radius(theme::RADIUS_SM)
                    .background(if hovered() || open() { theme::pressed() } else { theme::hover() })
                    .border(border())
                    .cursor(CursorIcon::Pointer)
                    .on_pointer_enter(move |_| hovered.set(true))
                    .on_pointer_leave(move |_| hovered.set(false))
                    .on_press(move |_| {
                        let next = !*open.peek();
                        open.set(next);
                    })
                    .child(text(selected, 13., theme::text()).width(Size::flex(1.)))
                    .child(icon(Icon::ChevronDown, 14., theme::secondary())),
            )
            .maybe(open(), |element| element.child(menu))
    }
}

#[derive(PartialEq)]
struct DropdownItem {
    label: String,
    active: bool,
    value: Value,
    name: String,
    on_done: EventHandler<()>,
}

impl Component for DropdownItem {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut hovered = use_state(|| false);
        let value = self.value.clone();
        let name = self.name.clone();
        let on_done = self.on_done.clone();
        rect()
            .width(Size::fill())
            .height(Size::px(32.))
            .padding((0., 10.))
            .horizontal()
            .content(Content::Flex)
            .cross_align(Alignment::Center)
            .corner_radius(theme::RADIUS_SM - 2.)
            .background(if hovered() { theme::hover() } else { Color::TRANSPARENT })
            .cursor(CursorIcon::Pointer)
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| {
                if name == "LauncherUiMode" && Some(&value) == Some(&actions::native_mode_value()) {
                    if actions::switch_to_native() {
                        super::quit();
                    }
                } else {
                    ctx.set_setting(&name, value.clone());
                }
                on_done.call(());
            })
            .child(text(self.label.clone(), 13., theme::text()).width(Size::flex(1.)))
            .maybe(self.active, |element| element.child(icon(Icon::Check, 14., theme::accent_hover())))
    }
}

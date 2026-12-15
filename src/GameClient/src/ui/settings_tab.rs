use super::widgets::{Button, ButtonStyle, Toggle, border, icon, text};
use super::Ctx;
use crate::bridge::{self, SettingEntry, t};
use crate::icons::Icon;
use crate::{actions, theme};
use freya::prelude::*;
use serde_json::Value;

const MAX_ADVANCED: usize = 400;

fn matches(entry: &SettingEntry, query: &str) -> bool {
    query.is_empty() || entry.localized_title().to_lowercase().contains(query) || entry.name.to_lowercase().contains(query) || entry.localized_description().to_lowercase().contains(query)
}

#[derive(Clone, PartialEq)]
struct Group {
    key: String,
    title: String,
    description: String,
    entries: Vec<SettingEntry>,
}

const ADVANCED_KEY: &str = "\u{1}advanced";
const LANGUAGE_KEY: &str = "\u{1}language";

fn groups(entries: &[SettingEntry], query: &str) -> Vec<Group> {
    let mut out: Vec<Group> = Vec::new();
    for entry in entries.iter().filter(|entry| entry.localized && matches(entry, query)) {
        let key = if entry.group.is_empty() { String::from("General") } else { entry.group.clone() };
        if let Some(group) = out.iter_mut().find(|group| group.key == key) {
            group.entries.push(entry.clone());
            continue;
        }
        let (group_title, description) = entry.localized_group();
        let title = if group_title.is_empty() { String::from("Voidstrap") } else { group_title };
        out.push(Group { key, title, description, entries: vec![entry.clone()] });
    }
    let advanced: Vec<SettingEntry> = entries.iter().filter(|entry| !entry.localized && matches(entry, query)).take(MAX_ADVANCED).cloned().collect();
    if !advanced.is_empty() {
        out.push(Group { key: ADVANCED_KEY.into(), title: t("GameClient.Settings.Advanced"), description: String::new(), entries: advanced });
    }
    out
}

#[derive(PartialEq)]
pub struct SettingsTab;

impl Component for SettingsTab {
    fn render(&self) -> impl IntoElement {
        let search = use_state(String::new);
        let mut selected = use_state(String::new);
        let query = search.read().trim().to_lowercase();
        let all = groups(&bridge::get().settings, "");
        let shown = groups(&bridge::get().settings, &query);
        let current = if *selected.read() == LANGUAGE_KEY || all.iter().any(|group| group.key == *selected.read()) { selected.read().clone() } else { all.first().map(|group| group.key.clone()).unwrap_or_default() };
        let mut nav = rect().width(Size::fill()).spacing(2.);
        let language_title = t("GameClient.Onboarding.LanguageTitle");
        nav = nav.child(NavItem {
            label: language_title.clone(),
            count: bridge::get().languages.len(),
            active: query.is_empty() && current == LANGUAGE_KEY,
            dimmed: !query.is_empty(),
            on_press: EventHandler::new(move |_| selected.set(LANGUAGE_KEY.to_string())),
        });
        for group in &all {
            let key = group.key.clone();
            let count = shown.iter().find(|item| item.key == group.key).map(|item| item.entries.len()).unwrap_or(0);
            nav = nav.child(NavItem {
                label: group.title.clone(),
                count,
                active: query.is_empty() && key == current,
                dimmed: !query.is_empty() && count == 0,
                on_press: EventHandler::new(move |_| selected.set(key.clone())),
            });
        }
        let mut body = rect().width(Size::fill()).spacing(theme::SPACE_XL);
        let visible: Vec<&Group> = if query.is_empty() { shown.iter().filter(|group| group.key == current).collect() } else { shown.iter().collect() };
        for group in &visible {
            body = body.child(section(group));
        }
        let language_page = query.is_empty() && current == LANGUAGE_KEY;
        if language_page {
            body = body.child(
                rect()
                    .width(Size::fill())
                    .spacing(12.)
                    .child(section_header(language_title, t("GameClient.Onboarding.Language"), 0))
                    .child(rect().width(Size::fill()).height(Size::px((bridge::get().languages.len() as f32 * 42. + 14.).clamp(120., 560.))).child(super::onboarding::LanguageList)),
            );
        }
        if visible.is_empty() && !language_page {
            body = body.child(
                rect()
                    .width(Size::fill())
                    .padding(48.)
                    .center()
                    .spacing(12.)
                    .child(icon(Icon::Search, 28., theme::muted()))
                    .child(text(t("GameClient.NoResults"), 14., theme::secondary())),
            );
        }
        rect()
            .width(Size::fill())
            .height(Size::fill())
            .content(Content::Flex)
            .child(
                rect()
                    .width(Size::fill())
                    .padding((theme::SPACE_LG, theme::SPACE_XL - 4., theme::SPACE_MD + 4., theme::SPACE_XL - 4.))
                    .horizontal()
                    .content(Content::Flex)
                    .cross_align(Alignment::Center)
                    .spacing(12.)
                    .child(label().text(t("GameClient.Tab.Settings")).font_size(26.).font_weight(FontWeight::BOLD).color(theme::text()).width(Size::flex(1.)).max_lines(1))
                    .child(
                        rect().width(Size::px(260.)).font_size(13.5).child(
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
                    }))
                    .leading(Icon::Window)),
            )
            .child(rect().width(Size::fill()).height(Size::px(1.)).background(theme::border()))
            .child(
                rect()
                    .width(Size::fill())
                    .height(Size::flex(1.))
                    .horizontal()
                    .content(Content::Flex)
                    .child(
                        rect()
                            .width(Size::px(220.))
                            .height(Size::fill())
                            .padding((theme::SPACE_MD, 12.))
                            .child(ScrollView::new().width(Size::fill()).height(Size::fill()).child(nav)),
                    )
                    .child(rect().width(Size::px(1.)).height(Size::fill()).background(theme::border()))
                    .child(
                        ScrollView::new()
                            .width(Size::flex(1.))
                            .height(Size::fill())
                            .child(rect().width(Size::fill()).padding((theme::SPACE_LG, theme::SPACE_XL - 4., theme::SPACE_XL, theme::SPACE_XL - 4.)).child(body)),
                    ),
            )
    }
}

fn section(group: &Group) -> Rect {
    let mut rows = rect()
        .width(Size::fill())
        .corner_radius(theme::RADIUS)
        .background(theme::surface())
        .border(border())
        .overflow(Overflow::Clip);
    for (index, entry) in group.entries.iter().enumerate() {
        if index > 0 {
            rows = rows.child(rect().width(Size::fill()).padding((0., theme::SPACE_MD)).child(rect().width(Size::fill()).height(Size::px(1.)).background(theme::border())));
        }
        rows = rows.child(SettingRow { entry: entry.clone() });
    }
    rect()
        .width(Size::fill())
        .spacing(12.)
        .child(section_header(group.title.clone(), group.description.clone(), group.entries.len()))
        .child(rows)
}

fn section_header(title: String, description: String, count: usize) -> Rect {
    rect()
        .width(Size::fill())
        .spacing(4.)
        .padding((0., 2.))
        .child(
            rect()
                .horizontal()
                .cross_align(Alignment::Center)
                .spacing(10.)
                .child(rect().width(Size::px(4.)).height(Size::px(16.)).corner_radius(2.).background(theme::accent()))
                .child(text(title, 17., theme::text()).font_weight(FontWeight::SEMI_BOLD))
                .maybe(count > 0, |element| {
                    element.child(
                        rect()
                            .padding((1., 8.))
                            .corner_radius(9.)
                            .background(theme::accent_soft(0x26))
                            .child(text(count.to_string(), 11., theme::accent_text()).font_weight(FontWeight::SEMI_BOLD).font_tabular()),
                    )
                }),
        )
        .maybe(!description.is_empty(), |element| {
            element.child(paragraph().span(Span::new(description.clone()).font_size(12.5).color(theme::secondary())).width(Size::fill()).max_lines(2).padding((0., 0., 0., 14.)))
        })
}

#[derive(PartialEq)]
struct NavItem {
    label: String,
    count: usize,
    active: bool,
    dimmed: bool,
    on_press: EventHandler<()>,
}

impl Component for NavItem {
    fn render(&self) -> impl IntoElement {
        let mut hovered = use_state(|| false);
        let on_press = self.on_press.clone();
        let active = self.active;
        let color = if active { theme::text() } else if self.dimmed { theme::muted() } else if hovered() { theme::text() } else { theme::secondary() };
        rect()
            .width(Size::fill())
            .height(Size::px(38.))
            .padding((0., 12.))
            .horizontal()
            .content(Content::Flex)
            .cross_align(Alignment::Center)
            .spacing(8.)
            .corner_radius(theme::RADIUS_SM)
            .background(if active { theme::accent_soft(0x2E) } else if hovered() { theme::hover() } else { Color::TRANSPARENT })
            .cursor(CursorIcon::Pointer)
            .a11y_role(AccessibilityRole::Tab)
            .a11y_alt(self.label.clone())
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| on_press.call(()))
            .child(rect().width(Size::px(3.)).height(Size::px(16.)).corner_radius(2.).background(if active { theme::accent() } else { Color::TRANSPARENT }))
            .child(text(self.label.clone(), 13.5, color).font_weight(if active { FontWeight::SEMI_BOLD } else { FontWeight::MEDIUM }).width(Size::flex(1.)))
            .child(text(self.count.to_string(), 11.5, if active { theme::accent_text() } else { theme::muted() }).font_tabular())
    }
}

pub fn input_colors() -> InputColorsThemePartial {
    InputColorsThemePartial::default()
        .background(theme::surface())
        .focus_background(theme::hover())
        .border_fill(theme::border())
        .focus_border_fill(theme::accent())
        .color(theme::text())
        .placeholder_color(theme::secondary())
}

fn title_for(entry: &SettingEntry) -> String {
    entry.localized_title()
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
                    label: title_for(&self.entry),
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
        let title = title_for(&self.entry);
        let description = self.entry.localized_description();
        let mut hovered = use_state(|| false);
        rect()
            .width(Size::fill())
            .min_height(Size::px(60.))
            .padding((14., theme::SPACE_MD + 2.))
            .background(if hovered() { theme::hover() } else { Color::TRANSPARENT })
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .horizontal()
            .content(Content::Flex)
            .cross_align(Alignment::Center)
            .spacing(16.)
            .child(
                rect()
                    .width(Size::flex(1.))
                    .spacing(2.)
                    .spacing(3.)
                    .child(text(title, 14., theme::text()).font_weight(FontWeight::MEDIUM))
                    .maybe(!description.is_empty(), |element| {
                        element.child(paragraph().span(Span::new(description.clone()).font_size(12.5).color(theme::secondary())).width(Size::fill()).max_lines(2).text_overflow(TextOverflow::Ellipsis))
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
        rect().width(Size::px(if numeric { 120. } else { 220. })).font_size(13.).child(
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
        let selected = self.entry.options.iter().position(|option| option.value == self.current).map(|index| bridge::option_label(&self.entry, index)).unwrap_or_else(|| self.current.to_string());
        let mut menu = rect()
            .position(Position::new_absolute().top(40.).right(0.))
            .layer(Layer::Overlay)
            .min_width(Size::px(200.))
            .max_height(Size::px(280.))
            .padding(4.)
            .corner_radius(theme::RADIUS)
            .background(theme::elevated())
            .border(border())
            .shadow(Shadow::new().y(12.).blur(32.).color(theme::shadow(0x99)));
        let mut items = rect().width(Size::fill()).spacing(2.);
        for (index, option) in self.entry.options.iter().enumerate() {
            items = items.child(DropdownItem {
                label: bridge::option_label(&self.entry, index),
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
            .background(if self.active { theme::accent_soft(0x26) } else if hovered() { theme::hover() } else { Color::TRANSPARENT })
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
            .maybe(self.active, |element| element.child(icon(Icon::Check, 14., theme::accent_text())))
    }
}

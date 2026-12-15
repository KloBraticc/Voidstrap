use crate::icons::Icon;
use crate::theme;
use freya::animation::*;
use freya::prelude::*;

pub fn border() -> Border {
    Border::new().fill(theme::border()).width(1.).alignment(BorderAlignment::Inner)
}

pub fn icon(kind: Icon, size: f32, color: Color) -> SvgViewer {
    SvgViewer::new((kind, bytes::Bytes::from(kind.svg())))
        .width(Size::px(size))
        .height(Size::px(size))
        .color(color)
}

pub fn text(value: impl Into<String>, size: f32, color: Color) -> Label {
    label().text(value.into()).font_size(size).color(color).max_lines(1).text_overflow(TextOverflow::Ellipsis)
}

pub fn card() -> Rect {
    let base = rect()
        .background(theme::card())
        .corner_radius(theme::RADIUS_LG)
        .border(border())
        .shadow(Shadow::new().y(12.).blur(36.).color(theme::shadow(0x70)))
        .on_pointer_down(|event: Event<PointerEventData>| event.stop_propagation());
    if crate::theme::is_light() { base } else { base.backdrop_blur(24.) }
}

#[derive(PartialEq)]
pub struct IconButton {
    pub icon: Icon,
    pub tooltip: String,
    pub on_press: EventHandler<()>,
    pub dot: bool,
}

impl Component for IconButton {
    fn render(&self) -> impl IntoElement {
        let mut hovered = use_state(|| false);
        let mut pressed = use_state(|| false);
        let on_press = self.on_press.clone();
        let tooltip = self.tooltip.clone();
        rect()
            .width(Size::px(38.))
            .height(Size::px(38.))
            .center()
            .corner_radius(theme::RADIUS_SM)
            .background(if pressed() { theme::pressed() } else if hovered() { theme::hover() } else { Color::TRANSPARENT })
            .cursor(CursorIcon::Pointer)
            .a11y_role(AccessibilityRole::Button)
            .a11y_alt(tooltip.clone())
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| {
                hovered.set(false);
                pressed.set(false);
            })
            .on_pointer_down(move |event: Event<PointerEventData>| {
                event.stop_propagation();
                pressed.set(true);
            })
            .on_global_pointer_up(move |_| { if *pressed.peek() { pressed.set(false); } })
            .on_press(move |_| on_press.call(()))
            .child(icon(self.icon, 18., if hovered() { theme::text() } else { theme::secondary() }))
            .maybe(self.dot, |element| {
                element.child(
                    rect()
                        .position(Position::new_absolute().top(8.).right(8.))
                        .width(Size::px(7.))
                        .height(Size::px(7.))
                        .corner_radius(4.)
                        .background(theme::accent()),
                )
            })
            .maybe(hovered() && !tooltip.is_empty(), |element| element.child(tooltip_bubble(tooltip.clone())))
    }
}

pub fn tooltip_bubble(value: String) -> Rect {
    rect()
        .position(Position::new_absolute().top(44.).right(0.))
        .layer(Layer::Overlay)
        .padding((6., 10.))
        .corner_radius(theme::RADIUS_SM)
        .background(theme::elevated())
        .border(border())
        .shadow(Shadow::new().y(6.).blur(18.).color(theme::shadow(0x80)))
        .child(label().text(value).font_size(12.).color(theme::text()).max_lines(1))
}

#[derive(PartialEq, Clone, Copy)]
pub enum ButtonStyle {
    Accent,
    Ghost,
    Outline,
}

#[derive(PartialEq)]
pub struct Button {
    pub label: String,
    pub style: ButtonStyle,
    pub on_press: EventHandler<()>,
    pub enabled: bool,
    pub height: f32,
    pub width: Size,
    pub font_size: f32,
    pub leading: Option<Icon>,
}

impl Button {
    pub fn new(label: impl Into<String>, style: ButtonStyle, on_press: impl Into<EventHandler<()>>) -> Self {
        Self { label: label.into(), style, on_press: on_press.into(), enabled: true, height: 36., width: Size::auto(), font_size: 13., leading: None }
    }

    pub fn height(mut self, height: f32) -> Self {
        self.height = height;
        self
    }

    pub fn width(mut self, width: Size) -> Self {
        self.width = width;
        self
    }

    pub fn font_size(mut self, size: f32) -> Self {
        self.font_size = size;
        self
    }

    pub fn enabled(mut self, enabled: bool) -> Self {
        self.enabled = enabled;
        self
    }

    pub fn leading(mut self, icon: Icon) -> Self {
        self.leading = Some(icon);
        self
    }
}

impl Component for Button {
    fn render(&self) -> impl IntoElement {
        let mut hovered = use_state(|| false);
        let mut pressed = use_state(|| false);
        let on_press = self.on_press.clone();
        let enabled = self.enabled;
        let (background, foreground) = match self.style {
            ButtonStyle::Accent => (
                if !enabled { theme::hover() } else if pressed() { theme::accent_pressed() } else if hovered() { theme::accent_hover() } else { theme::accent() },
                if enabled { theme::on_accent() } else { theme::secondary() },
            ),
            ButtonStyle::Ghost => (
                if pressed() { theme::pressed() } else if hovered() { theme::hover() } else { Color::TRANSPARENT },
                if hovered() { theme::text() } else { theme::secondary() },
            ),
            ButtonStyle::Outline => (
                if pressed() { theme::pressed() } else if hovered() { theme::hover() } else { Color::TRANSPARENT },
                theme::text(),
            ),
        };
        let leading = self.leading;
        rect()
            .height(Size::px(self.height))
            .width(self.width.clone())
            .padding((0., 18.))
            .horizontal()
            .center()
            .spacing(8.)
            .corner_radius(theme::RADIUS)
            .background(background)
            .maybe(self.style == ButtonStyle::Outline, |element| element.border(Border::new().fill(if hovered() { theme::border_strong() } else { theme::border() }).width(1.).alignment(BorderAlignment::Inner)))
            .maybe(self.style == ButtonStyle::Accent && enabled, |element| {
                element
                    .border(Border::new().fill(Color::from_argb(0x30, 0xFF, 0xFF, 0xFF)).width(1.).alignment(BorderAlignment::Inner))
            })
            .cursor(if enabled { CursorIcon::Pointer } else { CursorIcon::Default })
            .a11y_role(AccessibilityRole::Button)
            .a11y_alt(self.label.clone())
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| {
                hovered.set(false);
                pressed.set(false);
            })
            .on_pointer_down(move |event: Event<PointerEventData>| {
                event.stop_propagation();
                if enabled {
                    pressed.set(true);
                }
            })
            .on_global_pointer_up(move |_| { if *pressed.peek() { pressed.set(false); } })
            .on_press(move |_| {
                if enabled {
                    on_press.call(())
                }
            })
            .maybe(leading.is_some(), |element| element.child(icon(leading.unwrap_or(Icon::Play), self.font_size + 2., foreground)))
            .child(label().text(self.label.clone()).font_size(self.font_size).font_weight(FontWeight::SEMI_BOLD).color(foreground).max_lines(1))
    }
}

#[derive(PartialEq)]
pub struct Toggle {
    pub value: bool,
    pub on_change: EventHandler<bool>,
    pub reduced_motion: bool,
    pub label: String,
}

impl Component for Toggle {
    fn render(&self) -> impl IntoElement {
        let mut local = use_state(|| self.value);
        let mut synced = use_state(|| self.value);
        if *synced.peek() != self.value {
            synced.set(self.value);
            local.set(self.value);
        }
        let value = local();
        let on_change = self.on_change.clone();
        let mut hovered = use_state(|| false);
        let animation = use_animation_with_dependencies(&(value, self.reduced_motion), |conf, (value, reduced)| {
            conf.on_creation(OnCreation::Finish);
            conf.on_change(OnChange::Rerun);
            let (from, to) = if *value { (0., 1.) } else { (1., 0.) };
            AnimNum::new(from, to).time(if *reduced { 0 } else { theme::TOGGLE_MS }).ease(Ease::InOut).function(Function::Cubic)
        });
        let progress = animation.get().value();
        let off = if hovered() { theme::border_strong() } else { theme::pressed() };
        let on = if hovered() { theme::accent_hover() } else { theme::accent() };
        let knob_off = if theme::is_light() { Color::WHITE } else { theme::text() };
        rect()
            .width(Size::px(44.))
            .height(Size::px(24.))
            .corner_radius(12.)
            .background(theme::mix(off, on, progress))
            .border(Border::new().fill(theme::mix(theme::border_strong(), theme::accent_soft(0x00), progress)).width(1.).alignment(BorderAlignment::Inner))
            .cursor(CursorIcon::Pointer)
            .a11y_role(AccessibilityRole::Switch)
            .a11y_alt(self.label.clone())
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_pointer_down(|event: Event<PointerEventData>| event.stop_propagation())
            .on_press(move |_| {
                let next = !*local.peek();
                local.set(next);
                on_change.call(next);
            })
            .child(
                rect()
                    .position(Position::new_absolute().top(3.).left(3. + progress * 20.))
                    .width(Size::px(18.))
                    .height(Size::px(18.))
                    .corner_radius(9.)
                    .background(theme::mix(knob_off, theme::on_accent(), progress))
                    .shadow(Shadow::new().y(1.).blur(4.).color(theme::shadow(0x66))),
            )
    }
}

#[derive(PartialEq)]
pub struct Segmented {
    pub items: Vec<String>,
    pub selected: usize,
    pub on_select: EventHandler<usize>,
}

impl Component for Segmented {
    fn render(&self) -> impl IntoElement {
        let mut row = rect()
            .horizontal()
            .content(Content::Flex)
            .width(Size::fill())
            .height(Size::px(36.))
            .padding(3.)
            .corner_radius(theme::RADIUS)
            .background(theme::surface())
            .border(border());
        for (index, item) in self.items.iter().enumerate() {
            row = row.child(SegmentItem { label: item.clone(), active: index == self.selected, index, on_select: self.on_select.clone() });
        }
        row
    }
}

#[derive(PartialEq)]
struct SegmentItem {
    label: String,
    active: bool,
    index: usize,
    on_select: EventHandler<usize>,
}

impl Component for SegmentItem {
    fn render(&self) -> impl IntoElement {
        let mut hovered = use_state(|| false);
        let on_select = self.on_select.clone();
        let index = self.index;
        rect()
            .width(Size::flex(1.))
            .height(Size::fill())
            .center()
            .corner_radius(theme::RADIUS_SM - 1.)
            .background(if self.active { theme::accent() } else if hovered() { theme::hover() } else { Color::TRANSPARENT })
            .cursor(CursorIcon::Pointer)
            .a11y_role(AccessibilityRole::Tab)
            .a11y_alt(self.label.clone())
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| on_select.call(index))
            .child(
                label()
                    .text(self.label.clone())
                    .font_size(12.5)
                    .font_weight(FontWeight::MEDIUM)
                    .max_lines(1)
                    .color(if self.active { theme::on_accent() } else if hovered() { theme::text() } else { theme::secondary() }),
            )
    }
}

#[derive(PartialEq)]
pub struct Slider {
    pub value: f32,
    pub min: f32,
    pub max: f32,
    pub on_change: EventHandler<f32>,
}

impl Component for Slider {
    fn render(&self) -> impl IntoElement {
        let mut width = use_state(|| 1f32);
        let mut dragging = use_state(|| false);
        let (min, max) = (self.min, self.max);
        let ratio = ((self.value - min) / (max - min)).clamp(0., 1.);
        let on_change = self.on_change.clone();
        let on_move = self.on_change.clone();
        let pick = move |x: f64, width: f32| min + ((x as f32 / width.max(1.)).clamp(0., 1.)) * (max - min);
        rect()
            .width(Size::fill())
            .height(Size::px(24.))
            .cross_align(Alignment::Center)
            .main_align(Alignment::Center)
            .cursor(CursorIcon::Pointer)
            .a11y_role(AccessibilityRole::Slider)
            .on_sized(move |event: Event<SizedEventData>| width.set(event.data().area.width()))
            .on_pointer_down(move |event: Event<PointerEventData>| {
                event.stop_propagation();
                dragging.set(true);
                on_change.call(pick(event.element_location().x, width()));
            })
            .on_global_pointer_up(move |_| {
                if dragging() {
                    dragging.set(false);
                }
            })
            .on_pointer_move(move |event: Event<PointerEventData>| {
                if dragging() {
                    on_move.call(pick(event.element_location().x, width()));
                }
            })
            .child(
                rect()
                    .width(Size::fill())
                    .height(Size::px(6.))
                    .corner_radius(3.)
                    .background(theme::pressed())
                    .child(rect().width(Size::percent(ratio * 100.)).height(Size::fill()).corner_radius(3.).background(LinearGradient::new().angle(90.).stop((theme::accent_pressed(), 0.)).stop((theme::accent_hover(), 100.)))),
            )
            .child(
                rect()
                    .position(Position::new_absolute().top(3.).left((width() - 18.).max(0.) * ratio))
                    .width(Size::px(18.))
                    .height(Size::px(18.))
                    .corner_radius(9.)
                    .background(Color::WHITE)
                    .border(Border::new().fill(theme::accent()).width(3.).alignment(BorderAlignment::Inner))
                    .shadow(Shadow::new().y(1.).blur(6.).color(theme::shadow(0x80))),
            )
    }
}

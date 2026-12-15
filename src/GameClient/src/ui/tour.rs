use super::widgets::{Button, ButtonStyle, border};
use super::Ctx;
use crate::bridge::{t, tf};
use crate::{client_state, theme};
use freya::animation::*;
use freya::prelude::*;

const KEYS: [&str; 4] = ["GameClient.Tour.Play", "GameClient.Tour.Tabs", "GameClient.Tour.Profile", "GameClient.Tour.Settings"];

#[derive(PartialEq)]
pub struct Tour;

impl Component for Tour {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut tour = ctx.tour;
        let mut hint = ctx.hint;
        let index = tour.read().unwrap_or(0).min(KEYS.len() - 1);
        let reduced = *ctx.reduced_motion.read();
        let appear = use_animation_with_dependencies(&(index, reduced), |conf, (_, reduced)| {
            conf.on_creation(OnCreation::Run);
            conf.on_change(OnChange::Rerun);
            AnimNum::new(0., 1.).time(if *reduced { 0 } else { 220 }).ease(Ease::Out).function(Function::Cubic)
        });
        let progress = appear.get().value();
        let size = *Platform::get().current_window().root_size.read();
        let width = 300.;
        let mut finish = move || {
            tour.set(None);
            client_state::update(|state| state.tour_completed = true);
            if !client_state::get().native_hint_dismissed {
                hint.set(true);
            }
        };
        let position = match index {
            0 => Position::new_absolute().bottom(372.).right(24.),
            1 => Position::new_absolute().top(theme::NAVBAR_HEIGHT + 8.).left(((size.width - width) / 2.).max(0.)),
            2 => Position::new_absolute().bottom(140.).left(196.),
            _ => Position::new_absolute().top(theme::NAVBAR_HEIGHT + 8.).left((size.width / 2. + 60.).max(0.)),
        };
        let last = index == KEYS.len() - 1;
        rect()
            .position(position)
            .layer(Layer::Overlay)
            .width(Size::px(width))
            .padding(16.)
            .spacing(10.)
            .offset_y((1. - progress) * 10.)
            .opacity(progress)
            .corner_radius(theme::RADIUS_LG)
            .background(theme::elevated())
            .border(Border::new().fill(theme::accent()).width(1.5).alignment(BorderAlignment::Inner))
            .shadow(Shadow::new().y(10.).blur(32.).color(Color::from_argb(0x80, 0, 0, 0)))
            .on_pointer_down(|event: Event<PointerEventData>| event.stop_propagation())
            .child(
                rect()
                    .padding((3., 10.))
                    .corner_radius(10.)
                    .background(Color::from_argb(0x33, 0x2B, 0x4B, 0xFF))
                    .border(border())
                    .child(label().text(tf("GameClient.Tour.Step", &[&(index + 1).to_string(), &KEYS.len().to_string()])).font_size(11.5).font_weight(FontWeight::SEMI_BOLD).color(theme::accent_hover())),
            )
            .child(paragraph().span(Span::new(t(KEYS[index])).font_size(14.).color(theme::text())).width(Size::fill()))
            .child(
                rect()
                    .width(Size::fill())
                    .horizontal()
                    .main_align(Alignment::End)
                    .spacing(6.)
                    .maybe(!last, |element| element.child(Button::new(t("GameClient.Skip"), ButtonStyle::Ghost, EventHandler::new(move |_| finish())).height(32.)))
                    .child(
                        Button::new(
                            if last { t("GameClient.Done") } else { t("GameClient.Next") },
                            ButtonStyle::Accent,
                            EventHandler::new(move |_| {
                                if last {
                                    finish();
                                } else {
                                    tour.set(Some(index + 1));
                                }
                            }),
                        )
                        .height(32.),
                    ),
            )
    }
}

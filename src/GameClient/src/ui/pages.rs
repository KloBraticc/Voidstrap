use super::cards::{game_icon, visible_games};
use super::widgets::{Button, ButtonStyle, card, text};
use super::{Ctx, Tab};
use crate::bridge::{RecentGame, t};
use crate::icons::Icon;
use crate::{actions, client_state, theme};
use freya::animation::*;
use freya::prelude::*;

#[derive(PartialEq)]
pub struct PagePanel;

impl Component for PagePanel {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let tab = *ctx.tab.read();
        let reduced = *ctx.reduced_motion.read();
        let fade = use_animation_with_dependencies(&(tab as u8, reduced), |conf, (_, reduced)| {
            conf.on_creation(OnCreation::Run);
            conf.on_change(OnChange::Rerun);
            AnimNum::new(0., 1.).time(if *reduced { 0 } else { 180 }).ease(Ease::Out).function(Function::Cubic)
        });
        let progress = fade.get().value();
        let body: Element = match tab {
            Tab::Settings => super::settings_tab::SettingsTab.into_element(),
            Tab::Library => LibraryPage.into_element(),
            Tab::Friends => NativePage { view: "home" }.into_element(),
            _ => NativePage { view: "home" }.into_element(),
        };
        rect()
            .position(Position::new_absolute().top(0.).left(0.))
            .width(Size::fill())
            .height(Size::fill())
            .background(Color::from_argb(if theme::is_light() { 0x80 } else { 0x99 }, 0x0B, 0x10, 0x14))
            .padding((theme::NAVBAR_HEIGHT + 8., 24., 24., 24.))
            .cross_align(Alignment::Center)
            .child(
                card()
                    .width(Size::fill())
                    .max_width(Size::px(1100.))
                    .height(Size::fill())
                    .opacity(progress)
                    .offset_y((1. - progress) * 12.)
                    .overflow(Overflow::Clip)
                    .child(body),
            )
    }
}

#[derive(PartialEq)]
struct NativePage {
    view: &'static str,
}

impl Component for NativePage {
    fn render(&self) -> impl IntoElement {
        let view = self.view;
        rect()
            .width(Size::fill())
            .height(Size::fill())
            .center()
            .spacing(18.)
            .child(super::widgets::icon(Icon::Window, 44., theme::secondary()))
            .child(paragraph().span(Span::new(t("GameClient.OpenInNative")).font_size(15.).color(theme::text())).text_align(TextAlign::Center).max_width(Size::px(420.)))
            .child(Button::new(t("GameClient.OpenNative"), ButtonStyle::Accent, EventHandler::new(move |_| { actions::open_view(view); })).leading(Icon::External))
    }
}

#[derive(PartialEq)]
struct LibraryPage;

impl Component for LibraryPage {
    fn render(&self) -> impl IntoElement {
        let games = visible_games(false);
        let mut grid = rect().width(Size::fill()).horizontal().spacing(16.).content(Content::wrap_spacing(16.));
        for game in games {
            grid = grid.child(LibraryTile { game });
        }
        rect()
            .width(Size::fill())
            .height(Size::fill())
            .content(Content::Flex)
            .child(
                rect()
                    .width(Size::fill())
                    .padding((24., 28., 8., 28.))
                    .child(label().text(t("GameClient.Tab.Library")).font_size(24.).font_weight(FontWeight::BOLD).color(theme::text())),
            )
            .child(ScrollView::new().width(Size::fill()).height(Size::flex(1.)).child(rect().width(Size::fill()).padding((12., 28., 28., 28.)).child(grid)))
    }
}

#[derive(PartialEq)]
struct LibraryTile {
    game: RecentGame,
}

impl Component for LibraryTile {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut selected = ctx.selected;
        let mut tab = ctx.tab;
        let mut hovered = use_state(|| false);
        let place = self.game.place_id;
        rect()
            .width(Size::px(156.))
            .padding(8.)
            .spacing(8.)
            .corner_radius(theme::RADIUS)
            .background(if hovered() { theme::hover() } else { Color::TRANSPARENT })
            .cursor(CursorIcon::Pointer)
            .on_pointer_enter(move |_| hovered.set(true))
            .on_pointer_leave(move |_| hovered.set(false))
            .on_press(move |_| {
                selected.set(place);
                client_state::update(|state| state.selected_place_id = place);
                tab.set(Tab::Play);
            })
            .child(game_icon(&self.game.icon_url, 140., theme::RADIUS))
            .child(text(self.game.name.clone(), 13., theme::text()).font_weight(FontWeight::MEDIUM))
    }
}

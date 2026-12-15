use super::{Ctx, SceneCursor, Tab};
use crate::render::Frame;
use crate::theme;
use freya::engine::prelude::{AlphaType, ColorType, Data, FilterMode, ImageInfo, MipmapMode, Paint, SamplingOptions, SkImage, SkRect, raster_from_data};
use freya::prelude::*;
use std::cell::RefCell;
use std::rc::Rc;
use std::sync::atomic::Ordering;
use std::time::Duration;

fn to_image(frame: &Frame) -> Option<SkImage> {
    let info = ImageInfo::new((frame.width as i32, frame.height as i32), ColorType::BGRA8888, AlphaType::Opaque, None);
    let bytes: &[u8] = unsafe { std::slice::from_raw_parts(frame.pixels.as_ptr() as *const u8, frame.pixels.len() * 4) };
    raster_from_data(&info, Data::new_copy(bytes), frame.width as usize * 4)
}

#[derive(PartialEq)]
pub struct SceneLayer;

impl Component for SceneLayer {
    fn render(&self) -> impl IntoElement {
        let ctx = use_consume::<Ctx>();
        let mut tick = use_state(|| 0u64);
        let image = use_hook(|| Rc::new(RefCell::new(None::<SkImage>)));
        let window = Platform::get().current_window();
        let focused = *window.is_app_focused.read();
        let size = *window.root_size.read();
        let scale_factor = *window.scale_factor.read();
        let tab = *ctx.tab.read();
        let active = focused && tab == Tab::Play && size.width > 1. && size.height > 1.;
        let physical = ((size.width as f64 * scale_factor).round() as u32, (size.height as f64 * scale_factor).round() as u32);
        if let Some(renderer) = &ctx.renderer {
            renderer.set_view(physical.0, physical.1, active);
        }
        let mut active_state = use_state(|| active);
        if *active_state.peek() != active {
            active_state.set(active);
        }
        use_hook({
            let renderer = ctx.renderer.clone();
            let image = image.clone();
            let mut cursor = ctx.cursor;
            move || {
                let Some(renderer) = renderer else {
                    return;
                };
                spawn(async move {
                    let mut last = 0u64;
                    loop {
                        let running = *active_state.peek();
                        timer(Duration::from_millis(if running { 6 } else { 250 })).await;
                        let id = renderer.shared.frame_id.load(Ordering::Acquire);
                        if id != last {
                            last = id;
                            if let Some(frame) = renderer.take_frame() {
                                *image.borrow_mut() = to_image(&frame);
                                renderer.recycle(frame);
                                *tick.write() += 1;
                            }
                        }
                        let wanted = if renderer.shared.dragging.load(Ordering::Relaxed) {
                            SceneCursor::Grabbing
                        } else if renderer.shared.over_character.load(Ordering::Relaxed) {
                            SceneCursor::Grab
                        } else {
                            SceneCursor::Default
                        };
                        if *cursor.peek() != wanted {
                            cursor.set(wanted);
                        }
                    }
                });
            }
        });
        let _ = tick.read();
        let draw = image.clone();
        let callback = RenderCallback::new(move |context: &mut FillRenderContext| {
            let RenderTarget::Background { canvas, .. } = &context.target else {
                return;
            };
            let Some(image) = draw.borrow().clone() else {
                return;
            };
            let rect = SkRect::from_xywh(context.origin.x, context.origin.y, context.size.width, context.size.height);
            let sampling = SamplingOptions::new(FilterMode::Linear, MipmapMode::None);
            canvas.draw_image_rect_with_sampling_options(&image, None, rect, sampling, &Paint::default());
        });
        rect()
            .position(Position::new_absolute().top(0.).left(0.))
            .width(Size::fill())
            .height(Size::fill())
            .background(callback)
    }
}

#[derive(PartialEq)]
pub struct Shades;

impl Component for Shades {
    fn render(&self) -> impl IntoElement {
        rect()
            .position(Position::new_absolute().top(0.).left(0.))
            .width(Size::fill())
            .height(Size::fill())
            .overflow(Overflow::Clip)
            .child(
                rect()
                    .position(Position::new_absolute().top(0.).left(0.))
                    .width(Size::fill())
                    .height(Size::percent(16.))
                    .background(LinearGradient::new().angle(0.).stop((theme::shade(0xB3), 0.)).stop((Color::TRANSPARENT, 100.))),
            )
            .child(
                rect()
                    .position(Position::new_absolute().bottom(0.).left(0.))
                    .width(Size::fill())
                    .height(Size::percent(30.))
                    .background(LinearGradient::new().angle(180.).stop((theme::shade(0xC0), 0.)).stop((Color::TRANSPARENT, 100.))),
            )
    }
}

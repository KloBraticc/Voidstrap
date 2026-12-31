use std::panic::{catch_unwind, AssertUnwindSafe};

use rustybuzz::ttf_parser::colr::{self, CompositeMode, GradientExtend};
use rustybuzz::ttf_parser::{fonts_in_collection, name_id, GlyphId, OutlineBuilder, PlatformId, RasterImageFormat, RgbaColor, Transform as FontTransform};
use rustybuzz::{Direction, Face, UnicodeBuffer};
use tiny_skia::{BlendMode, Color, FillRule, FilterQuality, GradientStop, IntSize, LinearGradient, Mask, Paint, Path, PathBuilder, Pixmap, PixmapPaint, Point, RadialGradient, Rect, Shader, SpreadMode, SweepGradient, Transform};
use unicode_bidi::BidiInfo;
use unicode_script::{Script, UnicodeScript};

use crate::{give, swap_channels, VI_FAILED, VI_INVALID, VI_OK, VI_TOO_LARGE, VI_UNSUPPORTED};

const MAX_SIDE: f32 = 8192.0;
const MAX_SIZE: f32 = 512.0;
const PADDING: f32 = 1.0;
const CELL_TEXT_SHARE: f32 = 0.6;
const WHITE: RgbaColor = RgbaColor { red: 255, green: 255, blue: 255, alpha: 255 };
const ASSIGNED_PLANES: [std::ops::RangeInclusive<u32>; 2] = [0x20..=0x3_FFFF, 0xE_0000..=0x10_FFFF];
const ENGLISH: u16 = 0x0409;
const MAX_CHECKED_CHARACTERS: usize = 8192;
const VISIBILITY_CELL: u32 = 16;

pub struct Font {
    face: Face<'static>,
    _data: Box<[u8]>,
}

struct Placed {
    glyph: GlyphId,
    x: f32,
    y: f32,
}

struct Line {
    glyphs: Vec<Placed>,
    width: f32,
}

struct Outline(PathBuilder);

impl OutlineBuilder for Outline {
    fn move_to(&mut self, x: f32, y: f32) {
        self.0.move_to(x, y);
    }

    fn line_to(&mut self, x: f32, y: f32) {
        self.0.line_to(x, y);
    }

    fn quad_to(&mut self, x1: f32, y1: f32, x: f32, y: f32) {
        self.0.quad_to(x1, y1, x, y);
    }

    fn curve_to(&mut self, x1: f32, y1: f32, x2: f32, y2: f32, x: f32, y: f32) {
        self.0.cubic_to(x1, y1, x2, y2, x, y);
    }

    fn close(&mut self) {
        self.0.close();
    }
}

impl Font {
    fn open(data: &[u8], index: u32) -> Result<Self, i32> {
        let data: Box<[u8]> = data.into();
        let shared: &'static [u8] = unsafe { &*(data.as_ref() as *const [u8]) };
        let face = Face::from_slice(shared, index).ok_or(VI_UNSUPPORTED)?;
        Ok(Self { face, _data: data })
    }

    fn name(&self) -> String {
        let find = |id: u16| {
            let names = self.face.names().into_iter().filter(|name| name.name_id == id);
            let text = |name: rustybuzz::ttf_parser::name::Name| match name.to_string() {
                None if name.platform_id == PlatformId::Macintosh => Some(name.name.iter().map(|&letter| letter as char).collect()),
                text => text,
            };
            names.clone().filter(|name| name.is_unicode() && name.language_id == ENGLISH).find_map(text).or_else(|| names.into_iter().find_map(text)).filter(|name: &String| !name.trim().is_empty())
        };
        find(name_id::FULL_NAME).or_else(|| find(name_id::TYPOGRAPHIC_FAMILY)).or_else(|| find(name_id::FAMILY)).unwrap_or_default()
    }

    fn characters(&self) -> Vec<u8> {
        let mut found: Vec<(u32, GlyphId)> = ASSIGNED_PLANES
            .into_iter()
            .flatten()
            .filter_map(char::from_u32)
            .filter_map(|character| Some((character as u32, self.face.glyph_index(character).filter(|glyph| glyph.0 != 0)?)))
            .collect();
        if found.is_empty() {
            found = (1..self.face.number_of_glyphs()).map(|glyph| (0, GlyphId(glyph))).collect();
        }
        if found.len() <= MAX_CHECKED_CHARACTERS {
            found.retain(|(_, glyph)| self.is_visible(*glyph));
        }
        found.into_iter().flat_map(|(character, glyph)| [character, glyph.0 as u32]).flat_map(u32::to_le_bytes).collect()
    }

    fn is_visible(&self, glyph: GlyphId) -> bool {
        if self.face.is_color_glyph(glyph) {
            return self.draw_glyph(glyph, VISIBILITY_CELL).is_ok_and(|picture| picture.pixels().iter().any(|pixel| pixel.alpha() > 0));
        }
        self.ink(glyph, 1.0).is_some_and(|ink| ink.width() > 0.0 && ink.height() > 0.0)
    }

    fn shape(&self, text: &str, scale: f32) -> Line {
        let mut line = Line { glyphs: Vec::new(), width: 0.0 };
        let info = BidiInfo::new(text, None);
        for paragraph in &info.paragraphs {
            let (levels, runs) = info.visual_runs(paragraph, paragraph.range.clone());
            for run in runs {
                let is_backward = levels[run.start].is_rtl();
                let mut parts = split_by_script(&text[run]);
                if is_backward {
                    parts.reverse();
                }
                for part in parts {
                    self.shape_part(part, is_backward, scale, &mut line);
                }
            }
        }
        line
    }

    fn shape_part(&self, text: &str, is_backward: bool, scale: f32, line: &mut Line) {
        let mut buffer = UnicodeBuffer::new();
        buffer.push_str(text);
        buffer.guess_segment_properties();
        buffer.set_direction(if is_backward { Direction::RightToLeft } else { Direction::LeftToRight });
        let shaped = rustybuzz::shape(&self.face, &[], buffer);
        for (info, position) in shaped.glyph_infos().iter().zip(shaped.glyph_positions()) {
            line.glyphs.push(Placed {
                glyph: GlyphId(info.glyph_id as u16),
                x: line.width + position.x_offset as f32 * scale,
                y: -position.y_offset as f32 * scale,
            });
            line.width += position.x_advance as f32 * scale;
        }
    }

    fn wrap(&self, text: &str, scale: f32, max_width: f32) -> Vec<Line> {
        let mut lines = Vec::new();
        for paragraph in text.lines() {
            let mut rest = paragraph;
            loop {
                let whole = self.shape(rest, scale);
                if whole.width <= max_width || rest.is_empty() {
                    lines.push(whole);
                    break;
                }
                let end = self.fitting_length(rest, scale, max_width);
                lines.push(self.shape(rest[..end].trim_end(), scale));
                rest = rest[end..].trim_start();
                if rest.is_empty() {
                    break;
                }
            }
        }
        lines
    }

    fn fitting_length(&self, text: &str, scale: f32, max_width: f32) -> usize {
        let ends: Vec<usize> = text.char_indices().map(|(start, letter)| start + letter.len_utf8()).collect();
        let fitting = ends.partition_point(|&end| self.shape(text[..end].trim_end(), scale).width <= max_width).max(1);
        let end = ends[fitting - 1];
        match text[..end].rfind(' ') {
            Some(space) if end < text.len() && !text[end..].starts_with(' ') && space > 0 => space + 1,
            _ => end,
        }
    }

    fn draw_text(&self, text: &str, size: f32, max_width: f32) -> Result<Pixmap, i32> {
        let scale = size / self.face.units_per_em() as f32;
        let ascent = self.face.ascender() as f32 * scale;
        let line_height = (self.face.height() as f32 * scale).max(size);
        let mut placed = Vec::new();
        let mut bounds: Option<Rect> = None;
        for (index, line) in self.wrap(text, scale, max_width).into_iter().enumerate() {
            let top = index as f32 * line_height;
            bounds = union(bounds, Rect::from_xywh(0.0, top, line.width.max(1.0), line_height));
            for glyph in line.glyphs {
                let glyph = Placed { y: glyph.y + top + ascent, ..glyph };
                bounds = union(bounds, self.ink(glyph.glyph, scale).and_then(|ink| Rect::from_xywh(ink.x() + glyph.x, ink.y() + glyph.y, ink.width(), ink.height())));
                placed.push(glyph);
            }
        }
        let bounds = bounds.ok_or(VI_INVALID)?;
        let (width, height) = (bounds.width() + PADDING * 2.0, bounds.height() + PADDING * 2.0);
        if width > MAX_SIDE || height > MAX_SIDE {
            return Err(VI_TOO_LARGE);
        }
        let mut canvas = Pixmap::new(width.ceil() as u32, height.ceil() as u32).ok_or(VI_FAILED)?;
        for glyph in placed {
            canvas = self.paint(canvas, glyph.glyph, scale, glyph.x - bounds.x() + PADDING, glyph.y - bounds.y() + PADDING);
        }
        Ok(canvas)
    }

    fn draw_glyph(&self, glyph: GlyphId, cell: u32) -> Result<Pixmap, i32> {
        let side = cell as f32;
        let room = side - PADDING * 2.0;
        let canvas = Pixmap::new(cell, cell).ok_or(VI_FAILED)?;
        let mut scale = side * CELL_TEXT_SHARE / self.face.units_per_em() as f32;
        let Some(mut ink) = self.ink(glyph, scale) else {
            return Ok(canvas);
        };
        let shrink = (room / ink.width()).min(room / ink.height()).min(1.0);
        if shrink < 1.0 {
            scale *= shrink;
            ink = self.ink(glyph, scale).ok_or(VI_FAILED)?;
        }
        let x = (side - ink.width()) / 2.0 - ink.x();
        let baseline = (side + (self.face.ascender() as f32 + self.face.descender() as f32) * scale) / 2.0;
        let y = baseline.min(side - PADDING - ink.bottom()).max(PADDING - ink.y());
        Ok(self.paint(canvas, glyph, scale, x, y))
    }

    fn outline(&self, glyph: GlyphId) -> Option<Path> {
        let mut outline = Outline(PathBuilder::new());
        self.face.outline_glyph(glyph, &mut outline)?;
        outline.0.finish()
    }

    fn ink(&self, glyph: GlyphId, scale: f32) -> Option<Rect> {
        if self.face.is_color_glyph(glyph) {
            let width = (self.face.glyph_hor_advance(glyph)? as f32 * scale).max(1.0);
            let (top, bottom) = (-self.face.ascender() as f32 * scale, -self.face.descender() as f32 * scale);
            return Rect::from_ltrb(0.0, top, width, bottom.max(top + 1.0));
        }
        if let Some(image) = self.face.glyph_raster_image(glyph, u16::MAX) {
            let scale = scale * self.face.units_per_em() as f32 / image.pixels_per_em as f32;
            return Rect::from_xywh(image.x as f32 * scale, -(image.y as f32 + image.height as f32) * scale, image.width as f32 * scale, image.height as f32 * scale);
        }
        let bounds = self.outline(glyph)?.compute_tight_bounds()?;
        Rect::from_ltrb(bounds.left() * scale, -bounds.bottom() * scale, bounds.right() * scale, -bounds.top() * scale)
    }

    fn paint(&self, mut canvas: Pixmap, glyph: GlyphId, scale: f32, x: f32, y: f32) -> Pixmap {
        let place = Transform::from_row(scale, 0.0, 0.0, -scale, x, y);
        if self.face.is_color_glyph(glyph) {
            let has_clips = self.face.tables().colr.is_some_and(|table| !table.is_simple());
            let mut painter = ColorPainter { font: self, has_clips, layers: vec![(canvas, BlendMode::SourceOver)], transforms: vec![place], clips: Vec::new(), outline: None };
            self.face.paint_color_glyph(glyph, 0, WHITE, &mut painter);
            return painter.finish();
        }
        if let Some((image, transform)) = self.raster(glyph, scale, x, y) {
            canvas.draw_pixmap(0, 0, image.as_ref(), &PixmapPaint { quality: FilterQuality::Bilinear, ..PixmapPaint::default() }, transform, None);
            return canvas;
        }
        if let Some(path) = self.outline(glyph) {
            let paint = Paint { shader: Shader::SolidColor(color(WHITE)), ..Paint::default() };
            canvas.fill_path(&path, &paint, FillRule::Winding, place, None);
        }
        canvas
    }

    fn raster(&self, glyph: GlyphId, scale: f32, x: f32, y: f32) -> Option<(Pixmap, Transform)> {
        let image = self.face.glyph_raster_image(glyph, u16::MAX)?;
        if image.format != RasterImageFormat::PNG {
            return None;
        }
        let mut picture = image::load_from_memory_with_format(image.data, image::ImageFormat::Png).ok()?.into_rgba8();
        for pixel in picture.pixels_mut() {
            let alpha = pixel[3] as u32;
            (0..3).for_each(|channel| pixel[channel] = ((pixel[channel] as u32 * alpha + 127) / 255) as u8);
        }
        let (width, height) = picture.dimensions();
        let scale = scale * self.face.units_per_em() as f32 / image.pixels_per_em as f32;
        let place = Transform::from_row(scale, 0.0, 0.0, scale, x + image.x as f32 * scale, y - (image.y as f32 + height as f32) * scale);
        Some((Pixmap::from_vec(picture.into_raw(), IntSize::from_wh(width, height)?)?, place))
    }
}

struct ColorPainter<'f> {
    font: &'f Font,
    has_clips: bool,
    layers: Vec<(Pixmap, BlendMode)>,
    transforms: Vec<Transform>,
    clips: Vec<Mask>,
    outline: Option<Path>,
}

impl ColorPainter<'_> {
    fn transform(&self) -> Transform {
        self.transforms.last().copied().unwrap_or_default()
    }

    fn clip_to(&mut self, path: Option<Path>) {
        let transform = self.transform();
        let canvas = &self.layers[0].0;
        let Some(mut mask) = Mask::new(canvas.width(), canvas.height()) else {
            return;
        };
        if let Some(path) = path {
            match self.clips.last() {
                Some(outer) => {
                    mask = outer.clone();
                    mask.intersect_path(&path, FillRule::Winding, true, transform);
                }
                None => mask.fill_path(&path, FillRule::Winding, true, transform),
            }
        }
        self.clips.push(mask);
    }

    fn shader(&self, paint: colr::Paint) -> Option<Shader<'static>> {
        let transform = self.transform();
        let coordinates = self.font.face.variation_coordinates();
        match paint {
            colr::Paint::Solid(solid) => Some(Shader::SolidColor(color(solid))),
            colr::Paint::LinearGradient(gradient) => {
                let start = Point::from_xy(gradient.x0, gradient.y0);
                let (across_x, across_y) = (gradient.y2 - gradient.y0, gradient.x0 - gradient.x2);
                let length = across_x * across_x + across_y * across_y;
                let mut end = Point::from_xy(gradient.x1, gradient.y1);
                if length > 0.0 {
                    let share = ((end.x - start.x) * across_x + (end.y - start.y) * across_y) / length;
                    end = Point::from_xy(start.x + across_x * share, start.y + across_y * share);
                }
                LinearGradient::new(start, end, stops(gradient.stops(0, coordinates)), spread(gradient.extend), transform)
            }
            colr::Paint::RadialGradient(gradient) => RadialGradient::new(
                Point::from_xy(gradient.x0, gradient.y0),
                gradient.r0,
                Point::from_xy(gradient.x1, gradient.y1),
                gradient.r1,
                stops(gradient.stops(0, coordinates)),
                spread(gradient.extend),
                transform,
            ),
            colr::Paint::SweepGradient(gradient) => SweepGradient::new(
                Point::from_xy(gradient.center_x, gradient.center_y),
                gradient.start_angle * 180.0,
                gradient.end_angle * 180.0,
                stops(gradient.stops(0, coordinates)),
                spread(gradient.extend),
                transform,
            ),
        }
    }

    fn finish(mut self) -> Pixmap {
        while self.layers.len() > 1 {
            colr::Painter::pop_layer(&mut self);
        }
        self.layers.remove(0).0
    }
}

impl<'a> colr::Painter<'a> for ColorPainter<'_> {
    fn outline_glyph(&mut self, glyph: GlyphId) {
        self.outline = self.font.outline(glyph);
    }

    fn paint(&mut self, paint: colr::Paint<'a>) {
        let Some(shader) = self.shader(paint) else {
            return;
        };
        let transform = self.transform();
        let paint = Paint { shader, ..Paint::default() };
        let Some((canvas, _)) = self.layers.last_mut() else {
            return;
        };
        if self.has_clips {
            if let Some(everything) = Rect::from_xywh(0.0, 0.0, canvas.width() as f32, canvas.height() as f32) {
                canvas.fill_rect(everything, &paint, Transform::identity(), self.clips.last());
            }
        } else if let Some(path) = &self.outline {
            canvas.fill_path(path, &paint, FillRule::Winding, transform, None);
        }
    }

    fn push_clip(&mut self) {
        let outline = self.outline.take();
        self.clip_to(outline);
    }

    fn push_clip_box(&mut self, area: colr::ClipBox) {
        self.clip_to(Rect::from_ltrb(area.x_min, area.y_min, area.x_max, area.y_max).map(PathBuilder::from_rect));
    }

    fn pop_clip(&mut self) {
        self.clips.pop();
    }

    fn push_layer(&mut self, mode: CompositeMode) {
        let (width, height) = (self.layers[0].0.width(), self.layers[0].0.height());
        if let Some(layer) = Pixmap::new(width, height) {
            self.layers.push((layer, blend(mode)));
        }
    }

    fn pop_layer(&mut self) {
        if self.layers.len() < 2 {
            return;
        }
        if let Some((layer, blend_mode)) = self.layers.pop() {
            if let Some((canvas, _)) = self.layers.last_mut() {
                canvas.draw_pixmap(0, 0, layer.as_ref(), &PixmapPaint { blend_mode, ..PixmapPaint::default() }, Transform::identity(), None);
            }
        }
    }

    fn push_transform(&mut self, inner: FontTransform) {
        let outer = self.transform();
        self.transforms.push(outer.pre_concat(Transform::from_row(inner.a, inner.b, inner.c, inner.d, inner.e, inner.f)));
    }

    fn pop_transform(&mut self) {
        self.transforms.pop();
    }
}

fn split_by_script(text: &str) -> Vec<&str> {
    let mut parts = Vec::new();
    let (mut start, mut current) = (0, Script::Common);
    for (index, letter) in text.char_indices() {
        let script = letter.script();
        if matches!(script, Script::Common | Script::Inherited) || script == current {
            continue;
        }
        if current != Script::Common {
            parts.push(&text[start..index]);
            start = index;
        }
        current = script;
    }
    parts.push(&text[start..]);
    parts
}

fn union(first: Option<Rect>, second: Option<Rect>) -> Option<Rect> {
    match (first, second) {
        (Some(first), Some(second)) => Rect::from_ltrb(first.left().min(second.left()), first.top().min(second.top()), first.right().max(second.right()), first.bottom().max(second.bottom())),
        (first, second) => first.or(second),
    }
}

fn color(color: RgbaColor) -> Color {
    Color::from_rgba8(color.red, color.green, color.blue, color.alpha)
}

fn stops(stops: colr::GradientStopsIter) -> Vec<GradientStop> {
    stops.map(|stop| GradientStop::new(stop.stop_offset, color(stop.color))).collect()
}

fn spread(extend: GradientExtend) -> SpreadMode {
    match extend {
        GradientExtend::Pad => SpreadMode::Pad,
        GradientExtend::Repeat => SpreadMode::Repeat,
        GradientExtend::Reflect => SpreadMode::Reflect,
    }
}

fn blend(mode: CompositeMode) -> BlendMode {
    match mode {
        CompositeMode::Clear => BlendMode::Clear,
        CompositeMode::Source => BlendMode::Source,
        CompositeMode::Destination => BlendMode::Destination,
        CompositeMode::SourceOver => BlendMode::SourceOver,
        CompositeMode::DestinationOver => BlendMode::DestinationOver,
        CompositeMode::SourceIn => BlendMode::SourceIn,
        CompositeMode::DestinationIn => BlendMode::DestinationIn,
        CompositeMode::SourceOut => BlendMode::SourceOut,
        CompositeMode::DestinationOut => BlendMode::DestinationOut,
        CompositeMode::SourceAtop => BlendMode::SourceAtop,
        CompositeMode::DestinationAtop => BlendMode::DestinationAtop,
        CompositeMode::Xor => BlendMode::Xor,
        CompositeMode::Plus => BlendMode::Plus,
        CompositeMode::Screen => BlendMode::Screen,
        CompositeMode::Overlay => BlendMode::Overlay,
        CompositeMode::Darken => BlendMode::Darken,
        CompositeMode::Lighten => BlendMode::Lighten,
        CompositeMode::ColorDodge => BlendMode::ColorDodge,
        CompositeMode::ColorBurn => BlendMode::ColorBurn,
        CompositeMode::HardLight => BlendMode::HardLight,
        CompositeMode::SoftLight => BlendMode::SoftLight,
        CompositeMode::Difference => BlendMode::Difference,
        CompositeMode::Exclusion => BlendMode::Exclusion,
        CompositeMode::Multiply => BlendMode::Multiply,
        CompositeMode::Hue => BlendMode::Hue,
        CompositeMode::Saturation => BlendMode::Saturation,
        CompositeMode::Color => BlendMode::Color,
        CompositeMode::Luminosity => BlendMode::Luminosity,
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_font_open(data: *const u8, length: usize, index: u32, out_faces: *mut u32, out_font: *mut *mut Font) -> i32 {
    if data.is_null() || length == 0 || out_faces.is_null() || out_font.is_null() {
        return VI_INVALID;
    }
    *out_font = std::ptr::null_mut();
    let data = std::slice::from_raw_parts(data, length);
    match catch_unwind(AssertUnwindSafe(|| Font::open(data, index))) {
        Ok(Ok(font)) => {
            *out_faces = fonts_in_collection(data).unwrap_or(1);
            *out_font = Box::into_raw(Box::new(font));
            VI_OK
        }
        Ok(Err(code)) => code,
        Err(_) => VI_FAILED,
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_font_close(font: *mut Font) {
    if !font.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| drop(Box::from_raw(font))));
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_font_name(font: *const Font, out_bytes: *mut *mut u8, out_length: *mut usize) -> i32 {
    read(font, out_bytes, out_length, |font| font.name().into_bytes())
}

#[no_mangle]
pub unsafe extern "C" fn vi_font_characters(font: *const Font, out_bytes: *mut *mut u8, out_length: *mut usize) -> i32 {
    read(font, out_bytes, out_length, Font::characters)
}

unsafe fn read(font: *const Font, out_bytes: *mut *mut u8, out_length: *mut usize, get: impl FnOnce(&Font) -> Vec<u8>) -> i32 {
    if font.is_null() || out_bytes.is_null() || out_length.is_null() {
        return VI_INVALID;
    }
    match catch_unwind(AssertUnwindSafe(|| get(&*font))) {
        Ok(bytes) => {
            give(bytes, out_bytes, out_length);
            VI_OK
        }
        Err(_) => VI_FAILED,
    }
}

#[no_mangle]
pub unsafe extern "C" fn vi_font_draw_text(
    font: *const Font,
    text: *const u8,
    text_length: usize,
    size: f32,
    max_width: u32,
    out_width: *mut u32,
    out_height: *mut u32,
    out_bytes: *mut *mut u8,
    out_length: *mut usize,
) -> i32 {
    if text.is_null() || !(1.0..=MAX_SIZE).contains(&size) || max_width == 0 {
        return VI_INVALID;
    }
    let Ok(text) = std::str::from_utf8(std::slice::from_raw_parts(text, text_length)) else {
        return VI_INVALID;
    };
    draw(font, out_width, out_height, out_bytes, out_length, |font| font.draw_text(text, size, max_width as f32))
}

#[no_mangle]
pub unsafe extern "C" fn vi_font_draw_glyph(
    font: *const Font,
    glyph: u32,
    cell: u32,
    out_width: *mut u32,
    out_height: *mut u32,
    out_bytes: *mut *mut u8,
    out_length: *mut usize,
) -> i32 {
    if glyph > u16::MAX as u32 || !(4..=MAX_SIZE as u32).contains(&cell) {
        return VI_INVALID;
    }
    draw(font, out_width, out_height, out_bytes, out_length, |font| font.draw_glyph(GlyphId(glyph as u16), cell))
}

unsafe fn draw(
    font: *const Font,
    out_width: *mut u32,
    out_height: *mut u32,
    out_bytes: *mut *mut u8,
    out_length: *mut usize,
    paint: impl FnOnce(&Font) -> Result<Pixmap, i32>,
) -> i32 {
    if font.is_null() || out_width.is_null() || out_height.is_null() || out_bytes.is_null() || out_length.is_null() {
        return VI_INVALID;
    }
    match catch_unwind(AssertUnwindSafe(|| paint(&*font))) {
        Ok(Ok(picture)) => {
            (*out_width, *out_height) = (picture.width(), picture.height());
            let mut pixels = picture.take_demultiplied();
            swap_channels(&mut pixels);
            give(pixels, out_bytes, out_length);
            VI_OK
        }
        Ok(Err(code)) => code,
        Err(_) => VI_FAILED,
    }
}

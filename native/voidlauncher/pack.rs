use std::collections::HashMap;
use std::io::Write;
use std::ops::Range;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::thread;

use lzma_rust2::{LzmaOptions, LzmaWriter};
use ppmd_rust::Ppmd7Encoder;

use crate::unpack::{after_method, Column, Values, CODE_PROPERTIES, EXPECTED_ADDRESS, NO_ADDRESS, RAW_BYTE, TEXT_MEMORY, TEXT_ORDER};

const BUNDLE_SIGNATURE: [u8; 32] = [
    0x8b, 0x12, 0x02, 0xb9, 0x6a, 0x61, 0x20, 0x38, 0x72, 0x7b, 0x93, 0x02, 0x14, 0xd7, 0xa0, 0x32,
    0x13, 0xf5, 0xb9, 0xe6, 0xef, 0xae, 0x33, 0x18, 0xee, 0x3b, 0x2d, 0xce, 0x24, 0xb3, 0x6a, 0xae,
];
const BUNDLE_VERSION: usize = 6;
const MIN_TEXT_RESOURCE: usize = 64 << 10;
const MIN_CONSTANT_HEAP: usize = 32 << 10;
const MIN_COLUMN_ROWS: usize = 16;

enum Cell {
    Two,
    Four,
    Text,
    Guid,
    Blob,
    Row(usize),
    Coded(u32, &'static [usize]),
}

use Cell::{Blob, Coded, Four, Guid, Row, Text, Two};

const METHODS: usize = 6;
const TYPE_DEF_OR_REF: Cell = Coded(2, &[2, 1, 27]);
const HAS_CONSTANT: Cell = Coded(2, &[4, 8, 23]);
const HAS_ATTRIBUTE: Cell = Coded(5, &[6, 4, 1, 2, 8, 9, 10, 0, 14, 23, 20, 17, 26, 27, 32, 35, 38, 39, 40, 42, 44, 43]);
const HAS_MARSHAL: Cell = Coded(1, &[4, 8]);
const HAS_SECURITY: Cell = Coded(2, &[2, 6, 32]);
const MEMBER_PARENT: Cell = Coded(3, &[2, 1, 26, 6, 27]);
const HAS_SEMANTICS: Cell = Coded(1, &[20, 23]);
const METHOD_DEF_OR_REF: Cell = Coded(1, &[6, 10]);
const MEMBER_FORWARDED: Cell = Coded(1, &[4, 6]);
const IMPLEMENTATION: Cell = Coded(2, &[38, 35, 39]);
const ATTRIBUTE_TYPE: Cell = Coded(3, &[6, 10]);
const RESOLUTION_SCOPE: Cell = Coded(2, &[0, 26, 35, 1]);
const TYPE_OR_METHOD: Cell = Coded(1, &[2, 6]);

const TABLES: &[(usize, &[Cell])] = &[
    (0, &[Two, Text, Guid, Guid, Guid]),
    (1, &[RESOLUTION_SCOPE, Text, Text]),
    (2, &[Four, Text, Text, TYPE_DEF_OR_REF, Row(4), Row(METHODS)]),
    (3, &[Row(4)]),
    (4, &[Two, Text, Blob]),
    (5, &[Row(METHODS)]),
    (METHODS, &[Four, Two, Two, Text, Blob, Row(8)]),
    (7, &[Row(8)]),
    (8, &[Two, Two, Text]),
    (9, &[Row(2), TYPE_DEF_OR_REF]),
    (10, &[MEMBER_PARENT, Text, Blob]),
    (11, &[Two, HAS_CONSTANT, Blob]),
    (12, &[HAS_ATTRIBUTE, ATTRIBUTE_TYPE, Blob]),
    (13, &[HAS_MARSHAL, Blob]),
    (14, &[Two, HAS_SECURITY, Blob]),
    (15, &[Two, Four, Row(2)]),
    (16, &[Four, Row(4)]),
    (17, &[Blob]),
    (18, &[Row(2), Row(20)]),
    (19, &[Row(20)]),
    (20, &[Two, Text, TYPE_DEF_OR_REF]),
    (21, &[Row(2), Row(23)]),
    (22, &[Row(23)]),
    (23, &[Two, Text, Blob]),
    (24, &[Two, Row(METHODS), HAS_SEMANTICS]),
    (25, &[Row(2), METHOD_DEF_OR_REF, METHOD_DEF_OR_REF]),
    (26, &[Text]),
    (27, &[Blob]),
    (28, &[Two, MEMBER_FORWARDED, Text, Row(26)]),
    (29, &[Four, Row(4)]),
    (32, &[Four, Two, Two, Two, Two, Four, Blob, Text, Text]),
    (35, &[Two, Two, Two, Two, Four, Blob, Text, Text, Blob]),
    (38, &[Four, Text, Blob]),
    (39, &[Four, Four, Text, Text, IMPLEMENTATION]),
    (40, &[Four, Four, Text, IMPLEMENTATION]),
    (41, &[Row(2), Row(2)]),
    (42, &[Two, Two, TYPE_OR_METHOD, Text]),
    (43, &[METHOD_DEF_OR_REF, Blob]),
    (44, &[Row(42), TYPE_DEF_OR_REF]),
];

const RISING_CELLS: &[(usize, usize)] = &[
    (2, 4),
    (2, 5),
    (METHODS, 5),
    (9, 0),
    (10, 0),
    (11, 1),
    (12, 0),
    (17, 0),
    (18, 0),
    (18, 1),
    (21, 0),
    (21, 1),
    (24, 1),
    (24, 2),
    (25, 0),
    (29, 0),
    (29, 1),
    (41, 0),
    (41, 1),
    (42, 2),
];

#[derive(Default)]
struct Layout {
    texts: Vec<Range<usize>>,
    columns: Vec<Column>,
}

pub fn pack(payload: &[u8], known: &[u8]) -> Vec<u8> {
    let mut layout = Layout::default();
    for start in bundled_files(payload) {
        read_image(payload, start, &mut layout);
    }
    layout.texts.sort_by_key(|text| text.start);

    let mut code = Vec::new();
    let mut shortened = payload.to_vec();
    for column in &layout.columns {
        code.extend(store(column));
        shorten(&mut shortened, column);
    }

    let mut end = 0;
    for text in &layout.texts {
        code.extend(&shortened[end..text.start]);
        end = text.end;
    }
    code.extend(&shortened[end..]);

    let (packed_texts, code) = thread::scope(|scope| {
        let packed_texts = scope.spawn(|| pack_texts(payload, &layout.texts));
        let code = pack_code(&code, known);
        (packed_texts.join().expect("the texts could not be packed"), code)
    });
    let mut texts = Vec::new();
    let mut header = Vec::new();
    let mut end = 0;
    for (text, (symbols, packed)) in layout.texts.iter().zip(packed_texts) {
        header.extend([text.start - end, text.len(), symbols, packed.len()]);
        texts.extend(packed);
        end = text.end;
    }

    let numbers = [layout.texts.len(), layout.columns.len(), code.len()].into_iter().chain(header);
    let mut packed: Vec<u8> = numbers.flat_map(|number| (number as u32).to_le_bytes()).collect();
    packed.extend(code);
    packed.extend(texts);
    packed
}

fn pack_code(code: &[u8], known: &[u8]) -> Vec<u8> {
    let mut options = LzmaOptions::with_preset(9);
    options.preset_dict = Some(known.to_vec());
    assert_eq!(options.get_props(), CODE_PROPERTIES);
    let mut writer = LzmaWriter::new_no_header(Vec::new(), &options, false).expect("the code packer could not start");
    writer.write_all(code).expect("the code could not be packed");
    writer.finish().expect("the code could not be packed")
}

fn pack_texts(payload: &[u8], texts: &[Range<usize>]) -> Vec<(usize, Vec<u8>)> {
    let next = AtomicUsize::new(0);
    let work = || {
        let mut packed = Vec::new();
        loop {
            let index = next.fetch_add(1, Ordering::Relaxed);
            let Some(text) = texts.get(index) else {
                return packed;
            };
            let symbols = tokenize(&payload[text.clone()]);
            packed.push((index, (symbols.len(), pack_text(&symbols))));
        }
    };
    let workers = thread::available_parallelism().map_or(1, |count| count.get());
    let mut packed: Vec<_> = thread::scope(|scope| {
        let running: Vec<_> = (0..workers).map(|_| scope.spawn(work)).collect();
        running.into_iter().flat_map(|worker| worker.join().expect("a text could not be packed")).collect()
    });
    packed.sort_by_key(|(index, _)| *index);
    packed.into_iter().map(|(_, text)| text).collect()
}

fn pack_text(symbols: &[u8]) -> Vec<u8> {
    let mut writer = Ppmd7Encoder::new(Vec::new(), TEXT_ORDER, TEXT_MEMORY).expect("the text packer could not start");
    writer.write_all(symbols).expect("the text could not be packed");
    writer.finish(false).expect("the text could not be packed")
}

fn tokenize(text: &[u8]) -> Vec<u8> {
    let pieces: Vec<&[u8]> = match std::str::from_utf8(text) {
        Ok(text) => text.char_indices().map(|(start, letter)| &text.as_bytes()[start..start + letter.len_utf8()]).collect(),
        Err(_) => split_wide_text(text),
    };
    let mut uses: HashMap<&[u8], usize> = HashMap::new();
    for piece in &pieces {
        *uses.entry(piece).or_default() += 1;
    }
    let mut tokens: Vec<&[u8]> = uses.keys().copied().collect();
    tokens.sort_by_key(|token| (usize::MAX - uses[token], *token));
    tokens.truncate(RAW_BYTE as usize);
    tokens.sort();

    let mut symbols = vec![tokens.len() as u8];
    for token in &tokens {
        symbols.push(token.len() as u8);
        symbols.extend(*token);
    }
    let codes: HashMap<&[u8], u8> = tokens.iter().enumerate().map(|(code, token)| (*token, code as u8)).collect();
    for piece in pieces {
        match codes.get(piece) {
            Some(code) => symbols.push(*code),
            None => symbols.extend(piece.iter().flat_map(|byte| [RAW_BYTE, *byte])),
        }
    }
    symbols
}

fn split_wide_text(text: &[u8]) -> Vec<&[u8]> {
    let mut pieces = Vec::new();
    let mut start = 0;
    while start < text.len() {
        let is_letter = matches!(text[start..], [b' '..=b'~' | b'\n' | b'\r' | b'\t', 0, ..]);
        let length = if is_letter { 2 } else { 1 };
        pieces.push(&text[start..start + length]);
        start += length;
    }
    pieces
}

fn store(column: &Column) -> [u8; Column::STORED_LENGTH] {
    let values = match column.values {
        Values::Differences => 0,
        Values::MethodAddresses { file_shift } => file_shift,
    };
    let mut stored = [0; Column::STORED_LENGTH];
    for (field, value) in stored.chunks_exact_mut(4).zip([column.start as u32, column.rows as u32, column.stride as u32, column.width as u32, values]) {
        field.copy_from_slice(&value.to_le_bytes());
    }
    stored
}

fn shorten(data: &mut [u8], column: &Column) {
    let mut previous = 0u32;
    for row in 0..column.rows {
        let at = column.start + row * column.stride;
        let value = number(data, at, column.width);
        let stored = match column.values {
            Values::Differences => {
                let difference = value.wrapping_sub(previous);
                previous = value;
                difference
            }
            Values::MethodAddresses { .. } if value == 0 => NO_ADDRESS,
            Values::MethodAddresses { file_shift } => {
                let stored = if value == previous { EXPECTED_ADDRESS } else { value };
                let end = after_method(data, value.wrapping_add(file_shift) as usize).expect("a method lies outside the payload");
                previous = end.wrapping_sub(file_shift);
                stored
            }
        };
        data[at..at + column.width].copy_from_slice(&stored.to_le_bytes()[..column.width]);
    }
}

fn number(data: &[u8], at: usize, width: usize) -> u32 {
    data[at..at + width].iter().rev().fold(0, |value, byte| value << 8 | *byte as u32)
}

fn word(data: &[u8], at: usize) -> usize {
    number(data, at, 2) as usize
}

fn double(data: &[u8], at: usize) -> usize {
    number(data, at, 4) as usize
}

fn bundled_files(payload: &[u8]) -> Vec<usize> {
    let Some(signature) = payload.windows(BUNDLE_SIGNATURE.len()).position(|bytes| bytes == BUNDLE_SIGNATURE) else {
        return Vec::new();
    };
    let skip_name = |at: usize| at + 1 + payload[at] as usize;
    let mut at = double(payload, signature - 8);
    if double(payload, at) != BUNDLE_VERSION {
        println!("cargo:warning=the app is packed less tightly because this .NET SDK writes a new bundle layout");
        return Vec::new();
    }
    let count = double(payload, at + 8);
    at = skip_name(at + 12) + 40;
    let mut files = Vec::new();
    for _ in 0..count {
        files.push(double(payload, at));
        at = skip_name(at + 25);
    }
    files
}

fn read_image(payload: &[u8], start: usize, layout: &mut Layout) {
    if !payload[start..].starts_with(b"MZ") {
        return;
    }
    let header = start + double(payload, start + 60);
    if !payload[header..].starts_with(b"PE\0\0") {
        return;
    }
    let optional = header + 24;
    let directories = optional + if word(payload, optional) == 0x20b { 112 } else { 96 };
    let managed_header = double(payload, directories + 14 * 8);
    if managed_header == 0 {
        return;
    }
    let sections = optional + word(payload, header + 20);
    let section_count = word(payload, header + 6);
    let shift_of = |address: usize| {
        (0..section_count)
            .map(|index| sections + index * 40)
            .find(|section| (double(payload, section + 12)..double(payload, section + 12) + double(payload, section + 16)).contains(&address))
            .map(|section| start + double(payload, section + 20) - double(payload, section + 12))
            .expect("an address lies outside every section")
    };
    let at = |address: usize| address + shift_of(address);

    let managed_header = at(managed_header);
    let resources = double(payload, managed_header + 24);
    if resources != 0 {
        read_resources(payload, at(resources), double(payload, managed_header + 28), layout);
    }
    read_metadata(payload, at(double(payload, managed_header + 8)), &shift_of, layout);
}

fn read_resources(payload: &[u8], start: usize, length: usize, layout: &mut Layout) {
    let mut offset = 0;
    while offset + 4 <= length {
        let size = double(payload, start + offset);
        if offset + 4 + size > length {
            return;
        }
        let text = start + offset + 4..start + offset + 4 + size;
        if size >= MIN_TEXT_RESOURCE && std::str::from_utf8(&payload[text.clone()]).is_ok() {
            layout.texts.push(text);
        }
        offset = (offset + 4 + size).next_multiple_of(8);
    }
}

fn read_metadata(payload: &[u8], start: usize, shift_of: &dyn Fn(usize) -> usize, layout: &mut Layout) {
    let mut at = start + 16 + double(payload, start + 12);
    let count = word(payload, at + 2);
    at += 4;
    for _ in 0..count {
        let stream = start + double(payload, at);
        let size = double(payload, at + 4);
        let name_length = payload[at + 8..].iter().position(|byte| *byte == 0).unwrap();
        match &payload[at + 8..at + 8 + name_length] {
            b"#US" if size >= MIN_CONSTANT_HEAP => layout.texts.push(stream..stream + size),
            b"#~" => read_tables(payload, stream, shift_of, layout),
            _ => {}
        }
        at += 8 + (name_length + 1).next_multiple_of(4);
    }
}

fn read_tables(payload: &[u8], start: usize, shift_of: &dyn Fn(usize) -> usize, layout: &mut Layout) {
    let heaps = payload[start + 6];
    let present = u64::from_le_bytes(payload[start + 8..start + 16].try_into().unwrap());
    let mut rows = [0; 64];
    let mut at = start + 24;
    for (table, count) in rows.iter_mut().enumerate() {
        if present >> table & 1 != 0 {
            *count = double(payload, at);
            at += 4;
        }
    }
    let wide = |is_wide: bool| if is_wide { 4 } else { 2 };
    let width_of = |cell: &Cell| match cell {
        Two => 2,
        Four => 4,
        Text => wide(heaps & 1 != 0),
        Guid => wide(heaps & 2 != 0),
        Blob => wide(heaps & 4 != 0),
        Row(table) => wide(rows[*table] > 0xffff),
        Coded(bits, tables) => wide(tables.iter().any(|table| rows[*table] >= 1 << (16 - bits))),
    };
    for (table, count) in rows.iter().enumerate().filter(|(_, count)| **count > 0) {
        let Some((_, cells)) = TABLES.iter().find(|(id, _)| *id == table) else {
            return;
        };
        let widths: Vec<usize> = cells.iter().map(width_of).collect();
        let stride = widths.iter().sum();
        let mut start = at;
        for (index, width) in widths.into_iter().enumerate() {
            let values = if (table, index) == (METHODS, 0) {
                let first = (0..*count).map(|row| double(payload, at + row * stride)).find(|address| *address != 0);
                first.map(|address| Values::MethodAddresses { file_shift: shift_of(address) as u32 })
            } else {
                RISING_CELLS.contains(&(table, index)).then_some(Values::Differences)
            };
            if let Some(values) = values.filter(|_| *count >= MIN_COLUMN_ROWS) {
                layout.columns.push(Column { start, rows: *count, stride, width, values });
            }
            start += width;
        }
        at += count * stride;
    }
}

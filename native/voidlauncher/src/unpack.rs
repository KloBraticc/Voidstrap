use std::io::Read;
use std::mem::take;
use std::sync::Mutex;
use std::thread;

use lzma_rust2::LzmaReader;
use ppmd_rust::Ppmd7Decoder;

pub const CODE_PROPERTIES: u8 = 93;
pub const TEXT_ORDER: u32 = 6;
pub const TEXT_MEMORY: u32 = 16 << 20;
pub const RAW_BYTE: u8 = 255;
pub const EXPECTED_ADDRESS: u32 = 0;
pub const NO_ADDRESS: u32 = 1;
const MAX_HELPERS: usize = 8;

struct Text<'a> {
    packed: &'a [u8],
    symbols: usize,
    output: &'a mut [u8],
}

#[derive(Clone, Copy)]
pub enum Values {
    Differences,
    MethodAddresses { file_shift: u32 },
}

#[derive(Clone, Copy)]
pub struct Column {
    pub start: usize,
    pub rows: usize,
    pub stride: usize,
    pub width: usize,
    pub values: Values,
}

impl Column {
    pub const STORED_LENGTH: usize = 20;

    fn read(stored: &[u8; Self::STORED_LENGTH]) -> Self {
        let field = |index: usize| u32::from_le_bytes(stored[index * 4..index * 4 + 4].try_into().unwrap());
        Self {
            start: field(0) as usize,
            rows: field(1) as usize,
            stride: field(2) as usize,
            width: field(3) as usize,
            values: match field(4) {
                0 => Values::Differences,
                file_shift => Values::MethodAddresses { file_shift },
            },
        }
    }
}

pub fn unpack(packed: &[u8], length: usize, known: &[u8]) -> Option<Vec<u8>> {
    let mut header = packed;
    let texts = number(&mut header)?;
    let columns = number(&mut header)?;
    let code_length = number(&mut header)?;
    let mut sizes = Vec::new();
    for _ in 0..texts {
        sizes.push([number(&mut header)?, number(&mut header)?, number(&mut header)?, number(&mut header)?]);
    }

    let mut output = vec![0; length];
    let (code, mut packed_texts) = header.split_at_checked(code_length)?;
    let mut rest = output.as_mut_slice();
    let mut gaps = Vec::new();
    let mut work = Vec::new();
    for [gap, written, symbols, stored] in sizes {
        let (before, after) = take(&mut rest).split_at_mut_checked(gap)?;
        let (text, after) = after.split_at_mut_checked(written)?;
        let (packed, later) = packed_texts.split_at_checked(stored)?;
        gaps.push(before);
        work.push(Text { packed, symbols, output: text });
        rest = after;
        packed_texts = later;
    }
    gaps.push(rest);
    work.sort_by_key(|text| text.symbols);

    let work = Mutex::new(work);
    let columns = thread::scope(|scope| {
        let helpers: Vec<_> = (1..thread::available_parallelism().map_or(1, usize::from).min(MAX_HELPERS))
            .map_while(|_| thread::Builder::new().spawn_scoped(scope, || expand_all(&work)).ok())
            .collect();
        let columns = read_code(code, columns, gaps, known);
        let expanded = expand_all(&work) && helpers.into_iter().all(|helper| helper.join().unwrap_or(false));
        columns.filter(|_| expanded)
    })?;
    for column in &columns {
        restore(&mut output, column)?;
    }
    Some(output)
}

fn number(data: &mut &[u8]) -> Option<usize> {
    let (value, rest) = data.split_first_chunk::<4>()?;
    *data = rest;
    Some(u32::from_le_bytes(*value) as usize)
}

fn read_code(packed: &[u8], columns: usize, gaps: Vec<&mut [u8]>, known: &[u8]) -> Option<Vec<Column>> {
    let length = columns * Column::STORED_LENGTH + gaps.iter().map(|gap| gap.len()).sum::<usize>();
    let dictionary = (length + known.len()) as u32;
    let mut reader = LzmaReader::new_with_props(packed, length as u64, CODE_PROPERTIES, dictionary, Some(known)).ok()?;
    let mut read = Vec::new();
    for _ in 0..columns {
        let mut stored = [0; Column::STORED_LENGTH];
        reader.read_exact(&mut stored).ok()?;
        read.push(Column::read(&stored));
    }
    for gap in gaps {
        reader.read_exact(gap).ok()?;
    }
    Some(read)
}

fn expand_all(work: &Mutex<Vec<Text>>) -> bool {
    loop {
        let Ok(mut texts) = work.lock() else {
            return false;
        };
        let Some(text) = texts.pop() else {
            return true;
        };
        drop(texts);
        if expand(text).is_none() {
            return false;
        }
    }
}

fn expand(text: Text) -> Option<()> {
    let mut symbols = vec![0; text.symbols];
    Ppmd7Decoder::new(text.packed, TEXT_ORDER, TEXT_MEMORY).ok()?.read_exact(&mut symbols).ok()?;

    let (&count, mut symbols) = symbols.split_first()?;
    let mut tokens: [&[u8]; 256] = [&[]; 256];
    for token in tokens.iter_mut().take(count as usize) {
        let (&length, rest) = symbols.split_first()?;
        (*token, symbols) = rest.split_at_checked(length as usize)?;
    }

    let mut output = text.output;
    let mut is_raw = false;
    for symbol in symbols {
        if *symbol == RAW_BYTE && !is_raw {
            is_raw = true;
            continue;
        }
        let bytes = if is_raw { std::slice::from_ref(symbol) } else { tokens[*symbol as usize] };
        is_raw = false;
        let (target, rest) = output.split_at_mut_checked(bytes.len())?;
        target.copy_from_slice(bytes);
        output = rest;
    }
    output.is_empty().then_some(())
}

fn restore(output: &mut [u8], column: &Column) -> Option<()> {
    let mut previous = 0u32;
    for row in 0..column.rows {
        let at = column.start + row * column.stride;
        let mut cell = [0; 4];
        cell[..column.width].copy_from_slice(output.get(at..at + column.width)?);
        let stored = u32::from_le_bytes(cell);
        let value = match column.values {
            Values::Differences => {
                previous = previous.wrapping_add(stored);
                previous
            }
            Values::MethodAddresses { file_shift } => {
                let address = match stored {
                    EXPECTED_ADDRESS => previous,
                    NO_ADDRESS => 0,
                    address => address,
                };
                if address != 0 {
                    previous = after_method(output, address.wrapping_add(file_shift) as usize)?.wrapping_sub(file_shift);
                }
                address
            }
        };
        output[at..at + column.width].copy_from_slice(&value.to_le_bytes()[..column.width]);
    }
    Some(())
}

pub fn after_method(data: &[u8], start: usize) -> Option<u32> {
    let flags = *data.get(start)?;
    let is_tiny = |flags: u8| flags & 3 == 2;
    let align = |position: usize| (position + 3) & !3;
    let mut end = start + 1 + (flags >> 2) as usize;
    if !is_tiny(flags) {
        end = start + 12 + u32::from_le_bytes(*data.get(start + 4..)?.first_chunk()?) as usize;
        let mut has_section = flags & 8 != 0;
        while has_section {
            let section = align(end);
            let [kind, low, middle, high] = *data.get(section..)?.first_chunk()?;
            let is_large = kind & 0x40 != 0;
            end = section + u32::from_le_bytes([low, if is_large { middle } else { 0 }, if is_large { high } else { 0 }, 0]) as usize;
            has_section = kind & 0x80 != 0;
        }
    }
    Some(if is_tiny(*data.get(end)?) { end } else { align(end) } as u32)
}

pub fn fnv1a<'a>(bytes: impl Iterator<Item = &'a u8>) -> u64 {
    bytes.fold(0xcbf29ce484222325, |hash: u64, byte| (hash ^ *byte as u64).wrapping_mul(0x100000001b3))
}

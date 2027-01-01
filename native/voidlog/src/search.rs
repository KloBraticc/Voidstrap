use aho_corasick::{packed, AhoCorasick, BuildError, MatchKind};
use memchr::{memchr2, memmem, memrchr2};
use std::ops::Range;

const PIECE: usize = 4;

struct Marker {
    text: Vec<u8>,
    offset: usize,
}

enum Engine {
    Packed(packed::Searcher),
    Automaton(AhoCorasick),
}

pub struct Search {
    engine: Engine,
    groups: Vec<Vec<Marker>>,
}

impl Search {
    pub fn new(markers: &[&str]) -> Result<Search, BuildError> {
        let mut pieces: Vec<Vec<u8>> = Vec::new();
        let mut groups: Vec<Vec<Marker>> = Vec::new();
        for marker in markers.iter().map(|marker| marker.as_bytes()).filter(|marker| !marker.is_empty()) {
            let (offset, piece) = rarest_piece(marker);
            let group = pieces.iter().position(|known| known == piece).unwrap_or_else(|| {
                pieces.push(piece.to_vec());
                groups.push(Vec::new());
                pieces.len() - 1
            });
            groups[group].push(Marker { text: marker.to_vec(), offset });
        }
        let fast = pieces.iter().all(|piece| piece.len() == PIECE).then(|| packed::Searcher::new(&pieces)).flatten();
        let engine = match fast {
            Some(searcher) => Engine::Packed(searcher),
            None => Engine::Automaton(AhoCorasick::builder().match_kind(MatchKind::LeftmostFirst).build(&pieces)?),
        };
        Ok(Search { engine, groups })
    }

    pub fn find_line(&self, text: &[u8], from: usize, to: usize) -> Option<Range<usize>> {
        let text = &text[..to];
        let mut at = from;
        while at < to {
            let (group, start) = match &self.engine {
                Engine::Packed(searcher) => searcher.find_in(text, (at..to).into()).map(|hit| (hit.pattern(), hit.start())),
                Engine::Automaton(automaton) => automaton.find(&text[at..]).map(|hit| (hit.pattern(), at + hit.start())),
            }?;
            if self.groups[group.as_usize()].iter().any(|marker| is_at(text, from, start, marker)) {
                let line_start = last_break(&text[from..start]).map_or(from, |offset| from + offset + 1);
                let line_end = first_break(&text[start..]).map_or(to, |offset| start + offset);
                return Some(line_start..line_end);
            }
            at = start + 1;
        }
        None
    }
}

fn is_at(text: &[u8], from: usize, piece: usize, marker: &Marker) -> bool {
    piece.checked_sub(marker.offset).is_some_and(|start| start >= from && text[start..].starts_with(&marker.text))
}

fn rarest_piece(marker: &[u8]) -> (usize, &[u8]) {
    let channel_end = memmem::rfind(marker, b"] ").map_or(0, |at| at + 2);
    let from = if marker.len() >= channel_end + PIECE { channel_end } else { 0 };
    marker[from..]
        .windows(PIECE.min(marker.len()))
        .enumerate()
        .map(|(offset, piece)| (from + offset, piece))
        .min_by_key(|(_, piece)| piece.iter().map(|&byte| commonness(byte)).sum::<u32>())
        .unwrap_or((0, marker))
}

fn commonness(byte: u8) -> u32 {
    match byte {
        b' ' | b'0'..=b'9' | b'e' | b't' | b'a' | b'o' | b'n' => 10,
        b'i' | b'r' | b's' | b'l' | b':' | b'.' | b',' | b'[' | b']' => 9,
        b'F' | b'L' | b'I' | b'g' | b'f' | b'd' | b'c' | b'u' | b'm' | b'p' | b'h' | b'-' | b'/' => 8,
        b'b' | b'y' | b'w' | b'v' | b'k' | b'D' | b'S' | b'T' | b'(' | b')' | b'=' | b'_' | b'"' => 6,
        b'x' | b'A'..=b'Z' => 4,
        _ => 2,
    }
}

pub fn first_break(bytes: &[u8]) -> Option<usize> {
    memchr2(b'\n', b'\r', bytes)
}

pub fn last_break(bytes: &[u8]) -> Option<usize> {
    memrchr2(b'\n', b'\r', bytes)
}

use std::panic::{catch_unwind, AssertUnwindSafe};

use texture2ddecoder as blocks;

use crate::{MAX_EDGE, VI_FAILED, VI_INVALID, VI_OK, VI_UNSUPPORTED};

const EAC_RED: u32 = 8;
const ASTC: u32 = 0x100;
const OPAQUE_BLACK: u32 = 0xFF00_0000;

fn decode(data: &[u8], format: u32, width: usize, height: usize) -> Result<Vec<u32>, i32> {
    let mut pixels = vec![OPAQUE_BLACK; width * height];
    let result = match format {
        1 => blocks::decode_bc6_unsigned(data, width, height, &mut pixels),
        2 => blocks::decode_bc6_signed(data, width, height, &mut pixels),
        3 => blocks::decode_bc7(data, width, height, &mut pixels),
        4 => blocks::decode_etc1(data, width, height, &mut pixels),
        5 => blocks::decode_etc2_rgb(data, width, height, &mut pixels),
        6 => blocks::decode_etc2_rgba1(data, width, height, &mut pixels),
        7 => blocks::decode_etc2_rgba8(data, width, height, &mut pixels),
        EAC_RED => blocks::decode_eacr(data, width, height, &mut pixels),
        9 => blocks::decode_eacrg(data, width, height, &mut pixels),
        _ if format >= ASTC => {
            let (block_width, block_height) = ((format >> 4 & 0xF) as usize, (format & 0xF) as usize);
            if !(4..=12).contains(&block_width) || !(4..=12).contains(&block_height) {
                return Err(VI_UNSUPPORTED);
            }
            blocks::decode_astc(data, width, height, block_width, block_height, &mut pixels)
        }
        _ => return Err(VI_UNSUPPORTED),
    };
    result.map_err(|_| VI_INVALID)?;
    if format == EAC_RED {
        for pixel in &mut pixels {
            *pixel = OPAQUE_BLACK | (*pixel >> 16 & 0xFF) * 0x01_0101;
        }
    }
    Ok(pixels)
}

#[no_mangle]
pub unsafe extern "C" fn vi_texture_decode(data: *const u8, length: usize, format: u32, width: u32, height: u32, output: *mut u8, output_length: usize) -> i32 {
    if data.is_null() || output.is_null() || width == 0 || height == 0 || width > MAX_EDGE || height > MAX_EDGE {
        return VI_INVALID;
    }
    if output_length as u64 != (width as u64) * (height as u64) * 4 {
        return VI_INVALID;
    }
    let data = std::slice::from_raw_parts(data, length);
    match catch_unwind(AssertUnwindSafe(|| decode(data, format, width as usize, height as usize))) {
        Ok(Ok(pixels)) => {
            let output = std::slice::from_raw_parts_mut(output, output_length);
            for (to, from) in output.chunks_exact_mut(4).zip(pixels) {
                to.copy_from_slice(&from.to_le_bytes());
            }
            VI_OK
        }
        Ok(Err(code)) => code,
        Err(_) => VI_FAILED,
    }
}

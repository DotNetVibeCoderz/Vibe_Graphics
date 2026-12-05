//! BC1 / BC3 / BC7 block compression (intel_tex_2) and decompression (bcdec_rs).
//!
//! Images of any size are accepted: the encoder works on a copy padded to a multiple of 4 by clamping edge
//! texels, and block rows are compressed in parallel strips with rayon.

use rayon::prelude::*;

use crate::Result;

pub const BC1: u32 = 1;
pub const BC3: u32 = 3;
pub const BC7: u32 = 7;

fn block_bytes(format: u32) -> Option<usize> {
    match format {
        BC1 => Some(8),
        BC3 | BC7 => Some(16),
        _ => None,
    }
}

pub fn compressed_size(format: u32, width: u32, height: u32) -> Option<usize> {
    let b = block_bytes(format)?;
    Some(width.div_ceil(4) as usize * height.div_ceil(4) as usize * b)
}

/// Copies `src` into a buffer whose size is a multiple of 4, replicating the last row/column.
fn pad(src: &[u8], w: u32, h: u32) -> (Vec<u8>, u32, u32) {
    let pw = w.div_ceil(4) * 4;
    let ph = h.div_ceil(4) * 4;
    if pw == w && ph == h {
        return (src[..(w * h * 4) as usize].to_vec(), w, h);
    }
    let mut out = vec![0u8; (pw * ph * 4) as usize];
    for y in 0..ph {
        let sy = y.min(h - 1);
        for x in 0..pw {
            let sx = x.min(w - 1);
            let s = ((sy * w + sx) * 4) as usize;
            let d = ((y * pw + x) * 4) as usize;
            out[d..d + 4].copy_from_slice(&src[s..s + 4]);
        }
    }
    (out, pw, ph)
}

fn bc7_settings(quality: u32, has_alpha: bool) -> intel_tex_2::bc7::EncodeSettings {
    use intel_tex_2::bc7::*;
    match (quality, has_alpha) {
        (0, false) => opaque_ultra_fast_settings(),
        (1, false) => opaque_fast_settings(),
        (2, false) => opaque_basic_settings(),
        (_, false) => opaque_slow_settings(),
        (0, true) => alpha_ultra_fast_settings(),
        (1, true) => alpha_fast_settings(),
        (2, true) => alpha_basic_settings(),
        (_, true) => alpha_slow_settings(),
    }
}

pub fn compress(format: u32, quality: u32, src: &[u8], w: u32, h: u32, dst: &mut [u8]) -> Result<()> {
    if w == 0 || h == 0 {
        return Err("compress: zero size".into());
    }
    let size = compressed_size(format, w, h).ok_or_else(|| format!("unknown BC format {format} (use 1, 3 or 7)"))?;
    if src.len() < (w * h * 4) as usize {
        return Err("compress: input too small".into());
    }
    if dst.len() < size {
        return Err(format!("compress: output needs {size} bytes"));
    }
    let (px, pw, ph) = pad(src, w, h);
    let has_alpha = px.chunks_exact(4).any(|p| p[3] != 255);
    let bb = block_bytes(format).unwrap();
    let blocks_x = (pw / 4) as usize;
    let row_bytes = blocks_x * bb;
    // One strip = STRIP block rows; strips are independent.
    const STRIP: usize = 8;
    let settings = bc7_settings(quality, has_alpha);
    dst[..size].par_chunks_mut(row_bytes * STRIP).enumerate().for_each(|(i, out)| {
        let rows = out.len() / row_bytes;
        let y0 = i * STRIP * 4;
        let stride = pw * 4;
        let data = &px[y0 * stride as usize..(y0 + rows * 4) * stride as usize];
        let surface = intel_tex_2::RgbaSurface { data, width: pw, height: (rows * 4) as u32, stride };
        match format {
            BC1 => intel_tex_2::bc1::compress_blocks_into(&surface, out),
            BC3 => intel_tex_2::bc3::compress_blocks_into(&surface, out),
            _ => intel_tex_2::bc7::compress_blocks_into(&settings, &surface, out),
        }
    });
    let _ = ph;
    Ok(())
}

pub fn decompress(format: u32, src: &[u8], w: u32, h: u32, dst: &mut [u8]) -> Result<()> {
    let size = compressed_size(format, w, h).ok_or_else(|| format!("unknown BC format {format} (use 1, 3 or 7)"))?;
    if src.len() < size {
        return Err(format!("decompress: input needs {size} bytes"));
    }
    if dst.len() < (w * h * 4) as usize {
        return Err("decompress: output too small".into());
    }
    let bb = block_bytes(format).unwrap();
    let bx = w.div_ceil(4) as usize;
    let by = h.div_ceil(4) as usize;
    let row_px = (w * 4) as usize;
    // Decode block rows in parallel into a padded buffer, then crop.
    let pw = bx * 4;
    let mut padded = vec![0u8; pw * by * 4 * 4];
    padded.par_chunks_mut(pw * 4 * 4).enumerate().for_each(|(row, out)| {
        for x in 0..bx {
            let block = &src[(row * bx + x) * bb..(row * bx + x + 1) * bb];
            let o = &mut out[x * 16..];
            match format {
                BC1 => bcdec_rs::bc1(block, o, pw * 4),
                BC3 => bcdec_rs::bc3(block, o, pw * 4),
                _ => bcdec_rs::bc7(block, o, pw * 4),
            }
        }
    });
    for y in 0..h as usize {
        dst[y * row_px..(y + 1) * row_px].copy_from_slice(&padded[y * pw * 4..y * pw * 4 + row_px]);
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn gradient(w: u32, h: u32) -> Vec<u8> {
        let mut v = Vec::new();
        for y in 0..h {
            for x in 0..w {
                v.extend_from_slice(&[(x * 255 / w) as u8, (y * 255 / h) as u8, ((x + y) * 3) as u8, 255]);
            }
        }
        v
    }

    fn psnr(a: &[u8], b: &[u8]) -> f64 {
        let mse: f64 = a.iter().zip(b).map(|(x, y)| (*x as f64 - *y as f64).powi(2)).sum::<f64>() / a.len() as f64;
        if mse == 0.0 { 99.0 } else { 10.0 * (255.0f64 * 255.0 / mse).log10() }
    }

    #[test]
    fn round_trip_all_formats() {
        for (f, min) in [(BC1, 30.0), (BC3, 30.0), (BC7, 38.0)] {
            let (w, h) = (37, 21);
            let src = gradient(w, h);
            let mut c = vec![0u8; compressed_size(f, w, h).unwrap()];
            compress(f, 2, &src, w, h, &mut c).unwrap();
            let mut d = vec![0u8; (w * h * 4) as usize];
            decompress(f, &c, w, h, &mut d).unwrap();
            let p = psnr(&src, &d);
            assert!(p > min, "format {f}: psnr {p}");
        }
    }
}

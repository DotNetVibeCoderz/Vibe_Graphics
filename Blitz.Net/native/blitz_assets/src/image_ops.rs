//! PNG decode, resize and premultiply.

use rayon::prelude::*;

use crate::Result;

/// Decodes to RGBA8, optionally premultiplied. Returns (width, height, pixels).
pub fn decode(data: &[u8], premultiply_alpha: bool) -> Result<(u32, u32, Vec<u8>)> {
    let img = image::load_from_memory(data).map_err(|e| format!("image decode failed: {e}"))?;
    let rgba = img.into_rgba8();
    let (w, h) = rgba.dimensions();
    let mut px = rgba.into_raw();
    if premultiply_alpha {
        premultiply(&mut px);
    }
    Ok((w, h, px))
}

/// Premultiplies in place with the same rounding as Blitz.Net's `Color.Premultiplied` ((c * a + 127) / 255).
pub fn premultiply(px: &mut [u8]) {
    px.par_chunks_mut(4 * 4096).for_each(|chunk| {
        for p in chunk.chunks_exact_mut(4) {
            let a = p[3] as u32;
            if a == 255 {
                continue;
            }
            p[0] = ((p[0] as u32 * a + 127) / 255) as u8;
            p[1] = ((p[1] as u32 * a + 127) / 255) as u8;
            p[2] = ((p[2] as u32 * a + 127) / 255) as u8;
        }
    });
}

pub fn resize(src: &[u8], w: u32, h: u32, nw: u32, nh: u32, filter: u32, dst: &mut [u8]) -> Result<()> {
    if w == 0 || h == 0 || nw == 0 || nh == 0 {
        return Err("resize: zero size".into());
    }
    if src.len() < (w * h * 4) as usize || dst.len() < (nw * nh * 4) as usize {
        return Err("resize: buffer too small".into());
    }
    let img = image::RgbaImage::from_raw(w, h, src[..(w * h * 4) as usize].to_vec()).ok_or("resize: bad input")?;
    let f = match filter {
        0 => image::imageops::FilterType::Nearest,
        1 => image::imageops::FilterType::Triangle,
        2 => image::imageops::FilterType::CatmullRom,
        _ => image::imageops::FilterType::Lanczos3,
    };
    let out = image::imageops::resize(&img, nw, nh, f);
    dst[..(nw * nh * 4) as usize].copy_from_slice(out.as_raw());
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn premultiply_matches_managed_rounding() {
        let mut px = [200u8, 100, 50, 128, 10, 20, 30, 255];
        premultiply(&mut px);
        assert_eq!(&px[..4], &[((200 * 128 + 127) / 255) as u8, ((100 * 128 + 127) / 255) as u8, ((50 * 128 + 127) / 255) as u8, 128]);
        assert_eq!(&px[4..], &[10, 20, 30, 255]);
    }

    #[test]
    fn resize_halves() {
        let src = vec![255u8; 8 * 8 * 4];
        let mut dst = vec![0u8; 4 * 4 * 4];
        resize(&src, 8, 8, 4, 4, 1, &mut dst).unwrap();
        assert!(dst.iter().all(|&v| v == 255));
    }
}

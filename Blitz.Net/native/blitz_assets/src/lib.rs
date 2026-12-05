//! blitz_assets: native helpers for the Blitz.Net content pipeline, exposed through a flat C ABI.
//!
//! * Block compression for the GPU path: BC1, BC3 and BC7 (Intel ISPC Texture Compressor through
//!   `intel_tex_2`, MIT/Apache-2.0), and decompression of the same formats (`bcdec_rs`, MIT).
//! * Fast PNG decode (`image`), resize and premultiply, parallelised with `rayon`.
//! * Audio: decode OGG Vorbis, MP3 and WAV (`symphonia`, MPL-2.0), resample, encode WAV.
//!
//! Conventions (same as blitz_gpu / blitz_native):
//! * functions returning `i32` use 0 = success, -1 = error (message from `ba_last_error`), -2 = Rust panic.
//!   Panics never cross the FFI boundary.
//! * variable-size results come back as an opaque `Buffer` handle: read it with `ba_buffer_data` /
//!   `ba_buffer_len`, then free it with `ba_buffer_free`.
//! * pixels are RGBA8 (`R | G << 8 | B << 16 | A << 24` when read as little-endian u32: Blitz.Net's layout).
//!
//! Made by Gravicode Studios, led by Kang Fadhil.

pub mod audio;
pub mod bc;
pub mod image_ops;

use std::cell::RefCell;
use std::panic::{catch_unwind, AssertUnwindSafe};

/// API version: major << 16 | minor. The managed bindings refuse another major.
pub const API_VERSION: u32 = 1 << 16;

pub type Result<T> = std::result::Result<T, String>;

thread_local! {
    static LAST_ERROR: RefCell<String> = const { RefCell::new(String::new()) };
}

fn set_error(e: impl Into<String>) {
    LAST_ERROR.with(|l| *l.borrow_mut() = e.into());
}

fn guard<F: FnOnce() -> Result<i32>>(f: F) -> i32 {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(Ok(v)) => v,
        Ok(Err(e)) => {
            set_error(e);
            -1
        }
        Err(p) => {
            let msg = p
                .downcast_ref::<String>()
                .cloned()
                .or_else(|| p.downcast_ref::<&str>().map(|s| s.to_string()))
                .unwrap_or_else(|| "unknown panic".into());
            set_error(format!("panic in blitz_assets: {msg}"));
            -2
        }
    }
}

unsafe fn slice<'a, T>(p: *const T, n: usize) -> &'a [T] {
    if p.is_null() || n == 0 { &[] } else { unsafe { std::slice::from_raw_parts(p, n) } }
}

unsafe fn slice_mut<'a, T>(p: *mut T, n: usize) -> &'a mut [T] {
    if p.is_null() || n == 0 { &mut [] } else { unsafe { std::slice::from_raw_parts_mut(p, n) } }
}

/// An owned byte buffer handed to the managed side.
pub struct Buffer(pub Vec<u8>);

fn out_buffer(out: *mut *mut Buffer, data: Vec<u8>) -> Result<()> {
    if out.is_null() {
        return Err("null buffer out pointer".into());
    }
    unsafe { *out = Box::into_raw(Box::new(Buffer(data))) };
    Ok(())
}

fn floats_to_bytes(v: Vec<f32>) -> Vec<u8> {
    let mut out = Vec::with_capacity(v.len() * 4);
    for s in v {
        out.extend_from_slice(&s.to_le_bytes());
    }
    out
}

#[no_mangle]
pub extern "C" fn ba_version() -> u32 {
    API_VERSION
}

/// Copies the calling thread's last error (UTF-8) into `buf`; returns its full length in bytes.
#[no_mangle]
pub unsafe extern "C" fn ba_last_error(buf: *mut u8, cap: u32) -> u32 {
    LAST_ERROR.with(|l| {
        let s = l.borrow();
        let bytes = s.as_bytes();
        let n = bytes.len().min(cap as usize);
        if !buf.is_null() && n > 0 {
            unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), buf, n) };
        }
        bytes.len() as u32
    })
}

#[no_mangle]
pub unsafe extern "C" fn ba_buffer_data(b: *const Buffer) -> *const u8 {
    match unsafe { b.as_ref() } {
        Some(b) => b.0.as_ptr(),
        None => std::ptr::null(),
    }
}

#[no_mangle]
pub unsafe extern "C" fn ba_buffer_len(b: *const Buffer) -> u64 {
    unsafe { b.as_ref() }.map_or(0, |b| b.0.len() as u64)
}

#[no_mangle]
pub unsafe extern "C" fn ba_buffer_free(b: *mut Buffer) {
    if !b.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| drop(unsafe { Box::from_raw(b) })));
    }
}

// ---------------------------------------------------------------------- images

/// Decodes an encoded image (PNG) into RGBA8. `premultiply` != 0 multiplies color by alpha (Blitz.Net's
/// texture layout). Returns the pixels as a buffer of `width * height * 4` bytes.
#[no_mangle]
pub unsafe extern "C" fn ba_image_decode(data: *const u8, len: u64, premultiply: u32, out_w: *mut u32, out_h: *mut u32, out: *mut *mut Buffer) -> i32 {
    guard(|| {
        let (w, h, px) = image_ops::decode(unsafe { slice(data, len as usize) }, premultiply != 0)?;
        unsafe {
            if let Some(o) = out_w.as_mut() {
                *o = w;
            }
            if let Some(o) = out_h.as_mut() {
                *o = h;
            }
        }
        out_buffer(out, px)?;
        Ok(0)
    })
}

/// Decodes `count` images in parallel (rayon). `datas[i]`/`lens[i]` describe each input; results land in
/// `out_w[i]`, `out_h[i]`, `out[i]`. Returns 0 when every image decoded; on error all buffers created so far are
/// still returned (null for failures) and the message names the first failing index.
#[no_mangle]
pub unsafe extern "C" fn ba_image_decode_batch(
    count: u32,
    datas: *const *const u8,
    lens: *const u64,
    premultiply: u32,
    out_w: *mut u32,
    out_h: *mut u32,
    out: *mut *mut Buffer,
) -> i32 {
    guard(|| {
        use rayon::prelude::*;
        let n = count as usize;
        let ptrs = unsafe { slice(datas, n) };
        let lens = unsafe { slice(lens, n) };
        if ptrs.len() != n || lens.len() != n {
            return Err("null batch arrays".into());
        }
        // Raw pointers are not Send; carry them as usize across the rayon boundary.
        let inputs: Vec<(usize, usize)> = ptrs.iter().zip(lens).map(|(p, l)| (*p as usize, *l as usize)).collect();
        let results: Vec<Result<(u32, u32, Vec<u8>)>> = inputs
            .par_iter()
            .map(|&(p, l)| image_ops::decode(unsafe { slice(p as *const u8, l) }, premultiply != 0))
            .collect();
        let ws = unsafe { slice_mut(out_w, n) };
        let hs = unsafe { slice_mut(out_h, n) };
        let os = unsafe { slice_mut(out, n) };
        let mut first_error: Option<String> = None;
        for (i, r) in results.into_iter().enumerate() {
            match r {
                Ok((w, h, px)) => {
                    if i < ws.len() {
                        ws[i] = w;
                    }
                    if i < hs.len() {
                        hs[i] = h;
                    }
                    if i < os.len() {
                        os[i] = Box::into_raw(Box::new(Buffer(px)));
                    }
                }
                Err(e) => {
                    if i < os.len() {
                        os[i] = std::ptr::null_mut();
                    }
                    if first_error.is_none() {
                        first_error = Some(format!("image {i}: {e}"));
                    }
                }
            }
        }
        match first_error {
            Some(e) => Err(e),
            None => Ok(0),
        }
    })
}

/// Resizes RGBA8 pixels (premultiplied input gives correct filtering at edges). filter: 0 nearest,
/// 1 triangle (bilinear), 2 Catmull-Rom, 3 Lanczos3. `out` must hold `nw * nh * 4` bytes.
#[no_mangle]
pub unsafe extern "C" fn ba_image_resize(rgba: *const u8, w: u32, h: u32, nw: u32, nh: u32, filter: u32, out: *mut u8) -> i32 {
    guard(|| {
        let src = unsafe { slice(rgba, (w as usize) * (h as usize) * 4) };
        let dst = unsafe { slice_mut(out, (nw as usize) * (nh as usize) * 4) };
        image_ops::resize(src, w, h, nw, nh, filter, dst)?;
        Ok(0)
    })
}

/// Premultiplies RGBA8 pixels in place (parallel).
#[no_mangle]
pub unsafe extern "C" fn ba_premultiply(rgba: *mut u8, len: u64) -> i32 {
    guard(|| {
        image_ops::premultiply(unsafe { slice_mut(rgba, len as usize) });
        Ok(0)
    })
}

// ---------------------------------------------------------------------- block compression

/// Size in bytes of a `width` x `height` image in `format` (1 = BC1, 3 = BC3, 7 = BC7), or 0 when unknown.
#[no_mangle]
pub extern "C" fn ba_bc_size(format: u32, width: u32, height: u32) -> u64 {
    bc::compressed_size(format, width, height).unwrap_or(0) as u64
}

/// Compresses RGBA8 pixels. quality: 0 fastest .. 3 best (BC7 only; BC1/BC3 have one mode). Any size works:
/// edges are padded by clamping. `out` must hold `ba_bc_size(format, width, height)` bytes.
#[no_mangle]
pub unsafe extern "C" fn ba_bc_compress(format: u32, quality: u32, rgba: *const u8, width: u32, height: u32, out: *mut u8, cap: u64) -> i32 {
    guard(|| {
        let src = unsafe { slice(rgba, (width as usize) * (height as usize) * 4) };
        let dst = unsafe { slice_mut(out, cap as usize) };
        bc::compress(format, quality, src, width, height, dst)?;
        Ok(0)
    })
}

/// Decompresses BC1/BC3/BC7 blocks into RGBA8 (`out` holds `width * height * 4` bytes).
#[no_mangle]
pub unsafe extern "C" fn ba_bc_decompress(format: u32, data: *const u8, len: u64, width: u32, height: u32, out: *mut u8) -> i32 {
    guard(|| {
        let src = unsafe { slice(data, len as usize) };
        let dst = unsafe { slice_mut(out, (width as usize) * (height as usize) * 4) };
        bc::decompress(format, src, width, height, dst)?;
        Ok(0)
    })
}

// ---------------------------------------------------------------------- audio

/// Decodes OGG Vorbis, MP3 or WAV into interleaved f32 samples (buffer of little-endian f32).
/// `hint` is an optional file extension ("ogg", "mp3", "wav") that speeds up probing.
#[no_mangle]
pub unsafe extern "C" fn ba_audio_decode(
    data: *const u8,
    len: u64,
    hint: *const u8,
    hint_len: u32,
    out_channels: *mut u32,
    out_rate: *mut u32,
    out: *mut *mut Buffer,
) -> i32 {
    guard(|| {
        let bytes = unsafe { slice(data, len as usize) }.to_vec();
        let hint = std::str::from_utf8(unsafe { slice(hint, hint_len as usize) }).unwrap_or("");
        let (channels, rate, samples) = audio::decode(bytes, hint)?;
        unsafe {
            if let Some(o) = out_channels.as_mut() {
                *o = channels;
            }
            if let Some(o) = out_rate.as_mut() {
                *o = rate;
            }
        }
        out_buffer(out, floats_to_bytes(samples))?;
        Ok(0)
    })
}

/// Resamples interleaved f32 audio from `src_rate` to `dst_rate` (windowed-sinc, 16 taps).
#[no_mangle]
pub unsafe extern "C" fn ba_audio_resample(samples: *const f32, frames: u64, channels: u32, src_rate: u32, dst_rate: u32, out: *mut *mut Buffer) -> i32 {
    guard(|| {
        let src = unsafe { slice(samples, frames as usize * channels as usize) };
        let r = audio::resample(src, channels as usize, src_rate, dst_rate)?;
        out_buffer(out, floats_to_bytes(r))?;
        Ok(0)
    })
}

/// Encodes interleaved f32 audio as a RIFF WAV file. bits: 16 (PCM) or 32 (IEEE float).
#[no_mangle]
pub unsafe extern "C" fn ba_wav_encode(samples: *const f32, frames: u64, channels: u32, rate: u32, bits: u32, out: *mut *mut Buffer) -> i32 {
    guard(|| {
        let src = unsafe { slice(samples, frames as usize * channels as usize) };
        out_buffer(out, audio::encode_wav(src, channels as u16, rate, bits)?)?;
        Ok(0)
    })
}

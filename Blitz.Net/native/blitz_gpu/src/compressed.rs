//! Block-compressed (BC1 / BC3 / BC7) source textures, as produced by the Blitz.Net content pipeline.
//!
//! When the device has `TEXTURE_COMPRESSION_BC` the blocks are uploaded as-is (4-8x less VRAM and bandwidth);
//! otherwise they are decoded to RGBA8 on the CPU (bcdec_rs) and uploaded like any texture.

use crate::gpu::{make_texture, source_usage, Gpu, Result, LDR_FORMAT};

fn block_bytes(format: u32) -> Result<(u32, wgpu::TextureFormat)> {
    match format {
        1 => Ok((8, wgpu::TextureFormat::Bc1RgbaUnorm)),
        3 => Ok((16, wgpu::TextureFormat::Bc3RgbaUnorm)),
        7 => Ok((16, wgpu::TextureFormat::Bc7RgbaUnorm)),
        _ => Err(format!("unknown BC format {format} (use 1, 3 or 7)")),
    }
}

/// Decodes BC blocks to tightly packed RGBA8 (`width * height * 4`).
pub fn decode(format: u32, data: &[u8], width: u32, height: u32) -> Result<Vec<u8>> {
    let (bb, _) = block_bytes(format)?;
    let (bx, by) = (width.div_ceil(4) as usize, height.div_ceil(4) as usize);
    if data.len() < bx * by * bb as usize {
        return Err("compressed data is too short".into());
    }
    let pw = bx * 4;
    let mut padded = vec![0u8; pw * by * 4 * 4];
    for y in 0..by {
        for x in 0..bx {
            let i = (y * bx + x) * bb as usize;
            let block = &data[i..i + bb as usize];
            let out = &mut padded[(y * 4 * pw + x * 4) * 4..];
            match format {
                1 => bcdec_rs::bc1(block, out, pw * 4),
                3 => bcdec_rs::bc3(block, out, pw * 4),
                _ => bcdec_rs::bc7(block, out, pw * 4),
            }
        }
    }
    let row = (width * 4) as usize;
    let mut out = vec![0u8; row * height as usize];
    for y in 0..height as usize {
        out[y * row..(y + 1) * row].copy_from_slice(&padded[y * pw * 4..y * pw * 4 + row]);
    }
    Ok(out)
}

impl Gpu {
    pub fn bc_supported(&self) -> bool {
        self.device.features().contains(wgpu::Features::TEXTURE_COMPRESSION_BC)
    }

    /// Returns true when the texture stayed compressed, false when it was decompressed.
    pub fn texture_upload_bc(&mut self, id: u32, width: u32, height: u32, format: u32, data: &[u8]) -> Result<bool> {
        if id == 0 || width == 0 || height == 0 {
            return Err("invalid compressed texture".into());
        }
        let (bb, tf) = block_bytes(format)?;
        let (bx, by) = (width.div_ceil(4), height.div_ceil(4));
        if data.len() < (bx * by * bb) as usize {
            return Err("compressed data is too short".into());
        }
        if self.bc_supported() {
            // BC textures must be a whole number of blocks; the sprite shader only reads inside the source rect.
            let tex = make_texture(&self.device, "blitz.texture.bc", bx * 4, by * 4, tf, source_usage());
            self.queue.write_texture(
                wgpu::TexelCopyTextureInfo { texture: &tex.texture, mip_level: 0, origin: wgpu::Origin3d::ZERO, aspect: wgpu::TextureAspect::All },
                &data[..(bx * by * bb) as usize],
                wgpu::TexelCopyBufferLayout { offset: 0, bytes_per_row: Some(bx * bb), rows_per_image: Some(by) },
                wgpu::Extent3d { width: bx * 4, height: by * 4, depth_or_array_layers: 1 },
            );
            self.texture_insert(id, tex);
            self.check()?;
            return Ok(true);
        }
        let rgba = decode(format, data, width, height)?;
        let tex = make_texture(&self.device, "blitz.texture", width, height, LDR_FORMAT, source_usage());
        self.queue.write_texture(
            wgpu::TexelCopyTextureInfo { texture: &tex.texture, mip_level: 0, origin: wgpu::Origin3d::ZERO, aspect: wgpu::TextureAspect::All },
            &rgba,
            wgpu::TexelCopyBufferLayout { offset: 0, bytes_per_row: Some(width * 4), rows_per_image: Some(height) },
            wgpu::Extent3d { width, height, depth_or_array_layers: 1 },
        );
        self.texture_insert(id, tex);
        self.check()?;
        Ok(false)
    }
}

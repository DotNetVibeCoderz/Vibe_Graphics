//! Getting frames back to the CPU.
//!
//! [`Renderer::read_pixels`] returns the frame that was just drawn, and to do
//! that it has to wait until the GPU has finished it: CPU and GPU take turns.
//! [`Renderer::read_pixels_pipelined`] hands out the frame before that one
//! instead, which the GPU finished while the CPU was preparing the next. The
//! two then work at the same time, at the price of one frame of delay.

use super::Renderer;
use crate::error::{Error, Result};
use std::sync::mpsc::{Receiver, channel};

type MapResult = std::result::Result<(), wgpu::BufferAsyncError>;

/// A frame on its way from the GPU.
struct InFlight {
    buffer: wgpu::Buffer,
    width: u32,
    height: u32,
    submission: wgpu::SubmissionIndex,
    /// None once the buffer is mapped.
    mapped: Option<Receiver<MapResult>>,
}

#[derive(Default)]
pub(super) struct PipelinedReadback {
    previous: Option<InFlight>,
    spare: Option<wgpu::Buffer>,
}

fn padded_row(width: u32) -> u32 {
    (width * 4).next_multiple_of(wgpu::COPY_BYTES_PER_ROW_ALIGNMENT)
}

impl Renderer {
    /// Copies the offscreen target back to the CPU as tightly packed RGBA8.
    /// Only available on renderers created with [`Renderer::new_offscreen`].
    pub fn read_pixels(&mut self) -> Result<Vec<u8>> {
        // One readback buffer, kept and reused while the size stays the same.
        // A host that reads every frame would otherwise allocate and free a
        // frame's worth of mappable memory each time, which on mobile drivers
        // costs more than the copy itself.
        let spare = self.readback.take();
        let mut frame = self.start_readback(spare)?;
        let mut pixels = vec![0; (frame.width * frame.height * 4) as usize];
        self.finish_readback(&mut frame, &mut pixels)?;
        frame.buffer.unmap();
        self.readback = Some(frame.buffer);
        Ok(pixels)
    }

    /// Starts copying the frame just drawn and writes the one before it into
    /// `destination`, as tightly packed RGBA8. The first frame, and the first
    /// one after a resize, has nothing before it and is waited for, so there
    /// is always a picture. Returns the number of bytes written.
    ///
    /// Call it once per rendered frame.
    pub fn read_pixels_pipelined(&mut self, destination: &mut [u8]) -> Result<usize> {
        let spare = self.pipelined.spare.take();
        let mut latest = self.start_readback(spare)?;
        let previous = self
            .pipelined
            .previous
            .take()
            .filter(|frame| frame.width == latest.width && frame.height == latest.height);
        let written = match previous {
            Some(mut frame) => {
                let written = self.finish_readback(&mut frame, destination)?;
                frame.buffer.unmap();
                self.pipelined.spare = Some(frame.buffer);
                written
            }
            // Stays mapped, and is handed out once more by the next call.
            None => self.finish_readback(&mut latest, destination)?,
        };
        self.pipelined.previous = Some(latest);
        Ok(written)
    }

    fn start_readback(&self, spare: Option<wgpu::Buffer>) -> Result<InFlight> {
        let texture = self
            .targets
            .offscreen
            .as_ref()
            .ok_or(Error::Surface("renderer is not offscreen".into()))?;
        let (width, height) = (self.config.width, self.config.height);
        let padded = padded_row(width);
        let size = u64::from(padded) * u64::from(height);
        let buffer = spare
            .filter(|buffer| buffer.size() == size)
            .unwrap_or_else(|| {
                self.device.create_buffer(&wgpu::BufferDescriptor {
                    label: Some("threenet.readback"),
                    size,
                    usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
                    mapped_at_creation: false,
                })
            });
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("threenet.readback.encoder"),
            });
        encoder.copy_texture_to_buffer(
            wgpu::TexelCopyTextureInfo {
                texture,
                mip_level: 0,
                origin: wgpu::Origin3d::ZERO,
                aspect: wgpu::TextureAspect::All,
            },
            wgpu::TexelCopyBufferInfo {
                buffer: &buffer,
                layout: wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(padded),
                    rows_per_image: Some(height),
                },
            },
            wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
        );
        let submission = self.queue.submit(Some(encoder.finish()));
        let (sender, receiver) = channel();
        buffer
            .slice(..)
            .map_async(wgpu::MapMode::Read, move |result| {
                let _ = sender.send(result);
            });
        Ok(InFlight {
            buffer,
            width,
            height,
            submission,
            mapped: Some(receiver),
        })
    }

    /// Waits for a frame, but for nothing submitted after it, and copies it out.
    fn finish_readback(&self, frame: &mut InFlight, destination: &mut [u8]) -> Result<usize> {
        let unpadded = (frame.width * 4) as usize;
        let written = unpadded * frame.height as usize;
        if destination.len() < written {
            return Err(Error::Surface("pixel buffer is too small".into()));
        }
        if let Some(receiver) = frame.mapped.take() {
            self.device
                .poll(wgpu::PollType::Wait {
                    submission_index: Some(frame.submission.clone()),
                    timeout: None,
                })
                .map_err(|e| Error::Device(e.to_string()))?;
            receiver
                .recv()
                .map_err(|e| Error::Device(e.to_string()))?
                .map_err(|e| Error::Device(e.to_string()))?;
        }
        let data = frame
            .buffer
            .slice(..)
            .get_mapped_range()
            .map_err(|e| Error::Device(e.to_string()))?;
        for (row, target) in data
            .chunks_exact(padded_row(frame.width) as usize)
            .zip(destination.chunks_exact_mut(unpadded))
        {
            target.copy_from_slice(&row[..unpadded]);
        }
        Ok(written)
    }
}

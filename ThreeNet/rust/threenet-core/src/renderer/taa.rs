//! Temporal Anti-Aliasing (TAA) with 16-phase Halton (2, 3) projection jitter,
//! depth-based reprojection and 3x3 YCoCg variance clipping.

use bytemuck::{Pod, Zeroable};
use wgpu::util::DeviceExt;

use crate::math::{Mat4, Vec2};
use crate::renderer::pipeline::HDR_FORMAT;

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
struct TaaUniform {
    inverse_view_projection: [[f32; 4]; 4],
    previous_view_projection: [[f32; 4]; 4],
    params: [f32; 4],
    extra: [f32; 4],
}

/// User facing TAA settings.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct TaaSettings {
    pub enabled: bool,
    /// Weight of the new frame (`0.05..0.5`; lower = smoother, higher = more responsive).
    pub blend_factor: f32,
    /// Post-resolve sharpening (`0..1`).
    pub sharpness: f32,
}

impl Default for TaaSettings {
    fn default() -> Self {
        Self {
            enabled: false,
            blend_factor: 0.12,
            sharpness: 0.25,
        }
    }
}

/// Halton radical inverse for subpixel jitter generation.
fn halton(mut index: u32, base: u32) -> f32 {
    let mut f = 1.0f32;
    let mut r = 0.0f32;
    let bf = base as f32;
    while index > 0 {
        f /= bf;
        r += f * (index % base) as f32;
        index /= base;
    }
    r
}

/// Returns the subpixel jitter offset in pixels `[-0.5, 0.5]^2` for `frame_index`.
pub fn halton_jitter_pixels(frame_index: u32) -> Vec2 {
    let phase = (frame_index % 16) + 1;
    Vec2::new(halton(phase, 2) - 0.5, halton(phase, 3) - 0.5)
}

/// Applies subpixel jitter (in pixels) to a perspective or orthographic projection matrix.
pub fn jitter_projection(mut projection: Mat4, is_perspective: bool, width: u32, height: u32, jitter_px: Vec2) -> Mat4 {
    let dx = jitter_px.x * 2.0 / width.max(1) as f32;
    let dy = -jitter_px.y * 2.0 / height.max(1) as f32;
    if is_perspective {
        projection.z_axis.x -= dx;
        projection.z_axis.y -= dy;
    } else {
        projection.w_axis.x += dx;
        projection.w_axis.y += dy;
    }
    projection
}

pub struct Taa {
    layout: wgpu::BindGroupLayout,
    pipeline: wgpu::RenderPipeline,
    sampler: wgpu::Sampler,
    uniform: wgpu::Buffer,
    history: Option<(u32, u32, [wgpu::TextureView; 2])>,
    write_index: usize,
    history_valid: bool,
    frame_index: u32,
}

impl std::fmt::Debug for Taa {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Taa")
            .field("history_valid", &self.history_valid)
            .field("frame_index", &self.frame_index)
            .finish()
    }
}

impl Taa {
    pub fn new(device: &wgpu::Device) -> Self {
        let layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("threenet.layout.taa"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 2,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: false },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 3,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 4,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: wgpu::BufferSize::new(size_of::<TaaUniform>() as u64),
                    },
                    count: None,
                },
            ],
        });

        let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("threenet.shader.taa"),
            source: wgpu::ShaderSource::Wgsl(include_str!("../shaders/taa.wgsl").into()),
        });
        let pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("threenet.pipeline_layout.taa"),
            bind_group_layouts: &[Some(&layout)],
            immediate_size: 0,
        });
        let pipeline = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("threenet.pipeline.taa"),
            layout: Some(&pl),
            vertex: wgpu::VertexState {
                module: &shader,
                entry_point: Some("vs_fullscreen"),
                buffers: &[],
                compilation_options: Default::default(),
            },
            fragment: Some(wgpu::FragmentState {
                module: &shader,
                entry_point: Some("fs_taa"),
                targets: &[Some(wgpu::ColorTargetState {
                    format: HDR_FORMAT,
                    blend: None,
                    write_mask: wgpu::ColorWrites::ALL,
                })],
                compilation_options: Default::default(),
            }),
            primitive: wgpu::PrimitiveState::default(),
            depth_stencil: None,
            multisample: wgpu::MultisampleState::default(),
            multiview_mask: None,
            cache: None,
        });

        let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("threenet.taa.sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            ..Default::default()
        });
        let uniform = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.taa.uniform"),
            contents: bytemuck::bytes_of(&TaaUniform::zeroed()),
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
        });

        Self {
            layout,
            pipeline,
            sampler,
            uniform,
            history: None,
            write_index: 0,
            history_valid: false,
            frame_index: 0,
        }
    }

    pub fn next_jitter(&mut self) -> Vec2 {
        let j = halton_jitter_pixels(self.frame_index);
        self.frame_index = self.frame_index.wrapping_add(1);
        j
    }

    pub fn reset(&mut self) {
        self.history_valid = false;
    }

    fn ensure_history(&mut self, device: &wgpu::Device, width: u32, height: u32) {
        if let Some((w, h, _)) = &self.history
            && *w == width
            && *h == height
        {
            return;
        }
        let make = |label: &str| {
            device
                .create_texture(&wgpu::TextureDescriptor {
                    label: Some(label),
                    size: wgpu::Extent3d {
                        width: width.max(1),
                        height: height.max(1),
                        depth_or_array_layers: 1,
                    },
                    mip_level_count: 1,
                    sample_count: 1,
                    dimension: wgpu::TextureDimension::D2,
                    format: HDR_FORMAT,
                    usage: wgpu::TextureUsages::RENDER_ATTACHMENT
                        | wgpu::TextureUsages::TEXTURE_BINDING,
                    view_formats: &[],
                })
                .create_view(&wgpu::TextureViewDescriptor::default())
        };
        self.history = Some((
            width,
            height,
            [make("threenet.taa.history.a"), make("threenet.taa.history.b")],
        ));
        self.history_valid = false;
    }

    #[allow(clippy::too_many_arguments)]
    pub fn run<'a>(
        &'a mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        encoder: &mut wgpu::CommandEncoder,
        hdr: &'a wgpu::TextureView,
        depth: Option<&wgpu::TextureView>,
        view_projection: &Mat4,
        previous_view_projection: &Mat4,
        width: u32,
        height: u32,
        settings: &TaaSettings,
    ) -> &'a wgpu::TextureView {
        if !settings.enabled {
            self.history_valid = false;
            return hdr;
        }
        let Some(depth) = depth else {
            return hdr;
        };

        self.ensure_history(device, width, height);
        let read_idx = 1 - self.write_index;
        let write_idx = self.write_index;

        queue.write_buffer(
            &self.uniform,
            0,
            bytemuck::bytes_of(&TaaUniform {
                inverse_view_projection: view_projection.inverse().to_cols_array_2d(),
                previous_view_projection: previous_view_projection.to_cols_array_2d(),
                params: [
                    1.0 / width.max(1) as f32,
                    1.0 / height.max(1) as f32,
                    settings.blend_factor.clamp(0.02, 1.0),
                    if self.history_valid { 1.0 } else { 0.0 },
                ],
                extra: [settings.sharpness.clamp(0.0, 1.0), 0.0, 0.0, 0.0],
            }),
        );

        let (_, _, views) = self.history.as_ref().expect("history created above");
        let prev_view = &views[read_idx];
        let curr_out = &views[write_idx];

        let bind_group = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("threenet.bind_group.taa"),
            layout: &self.layout,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(hdr),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::TextureView(prev_view),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: wgpu::BindingResource::TextureView(depth),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: wgpu::BindingResource::Sampler(&self.sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 4,
                    resource: self.uniform.as_entire_binding(),
                },
            ],
        });

        let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
            label: Some("threenet.pass.taa"),
            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                view: curr_out,
                depth_slice: None,
                resolve_target: None,
                ops: wgpu::Operations {
                    load: wgpu::LoadOp::Clear(wgpu::Color::BLACK),
                    store: wgpu::StoreOp::Store,
                },
            })],
            depth_stencil_attachment: None,
            timestamp_writes: None,
            occlusion_query_set: None,
            multiview_mask: None,
        });
        pass.set_pipeline(&self.pipeline);
        pass.set_bind_group(0, &bind_group, &[]);
        pass.draw(0..3, 0..1);
        drop(pass);

        self.history_valid = true;
        self.write_index = 1 - self.write_index;
        &self.history.as_ref().expect("history exists").2[write_idx]
    }
}

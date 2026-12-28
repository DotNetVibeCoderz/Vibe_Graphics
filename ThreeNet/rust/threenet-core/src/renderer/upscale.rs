//! Smart resolution upscaling:
//! - [`UpscalingMode::Bilinear`]: fast linear upsample from render scale.
//! - [`UpscalingMode::Fsr1`]: AMD FidelityFX Super Resolution 1.0 (EASU + RCAS).
//! - [`UpscalingMode::Temporal`]: Temporal Super Resolution (TAAU + RCAS) using
//!   Halton-jittered low-res frames accumulated into a native-resolution history.

use bytemuck::{Pod, Zeroable};
use wgpu::util::DeviceExt;

use crate::math::{Mat4, Vec2};
use crate::renderer::pipeline::HDR_FORMAT;
use crate::renderer::taa::halton_jitter_pixels;

/// Upscaling algorithm applied when rendering below native resolution.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[repr(u32)]
pub enum UpscalingMode {
    /// Native resolution (100% render scale).
    #[default]
    Off = 0,
    /// Render at `render_scale` and upsample bilinearly.
    Bilinear = 1,
    /// AMD FSR 1.0: Edge-Adaptive Spatial Upsampling (EASU) + Robust Contrast-Adaptive Sharpening (RCAS).
    Fsr1 = 2,
    /// Temporal Super Resolution (TAAU): accumulates subpixel-jittered low-res frames
    /// into a full-resolution history buffer with depth reprojection and RCAS sharpening.
    Temporal = 3,
}

impl UpscalingMode {
    pub fn from_u32(value: u32) -> Self {
        match value {
            1 => UpscalingMode::Bilinear,
            2 => UpscalingMode::Fsr1,
            3 => UpscalingMode::Temporal,
            _ => UpscalingMode::Off,
        }
    }
}

/// User facing upscaling settings.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct UpscalingSettings {
    pub mode: UpscalingMode,
    /// Internal 3D render resolution multiplier (`0.25..1.0`).
    pub render_scale: f32,
    /// RCAS sharpening strength (`0..1`).
    pub sharpness: f32,
}

impl Default for UpscalingSettings {
    fn default() -> Self {
        Self {
            mode: UpscalingMode::Off,
            render_scale: 1.0,
            sharpness: 0.5,
        }
    }
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
struct UpscaleUniform {
    inverse_view_projection: [[f32; 4]; 4],
    previous_view_projection: [[f32; 4]; 4],
    sizes: [f32; 4],
    params: [f32; 4],
}

pub struct Upscaler {
    layout: wgpu::BindGroupLayout,
    bilinear_pipeline: wgpu::RenderPipeline,
    easu_pipeline: wgpu::RenderPipeline,
    rcas_pipeline: wgpu::RenderPipeline,
    taau_pipeline: wgpu::RenderPipeline,
    sampler: wgpu::Sampler,
    uniform: wgpu::Buffer,
    targets: Option<(u32, u32, wgpu::TextureView, wgpu::TextureView, [wgpu::TextureView; 2])>,
    write_index: usize,
    history_valid: bool,
    frame_index: u32,
}

impl std::fmt::Debug for Upscaler {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Upscaler")
            .field("history_valid", &self.history_valid)
            .finish()
    }
}

impl Upscaler {
    pub fn new(device: &wgpu::Device) -> Self {
        let layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("threenet.layout.upscale"),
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
                        min_binding_size: wgpu::BufferSize::new(size_of::<UpscaleUniform>() as u64),
                    },
                    count: None,
                },
            ],
        });

        let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("threenet.shader.upscale"),
            source: wgpu::ShaderSource::Wgsl(include_str!("../shaders/upscale.wgsl").into()),
        });
        let pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("threenet.pipeline_layout.upscale"),
            bind_group_layouts: &[Some(&layout)],
            immediate_size: 0,
        });
        let make = |label: &str, entry: &str| {
            device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                label: Some(label),
                layout: Some(&pl),
                vertex: wgpu::VertexState {
                    module: &shader,
                    entry_point: Some("vs_fullscreen"),
                    buffers: &[],
                    compilation_options: Default::default(),
                },
                fragment: Some(wgpu::FragmentState {
                    module: &shader,
                    entry_point: Some(entry),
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
            })
        };

        let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("threenet.upscale.sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            ..Default::default()
        });
        let uniform = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.upscale.uniform"),
            contents: bytemuck::bytes_of(&UpscaleUniform::zeroed()),
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
        });

        Self {
            layout,
            bilinear_pipeline: make("threenet.pipeline.upscale.bilinear", "fs_bilinear"),
            easu_pipeline: make("threenet.pipeline.upscale.easu", "fs_fsr_easu"),
            rcas_pipeline: make("threenet.pipeline.upscale.rcas", "fs_fsr_rcas"),
            taau_pipeline: make("threenet.pipeline.upscale.taau", "fs_taau"),
            sampler,
            uniform,
            targets: None,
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

    fn ensure_targets(&mut self, device: &wgpu::Device, width: u32, height: u32) {
        if let Some((w, h, _, _, _)) = &self.targets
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
        self.targets = Some((
            width,
            height,
            make("threenet.upscale.stage"),
            make("threenet.upscale.out"),
            [
                make("threenet.upscale.history.a"),
                make("threenet.upscale.history.b"),
            ],
        ));
        self.history_valid = false;
    }

    #[allow(clippy::too_many_arguments)]
    pub fn run<'a>(
        &'a mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        encoder: &mut wgpu::CommandEncoder,
        src_hdr: &'a wgpu::TextureView,
        depth: Option<&wgpu::TextureView>,
        view_projection: &Mat4,
        previous_view_projection: &Mat4,
        render_width: u32,
        render_height: u32,
        output_width: u32,
        output_height: u32,
        jitter_px: Vec2,
        settings: &UpscalingSettings,
    ) -> &'a wgpu::TextureView {
        let needs_upscale = settings.mode != UpscalingMode::Off
            && (render_width != output_width
                || render_height != output_height
                || settings.mode == UpscalingMode::Temporal
                || (settings.mode == UpscalingMode::Fsr1 && settings.sharpness > 0.001));
        if !needs_upscale {
            self.history_valid = false;
            return src_hdr;
        }

        self.ensure_targets(device, output_width, output_height);
        let depth_view = depth.unwrap_or(src_hdr);

        queue.write_buffer(
            &self.uniform,
            0,
            bytemuck::bytes_of(&UpscaleUniform {
                inverse_view_projection: view_projection.inverse().to_cols_array_2d(),
                previous_view_projection: previous_view_projection.to_cols_array_2d(),
                sizes: [
                    render_width.max(1) as f32,
                    render_height.max(1) as f32,
                    output_width.max(1) as f32,
                    output_height.max(1) as f32,
                ],
                params: [
                    settings.sharpness.clamp(0.0, 1.0),
                    jitter_px.x,
                    jitter_px.y,
                    if self.history_valid && depth.is_some() {
                        1.0
                    } else {
                        0.0
                    },
                ],
            }),
        );

        let bind = |device: &wgpu::Device, a: &wgpu::TextureView, b: &wgpu::TextureView| {
            device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("threenet.bind_group.upscale"),
                layout: &self.layout,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::TextureView(a),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(b),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: wgpu::BindingResource::TextureView(depth_view),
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
            })
        };

        let draw_pass = |encoder: &mut wgpu::CommandEncoder,
                         label: &str,
                         target: &wgpu::TextureView,
                         pipeline: &wgpu::RenderPipeline,
                         bg: &wgpu::BindGroup| {
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some(label),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: target,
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
            pass.set_pipeline(pipeline);
            pass.set_bind_group(0, bg, &[]);
            pass.draw(0..3, 0..1);
        };

        let (_, _, stage, out, history) = self.targets.as_ref().expect("targets created above");
        match settings.mode {
            UpscalingMode::Bilinear => {
                self.history_valid = false;
                let bg = bind(device, src_hdr, src_hdr);
                draw_pass(
                    encoder,
                    "threenet.pass.upscale.bilinear",
                    out,
                    &self.bilinear_pipeline,
                    &bg,
                );
                &self.targets.as_ref().expect("targets exist").3
            }
            UpscalingMode::Fsr1 => {
                self.history_valid = false;
                let bg_easu = bind(device, src_hdr, src_hdr);
                draw_pass(
                    encoder,
                    "threenet.pass.upscale.fsr1.easu",
                    stage,
                    &self.easu_pipeline,
                    &bg_easu,
                );
                let bg_rcas = bind(device, stage, stage);
                draw_pass(
                    encoder,
                    "threenet.pass.upscale.fsr1.rcas",
                    out,
                    &self.rcas_pipeline,
                    &bg_rcas,
                );
                &self.targets.as_ref().expect("targets exist").3
            }
            UpscalingMode::Temporal => {
                let read_idx = 1 - self.write_index;
                let write_idx = self.write_index;
                let bg_taau = bind(device, src_hdr, &history[read_idx]);
                draw_pass(
                    encoder,
                    "threenet.pass.upscale.taau",
                    &history[write_idx],
                    &self.taau_pipeline,
                    &bg_taau,
                );
                let bg_rcas = bind(device, &history[write_idx], &history[write_idx]);
                draw_pass(
                    encoder,
                    "threenet.pass.upscale.taau.rcas",
                    out,
                    &self.rcas_pipeline,
                    &bg_rcas,
                );
                self.history_valid = true;
                self.write_index = 1 - self.write_index;
                &self.targets.as_ref().expect("targets exist").3
            }
            UpscalingMode::Off => src_hdr,
        }
    }
}

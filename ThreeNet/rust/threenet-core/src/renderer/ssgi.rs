//! Screen-Space Global Illumination (SSGI).
//!
//! Computes dynamic single-bounce diffuse indirect illumination by tracing
//! cosine-weighted hemisphere rays in view space against the normal/depth
//! prepass, denoising bilaterally, and adding the bounce light to the HDR image.

use bytemuck::{Pod, Zeroable};
use wgpu::util::DeviceExt;

use crate::math::Mat4;
use crate::renderer::pipeline::HDR_FORMAT;

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
struct SsgiUniform {
    projection: [[f32; 4]; 4],
    inverse_projection: [[f32; 4]; 4],
    params: [f32; 4],
    extra: [f32; 4],
}

/// User facing SSGI settings.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct SsgiSettings {
    pub enabled: bool,
    /// Indirect bounce strength (`0..3`).
    pub intensity: f32,
    /// Maximum ray march radius in world units.
    pub radius: f32,
    /// Steps per hemisphere ray (`4..64`).
    pub steps: u32,
    /// Hemisphere rays per pixel (`2..16`).
    pub rays: u32,
}

impl Default for SsgiSettings {
    fn default() -> Self {
        Self {
            enabled: false,
            intensity: 1.0,
            radius: 4.0,
            steps: 16,
            rays: 6,
        }
    }
}

pub struct Ssgi {
    trace_layout: wgpu::BindGroupLayout,
    composite_layout: wgpu::BindGroupLayout,
    trace_pipeline: wgpu::RenderPipeline,
    composite_pipeline: wgpu::RenderPipeline,
    sampler: wgpu::Sampler,
    uniform: wgpu::Buffer,
    targets: Option<(u32, u32, wgpu::TextureView, wgpu::TextureView)>,
}

impl std::fmt::Debug for Ssgi {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Ssgi")
            .field("size", &self.targets.as_ref().map(|(w, h, _, _)| (*w, *h)))
            .finish()
    }
}

const SSGI_COMPOSITE_SHADER: &str = r#"
struct SsgiParams {
    projection: mat4x4<f32>,
    inverse_projection: mat4x4<f32>,
    params: vec4<f32>,
    extra: vec4<f32>,
};

@group(0) @binding(0) var scene_texture: texture_2d<f32>;
@group(0) @binding(1) var gi_texture: texture_2d<f32>;
@group(0) @binding(2) var gbuffer_texture: texture_2d<f32>;
@group(0) @binding(3) var linear_sampler: sampler;
@group(0) @binding(4) var<uniform> params: SsgiParams;

struct FullscreenVertex {
    @builtin(position) clip_position: vec4<f32>,
    @location(0) uv: vec2<f32>,
};

@vertex
fn vs_fullscreen(@builtin(vertex_index) index: u32) -> FullscreenVertex {
    let x = f32((index << 1u) & 2u);
    let y = f32(index & 2u);
    var out: FullscreenVertex;
    out.uv = vec2<f32>(x, 1.0 - y);
    out.clip_position = vec4<f32>(x * 2.0 - 1.0, y * 2.0 - 1.0, 0.0, 1.0);
    return out;
}

fn load_gb(uv: vec2<f32>) -> vec4<f32> {
    let size = vec2<f32>(textureDimensions(gbuffer_texture, 0));
    let pixel = clamp(vec2<i32>(uv * size), vec2<i32>(0), vec2<i32>(size) - vec2<i32>(1));
    return textureLoad(gbuffer_texture, pixel, 0);
}

@fragment
fn fs_ssgi_denoise_composite(input: FullscreenVertex) -> @location(0) vec4<f32> {
    let scene = textureSampleLevel(scene_texture, linear_sampler, input.uv, 0.0);
    let center_gb = load_gb(input.uv);
    let center_depth = center_gb.w;
    if (center_depth <= 0.0) {
        return scene;
    }
    let center_normal = normalize(center_gb.xyz);
    let texel = params.extra.xy;

    var sum = vec3<f32>(0.0);
    var weight_sum = 0.0;
    for (var dy: i32 = -2; dy <= 2; dy = dy + 1) {
        for (var dx: i32 = -2; dx <= 2; dx = dx + 1) {
            let offset = vec2<f32>(f32(dx), f32(dy)) * texel;
            let sample_uv = clamp(input.uv + offset, vec2<f32>(0.0), vec2<f32>(1.0));
            let gb = load_gb(sample_uv);
            if (gb.w <= 0.0) {
                continue;
            }
            let depth_diff = abs(gb.w - center_depth) / max(center_depth, 0.1);
            let normal_dot = max(dot(normalize(gb.xyz), center_normal), 0.0);
            let spatial = exp(-f32(dx * dx + dy * dy) * 0.2);
            let w = spatial * exp(-depth_diff * 8.0) * pow(normal_dot, 4.0);
            let gi = textureSampleLevel(gi_texture, linear_sampler, sample_uv, 0.0).rgb;
            sum = sum + gi * w;
            weight_sum = weight_sum + w;
        }
    }
    let indirect = sum / max(weight_sum, 1.0e-4);
    return vec4<f32>(scene.rgb + indirect * params.params.x, scene.a);
}
"#;

impl Ssgi {
    pub fn new(device: &wgpu::Device) -> Self {
        let trace_layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("threenet.layout.ssgi.trace"),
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
                        sample_type: wgpu::TextureSampleType::Float { filterable: false },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 2,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 3,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: wgpu::BufferSize::new(size_of::<SsgiUniform>() as u64),
                    },
                    count: None,
                },
            ],
        });

        let composite_layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("threenet.layout.ssgi.composite"),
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
                        min_binding_size: wgpu::BufferSize::new(size_of::<SsgiUniform>() as u64),
                    },
                    count: None,
                },
            ],
        });

        let trace_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("threenet.shader.ssgi.trace"),
            source: wgpu::ShaderSource::Wgsl(include_str!("../shaders/ssgi.wgsl").into()),
        });
        let composite_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("threenet.shader.ssgi.composite"),
            source: wgpu::ShaderSource::Wgsl(SSGI_COMPOSITE_SHADER.into()),
        });

        let make_pipeline = |label: &str,
                             layout: &wgpu::BindGroupLayout,
                             module: &wgpu::ShaderModule,
                             entry: &str| {
            let pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some(label),
                bind_group_layouts: &[Some(layout)],
                immediate_size: 0,
            });
            device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                label: Some(label),
                layout: Some(&pl),
                vertex: wgpu::VertexState {
                    module,
                    entry_point: Some("vs_fullscreen"),
                    buffers: &[],
                    compilation_options: Default::default(),
                },
                fragment: Some(wgpu::FragmentState {
                    module,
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

        let trace_pipeline = make_pipeline(
            "threenet.pipeline.ssgi.trace",
            &trace_layout,
            &trace_shader,
            "fs_ssgi_trace",
        );
        let composite_pipeline = make_pipeline(
            "threenet.pipeline.ssgi.composite",
            &composite_layout,
            &composite_shader,
            "fs_ssgi_denoise_composite",
        );

        let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("threenet.ssgi.sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            ..Default::default()
        });
        let uniform = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.ssgi.uniform"),
            contents: bytemuck::bytes_of(&SsgiUniform::zeroed()),
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
        });

        Self {
            trace_layout,
            composite_layout,
            trace_pipeline,
            composite_pipeline,
            sampler,
            uniform,
            targets: None,
        }
    }

    fn ensure_targets(&mut self, device: &wgpu::Device, width: u32, height: u32) {
        if let Some((w, h, _, _)) = &self.targets
            && *w == width
            && *h == height
        {
            return;
        }
        let make = |label: &str, w: u32, h: u32| {
            device
                .create_texture(&wgpu::TextureDescriptor {
                    label: Some(label),
                    size: wgpu::Extent3d {
                        width: w.max(1),
                        height: h.max(1),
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
        let half_w = (width / 2).max(1);
        let half_h = (height / 2).max(1);
        self.targets = Some((
            width,
            height,
            make("threenet.ssgi.half", half_w, half_h),
            make("threenet.ssgi.full", width, height),
        ));
    }

    #[allow(clippy::too_many_arguments)]
    pub fn run<'a>(
        &'a mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        encoder: &mut wgpu::CommandEncoder,
        hdr: &'a wgpu::TextureView,
        gbuffer: Option<&wgpu::TextureView>,
        projection: &Mat4,
        width: u32,
        height: u32,
        settings: &SsgiSettings,
    ) -> &'a wgpu::TextureView {
        if !settings.enabled || settings.intensity <= 0.0 {
            return hdr;
        }
        let Some(gbuffer) = gbuffer else {
            return hdr;
        };

        self.ensure_targets(device, width, height);
        let half_w = (width / 2).max(1) as f32;
        let half_h = (height / 2).max(1) as f32;
        let radius = settings.radius.max(0.1);
        queue.write_buffer(
            &self.uniform,
            0,
            bytemuck::bytes_of(&SsgiUniform {
                projection: projection.to_cols_array_2d(),
                inverse_projection: projection.inverse().to_cols_array_2d(),
                params: [
                    settings.intensity.clamp(0.0, 4.0),
                    radius,
                    settings.steps.clamp(4, 64) as f32,
                    settings.rays.clamp(2, 16) as f32,
                ],
                extra: [1.0 / half_w, 1.0 / half_h, (radius * 0.25).clamp(0.2, 2.0), 0.0],
            }),
        );

        let (_, _, half, full) = self.targets.as_ref().expect("targets just created");

        // Pass 1: half-res ray march.
        let trace_bind = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("threenet.bind_group.ssgi.trace"),
            layout: &self.trace_layout,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(hdr),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::TextureView(gbuffer),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: wgpu::BindingResource::Sampler(&self.sampler),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: self.uniform.as_entire_binding(),
                },
            ],
        });
        {
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("threenet.pass.ssgi.trace"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: half,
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
            pass.set_pipeline(&self.trace_pipeline);
            pass.set_bind_group(0, &trace_bind, &[]);
            pass.draw(0..3, 0..1);
        }

        // Pass 2: full-res bilateral denoise + composite.
        let comp_bind = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("threenet.bind_group.ssgi.composite"),
            layout: &self.composite_layout,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(hdr),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::TextureView(half),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: wgpu::BindingResource::TextureView(gbuffer),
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
        {
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("threenet.pass.ssgi.composite"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: full,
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
            pass.set_pipeline(&self.composite_pipeline);
            pass.set_bind_group(0, &comp_bind, &[]);
            pass.draw(0..3, 0..1);
        }

        full
    }
}

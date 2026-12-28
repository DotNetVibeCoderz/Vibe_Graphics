//! Volumetric lighting and fog (god rays).
//!
//! Runs a half-resolution ray march through the shadow maps with
//! Henyey-Greenstein Mie scattering, then filters and composites the resulting
//! light shafts and atmospheric transmittance onto the HDR scene buffer.

use bytemuck::{Pod, Zeroable};
use wgpu::util::DeviceExt;

use crate::math::Mat4;
use crate::renderer::pipeline::HDR_FORMAT;
use crate::shader::COMMON;

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
struct VolumetricUniform {
    camera_world: [[f32; 4]; 4],
    inverse_projection: [[f32; 4]; 4],
    params0: [f32; 4],
    params1: [f32; 4],
    fog_color: [f32; 4],
}

/// User facing volumetric fog / god rays settings.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct VolumetricFogSettings {
    pub enabled: bool,
    /// Participating medium density (typically `0.01..0.1`).
    pub density: f32,
    /// Henyey-Greenstein forward scattering anisotropy (`-0.9..0.95`). Higher
    /// values concentrate glow around light directions (god rays).
    pub anisotropy: f32,
    /// Brightness multiplier for scattered light.
    pub intensity: f32,
    /// Ray march steps per pixel (`8..128`).
    pub steps: u32,
    /// Maximum ray march distance from the camera, in world units.
    pub max_distance: f32,
    /// Exponential decay of fog density with world height `y` (`0` = uniform).
    pub height_falloff: f32,
    /// Linear RGB scattering tint.
    pub color: [f32; 3],
}

impl Default for VolumetricFogSettings {
    fn default() -> Self {
        Self {
            enabled: false,
            density: 0.025,
            anisotropy: 0.65,
            intensity: 1.0,
            steps: 32,
            max_distance: 60.0,
            height_falloff: 0.02,
            color: [1.0, 1.0, 1.0],
        }
    }
}

pub struct VolumetricFog {
    march_layout: wgpu::BindGroupLayout,
    composite_layout: wgpu::BindGroupLayout,
    march_pipeline: wgpu::RenderPipeline,
    composite_pipeline: wgpu::RenderPipeline,
    sampler: wgpu::Sampler,
    uniform: wgpu::Buffer,
    targets: Option<(u32, u32, wgpu::TextureView, wgpu::TextureView)>,
}

impl std::fmt::Debug for VolumetricFog {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("VolumetricFog")
            .field("size", &self.targets.as_ref().map(|(w, h, _, _)| (*w, *h)))
            .finish()
    }
}

impl VolumetricFog {
    pub fn new(device: &wgpu::Device, frame_layout: &wgpu::BindGroupLayout) -> Self {
        let make_layout = |label: &str, filterable_second: bool| {
            device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some(label),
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
                            sample_type: wgpu::TextureSampleType::Float {
                                filterable: filterable_second,
                            },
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
                            min_binding_size: wgpu::BufferSize::new(
                                size_of::<VolumetricUniform>() as u64,
                            ),
                        },
                        count: None,
                    },
                ],
            })
        };

        let march_layout = make_layout("threenet.layout.volumetric.march", false);
        let composite_layout = make_layout("threenet.layout.volumetric.composite", true);

        let source = format!("{COMMON}\n{}", include_str!("../shaders/volumetric.wgsl"));
        let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("threenet.shader.volumetric"),
            source: wgpu::ShaderSource::Wgsl(source.into()),
        });

        let make_pipeline = |label: &str, layout: &wgpu::BindGroupLayout, entry: &str| {
            let pipeline_layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some(label),
                bind_group_layouts: &[Some(frame_layout), Some(layout)],
                immediate_size: 0,
            });
            device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                label: Some(label),
                layout: Some(&pipeline_layout),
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

        let march_pipeline = make_pipeline(
            "threenet.pipeline.volumetric.march",
            &march_layout,
            "fs_volumetric_march",
        );
        let composite_pipeline = make_pipeline(
            "threenet.pipeline.volumetric.composite",
            &composite_layout,
            "fs_volumetric_composite",
        );

        let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("threenet.volumetric.sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            ..Default::default()
        });
        let uniform = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.volumetric.uniform"),
            contents: bytemuck::bytes_of(&VolumetricUniform::zeroed()),
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
        });

        Self {
            march_layout,
            composite_layout,
            march_pipeline,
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
            make("threenet.volumetric.half", half_w, half_h),
            make("threenet.volumetric.full", width, height),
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
        frame_bind_group: &wgpu::BindGroup,
        camera_world: &Mat4,
        projection: &Mat4,
        width: u32,
        height: u32,
        settings: &VolumetricFogSettings,
    ) -> &'a wgpu::TextureView {
        if !settings.enabled || settings.density <= 0.0 || settings.intensity <= 0.0 {
            return hdr;
        }
        let Some(gbuffer) = gbuffer else {
            return hdr;
        };

        self.ensure_targets(device, width, height);
        let half_w = (width / 2).max(1) as f32;
        let half_h = (height / 2).max(1) as f32;
        queue.write_buffer(
            &self.uniform,
            0,
            bytemuck::bytes_of(&VolumetricUniform {
                camera_world: camera_world.to_cols_array_2d(),
                inverse_projection: projection.inverse().to_cols_array_2d(),
                params0: [
                    settings.density.max(0.0),
                    settings.anisotropy.clamp(-0.9, 0.95),
                    settings.intensity.max(0.0),
                    settings.steps.clamp(8, 128) as f32,
                ],
                params1: [
                    settings.max_distance.max(1.0),
                    settings.height_falloff.max(0.0),
                    1.0 / half_w,
                    1.0 / half_h,
                ],
                fog_color: [settings.color[0], settings.color[1], settings.color[2], 0.15],
            }),
        );

        let (_, _, half, full) = self.targets.as_ref().expect("targets just created");

        // Pass 1: half-res ray march.
        let march_bind = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("threenet.bind_group.volumetric.march"),
            layout: &self.march_layout,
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
                label: Some("threenet.pass.volumetric.march"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: half,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                depth_stencil_attachment: None,
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            pass.set_pipeline(&self.march_pipeline);
            pass.set_bind_group(0, frame_bind_group, &[]);
            pass.set_bind_group(1, &march_bind, &[]);
            pass.draw(0..3, 0..1);
        }

        // Pass 2: full-res filter and composite.
        let composite_bind = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("threenet.bind_group.volumetric.composite"),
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
                label: Some("threenet.pass.volumetric.composite"),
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
            pass.set_bind_group(0, frame_bind_group, &[]);
            pass.set_bind_group(1, &composite_bind, &[]);
            pass.draw(0..3, 0..1);
        }

        full
    }
}

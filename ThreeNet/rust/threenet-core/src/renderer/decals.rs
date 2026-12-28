//! Screen-space projected decal renderer.
//!
//! Each enabled decal is drawn as an oriented unit cube with front-face culling
//! and no depth test so it renders cleanly even when the camera stands inside
//! the projection box. The fragment stage reconstructs world position and normal
//! from the normal/depth prepass, rejects fragments outside `[-0.5, 0.5]^3`,
//! and shades the decal using the shared PBR lighting library.

use bytemuck::{Pod, Zeroable};
use wgpu::util::DeviceExt;

use crate::decal::Decal;
use crate::math::{Mat3, Mat4, Vec3};
use crate::renderer::pipeline::HDR_FORMAT;
use crate::renderer::resources::{DefaultTextures, ResourceCache};
use crate::shader::COMMON;

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
struct DecalUniform {
    model: [[f32; 4]; 4],
    inverse_model: [[f32; 4]; 4],
    camera_world: [[f32; 4]; 4],
    inverse_projection: [[f32; 4]; 4],
    base_color: [f32; 4],
    emissive: [f32; 4],
    params: [f32; 4],
    flags: [f32; 4],
    axis_z: [f32; 4],
    axis_x: [f32; 4],
    axis_y: [f32; 4],
}

/// One decal gathered from the scene graph for this frame.
#[derive(Debug, Clone, Copy)]
pub struct DecalItem {
    pub decal: Decal,
    pub world: Mat4,
}

const CUBE_VERTICES: [[f32; 3]; 8] = [
    [-0.5, -0.5, -0.5],
    [0.5, -0.5, -0.5],
    [0.5, 0.5, -0.5],
    [-0.5, 0.5, -0.5],
    [-0.5, -0.5, 0.5],
    [0.5, -0.5, 0.5],
    [0.5, 0.5, 0.5],
    [-0.5, 0.5, 0.5],
];

// Counter-clockwise outward-facing cube triangles.
const CUBE_INDICES: [u16; 36] = [
    0, 2, 1, 0, 3, 2, // -Z
    4, 5, 6, 4, 6, 7, // +Z
    0, 1, 5, 0, 5, 4, // -Y
    3, 7, 6, 3, 6, 2, // +Y
    0, 4, 7, 0, 7, 3, // -X
    1, 2, 6, 1, 6, 5, // +X
];

pub struct Decals {
    layout: wgpu::BindGroupLayout,
    pipeline: wgpu::RenderPipeline,
    vertex_buffer: wgpu::Buffer,
    index_buffer: wgpu::Buffer,
    sampler: wgpu::Sampler,
    uniform_buffer: wgpu::Buffer,
    uniform_stride: u32,
    uniform_capacity: u32,
}

impl std::fmt::Debug for Decals {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Decals")
            .field("capacity", &self.uniform_capacity)
            .finish()
    }
}

impl Decals {
    pub fn new(device: &wgpu::Device, frame_layout: &wgpu::BindGroupLayout) -> Self {
        let alignment = device.limits().min_uniform_buffer_offset_alignment;
        let uniform_stride = (size_of::<DecalUniform>() as u32).div_ceil(alignment) * alignment;
        let uniform_capacity = 32u32;

        let layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("threenet.layout.decal"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::VERTEX_FRAGMENT,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: true,
                        min_binding_size: wgpu::BufferSize::new(size_of::<DecalUniform>() as u64),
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
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 3,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 4,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
                    count: None,
                },
            ],
        });

        let source = format!("{COMMON}\n{}", include_str!("../shaders/decal.wgsl"));
        let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("threenet.shader.decal"),
            source: wgpu::ShaderSource::Wgsl(source.into()),
        });
        let pipeline_layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("threenet.pipeline_layout.decal"),
            bind_group_layouts: &[Some(frame_layout), Some(&layout)],
            immediate_size: 0,
        });

        let vertex_layout = wgpu::VertexBufferLayout {
            array_stride: size_of::<[f32; 3]>() as wgpu::BufferAddress,
            step_mode: wgpu::VertexStepMode::Vertex,
            attributes: &[wgpu::VertexAttribute {
                format: wgpu::VertexFormat::Float32x3,
                offset: 0,
                shader_location: 0,
            }],
        };

        let pipeline = device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
            label: Some("threenet.pipeline.decal"),
            layout: Some(&pipeline_layout),
            vertex: wgpu::VertexState {
                module: &shader,
                entry_point: Some("vs_decal"),
                buffers: &[Some(vertex_layout)],
                compilation_options: Default::default(),
            },
            fragment: Some(wgpu::FragmentState {
                module: &shader,
                entry_point: Some("fs_decal"),
                targets: &[Some(wgpu::ColorTargetState {
                    format: HDR_FORMAT,
                    blend: Some(wgpu::BlendState::ALPHA_BLENDING),
                    write_mask: wgpu::ColorWrites::ALL,
                })],
                compilation_options: Default::default(),
            }),
            primitive: wgpu::PrimitiveState {
                topology: wgpu::PrimitiveTopology::TriangleList,
                // Render back faces of the box so the decal still draws when the
                // camera stands inside its volume.
                cull_mode: Some(wgpu::Face::Front),
                ..Default::default()
            },
            depth_stencil: None,
            multisample: wgpu::MultisampleState::default(),
            multiview_mask: None,
            cache: None,
        });

        let vertex_buffer = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.decal.vertices"),
            contents: bytemuck::cast_slice(&CUBE_VERTICES),
            usage: wgpu::BufferUsages::VERTEX,
        });
        let index_buffer = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.decal.indices"),
            contents: bytemuck::cast_slice(&CUBE_INDICES),
            usage: wgpu::BufferUsages::INDEX,
        });
        let sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("threenet.decal.sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            mipmap_filter: wgpu::MipmapFilterMode::Linear,
            ..Default::default()
        });
        let uniform_buffer = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("threenet.decal.uniform"),
            size: (uniform_stride * uniform_capacity) as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });

        Self {
            layout,
            pipeline,
            vertex_buffer,
            index_buffer,
            sampler,
            uniform_buffer,
            uniform_stride,
            uniform_capacity,
        }
    }

    #[allow(clippy::too_many_arguments)]
    pub fn render(
        &mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        encoder: &mut wgpu::CommandEncoder,
        hdr: &wgpu::TextureView,
        gbuffer: Option<&wgpu::TextureView>,
        frame_bind_group: &wgpu::BindGroup,
        resources: &ResourceCache,
        defaults: &DefaultTextures,
        items: &[DecalItem],
        camera_world: &Mat4,
        projection: &Mat4,
        width: u32,
        height: u32,
    ) -> u32 {
        if items.is_empty() {
            return 0;
        }
        let Some(gbuffer) = gbuffer else {
            return 0;
        };

        let count = items.len() as u32;
        if count > self.uniform_capacity {
            self.uniform_capacity = count.next_power_of_two();
            self.uniform_buffer = device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("threenet.decal.uniform"),
                size: (self.uniform_stride * self.uniform_capacity) as u64,
                usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            });
        }

        let stride = self.uniform_stride as usize;
        let mut staging = vec![0u8; stride * items.len()];
        let inv_proj = projection.inverse().to_cols_array_2d();
        let cam_world = camera_world.to_cols_array_2d();
        let mut bind_groups = Vec::with_capacity(items.len());

        for (index, item) in items.iter().enumerate() {
            let size = Vec3::new(
                item.decal.size.x.max(1e-4),
                item.decal.size.y.max(1e-4),
                item.decal.size.z.max(1e-4),
            );
            let model = item.world * Mat4::from_scale(size);
            let inverse_model = model.inverse();
            let basis = Mat3::from_mat4(item.world);
            let axis_x = basis.mul_vec3(Vec3::X).normalize_or(Vec3::X);
            let axis_y = basis.mul_vec3(Vec3::Y).normalize_or(Vec3::Y);
            let axis_z = basis.mul_vec3(Vec3::Z).normalize_or(Vec3::Z);

            let uniform = DecalUniform {
                model: model.to_cols_array_2d(),
                inverse_model: inverse_model.to_cols_array_2d(),
                camera_world: cam_world,
                inverse_projection: inv_proj,
                base_color: item.decal.base_color.to_array(),
                emissive: item.decal.emissive.extend(item.decal.opacity.clamp(0.0, 1.0)).to_array(),
                params: [
                    item.decal.roughness.clamp(0.04, 1.0),
                    item.decal.metallic.clamp(0.0, 1.0),
                    item.decal.fade_angle.clamp(0.0, 0.95),
                    item.decal.normal_strength.clamp(0.0, 2.0),
                ],
                flags: [
                    if item.decal.base_color_texture.is_some() { 1.0 } else { 0.0 },
                    if item.decal.normal_texture.is_some() { 1.0 } else { 0.0 },
                    width.max(1) as f32,
                    height.max(1) as f32,
                ],
                axis_z: axis_z.extend(0.0).to_array(),
                axis_x: axis_x.extend(0.0).to_array(),
                axis_y: axis_y.extend(0.0).to_array(),
            };
            let offset = index * stride;
            staging[offset..offset + size_of::<DecalUniform>()]
                .copy_from_slice(bytemuck::bytes_of(&uniform));

            let base_view = item
                .decal
                .base_color_texture
                .and_then(|id| resources.texture(id))
                .map(|t| &t.view)
                .unwrap_or(&defaults.white_srgb);
            let normal_view = item
                .decal
                .normal_texture
                .and_then(|id| resources.texture(id))
                .map(|t| &t.view)
                .unwrap_or(&defaults.flat_normal);
            let bind_group = device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("threenet.bind_group.decal"),
                layout: &self.layout,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                            buffer: &self.uniform_buffer,
                            offset: 0,
                            size: wgpu::BufferSize::new(size_of::<DecalUniform>() as u64),
                        }),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: wgpu::BindingResource::TextureView(gbuffer),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: wgpu::BindingResource::TextureView(base_view),
                    },
                    wgpu::BindGroupEntry {
                        binding: 3,
                        resource: wgpu::BindingResource::TextureView(normal_view),
                    },
                    wgpu::BindGroupEntry {
                        binding: 4,
                        resource: wgpu::BindingResource::Sampler(&self.sampler),
                    },
                ],
            });
            bind_groups.push((bind_group, offset as u32));
        }

        queue.write_buffer(&self.uniform_buffer, 0, &staging);

        let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
            label: Some("threenet.pass.decals"),
            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                view: hdr,
                depth_slice: None,
                resolve_target: None,
                ops: wgpu::Operations {
                    load: wgpu::LoadOp::Load,
                    store: wgpu::StoreOp::Store,
                },
            })],
            depth_stencil_attachment: None,
            timestamp_writes: None,
            occlusion_query_set: None,
            multiview_mask: None,
        });
        pass.set_pipeline(&self.pipeline);
        pass.set_bind_group(0, frame_bind_group, &[]);
        pass.set_vertex_buffer(0, self.vertex_buffer.slice(..));
        pass.set_index_buffer(self.index_buffer.slice(..), wgpu::IndexFormat::Uint16);
        for (bind_group, offset) in &bind_groups {
            pass.set_bind_group(1, bind_group, &[*offset]);
            pass.draw_indexed(0..CUBE_INDICES.len() as u32, 0, 0..1);
        }
        items.len() as u32
    }
}

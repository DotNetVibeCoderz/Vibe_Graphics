//! GPU render targets and uniform buffers for real-time planar reflections.
//!
//! Keeps its own frame/object uniform buffers and HDR color/depth targets so
//! the mirrored reflection pass and the main scene pass record into the same
//! command encoder without uniform-buffer overwrite hazards or GPU stalls.

use crate::renderer::pipeline::{DEPTH_FORMAT, HDR_FORMAT, Layouts};
use crate::renderer::shadows::ShadowMaps;
use crate::renderer::uniforms::{FrameUniform, ObjectUniform};

#[derive(Debug)]
struct PlanarTargets {
    width: u32,
    height: u32,
    color: wgpu::TextureView,
    depth: wgpu::TextureView,
}

pub struct PlanarPass {
    targets: Option<PlanarTargets>,
    frame_buffer: wgpu::Buffer,
    frame_bind_group: Option<wgpu::BindGroup>,
    frame_bind_group_key: Option<(Option<u32>, Option<u32>, u64, u32)>,
    object_buffer: wgpu::Buffer,
    object_bind_group: wgpu::BindGroup,
    object_capacity: u32,
    object_stride: u32,
    object_data: Vec<u8>,
    generation: u64,
}

impl std::fmt::Debug for PlanarPass {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("PlanarPass")
            .field("size", &self.targets.as_ref().map(|t| (t.width, t.height)))
            .field("generation", &self.generation)
            .finish()
    }
}

impl PlanarPass {
    pub fn new(device: &wgpu::Device, layouts: &Layouts, object_stride: u32) -> Self {
        let frame_buffer = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("threenet.planar.frame_uniform"),
            size: size_of::<FrameUniform>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let object_capacity = 64u32;
        let object_buffer = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("threenet.planar.object_uniform"),
            size: (object_stride * object_capacity) as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let object_bind_group = create_object_bind_group(device, layouts, &object_buffer);
        Self {
            targets: None,
            frame_buffer,
            frame_bind_group: None,
            frame_bind_group_key: None,
            object_buffer,
            object_bind_group,
            object_capacity,
            object_stride,
            object_data: Vec::new(),
            generation: 0,
        }
    }

    #[inline]
    pub fn generation(&self) -> u64 {
        self.generation
    }

    #[inline]
    pub fn color_view(&self) -> Option<&wgpu::TextureView> {
        self.targets.as_ref().map(|t| &t.color)
    }

    #[inline]
    pub fn targets(&self) -> Option<(&wgpu::TextureView, &wgpu::TextureView)> {
        self.targets.as_ref().map(|t| (&t.color, &t.depth))
    }

    #[inline]
    pub fn object_bind_group(&self) -> &wgpu::BindGroup {
        &self.object_bind_group
    }

    #[inline]
    pub fn frame_bind_group(&self) -> Option<&wgpu::BindGroup> {
        self.frame_bind_group.as_ref()
    }

    /// Allocates or resizes the reflection color & depth buffers.
    pub fn ensure_targets(&mut self, device: &wgpu::Device, width: u32, height: u32) {
        let w = width.max(1);
        let h = height.max(1);
        if self
            .targets
            .as_ref()
            .is_some_and(|t| t.width == w && t.height == h)
        {
            return;
        }
        let size = wgpu::Extent3d {
            width: w,
            height: h,
            depth_or_array_layers: 1,
        };
        let color = device
            .create_texture(&wgpu::TextureDescriptor {
                label: Some("threenet.planar.color"),
                size,
                mip_level_count: 1,
                sample_count: 1,
                dimension: wgpu::TextureDimension::D2,
                format: HDR_FORMAT,
                usage: wgpu::TextureUsages::RENDER_ATTACHMENT
                    | wgpu::TextureUsages::TEXTURE_BINDING,
                view_formats: &[],
            })
            .create_view(&wgpu::TextureViewDescriptor::default());
        let depth = device
            .create_texture(&wgpu::TextureDescriptor {
                label: Some("threenet.planar.depth"),
                size,
                mip_level_count: 1,
                sample_count: 1,
                dimension: wgpu::TextureDimension::D2,
                format: DEPTH_FORMAT,
                usage: wgpu::TextureUsages::RENDER_ATTACHMENT,
                view_formats: &[],
            })
            .create_view(&wgpu::TextureViewDescriptor::default());
        self.targets = Some(PlanarTargets {
            width: w,
            height: h,
            color,
            depth,
        });
        self.generation = self.generation.wrapping_add(1);
    }

    pub fn write_frame(&self, queue: &wgpu::Queue, uniform: &FrameUniform) {
        queue.write_buffer(&self.frame_buffer, 0, bytemuck::bytes_of(uniform));
    }

    #[allow(clippy::too_many_arguments)]
    pub fn ensure_frame_bind_group(
        &mut self,
        device: &wgpu::Device,
        layouts: &Layouts,
        key: (Option<u32>, Option<u32>, u64, u32),
        lights_buffer: &wgpu::Buffer,
        environment_view: &wgpu::TextureView,
        environment_sampler: &wgpu::Sampler,
        shadow_maps: &ShadowMaps,
        white_ao: &wgpu::TextureView,
        ao_sampler: &wgpu::Sampler,
        environment_cube: &wgpu::TextureView,
        black_fallback: &wgpu::TextureView,
        probe_cube: &wgpu::TextureView,
    ) {
        if self.frame_bind_group_key != Some(key) || self.frame_bind_group.is_none() {
            self.frame_bind_group = Some(device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("threenet.planar.frame_bind_group"),
                layout: &layouts.frame,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: self.frame_buffer.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: lights_buffer.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: wgpu::BindingResource::TextureView(environment_view),
                    },
                    wgpu::BindGroupEntry {
                        binding: 3,
                        resource: wgpu::BindingResource::Sampler(environment_sampler),
                    },
                    wgpu::BindGroupEntry {
                        binding: 4,
                        resource: wgpu::BindingResource::TextureView(shadow_maps.array_view()),
                    },
                    wgpu::BindGroupEntry {
                        binding: 5,
                        resource: wgpu::BindingResource::Sampler(shadow_maps.sampler()),
                    },
                    wgpu::BindGroupEntry {
                        binding: 6,
                        resource: shadow_maps.uniform_buffer().as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 7,
                        resource: wgpu::BindingResource::TextureView(white_ao),
                    },
                    wgpu::BindGroupEntry {
                        binding: 8,
                        resource: wgpu::BindingResource::Sampler(ao_sampler),
                    },
                    wgpu::BindGroupEntry {
                        binding: 9,
                        resource: wgpu::BindingResource::TextureView(environment_cube),
                    },
                    wgpu::BindGroupEntry {
                        binding: 10,
                        resource: wgpu::BindingResource::TextureView(black_fallback),
                    },
                    wgpu::BindGroupEntry {
                        binding: 11,
                        resource: wgpu::BindingResource::TextureView(probe_cube),
                    },
                    wgpu::BindGroupEntry {
                        binding: 12,
                        resource: wgpu::BindingResource::Sampler(shadow_maps.depth_sampler()),
                    },
                    // Never sample our own planar target during the planar pass!
                    wgpu::BindGroupEntry {
                        binding: 13,
                        resource: wgpu::BindingResource::TextureView(black_fallback),
                    },
                ],
            }));
            self.frame_bind_group_key = Some(key);
        }
    }

    pub fn upload_objects(
        &mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        layouts: &Layouts,
        uniforms: &[ObjectUniform],
    ) -> Vec<u32> {
        let count = uniforms.len() as u32;
        if count == 0 {
            return Vec::new();
        }
        if count > self.object_capacity {
            self.object_capacity = count.next_power_of_two();
            self.object_buffer = device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("threenet.planar.object_uniform"),
                size: (self.object_stride * self.object_capacity) as u64,
                usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            });
            self.object_bind_group = create_object_bind_group(device, layouts, &self.object_buffer);
        }
        let stride = self.object_stride as usize;
        self.object_data.clear();
        self.object_data.resize(stride * uniforms.len(), 0);
        let mut offsets = Vec::with_capacity(uniforms.len());
        for (i, u) in uniforms.iter().enumerate() {
            let offset = i * stride;
            self.object_data[offset..offset + size_of::<ObjectUniform>()]
                .copy_from_slice(bytemuck::bytes_of(u));
            offsets.push(offset as u32);
        }
        queue.write_buffer(&self.object_buffer, 0, &self.object_data);
        offsets
    }
}

fn create_object_bind_group(
    device: &wgpu::Device,
    layouts: &Layouts,
    buffer: &wgpu::Buffer,
) -> wgpu::BindGroup {
    device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("threenet.planar.object_bind_group"),
        layout: &layouts.object,
        entries: &[wgpu::BindGroupEntry {
            binding: 0,
            resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                buffer,
                offset: 0,
                size: wgpu::BufferSize::new(size_of::<ObjectUniform>() as u64),
            }),
        }],
    })
}

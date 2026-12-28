//! GPU compute BVH ray tracer: exact ray-traced shadows, reflections,
//! multi-bounce global illumination and full progressive Monte Carlo path
//! tracing on any wgpu compute-capable adapter.

use bytemuck::{Pod, Zeroable};
use wgpu::util::DeviceExt;

use crate::bvh::{BvhNode, RtMaterial, RtTriangle, SceneBvh};
use crate::math::{Mat4, Vec3};
use crate::renderer::pipeline::HDR_FORMAT;
use crate::renderer::uniforms::LightUniform;
use crate::scene::{Scene, SkyMode};

/// Which GPU ray tracing mode is active.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[repr(u32)]
pub enum RayTracingMode {
    #[default]
    Off = 0,
    /// Exact ray-traced shadow visibility against the scene BVH.
    Shadows = 1,
    /// Exact ray-traced specular reflections (including off-screen geometry).
    Reflections = 2,
    /// Ray-traced diffuse global illumination bounces.
    Gi = 3,
    /// Combines ray-traced shadows, reflections and GI over the rasterised scene.
    Hybrid = 4,
    /// Full GPU Monte Carlo path tracer with progressive accumulation.
    PathTrace = 5,
}

impl RayTracingMode {
    pub fn from_u32(value: u32) -> Self {
        match value {
            1 => RayTracingMode::Shadows,
            2 => RayTracingMode::Reflections,
            3 => RayTracingMode::Gi,
            4 => RayTracingMode::Hybrid,
            5 => RayTracingMode::PathTrace,
            _ => RayTracingMode::Off,
        }
    }
}

/// User facing ray tracing settings.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct RayTracingSettings {
    pub mode: RayTracingMode,
    /// Indirect bounce depth (`1..6`).
    pub bounces: u32,
    /// Samples per pixel per frame (`1..16`).
    pub samples_per_pixel: u32,
    /// Maximum ray travel distance, in world units.
    pub max_distance: f32,
    /// Specular reflection weight in `Reflections` / `Hybrid` modes.
    pub reflection_strength: f32,
    /// Global illumination bounce weight in `Gi` / `Hybrid` modes.
    pub gi_strength: f32,
    /// Shadow darkening weight in `Shadows` / `Hybrid` modes.
    pub shadow_strength: f32,
}

impl Default for RayTracingSettings {
    fn default() -> Self {
        Self {
            mode: RayTracingMode::Off,
            bounces: 2,
            samples_per_pixel: 2,
            max_distance: 100.0,
            reflection_strength: 1.0,
            gi_strength: 1.0,
            shadow_strength: 1.0,
        }
    }
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
struct RtLight {
    position: [f32; 4],
    direction: [f32; 4],
    color: [f32; 4],
    params: [f32; 4],
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
struct RtParams {
    camera_world: [[f32; 4]; 4],
    inverse_projection: [[f32; 4]; 4],
    dims_mode: [u32; 4],
    counts: [u32; 4],
    weights: [f32; 4],
    ambient_accum: [f32; 4],
    sky_color: [f32; 4],
    sun_reset: [f32; 4],
}

struct GpuBvh {
    signature: u64,
    nodes_buf: wgpu::Buffer,
    triangles_buf: wgpu::Buffer,
    materials_buf: wgpu::Buffer,
    node_count: u32,
}

pub struct RayTracer {
    layout: wgpu::BindGroupLayout,
    pipeline: Option<wgpu::ComputePipeline>,
    params_buf: wgpu::Buffer,
    lights_buf: wgpu::Buffer,
    gpu_bvh: Option<GpuBvh>,
    target: Option<(u32, u32, wgpu::TextureView, wgpu::Buffer)>,
    frame_index: u32,
    accum_frames: u32,
    last_camera_world: Option<Mat4>,
    last_projection: Option<Mat4>,
}

impl std::fmt::Debug for RayTracer {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("RayTracer")
            .field("supported", &self.pipeline.is_some())
            .field("accum_frames", &self.accum_frames)
            .finish()
    }
}

impl RayTracer {
    pub fn new(device: &wgpu::Device, supports_compute: bool) -> Self {
        let storage_ro = |binding: u32| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: wgpu::ShaderStages::COMPUTE,
            ty: wgpu::BindingType::Buffer {
                ty: wgpu::BufferBindingType::Storage { read_only: true },
                has_dynamic_offset: false,
                min_binding_size: None,
            },
            count: None,
        };
        let layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("threenet.layout.raytrace"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: wgpu::BufferSize::new(size_of::<RtParams>() as u64),
                    },
                    count: None,
                },
                storage_ro(1),
                storage_ro(2),
                storage_ro(3),
                storage_ro(4),
                wgpu::BindGroupLayoutEntry {
                    binding: 5,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: false },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 6,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: false },
                        view_dimension: wgpu::TextureViewDimension::D2,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 7,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: false },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 8,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::StorageTexture {
                        access: wgpu::StorageTextureAccess::WriteOnly,
                        format: HDR_FORMAT,
                        view_dimension: wgpu::TextureViewDimension::D2,
                    },
                    count: None,
                },
            ],
        });

        let pipeline = if supports_compute {
            let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some("threenet.shader.raytrace"),
                source: wgpu::ShaderSource::Wgsl(include_str!("../shaders/raytrace.wgsl").into()),
            });
            let pipeline_layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some("threenet.pipeline_layout.raytrace"),
                bind_group_layouts: &[Some(&layout)],
                immediate_size: 0,
            });
            Some(device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some("threenet.pipeline.raytrace"),
                layout: Some(&pipeline_layout),
                module: &shader,
                entry_point: Some("cs_raytrace"),
                compilation_options: Default::default(),
                cache: None,
            }))
        } else {
            None
        };

        let params_buf = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.raytrace.params"),
            contents: bytemuck::bytes_of(&RtParams::zeroed()),
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
        });
        let lights_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("threenet.raytrace.lights"),
            size: (size_of::<RtLight>() * crate::renderer::uniforms::MAX_LIGHTS) as u64,
            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });

        Self {
            layout,
            pipeline,
            params_buf,
            lights_buf,
            gpu_bvh: None,
            target: None,
            frame_index: 0,
            accum_frames: 0,
            last_camera_world: None,
            last_projection: None,
        }
    }

    fn ensure_target(&mut self, device: &wgpu::Device, width: u32, height: u32) -> bool {
        if let Some((w, h, _, _)) = &self.target
            && *w == width
            && *h == height
        {
            return false;
        }
        let view = device
            .create_texture(&wgpu::TextureDescriptor {
                label: Some("threenet.raytrace.target"),
                size: wgpu::Extent3d {
                    width: width.max(1),
                    height: height.max(1),
                    depth_or_array_layers: 1,
                },
                mip_level_count: 1,
                sample_count: 1,
                dimension: wgpu::TextureDimension::D2,
                format: HDR_FORMAT,
                usage: wgpu::TextureUsages::STORAGE_BINDING | wgpu::TextureUsages::TEXTURE_BINDING,
                view_formats: &[],
            })
            .create_view(&wgpu::TextureViewDescriptor::default());
        let accum = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("threenet.raytrace.accum"),
            size: (width.max(1) as u64 * height.max(1) as u64) * size_of::<[f32; 4]>() as u64,
            usage: wgpu::BufferUsages::STORAGE,
            mapped_at_creation: false,
        });
        self.target = Some((width, height, view, accum));
        self.accum_frames = 0;
        true
    }

    fn scene_signature(scene: &Scene) -> u64 {
        let mut hash = scene.id().wrapping_mul(0x9E37_79B9_7F4A_7C15);
        for (id, node) in scene.nodes() {
            let Some(binding) = node.mesh else { continue };
            if !scene.is_visible_in_hierarchy(id) {
                continue;
            }
            let geo_ver = scene.geometry(binding.geometry).map_or(0, |g| g.version());
            let mat_ver = scene.material(binding.material).map_or(0, |m| m.version());
            hash = hash.rotate_left(7) ^ (id as u64);
            hash = hash.rotate_left(13) ^ ((geo_ver as u64) << 32 | mat_ver as u64);
            hash = hash.rotate_left(5) ^ (node.instance_version() as u64);
            for col in node.world_matrix().to_cols_array() {
                hash = hash.rotate_left(3) ^ (col.to_bits() as u64);
            }
        }
        hash
    }

    fn ensure_bvh(&mut self, device: &wgpu::Device, scene: &mut Scene) -> bool {
        let sig = Self::scene_signature(scene);
        if self.gpu_bvh.as_ref().is_some_and(|b| b.signature == sig) {
            return false;
        }
        // Bound the GPU BVH to fit comfortably inside the adapter's storage buffer limits.
        let limits = device.limits();
        let max_bytes = (limits.max_storage_buffer_binding_size as usize)
            .min(limits.max_buffer_size as usize);
        let max_by_tris = max_bytes / size_of::<RtTriangle>().max(1);
        let max_by_nodes = (max_bytes / size_of::<BvhNode>().max(1)) / 2;
        let gpu_budget = max_by_tris.min(max_by_nodes).min(180_000).max(1);

        let bvh = SceneBvh::from_scene_with_budget(scene, gpu_budget);
        let fallback_node = [BvhNode::zeroed()];
        let fallback_tri = [RtTriangle::zeroed()];
        let fallback_mat = [RtMaterial::zeroed()];
        let nodes: &[BvhNode] = if bvh.nodes.is_empty() {
            &fallback_node
        } else {
            &bvh.nodes
        };
        let tris: &[RtTriangle] = if bvh.triangles.is_empty() {
            &fallback_tri
        } else {
            &bvh.triangles
        };
        let mats: &[RtMaterial] = if bvh.materials.is_empty() {
            &fallback_mat
        } else {
            &bvh.materials
        };

        let nodes_buf = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.raytrace.bvh_nodes"),
            contents: bytemuck::cast_slice(nodes),
            usage: wgpu::BufferUsages::STORAGE,
        });
        let triangles_buf = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.raytrace.triangles"),
            contents: bytemuck::cast_slice(tris),
            usage: wgpu::BufferUsages::STORAGE,
        });
        let materials_buf = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.raytrace.materials"),
            contents: bytemuck::cast_slice(mats),
            usage: wgpu::BufferUsages::STORAGE,
        });
        self.gpu_bvh = Some(GpuBvh {
            signature: sig,
            nodes_buf,
            triangles_buf,
            materials_buf,
            node_count: bvh.nodes.len() as u32,
        });
        self.accum_frames = 0;
        true
    }

    #[allow(clippy::too_many_arguments)]
    pub fn run<'a>(
        &'a mut self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        encoder: &mut wgpu::CommandEncoder,
        scene: &mut Scene,
        lights: &[LightUniform],
        hdr: &'a wgpu::TextureView,
        gbuffer: Option<&wgpu::TextureView>,
        camera_world: &Mat4,
        projection: &Mat4,
        width: u32,
        height: u32,
        settings: &RayTracingSettings,
    ) -> &'a wgpu::TextureView {
        if settings.mode == RayTracingMode::Off {
            return hdr;
        }
        if self.pipeline.is_none() {
            return hdr;
        }
        let gbuffer_view = match gbuffer {
            Some(g) => g,
            None => hdr,
        };
        if settings.mode != RayTracingMode::PathTrace && gbuffer.is_none() {
            return hdr;
        }

        let resized = self.ensure_target(device, width, height);
        let bvh_changed = self.ensure_bvh(device, scene);

        let camera_moved = self.last_camera_world != Some(*camera_world)
            || self.last_projection != Some(*projection);
        self.last_camera_world = Some(*camera_world);
        self.last_projection = Some(*projection);

        let reset = resized || bvh_changed || camera_moved || self.accum_frames == 0;
        if reset {
            self.accum_frames = 1;
        } else {
            self.accum_frames = self.accum_frames.saturating_add(1).min(256);
        }
        self.frame_index = self.frame_index.wrapping_add(1);

        // Upload flattened lights.
        let mut rt_lights = Vec::with_capacity(lights.len().max(1));
        for l in lights {
            rt_lights.push(RtLight {
                position: l.position,
                direction: l.direction,
                color: l.color,
                params: l.params,
            });
        }
        if rt_lights.is_empty() {
            rt_lights.push(RtLight::zeroed());
        }
        queue.write_buffer(&self.lights_buf, 0, bytemuck::cast_slice(&rt_lights));

        let gpu_bvh = self.gpu_bvh.as_ref().expect("bvh created above");
        let ambient = scene.environment.ambient_color * scene.environment.ambient_intensity;
        let bg = scene.environment.background;
        let sun = scene.environment.sun_direction.normalize_or(Vec3::Y);
        let params = RtParams {
            camera_world: camera_world.to_cols_array_2d(),
            inverse_projection: projection.inverse().to_cols_array_2d(),
            dims_mode: [width, height, settings.mode as u32, self.frame_index],
            counts: [
                settings.bounces.clamp(1, 6),
                settings.samples_per_pixel.clamp(1, 16),
                lights.len() as u32,
                gpu_bvh.node_count,
            ],
            weights: [
                settings.max_distance.max(1.0),
                settings.reflection_strength.clamp(0.0, 2.0),
                settings.gi_strength.clamp(0.0, 2.0),
                settings.shadow_strength.clamp(0.0, 1.0),
            ],
            ambient_accum: [ambient.x, ambient.y, ambient.z, 1.0 / self.accum_frames as f32],
            sky_color: [
                bg[0],
                bg[1],
                bg[2],
                if scene.environment.sky == SkyMode::Procedural {
                    1.0
                } else {
                    0.0
                },
            ],
            sun_reset: [sun.x, sun.y, sun.z, if reset { 1.0 } else { 0.0 }],
        };
        queue.write_buffer(&self.params_buf, 0, bytemuck::bytes_of(&params));

        let (_, _, target, accum) = self.target.as_ref().expect("target created above");
        let bind_group = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("threenet.bind_group.raytrace"),
            layout: &self.layout,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: self.params_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: gpu_bvh.nodes_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: gpu_bvh.triangles_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: gpu_bvh.materials_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 4,
                    resource: self.lights_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 5,
                    resource: wgpu::BindingResource::TextureView(hdr),
                },
                wgpu::BindGroupEntry {
                    binding: 6,
                    resource: wgpu::BindingResource::TextureView(gbuffer_view),
                },
                wgpu::BindGroupEntry {
                    binding: 7,
                    resource: accum.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 8,
                    resource: wgpu::BindingResource::TextureView(target),
                },
            ],
        });

        let pipeline = self.pipeline.as_ref().expect("checked above");
        let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
            label: Some("threenet.pass.raytrace"),
            timestamp_writes: None,
        });
        pass.set_pipeline(pipeline);
        pass.set_bind_group(0, &bind_group, &[]);
        pass.dispatch_workgroups(width.div_ceil(8), height.div_ceil(8), 1);
        drop(pass);

        target
    }
}

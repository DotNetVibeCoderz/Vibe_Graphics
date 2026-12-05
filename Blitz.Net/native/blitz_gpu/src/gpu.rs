//! Device, caches and the command renderer.
//!
//! The managed side owns ids: every `Texture2D` gets a `u32` id, and render targets use the same id space.
//! Textures are uploaded (fully or by region) when their managed version changes; render targets stay
//! resident on the GPU between batches, and are only uploaded when the CPU touched the pixels.

use std::collections::HashMap;
use std::num::NonZeroU64;
use std::sync::atomic::{AtomicBool, AtomicU8, Ordering};
use std::sync::{Arc, Mutex};

use bytemuck::{Pod, Zeroable};

pub const LDR_FORMAT: wgpu::TextureFormat = wgpu::TextureFormat::Rgba8Unorm;
pub const HDR_FORMAT: wgpu::TextureFormat = wgpu::TextureFormat::Rgba16Float;
pub const SHADOW_FORMAT: wgpu::TextureFormat = wgpu::TextureFormat::Depth32Float;

/// Uniform slots are 256 bytes (the WebGPU minimum dynamic offset alignment).
const SLOT: u64 = 256;
const ARENA_SLOTS: u64 = 256;

pub type Result<T> = std::result::Result<T, String>;

/// One SpriteBatch command, see `sprite.wgsl` for the field meaning. 48 bytes.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct Instance {
    pub a: [f32; 4],
    pub b: [f32; 4],
    pub c: [u32; 4],
}

/// A run of instances sharing texture, blend mode and material.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct Batch {
    pub first: u32,
    pub count: u32,
    /// Managed texture id; 0 binds a 1x1 white texture (shapes).
    pub texture: u32,
    /// 0 Alpha, 1 Additive, 2 Multiply, 3 Opaque (BlendMode order).
    pub blend: u32,
    /// 0 = none.
    pub material: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct Options {
    /// 0 high performance, 1 low power.
    pub power: u32,
    /// Non-zero: use the software adapter (WARP / llvmpipe).
    pub force_fallback: u32,
    /// Non-zero: render into Rgba16Float targets and tonemap on readback/present.
    pub hdr: u32,
    /// 0 clamp, 1 Reinhard, 2 ACES.
    pub tonemap: u32,
    pub exposure: f32,
    /// Bit mask: 1 Vulkan, 2 Metal, 4 DX12, 8 GL. 0 = platform default.
    pub backends: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable)]
struct SpriteGlobals {
    size: [f32; 2],
    inv_size: [f32; 2],
    time: f32,
    pad: [f32; 3],
}

#[repr(C)]
#[derive(Clone, Copy, Pod, Zeroable, Default)]
pub(crate) struct PostUniform {
    pub size: [f32; 4],
    pub p0: [f32; 4],
    pub p1: [f32; 4],
    pub p2: [f32; 4],
}

pub(crate) struct Tex {
    pub texture: wgpu::Texture,
    pub view: wgpu::TextureView,
    pub width: u32,
    pub height: u32,
}

struct SourceTexture {
    tex: Tex,
    bind: wgpu::BindGroup,
    generation: u32,
}

const RB_IDLE: u8 = 0;
const RB_PENDING: u8 = 1;
const RB_MAPPED: u8 = 2;
const RB_FAILED: u8 = 3;

struct Readback {
    buffer: wgpu::Buffer,
    state: Arc<AtomicU8>,
    submission: Option<wgpu::SubmissionIndex>,
}

pub(crate) struct Target {
    pub width: u32,
    pub height: u32,
    pub main: Tex,
    pub scratch: Tex,
    /// HDR targets resolve into this before readback; uploads land here first.
    pub ldr: Option<Tex>,
    sync_read: Option<Readback>,
    async_read: [Option<Readback>; 2],
    next_async: usize,
    pub bloom_down: Vec<Tex>,
    pub bloom_up: Vec<Tex>,
    pub light_map: Option<Tex>,
    pub shadow: Option<Tex>,
}

pub(crate) struct Material {
    pub name: String,
    pub module: wgpu::ShaderModule,
    pub pipelines: HashMap<u32, wgpu::RenderPipeline>,
    pub params: wgpu::Buffer,
    pub param_data: Vec<f32>,
    pub params_dirty: bool,
    pub textures: [u32; 4],
    pub bind: Option<wgpu::BindGroup>,
    pub bind_key: [(u32, u32); 4],
}

pub(crate) struct Arena {
    pub buffer: wgpu::Buffer,
    pub bind: wgpu::BindGroup,
    pub data: Vec<u8>,
}

impl Arena {
    pub fn push<T: Pod>(&mut self, value: &T) -> u32 {
        let offset = self.data.len();
        assert!((offset as u64) < SLOT * ARENA_SLOTS, "uniform arena overflow");
        self.data.extend_from_slice(bytemuck::bytes_of(value));
        self.data.resize(offset + SLOT as usize, 0);
        offset as u32
    }
}

pub(crate) struct Layouts {
    pub uniform: wgpu::BindGroupLayout,
    pub texture: wgpu::BindGroupLayout,
    pub post: wgpu::BindGroupLayout,
    pub material: wgpu::BindGroupLayout,
    pub shadow: wgpu::BindGroupLayout,
}

#[derive(Clone, Copy, PartialEq, Eq, Hash)]
pub(crate) enum PipeKind {
    Sprite,
    Post(&'static str),
    Shadow,
    Light,
}

pub struct Gpu {
    pub(crate) instance: wgpu::Instance,
    pub(crate) adapter: wgpu::Adapter,
    pub(crate) device: wgpu::Device,
    pub(crate) queue: wgpu::Queue,
    pub(crate) hdr: bool,
    pub(crate) tonemap: u32,
    pub(crate) exposure: f32,
    pub(crate) time: f32,
    pub(crate) layouts: Layouts,
    pub(crate) sprite_module: wgpu::ShaderModule,
    pub(crate) post_module: wgpu::ShaderModule,
    pub(crate) light_module: wgpu::ShaderModule,
    pub(crate) linear_sampler: wgpu::Sampler,
    pub(crate) repeat_sampler: wgpu::Sampler,
    pipelines: HashMap<(PipeKind, wgpu::TextureFormat, u32), wgpu::RenderPipeline>,
    textures: HashMap<u32, SourceTexture>,
    pub(crate) targets: HashMap<u32, Target>,
    pub(crate) materials: HashMap<u32, Material>,
    pub(crate) next_material: u32,
    white: SourceTexture,
    pub(crate) arena: Arena,
    instance_buffer: wgpu::Buffer,
    pub(crate) aux_buffers: [wgpu::Buffer; 2],
    error: Arc<Mutex<Option<String>>>,
    lost: Arc<AtomicBool>,
    texture_generation: u32,
    pub(crate) presenters: HashMap<u32, crate::present::Presenter>,
    pub(crate) next_presenter: u32,
    /// Radiance-cascades GI state, created on first use (see gi.rs).
    pub(crate) gi: Option<Box<crate::gi::GiState>>,
}

pub(crate) fn backends_from_mask(mask: u32) -> wgpu::Backends {
    if mask == 0 {
        if let Some(b) = wgpu::Backends::from_env() {
            return b;
        }
        // DX12 only on Windows: enumerating Vulkan crashes on machines with stale loader entries (ThreeNet).
        return if cfg!(target_os = "windows") { wgpu::Backends::DX12 } else { wgpu::Backends::PRIMARY | wgpu::Backends::GL };
    }
    let mut b = wgpu::Backends::empty();
    if mask & 1 != 0 {
        b |= wgpu::Backends::VULKAN;
    }
    if mask & 2 != 0 {
        b |= wgpu::Backends::METAL;
    }
    if mask & 4 != 0 {
        b |= wgpu::Backends::DX12;
    }
    if mask & 8 != 0 {
        b |= wgpu::Backends::GL;
    }
    b
}

pub(crate) fn create_instance(mask: u32) -> wgpu::Instance {
    let mut descriptor = wgpu::InstanceDescriptor::new_without_display_handle();
    descriptor.backends = backends_from_mask(mask);
    wgpu::Instance::new(descriptor)
}

fn blend_state(blend: u32) -> Option<wgpu::BlendState> {
    use wgpu::{BlendComponent as C, BlendFactor as F, BlendOperation as O};
    match blend {
        0 => Some(wgpu::BlendState::PREMULTIPLIED_ALPHA_BLENDING),
        1 => Some(wgpu::BlendState {
            color: C { src_factor: F::One, dst_factor: F::One, operation: O::Add },
            alpha: C { src_factor: F::One, dst_factor: F::One, operation: O::Add },
        }),
        2 => Some(wgpu::BlendState {
            color: C { src_factor: F::Dst, dst_factor: F::OneMinusSrcAlpha, operation: O::Add },
            alpha: C { src_factor: F::Zero, dst_factor: F::One, operation: O::Add },
        }),
        _ => None,
    }
}

impl Gpu {
    /// Creates the device. Tries the preferred adapter first, then the fallback (software) adapter.
    pub fn new(options: &Options, instance: Option<wgpu::Instance>, surface: Option<&wgpu::Surface<'_>>) -> Result<Self> {
        let instance = instance.unwrap_or_else(|| create_instance(options.backends));
        let env_fallback = std::env::var_os("BLITZ_GPU_FALLBACK").is_some_and(|v| v != "0");
        let power = if options.power == 1 { wgpu::PowerPreference::LowPower } else { wgpu::PowerPreference::HighPerformance };
        let mut adapter = None;
        let attempts: &[bool] = if options.force_fallback != 0 || env_fallback { &[true] } else { &[false, true] };
        for &fallback in attempts {
            if let Ok(a) = pollster::block_on(instance.request_adapter(&wgpu::RequestAdapterOptions {
                power_preference: power,
                force_fallback_adapter: fallback,
                compatible_surface: surface,
                apply_limit_buckets: false,
            })) {
                adapter = Some(a);
                break;
            }
        }
        let adapter = adapter.ok_or_else(|| "no GPU adapter available".to_string())?;
        let (device, queue) = pollster::block_on(adapter.request_device(&wgpu::DeviceDescriptor {
            label: Some("blitz.device"),
            // BC texture compression when the adapter has it (compressed.rs falls back to decompression otherwise).
            required_features: adapter.features() & wgpu::Features::TEXTURE_COMPRESSION_BC,
            required_limits: wgpu::Limits::downlevel_defaults().using_resolution(adapter.limits()),
            experimental_features: wgpu::ExperimentalFeatures::disabled(),
            memory_hints: wgpu::MemoryHints::Performance,
            trace: wgpu::Trace::Off,
        }))
        .map_err(|e| format!("device creation failed: {e}"))?;

        let error = Arc::new(Mutex::new(None::<String>));
        {
            let error = error.clone();
            device.on_uncaptured_error(Arc::new(move |e: wgpu::Error| {
                if let Ok(mut slot) = error.lock() {
                    if slot.is_none() {
                        *slot = Some(e.to_string());
                    }
                }
            }));
        }
        let lost = Arc::new(AtomicBool::new(false));
        {
            let lost = lost.clone();
            device.set_device_lost_callback(move |_, _| lost.store(true, Ordering::Release));
        }

        let layouts = create_layouts(&device);
        let sprite_module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("blitz.sprite"),
            source: wgpu::ShaderSource::Wgsl(include_str!("shaders/sprite.wgsl").into()),
        });
        let post_module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("blitz.post"),
            source: wgpu::ShaderSource::Wgsl(include_str!("shaders/post.wgsl").into()),
        });
        let light_module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("blitz.light"),
            source: wgpu::ShaderSource::Wgsl(include_str!("shaders/light.wgsl").into()),
        });
        let linear_sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("blitz.linear_clamp"),
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            ..Default::default()
        });
        let repeat_sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("blitz.linear_repeat"),
            address_mode_u: wgpu::AddressMode::Repeat,
            address_mode_v: wgpu::AddressMode::Repeat,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            ..Default::default()
        });

        let arena_buffer = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("blitz.uniform_arena"),
            size: SLOT * ARENA_SLOTS,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let arena_bind = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("blitz.uniform_arena"),
            layout: &layouts.uniform,
            entries: &[wgpu::BindGroupEntry {
                binding: 0,
                resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                    buffer: &arena_buffer,
                    offset: 0,
                    size: NonZeroU64::new(SLOT),
                }),
            }],
        });

        let white_tex = make_texture(&device, "blitz.white", 1, 1, LDR_FORMAT, source_usage());
        queue.write_texture(
            wgpu::TexelCopyTextureInfo { texture: &white_tex.texture, mip_level: 0, origin: wgpu::Origin3d::ZERO, aspect: wgpu::TextureAspect::All },
            &[255u8; 4],
            wgpu::TexelCopyBufferLayout { offset: 0, bytes_per_row: Some(4), rows_per_image: None },
            wgpu::Extent3d { width: 1, height: 1, depth_or_array_layers: 1 },
        );
        let white_bind = texture_bind(&device, &layouts.texture, &white_tex.view);
        let instance_buffer = vertex_buffer(&device, "blitz.instances", 48 * 4096);
        let aux_buffers = [vertex_buffer(&device, "blitz.aux0", 64 * 1024), vertex_buffer(&device, "blitz.aux1", 64 * 1024)];

        Ok(Self {
            instance,
            adapter,
            device,
            queue,
            hdr: options.hdr != 0,
            tonemap: options.tonemap,
            exposure: if options.exposure > 0.0 { options.exposure } else { 1.0 },
            time: 0.0,
            layouts,
            sprite_module,
            post_module,
            light_module,
            linear_sampler,
            repeat_sampler,
            pipelines: HashMap::new(),
            textures: HashMap::new(),
            targets: HashMap::new(),
            materials: HashMap::new(),
            next_material: 1,
            white: SourceTexture { tex: white_tex, bind: white_bind, generation: 0 },
            arena: Arena { buffer: arena_buffer, bind: arena_bind, data: Vec::with_capacity(4096) },
            instance_buffer,
            aux_buffers,
            error,
            lost,
            texture_generation: 1,
            presenters: HashMap::new(),
            next_presenter: 1,
            gi: None,
        })
    }

    pub fn main_format(&self) -> wgpu::TextureFormat {
        if self.hdr { HDR_FORMAT } else { LDR_FORMAT }
    }

    pub fn info(&self) -> wgpu::AdapterInfo {
        self.adapter.get_info()
    }

    /// Returns (and clears) a validation error raised since the last check, or an error if the device is lost.
    pub(crate) fn check(&self) -> Result<()> {
        if self.lost.load(Ordering::Acquire) {
            return Err("GPU device lost".into());
        }
        if let Ok(mut slot) = self.error.lock() {
            if let Some(e) = slot.take() {
                return Err(e);
            }
        }
        Ok(())
    }

    /// Writes the uniform arena and submits; every operation ends here.
    pub(crate) fn submit(&mut self, encoder: wgpu::CommandEncoder) -> Result<wgpu::SubmissionIndex> {
        if !self.arena.data.is_empty() {
            self.queue.write_buffer(&self.arena.buffer, 0, &self.arena.data);
            self.arena.data.clear();
        }
        let index = self.queue.submit(Some(encoder.finish()));
        self.check()?;
        Ok(index)
    }

    pub(crate) fn encoder(&self, label: &str) -> wgpu::CommandEncoder {
        self.device.create_command_encoder(&wgpu::CommandEncoderDescriptor { label: Some(label) })
    }

    // ------------------------------------------------------------------ pipelines

    pub(crate) fn pipeline(&mut self, kind: PipeKind, format: wgpu::TextureFormat, blend: u32) -> wgpu::RenderPipeline {
        if let Some(p) = self.pipelines.get(&(kind, format, blend)) {
            return p.clone();
        }
        let device = &self.device;
        let l = &self.layouts;
        let p = match kind {
            PipeKind::Sprite => {
                let layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                    label: Some("blitz.sprite"),
                    bind_group_layouts: &[Some(&l.uniform), Some(&l.texture)],
                    immediate_size: 0,
                });
                sprite_pipeline(device, &layout, &self.sprite_module, "fs_main", format, blend)
            }
            PipeKind::Post(entry) => {
                let layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                    label: Some("blitz.post"),
                    bind_group_layouts: &[Some(&l.uniform), Some(&l.post)],
                    immediate_size: 0,
                });
                device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                    label: Some(entry),
                    layout: Some(&layout),
                    vertex: wgpu::VertexState { module: &self.post_module, entry_point: Some("vs_full"), buffers: &[], compilation_options: Default::default() },
                    fragment: Some(wgpu::FragmentState {
                        module: &self.post_module,
                        entry_point: Some(entry),
                        targets: &[Some(wgpu::ColorTargetState { format, blend: blend_state(blend), write_mask: wgpu::ColorWrites::ALL })],
                        compilation_options: Default::default(),
                    }),
                    primitive: wgpu::PrimitiveState::default(),
                    depth_stencil: None,
                    multisample: wgpu::MultisampleState::default(),
                    multiview_mask: None,
                    cache: None,
                })
            }
            PipeKind::Shadow => {
                let layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                    label: Some("blitz.shadow"),
                    bind_group_layouts: &[Some(&l.uniform)],
                    immediate_size: 0,
                });
                let attrs = wgpu::vertex_attr_array![0 => Float32x4, 1 => Float32x4];
                device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                    label: Some("blitz.shadow"),
                    layout: Some(&layout),
                    vertex: wgpu::VertexState {
                        module: &self.light_module,
                        entry_point: Some("vs_shadow"),
                        buffers: &[Some(wgpu::VertexBufferLayout { array_stride: 32, step_mode: wgpu::VertexStepMode::Instance, attributes: &attrs })],
                        compilation_options: Default::default(),
                    },
                    fragment: Some(wgpu::FragmentState { module: &self.light_module, entry_point: Some("fs_shadow"), targets: &[], compilation_options: Default::default() }),
                    primitive: wgpu::PrimitiveState::default(),
                    depth_stencil: Some(wgpu::DepthStencilState {
                        format: SHADOW_FORMAT,
                        depth_write_enabled: Some(true),
                        depth_compare: Some(wgpu::CompareFunction::Less),
                        stencil: Default::default(),
                        bias: Default::default(),
                    }),
                    multisample: wgpu::MultisampleState::default(),
                    multiview_mask: None,
                    cache: None,
                })
            }
            PipeKind::Light => {
                let layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                    label: Some("blitz.light"),
                    bind_group_layouts: &[Some(&l.uniform), Some(&l.shadow)],
                    immediate_size: 0,
                });
                let attrs = wgpu::vertex_attr_array![0 => Float32x4, 1 => Float32x4, 2 => Float32x4, 3 => Float32x4];
                device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                    label: Some("blitz.light"),
                    layout: Some(&layout),
                    vertex: wgpu::VertexState {
                        module: &self.light_module,
                        entry_point: Some("vs_light"),
                        buffers: &[Some(wgpu::VertexBufferLayout { array_stride: 64, step_mode: wgpu::VertexStepMode::Instance, attributes: &attrs })],
                        compilation_options: Default::default(),
                    },
                    fragment: Some(wgpu::FragmentState {
                        module: &self.light_module,
                        entry_point: Some("fs_light"),
                        targets: &[Some(wgpu::ColorTargetState { format, blend: blend_state(1), write_mask: wgpu::ColorWrites::ALL })],
                        compilation_options: Default::default(),
                    }),
                    primitive: wgpu::PrimitiveState::default(),
                    depth_stencil: None,
                    multisample: wgpu::MultisampleState::default(),
                    multiview_mask: None,
                    cache: None,
                })
            }
        };
        self.pipelines.insert((kind, format, blend), p.clone());
        p
    }

    pub(crate) fn post_bind(&self, a: &wgpu::TextureView, b: Option<&wgpu::TextureView>) -> wgpu::BindGroup {
        self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("blitz.post"),
            layout: &self.layouts.post,
            entries: &[
                wgpu::BindGroupEntry { binding: 0, resource: wgpu::BindingResource::TextureView(a) },
                wgpu::BindGroupEntry { binding: 1, resource: wgpu::BindingResource::TextureView(b.unwrap_or(&self.white.tex.view)) },
                wgpu::BindGroupEntry { binding: 2, resource: wgpu::BindingResource::Sampler(&self.linear_sampler) },
            ],
        })
    }

    /// Records one full-screen pass from `src` (and optionally `src_b`) into `dst`.
    #[allow(clippy::too_many_arguments)]
    pub(crate) fn fullscreen(
        &mut self,
        encoder: &mut wgpu::CommandEncoder,
        entry: &'static str,
        dst: &wgpu::TextureView,
        dst_format: wgpu::TextureFormat,
        src: &wgpu::TextureView,
        src_b: Option<&wgpu::TextureView>,
        uniform: &PostUniform,
        scissor: Option<[u32; 4]>,
        load: bool,
    ) {
        let pipeline = self.pipeline(PipeKind::Post(entry), dst_format, u32::MAX);
        let bind = self.post_bind(src, src_b);
        let offset = self.arena.push(uniform);
        let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
            label: Some(entry),
            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                view: dst,
                depth_slice: None,
                resolve_target: None,
                ops: wgpu::Operations {
                    load: if load { wgpu::LoadOp::Load } else { wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT) },
                    store: wgpu::StoreOp::Store,
                },
            })],
            depth_stencil_attachment: None,
            timestamp_writes: None,
            occlusion_query_set: None,
            multiview_mask: None,
        });
        if let Some([x, y, w, h]) = scissor {
            pass.set_scissor_rect(x, y, w, h);
        }
        pass.set_pipeline(&pipeline);
        pass.set_bind_group(0, &self.arena.bind, &[offset]);
        pass.set_bind_group(1, &bind, &[]);
        pass.draw(0..3, 0..1);
    }

    // ------------------------------------------------------------------ textures

    pub fn texture_upload(&mut self, id: u32, width: u32, height: u32, pixels: &[u32], region: [u32; 4]) -> Result<()> {
        if id == 0 || width == 0 || height == 0 || pixels.len() < (width * height) as usize {
            return Err("invalid texture upload".into());
        }
        let mut region = region;
        let recreate = match self.textures.get(&id) {
            Some(t) => t.tex.width != width || t.tex.height != height,
            None => true,
        };
        if recreate {
            let tex = make_texture(&self.device, "blitz.texture", width, height, LDR_FORMAT, source_usage());
            let bind = texture_bind(&self.device, &self.layouts.texture, &tex.view);
            self.texture_generation += 1;
            self.textures.insert(id, SourceTexture { tex, bind, generation: self.texture_generation });
            region = [0, 0, width, height];
        }
        let entry = &self.textures[&id];
        write_region(&self.queue, &entry.tex.texture, width, pixels, region);
        self.check()
    }

    /// Registers an already-filled source texture under a managed id (compressed uploads, see compressed.rs).
    pub(crate) fn texture_insert(&mut self, id: u32, tex: Tex) {
        let bind = texture_bind(&self.device, &self.layouts.texture, &tex.view);
        self.texture_generation += 1;
        self.textures.insert(id, SourceTexture { tex, bind, generation: self.texture_generation });
    }

    pub fn texture_release(&mut self, id: u32) {
        self.textures.remove(&id);
        self.targets.remove(&id);
    }

    pub(crate) fn texture_view_and_gen(&self, id: u32) -> (&wgpu::TextureView, u32) {
        match self.textures.get(&id) {
            Some(t) => (&t.tex.view, t.generation),
            None => (&self.white.tex.view, 0),
        }
    }

    // ------------------------------------------------------------------ targets

    pub(crate) fn ensure_target(&mut self, id: u32, width: u32, height: u32) -> bool {
        if let Some(t) = self.targets.get(&id) {
            if t.width == width && t.height == height {
                return false;
            }
        }
        let format = self.main_format();
        let usage = wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_SRC | wgpu::TextureUsages::COPY_DST;
        let target = Target {
            width,
            height,
            main: make_texture(&self.device, "blitz.target.main", width, height, format, usage),
            scratch: make_texture(&self.device, "blitz.target.scratch", width, height, format, usage),
            ldr: if self.hdr { Some(make_texture(&self.device, "blitz.target.ldr", width, height, LDR_FORMAT, usage)) } else { None },
            sync_read: None,
            async_read: [None, None],
            next_async: 0,
            bloom_down: Vec::new(),
            bloom_up: Vec::new(),
            light_map: None,
            shadow: None,
        };
        // Initialise every render-target texture with a clear before anything else touches it. On DX12, placed
        // render targets (which reuse freed heap memory) must start with a Clear/Discard: a copy alone leaves
        // compression metadata stale on some drivers (seen on Intel as garbage tiles after textures were freed).
        let mut enc = self.encoder("blitz.target.init");
        for view in [Some(&target.main.view), Some(&target.scratch.view), target.ldr.as_ref().map(|t| &t.view)].into_iter().flatten() {
            clear_view(&mut enc, view);
        }
        self.queue.submit(Some(enc.finish()));
        self.targets.insert(id, target);
        true
    }

    /// Copies CPU pixels (a region of them) into the GPU copy of a render target.
    pub fn target_upload(&mut self, id: u32, width: u32, height: u32, pixels: &[u32], region: [u32; 4]) -> Result<()> {
        if pixels.len() < (width * height) as usize {
            return Err("pixel buffer too small".into());
        }
        let mut region = clamp_region(region, width, height);
        if self.ensure_target(id, width, height) {
            region = [0, 0, width, height];
        }
        if region[2] == 0 || region[3] == 0 {
            return Ok(());
        }
        let t = &self.targets[&id];
        match &t.ldr {
            None => {
                write_region(&self.queue, &t.main.texture, width, pixels, region);
                self.check()
            }
            Some(ldr) => {
                write_region(&self.queue, &ldr.texture, width, pixels, region);
                let (ldr_view, main_view) = (ldr.view.clone(), t.main.view.clone());
                let mut enc = self.encoder("blitz.upload");
                let u = PostUniform { size: [width as f32, height as f32, width as f32, height as f32], ..Default::default() };
                self.fullscreen(&mut enc, "fs_copy", &main_view, HDR_FORMAT, &ldr_view, None, &u, Some(region), true);
                self.submit(enc).map(|_| ())
            }
        }
    }

    // ------------------------------------------------------------------ rendering

    pub fn render(&mut self, target_id: u32, scissor: [i32; 4], instances: &[Instance], batches: &[Batch]) -> Result<()> {
        let (width, height, view) = match self.targets.get(&target_id) {
            Some(t) => (t.width, t.height, t.main.view.clone()),
            None => return Err("render target was not uploaded".into()),
        };
        let x0 = scissor[0].clamp(0, width as i32) as u32;
        let y0 = scissor[1].clamp(0, height as i32) as u32;
        let x1 = (scissor[0] + scissor[2]).clamp(0, width as i32) as u32;
        let y1 = (scissor[1] + scissor[3]).clamp(0, height as i32) as u32;
        if x1 <= x0 || y1 <= y0 || instances.is_empty() {
            return Ok(());
        }
        let bytes = std::mem::size_of_val(instances) as u64;
        if bytes > self.instance_buffer.size() {
            self.instance_buffer = vertex_buffer(&self.device, "blitz.instances", bytes.next_power_of_two());
        }
        self.queue.write_buffer(&self.instance_buffer, 0, bytemuck::cast_slice(instances));
        self.upload_material_params();

        let format = self.main_format();
        let globals = SpriteGlobals {
            size: [width as f32, height as f32],
            inv_size: [1.0 / width as f32, 1.0 / height as f32],
            time: self.time,
            pad: [0.0; 3],
        };
        let offset = self.arena.push(&globals);

        // Resolve every pipeline and bind group before the pass borrows the encoder.
        let mut draws: Vec<(wgpu::RenderPipeline, wgpu::BindGroup, Option<wgpu::BindGroup>, u32, u32)> = Vec::with_capacity(batches.len());
        for b in batches {
            let count = b.count.min(instances.len() as u32 - b.first.min(instances.len() as u32));
            if count == 0 {
                continue;
            }
            let (pipeline, material_bind) = if b.material != 0 && self.materials.contains_key(&b.material) {
                let p = self.material_pipeline(b.material, format, b.blend)?;
                let bind = self.material_bind(b.material);
                (p, Some(bind))
            } else {
                (self.pipeline(PipeKind::Sprite, format, b.blend), None)
            };
            let tex_bind = match self.textures.get(&b.texture) {
                Some(t) => t.bind.clone(),
                None => self.white.bind.clone(),
            };
            draws.push((pipeline, tex_bind, material_bind, b.first, count));
        }

        let mut enc = self.encoder("blitz.render");
        {
            let mut pass = enc.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("blitz.batch"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &view,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations { load: wgpu::LoadOp::Load, store: wgpu::StoreOp::Store },
                })],
                depth_stencil_attachment: None,
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            pass.set_scissor_rect(x0, y0, x1 - x0, y1 - y0);
            pass.set_vertex_buffer(0, self.instance_buffer.slice(..bytes));
            pass.set_bind_group(0, &self.arena.bind, &[offset]);
            for (pipeline, tex_bind, mat_bind, first, count) in &draws {
                pass.set_pipeline(pipeline);
                pass.set_bind_group(1, tex_bind, &[]);
                if let Some(m) = mat_bind {
                    pass.set_bind_group(2, m, &[]);
                }
                pass.draw(0..6, *first..*first + *count);
            }
        }
        self.submit(enc).map(|_| ())
    }

    // ------------------------------------------------------------------ readback

    fn readback_source(&mut self, id: u32, encoder: &mut wgpu::CommandEncoder) -> Result<(wgpu::Texture, u32, u32)> {
        let t = self.targets.get(&id).ok_or("unknown render target")?;
        let (w, h) = (t.width, t.height);
        match &t.ldr {
            None => Ok((t.main.texture.clone(), w, h)),
            Some(ldr) => {
                let (ldr_view, ldr_tex, main_view) = (ldr.view.clone(), ldr.texture.clone(), t.main.view.clone());
                let u = PostUniform {
                    size: [w as f32, h as f32, w as f32, h as f32],
                    p0: [self.tonemap as f32, self.exposure, 0.0, 0.0],
                    ..Default::default()
                };
                self.fullscreen(encoder, "fs_resolve", &ldr_view, LDR_FORMAT, &main_view, None, &u, None, false);
                Ok((ldr_tex, w, h))
            }
        }
    }

    fn make_readback(&self, w: u32, h: u32) -> Readback {
        Readback {
            buffer: self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("blitz.readback"),
                size: padded_row(w) as u64 * h as u64,
                usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
                mapped_at_creation: false,
            }),
            state: Arc::new(AtomicU8::new(RB_IDLE)),
            submission: None,
        }
    }

    /// Synchronous readback: waits for the GPU. Used by default and by tests.
    pub fn target_read(&mut self, id: u32, out: &mut [u32]) -> Result<()> {
        let mut enc = self.encoder("blitz.readback");
        let (tex, w, h) = self.readback_source(id, &mut enc)?;
        if out.len() < (w * h) as usize {
            return Err("output buffer too small".into());
        }
        let needs = self.targets[&id].sync_read.is_none();
        if needs {
            let rb = self.make_readback(w, h);
            self.targets.get_mut(&id).unwrap().sync_read = Some(rb);
        }
        let buffer = self.targets[&id].sync_read.as_ref().unwrap().buffer.clone();
        copy_to_buffer(&mut enc, &tex, &buffer, w, h);
        let index = self.submit(enc)?;
        let slice = buffer.slice(..);
        let (tx, rx) = std::sync::mpsc::channel();
        slice.map_async(wgpu::MapMode::Read, move |r| {
            let _ = tx.send(r);
        });
        self.device
            .poll(wgpu::PollType::Wait { submission_index: Some(index), timeout: None })
            .map_err(|e| format!("poll failed: {e}"))?;
        rx.recv().map_err(|e| e.to_string())?.map_err(|e| format!("map failed: {e}"))?;
        {
            let data = slice.get_mapped_range().map_err(|e| e.to_string())?;
            unpack_rows(&data, out, w, h);
        }
        buffer.unmap();
        self.check()
    }

    /// Double-buffered readback: queues a copy of the current frame and writes the PREVIOUS frame into `out`.
    /// Returns true when `out` was written. The CPU only ever waits for the frame before, never this one.
    pub fn target_read_async(&mut self, id: u32, out: &mut [u32]) -> Result<bool> {
        let mut enc = self.encoder("blitz.readback.async");
        let (tex, w, h) = self.readback_source(id, &mut enc)?;
        if out.len() < (w * h) as usize {
            return Err("output buffer too small".into());
        }
        for i in 0..2 {
            if self.targets[&id].async_read[i].is_none() {
                let rb = self.make_readback(w, h);
                self.targets.get_mut(&id).unwrap().async_read[i] = Some(rb);
            }
        }
        let cur = self.targets[&id].next_async;
        let prev = cur ^ 1;
        // The current slot was consumed as "previous" by the last call; make sure it is free.
        self.drain(id, cur, None)?;
        let buffer = self.targets[&id].async_read[cur].as_ref().unwrap().buffer.clone();
        copy_to_buffer(&mut enc, &tex, &buffer, w, h);
        let index = self.submit(enc)?;
        {
            let t = self.targets.get_mut(&id).unwrap();
            let rb = t.async_read[cur].as_mut().unwrap();
            let state = rb.state.clone();
            state.store(RB_PENDING, Ordering::Release);
            rb.submission = Some(index);
            rb.buffer.slice(..).map_async(wgpu::MapMode::Read, move |r| {
                state.store(if r.is_ok() { RB_MAPPED } else { RB_FAILED }, Ordering::Release);
            });
            t.next_async = prev;
        }
        self.drain(id, prev, Some(out))
    }

    /// Waits for slot `slot` (if pending), copies it into `out` when given, and unmaps it.
    fn drain(&mut self, id: u32, slot: usize, out: Option<&mut [u32]>) -> Result<bool> {
        let (w, h) = (self.targets[&id].width, self.targets[&id].height);
        let (state, submission, buffer) = {
            let rb = self.targets[&id].async_read[slot].as_ref().unwrap();
            (rb.state.clone(), rb.submission.clone(), rb.buffer.clone())
        };
        let s = state.load(Ordering::Acquire);
        if s == RB_IDLE {
            return Ok(false);
        }
        if s == RB_PENDING {
            self.device
                .poll(wgpu::PollType::Wait { submission_index: submission, timeout: None })
                .map_err(|e| format!("poll failed: {e}"))?;
        }
        let s = state.load(Ordering::Acquire);
        let mut wrote = false;
        if s == RB_MAPPED {
            if let Some(out) = out {
                let data = buffer.slice(..).get_mapped_range().map_err(|e| e.to_string())?;
                unpack_rows(&data, out, w, h);
                wrote = true;
            }
            buffer.unmap();
        }
        state.store(RB_IDLE, Ordering::Release);
        Ok(wrote)
    }
}

// ---------------------------------------------------------------------- helpers

pub(crate) fn source_usage() -> wgpu::TextureUsages {
    wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST
}

pub(crate) fn make_texture(device: &wgpu::Device, label: &str, width: u32, height: u32, format: wgpu::TextureFormat, usage: wgpu::TextureUsages) -> Tex {
    let texture = device.create_texture(&wgpu::TextureDescriptor {
        label: Some(label),
        size: wgpu::Extent3d { width: width.max(1), height: height.max(1), depth_or_array_layers: 1 },
        mip_level_count: 1,
        sample_count: 1,
        dimension: wgpu::TextureDimension::D2,
        format,
        usage,
        view_formats: &[],
    });
    let view = texture.create_view(&Default::default());
    Tex { texture, view, width: width.max(1), height: height.max(1) }
}

/// Records a pass that only clears `view` to transparent black.
pub(crate) fn clear_view(enc: &mut wgpu::CommandEncoder, view: &wgpu::TextureView) {
    let _ = enc.begin_render_pass(&wgpu::RenderPassDescriptor {
        label: Some("blitz.clear"),
        color_attachments: &[Some(wgpu::RenderPassColorAttachment {
            view,
            depth_slice: None,
            resolve_target: None,
            ops: wgpu::Operations { load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT), store: wgpu::StoreOp::Store },
        })],
        depth_stencil_attachment: None,
        timestamp_writes: None,
        occlusion_query_set: None,
        multiview_mask: None,
    });
}

fn vertex_buffer(device: &wgpu::Device, label: &str, size: u64) -> wgpu::Buffer {
    device.create_buffer(&wgpu::BufferDescriptor {
        label: Some(label),
        size,
        usage: wgpu::BufferUsages::VERTEX | wgpu::BufferUsages::COPY_DST,
        mapped_at_creation: false,
    })
}

pub(crate) fn grow_vertex_buffer(device: &wgpu::Device, buffer: &mut wgpu::Buffer, bytes: u64) {
    if bytes > buffer.size() {
        *buffer = vertex_buffer(device, "blitz.aux", bytes.next_power_of_two());
    }
}

fn texture_bind(device: &wgpu::Device, layout: &wgpu::BindGroupLayout, view: &wgpu::TextureView) -> wgpu::BindGroup {
    device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("blitz.texture"),
        layout,
        entries: &[wgpu::BindGroupEntry { binding: 0, resource: wgpu::BindingResource::TextureView(view) }],
    })
}

fn clamp_region(r: [u32; 4], w: u32, h: u32) -> [u32; 4] {
    let x = r[0].min(w);
    let y = r[1].min(h);
    [x, y, r[2].min(w - x), r[3].min(h - y)]
}

fn write_region(queue: &wgpu::Queue, texture: &wgpu::Texture, width: u32, pixels: &[u32], region: [u32; 4]) {
    let [x, y, rw, rh] = region;
    if rw == 0 || rh == 0 {
        return;
    }
    let bytes: &[u8] = bytemuck::cast_slice(pixels);
    queue.write_texture(
        wgpu::TexelCopyTextureInfo { texture, mip_level: 0, origin: wgpu::Origin3d { x, y, z: 0 }, aspect: wgpu::TextureAspect::All },
        bytes,
        wgpu::TexelCopyBufferLayout { offset: ((y * width + x) * 4) as u64, bytes_per_row: Some(width * 4), rows_per_image: None },
        wgpu::Extent3d { width: rw, height: rh, depth_or_array_layers: 1 },
    );
}

fn padded_row(w: u32) -> u32 {
    let row = w * 4;
    row.div_ceil(256) * 256
}

fn copy_to_buffer(enc: &mut wgpu::CommandEncoder, tex: &wgpu::Texture, buffer: &wgpu::Buffer, w: u32, h: u32) {
    enc.copy_texture_to_buffer(
        wgpu::TexelCopyTextureInfo { texture: tex, mip_level: 0, origin: wgpu::Origin3d::ZERO, aspect: wgpu::TextureAspect::All },
        wgpu::TexelCopyBufferInfo {
            buffer,
            layout: wgpu::TexelCopyBufferLayout { offset: 0, bytes_per_row: Some(padded_row(w)), rows_per_image: Some(h) },
        },
        wgpu::Extent3d { width: w, height: h, depth_or_array_layers: 1 },
    );
}

fn unpack_rows(data: &[u8], out: &mut [u32], w: u32, h: u32) {
    let stride = padded_row(w) as usize;
    let row_bytes = (w * 4) as usize;
    let dst: &mut [u8] = bytemuck::cast_slice_mut(&mut out[..(w * h) as usize]);
    if stride == row_bytes {
        dst.copy_from_slice(&data[..row_bytes * h as usize]);
        return;
    }
    for y in 0..h as usize {
        dst[y * row_bytes..(y + 1) * row_bytes].copy_from_slice(&data[y * stride..y * stride + row_bytes]);
    }
}

fn sprite_pipeline(
    device: &wgpu::Device,
    layout: &wgpu::PipelineLayout,
    module: &wgpu::ShaderModule,
    fs_entry: &str,
    format: wgpu::TextureFormat,
    blend: u32,
) -> wgpu::RenderPipeline {
    let attrs = wgpu::vertex_attr_array![0 => Float32x4, 1 => Float32x4, 2 => Uint32x4];
    device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
        label: Some("blitz.sprite"),
        layout: Some(layout),
        vertex: wgpu::VertexState {
            module,
            entry_point: Some("vs_main"),
            buffers: &[Some(wgpu::VertexBufferLayout { array_stride: 48, step_mode: wgpu::VertexStepMode::Instance, attributes: &attrs })],
            compilation_options: Default::default(),
        },
        fragment: Some(wgpu::FragmentState {
            module,
            entry_point: Some(fs_entry),
            targets: &[Some(wgpu::ColorTargetState { format, blend: blend_state(blend), write_mask: wgpu::ColorWrites::ALL })],
            compilation_options: Default::default(),
        }),
        primitive: wgpu::PrimitiveState { cull_mode: None, ..Default::default() },
        depth_stencil: None,
        multisample: wgpu::MultisampleState::default(),
        multiview_mask: None,
        cache: None,
    })
}

pub(crate) fn material_pipeline_raw(
    device: &wgpu::Device,
    layouts: &Layouts,
    module: &wgpu::ShaderModule,
    format: wgpu::TextureFormat,
    blend: u32,
) -> wgpu::RenderPipeline {
    let layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
        label: Some("blitz.material"),
        bind_group_layouts: &[Some(&layouts.uniform), Some(&layouts.texture), Some(&layouts.material)],
        immediate_size: 0,
    });
    sprite_pipeline(device, &layout, module, "fs_material", format, blend)
}

fn create_layouts(device: &wgpu::Device) -> Layouts {
    let tex = |binding: u32| wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::FRAGMENT,
        ty: wgpu::BindingType::Texture {
            sample_type: wgpu::TextureSampleType::Float { filterable: true },
            view_dimension: wgpu::TextureViewDimension::D2,
            multisampled: false,
        },
        count: None,
    };
    let sampler = |binding: u32| wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::FRAGMENT,
        ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
        count: None,
    };
    let uniform = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
        label: Some("blitz.layout.uniform"),
        entries: &[wgpu::BindGroupLayoutEntry {
            binding: 0,
            visibility: wgpu::ShaderStages::VERTEX | wgpu::ShaderStages::FRAGMENT,
            ty: wgpu::BindingType::Buffer { ty: wgpu::BufferBindingType::Uniform, has_dynamic_offset: true, min_binding_size: None },
            count: None,
        }],
    });
    let texture = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor { label: Some("blitz.layout.texture"), entries: &[tex(0)] });
    let post = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor { label: Some("blitz.layout.post"), entries: &[tex(0), tex(1), sampler(2)] });
    let material = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
        label: Some("blitz.layout.material"),
        entries: &[
            wgpu::BindGroupLayoutEntry {
                binding: 0,
                visibility: wgpu::ShaderStages::FRAGMENT,
                ty: wgpu::BindingType::Buffer { ty: wgpu::BufferBindingType::Uniform, has_dynamic_offset: false, min_binding_size: None },
                count: None,
            },
            tex(1),
            tex(2),
            tex(3),
            tex(4),
            sampler(5),
        ],
    });
    let shadow = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
        label: Some("blitz.layout.shadow"),
        entries: &[wgpu::BindGroupLayoutEntry {
            binding: 0,
            visibility: wgpu::ShaderStages::FRAGMENT,
            ty: wgpu::BindingType::Texture {
                sample_type: wgpu::TextureSampleType::Depth,
                view_dimension: wgpu::TextureViewDimension::D2,
                multisampled: false,
            },
            count: None,
        }],
    });
    Layouts { uniform, texture, post, material, shadow }
}

//! Bind group layouts and the render pipeline cache for the scene pass.

use std::collections::HashMap;

use crate::geometry::{Topology, Vertex};
use crate::material::{CullMode, Material};
use crate::shader::{CustomShader, ShaderPass, compose};
use crate::renderer::uniforms::{
    FrameUniform, LightsUniform, MaterialUniform, ObjectUniform, ShadowUniform,
};

pub const DEPTH_FORMAT: wgpu::TextureFormat = wgpu::TextureFormat::Depth32Float;
pub const HDR_FORMAT: wgpu::TextureFormat = wgpu::TextureFormat::Rgba16Float;

/// The three bind group layouts of the scene shader:
/// frame (per view), material (per material) and object (per draw, dynamic).
#[derive(Debug)]
pub struct Layouts {
    pub frame: wgpu::BindGroupLayout,
    pub material: wgpu::BindGroupLayout,
    pub object: wgpu::BindGroupLayout,
}

impl Layouts {
    pub fn new(device: &wgpu::Device) -> Self {
        let uniform = |binding: u32, visibility: wgpu::ShaderStages, size: u64, dynamic: bool| {
            wgpu::BindGroupLayoutEntry {
                binding,
                visibility,
                ty: wgpu::BindingType::Buffer {
                    ty: wgpu::BufferBindingType::Uniform,
                    has_dynamic_offset: dynamic,
                    min_binding_size: wgpu::BufferSize::new(size),
                },
                count: None,
            }
        };
        let texture = |binding: u32| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: wgpu::ShaderStages::FRAGMENT,
            ty: wgpu::BindingType::Texture {
                sample_type: wgpu::TextureSampleType::Float { filterable: true },
                view_dimension: wgpu::TextureViewDimension::D2,
                multisampled: false,
            },
            count: None,
        };
        // A slot that takes any float texture, filterable or not, and so can
        // hold an Rgba32Float height field. Nothing may `textureSample` it; the
        // effect shaders `textureLoad` it and interpolate themselves.
        let raw_texture = |binding: u32| wgpu::BindGroupLayoutEntry {
            binding,
            visibility: wgpu::ShaderStages::VERTEX_FRAGMENT,
            ty: wgpu::BindingType::Texture {
                sample_type: wgpu::TextureSampleType::Float { filterable: false },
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

        let frame = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("threenet.layout.frame"),
            entries: &[
                uniform(
                    0,
                    wgpu::ShaderStages::VERTEX_FRAGMENT,
                    size_of::<FrameUniform>() as u64,
                    false,
                ),
                uniform(
                    1,
                    wgpu::ShaderStages::FRAGMENT,
                    size_of::<LightsUniform>() as u64,
                    false,
                ),
                texture(2),
                sampler(3),
                // Shadow map array + comparison sampler + cascade matrices.
                wgpu::BindGroupLayoutEntry {
                    binding: 4,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Depth,
                        view_dimension: wgpu::TextureViewDimension::D2Array,
                        multisampled: false,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 5,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Comparison),
                    count: None,
                },
                uniform(
                    6,
                    wgpu::ShaderStages::FRAGMENT,
                    size_of::<ShadowUniform>() as u64,
                    false,
                ),
                // Blurred SSAO term.
                texture(7),
                sampler(8),
                // What the opaque pass left, for a transmissive surface to
                // refract. Bound to the HDR target itself when nothing needs it.
                texture(10),
                // Cube environment map, bound to a 1x1 black cube when unset.
                wgpu::BindGroupLayoutEntry {
                    binding: 9,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::Cube,
                        multisampled: false,
                    },
                    count: None,
                },
                // Local reflection probe cube map, bound to a 1x1 black cube when unset.
                wgpu::BindGroupLayoutEntry {
                    binding: 11,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Texture {
                        sample_type: wgpu::TextureSampleType::Float { filterable: true },
                        view_dimension: wgpu::TextureViewDimension::Cube,
                        multisampled: false,
                    },
                    count: None,
                },
                // Non-comparison nearest sampler for PCSS blocker depth lookups.
                wgpu::BindGroupLayoutEntry {
                    binding: 12,
                    visibility: wgpu::ShaderStages::FRAGMENT,
                    ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::NonFiltering),
                    count: None,
                },
                // Planar reflection HDR color texture, bound to 1x1 black when unused.
                texture(13),
            ],
        });

        let material = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("threenet.layout.material"),
            entries: &[
                uniform(
                    0,
                    wgpu::ShaderStages::VERTEX_FRAGMENT,
                    size_of::<MaterialUniform>() as u64,
                    false,
                ),
                texture(1),
                texture(2),
                texture(3),
                texture(4),
                texture(5),
                sampler(6),
                // Free slot: the built-in shading never reads it, custom shaders
                // read it as `custom_texture`. The vertex stage needs it too,
                // because that is where a water surface is displaced.
                raw_texture(7),
                // Height / displacement map: vertex displacement + fragment POM.
                raw_texture(8),
                // Baked lightmap irradiance texture (supports HDR Rgba32Float and LDR).
                raw_texture(9),
            ],
        });

        let object = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("threenet.layout.object"),
            entries: &[uniform(
                0,
                wgpu::ShaderStages::VERTEX,
                size_of::<ObjectUniform>() as u64,
                true,
            )],
        });

        Self {
            frame,
            material,
            object,
        }
    }
}

/// How a pipeline writes into the colour target.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Blend {
    /// Writes the fragment as it is.
    Opaque,
    /// `src * a + dst * (1 - a)`, the usual transparency.
    Alpha,
    /// `src * a + dst`: light added to the frame, never subtracted.
    Additive,
}

impl Blend {
    fn state(self) -> Option<wgpu::BlendState> {
        match self {
            Blend::Opaque => None,
            Blend::Alpha => Some(wgpu::BlendState::ALPHA_BLENDING),
            Blend::Additive => Some(wgpu::BlendState {
                color: wgpu::BlendComponent {
                    src_factor: wgpu::BlendFactor::SrcAlpha,
                    dst_factor: wgpu::BlendFactor::One,
                    operation: wgpu::BlendOperation::Add,
                },
                alpha: wgpu::BlendComponent {
                    src_factor: wgpu::BlendFactor::One,
                    dst_factor: wgpu::BlendFactor::One,
                    operation: wgpu::BlendOperation::Add,
                },
            }),
        }
    }

    #[inline]
    fn is_blended(self) -> bool {
        !matches!(self, Blend::Opaque)
    }
}

/// Which pass a scene pipeline renders.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum PipelinePass {
    /// Lit colour into the HDR target.
    Forward,
    /// Surface attributes into the deferred G-buffer.
    GBuffer,
}

/// Formats of the five deferred G-buffer targets.
pub const GBUFFER_FORMATS: [wgpu::TextureFormat; 5] = [wgpu::TextureFormat::Rgba16Float; 5];

/// Shader feature switches baked into a scene pipeline's shader module
/// (`TN_*` constants in `common.wgsl`). A cleared bit removes that code from
/// the pipeline's shader, which is what keeps the scene shader small enough
/// for mobile GPUs.
///
/// The switches are plain `const`s rewritten in the source rather than WGSL
/// `override`s: naga's override pass rejects some valid shaders (custom
/// effect shaders failed with `ExpressionAlreadyInScope`).
pub mod features {
    /// Clearcoat, sheen, anisotropy, iridescence and transmission.
    pub const EXTENDED: u32 = 1 << 0;
    /// Image based lighting from the environment map or the procedural sky.
    pub const IBL: u32 = 1 << 1;
    pub const DEBUG: u32 = 1 << 2;
    pub const SHADOWS: u32 = 1 << 3;
    pub const CLIP: u32 = 1 << 4;
    pub const PROBE: u32 = 1 << 5;
    pub const SSAO: u32 = 1 << 6;
    /// Alpha masking. Its `discard` costs every pixel of the surface the early
    /// depth test (and hidden surface removal on tiled GPUs), so only materials
    /// that are masked may carry it.
    pub const MASK: u32 = 1 << 7;
    /// The bits that depend on the frame rather than on the material.
    pub const FRAME: u32 = IBL | DEBUG | SHADOWS | CLIP | PROBE | SSAO;

    const SWITCHES: [(&str, u32); 8] = [
        ("TN_EXTENDED", EXTENDED),
        ("TN_IBL", IBL),
        ("TN_DEBUG", DEBUG),
        ("TN_SHADOWS", SHADOWS),
        ("TN_CLIP", CLIP),
        ("TN_PROBE", PROBE),
        ("TN_SSAO", SSAO),
        ("TN_MASK", MASK),
    ];

    /// Switches off, in composed shader source, every feature missing from
    /// `mask`. `common.wgsl` declares each switch as `const TN_X: bool = true;`.
    pub fn apply(source: &str, mask: u32) -> String {
        let mut source = source.to_owned();
        for (name, bit) in SWITCHES {
            if mask & bit == 0 {
                let on = format!("const {name}: bool = true;");
                debug_assert!(source.contains(&on), "{name} missing from the shader prelude");
                source = source.replacen(&on, &format!("const {name}: bool = false;"), 1);
            }
        }
        source
    }
}

/// Everything that forces a distinct pipeline object.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct PipelineKey {
    pub pass: PipelinePass,
    pub topology: Topology,
    pub cull: CullMode,
    pub blend: Blend,
    pub depth_write: bool,
    pub depth_test: bool,
    pub wireframe: bool,
    pub samples: u32,
    pub format: wgpu::TextureFormat,
    /// Custom shader id (0 = built-in) and its version.
    pub shader: u32,
    pub shader_version: u32,
    /// Draws many copies from one instance buffer. A different vertex buffer
    /// layout and a different entry point, so it needs its own pipeline.
    pub instanced: bool,
    /// Flips triangle front-face winding from CCW to CW (used for mirrored planar reflection views).
    pub invert_winding: bool,
    /// Shader features this pipeline keeps (`features::*`). The material bits
    /// come from `for_material`; the frame bits are added per frame.
    pub features: u32,
}

impl PipelineKey {
    pub fn for_material(
        material: &Material,
        topology: Topology,
        samples: u32,
        format: wgpu::TextureFormat,
        shader: Option<&CustomShader>,
    ) -> Self {
        let blend = match material.alpha_mode {
            crate::material::AlphaMode::Additive => Blend::Additive,
            _ if material.is_transparent() => Blend::Alpha,
            _ => Blend::Opaque,
        };
        let shader_id = if shader.is_some() { material.shader.unwrap_or(0) } else { 0 };
        // A custom surface hook can switch any extended lobe on by itself, so
        // one that names them keeps them.
        let extended = shader.is_some_and(CustomShader::uses_extended_lobes)
            || material.clearcoat > 0.0
            || material.sheen.max_element() > 0.0
            || material.transmission > 0.0
            || material.iridescence > 0.0
            || material.anisotropy.abs() > 0.001
            || material.anisotropy_rotation.abs() > 0.0001
            || material.parallax_scale > 0.0
            || material.translucency > 0.0
            || material.subsurface > 0.0;
        Self {
            pass: PipelinePass::Forward,
            topology,
            cull: material.cull_mode,
            blend,
            // Transparent surfaces must not occlude each other.
            depth_write: material.depth_write && !blend.is_blended(),
            depth_test: material.depth_test,
            wireframe: material.wireframe,
            samples,
            format,
            shader: shader_id,
            shader_version: shader.map_or(0, CustomShader::version),
            instanced: false,
            invert_winding: false,
            features: if extended { features::EXTENDED } else { 0 }
                | if material.alpha_mode == crate::material::AlphaMode::Mask { features::MASK } else { 0 },
        }
    }

    /// The deferred G-buffer variant of this key (single sample, no blending).
    pub fn gbuffer(mut self) -> Self {
        self.pass = PipelinePass::GBuffer;
        self.blend = Blend::Opaque;
        self.samples = 1;
        self.format = GBUFFER_FORMATS[0];
        self
    }
}

/// How many different custom shaders keep their pipelines. More than any scene
/// uses; the limit is for editors, where every keystroke is a new shader.
const MAX_SOURCES: usize = 32;

#[derive(Debug)]
struct Source {
    number: u32,
    /// When a scene last brought it along.
    used: u64,
}

#[derive(Debug)]
pub struct PipelineCache {
    pipeline_layout: wgpu::PipelineLayout,
    modules: HashMap<(u32, PipelinePass, u32), wgpu::ShaderModule>,
    pipelines: HashMap<PipelineKey, wgpu::RenderPipeline>,
    /// Custom shaders by what they say, numbered from 1. Two scenes that bring
    /// the same source share its pipelines, so loading a level again compiles
    /// nothing. At most [`MAX_SOURCES`] are kept, the latest used ones.
    sources: HashMap<String, Source>,
    /// Which source a shader version stands for. Versions are unique in the
    /// process; ids are not, every scene starts counting at 1.
    known: HashMap<u32, u32>,
    clock: u64,
    next_source: u32,
    polygon_mode_line: bool,
}

impl PipelineCache {
    pub fn new(device: &wgpu::Device, layouts: &Layouts, polygon_mode_line: bool) -> Self {
        let pipeline_layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("threenet.pipeline_layout.scene"),
            bind_group_layouts: &[
                Some(&layouts.frame),
                Some(&layouts.material),
                Some(&layouts.object),
            ],
            immediate_size: 0,
        });
        Self {
            pipeline_layout,
            modules: HashMap::new(),
            pipelines: HashMap::new(),
            sources: HashMap::new(),
            known: HashMap::new(),
            clock: 0,
            next_source: 1,
            polygon_mode_line,
        }
    }

    /// Number of pipelines compiled so far and still kept.
    pub fn len(&self) -> usize {
        self.pipelines.len()
    }

    pub fn is_empty(&self) -> bool {
        self.pipelines.is_empty()
    }

    pub fn clear(&mut self) {
        self.pipelines.clear();
    }

    fn source_of(&mut self, version: u32, hooks: &str) -> u32 {
        if let Some(number) = self.known.get(&version) {
            return *number;
        }
        self.clock += 1;
        if let Some(source) = self.sources.get_mut(hooks) {
            source.used = self.clock;
            self.known.insert(version, source.number);
            return source.number;
        }
        if self.sources.len() >= MAX_SOURCES
            && let Some(oldest) = self.sources.values().min_by_key(|source| source.used).map(|s| s.number)
        {
            self.sources.retain(|_, source| source.number != oldest);
            self.known.retain(|_, number| *number != oldest);
            self.modules.retain(|(number, ..), _| *number != oldest);
            self.pipelines.retain(|key, _| key.shader != oldest);
        }
        let number = self.next_source;
        self.next_source += 1;
        self.sources.insert(hooks.to_owned(), Source { number, used: self.clock });
        self.known.insert(version, number);
        number
    }

    /// Returns (and builds on first use) the pipeline for `key`. `shader` must be
    /// the custom shader named by `key.shader`, if any.
    pub fn get(
        &mut self,
        device: &wgpu::Device,
        mut key: PipelineKey,
        shader: Option<&CustomShader>,
    ) -> &wgpu::RenderPipeline {
        if let Some(shader) = shader {
            // From here on the key names the source, not the scene's shader.
            key.shader = self.source_of(key.shader_version, &shader.hooks);
            key.shader_version = 0;
        }
        let module_key = (key.shader, key.pass, key.features);
        if !self.modules.contains_key(&module_key) {
            let pass = match key.pass {
                PipelinePass::Forward => ShaderPass::Forward,
                PipelinePass::GBuffer => ShaderPass::DeferredGBuffer,
            };
            let source = features::apply(&compose(pass, shader.map(|s| s.hooks.as_str())), key.features);
            let module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some(if key.shader == 0 {
                    "threenet.shader.scene"
                } else {
                    "threenet.shader.custom"
                }),
                source: wgpu::ShaderSource::Wgsl(source.into()),
            });
            self.modules.insert(module_key, module);
        }

        let polygon_mode_line = self.polygon_mode_line;
        let module = &self.modules[&module_key];
        let pipeline_layout = &self.pipeline_layout;
        self.pipelines.entry(key).or_insert_with(|| {
            let wireframe = key.wireframe && polygon_mode_line;
            let blend = key.blend.state();
            let forward_target = [Some(wgpu::ColorTargetState {
                format: key.format,
                blend,
                write_mask: wgpu::ColorWrites::ALL,
            })];
            let gbuffer_targets = GBUFFER_FORMATS.map(|format| {
                Some(wgpu::ColorTargetState {
                    format,
                    blend: None,
                    write_mask: wgpu::ColorWrites::ALL,
                })
            });
            let (entry_point, targets): (&str, &[Option<wgpu::ColorTargetState>]) = match key.pass {
                PipelinePass::Forward => ("fs_main", &forward_target),
                PipelinePass::GBuffer => ("fs_gbuffer", &gbuffer_targets),
            };
            device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                label: Some("threenet.pipeline.scene"),
                layout: Some(pipeline_layout),
                vertex: wgpu::VertexState {
                    module,
                    entry_point: Some(if key.instanced { "vs_instanced" } else { "vs_main" }),
                    buffers: if key.instanced {
                        &[Some(Vertex::LAYOUT), Some(Vertex::INSTANCE_LAYOUT)]
                    } else {
                        &[Some(Vertex::LAYOUT)]
                    },
                    compilation_options: Default::default(),
                },
                fragment: Some(wgpu::FragmentState {
                    module,
                    entry_point: Some(entry_point),
                    targets,
                    compilation_options: Default::default(),
                }),
                primitive: wgpu::PrimitiveState {
                    topology: key.topology.to_wgpu(),
                    strip_index_format: None,
                    front_face: if key.invert_winding {
                        wgpu::FrontFace::Cw
                    } else {
                        wgpu::FrontFace::Ccw
                    },
                    // Culling only applies to triangles.
                    cull_mode: if key.topology == Topology::TriangleList {
                        key.cull.to_wgpu()
                    } else {
                        None
                    },
                    polygon_mode: if wireframe {
                        wgpu::PolygonMode::Line
                    } else {
                        wgpu::PolygonMode::Fill
                    },
                    unclipped_depth: false,
                    conservative: false,
                },
                depth_stencil: Some(wgpu::DepthStencilState {
                    format: DEPTH_FORMAT,
                    depth_write_enabled: Some(key.depth_write),
                    depth_compare: Some(if key.depth_test {
                        wgpu::CompareFunction::LessEqual
                    } else {
                        wgpu::CompareFunction::Always
                    }),
                    stencil: wgpu::StencilState::default(),
                    bias: wgpu::DepthBiasState::default(),
                }),
                multisample: wgpu::MultisampleState {
                    count: key.samples,
                    mask: !0,
                    alpha_to_coverage_enabled: false,
                },
                multiview_mask: None,
                cache: None,
            })
        })
    }
}

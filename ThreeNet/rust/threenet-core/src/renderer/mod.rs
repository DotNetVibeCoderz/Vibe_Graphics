//! The wgpu backed renderer: device management, the forward scene pass and the
//! post-processing chain.

pub mod decals;
pub mod deferred;
pub mod effects;
pub mod occlusion;
pub mod pipeline;
pub mod planar;
pub mod overlay;
mod post;
pub mod raytrace;
pub mod resources;
pub mod shadows;
pub mod sky;
pub mod ssao;
pub mod ssgi;
mod readback;
pub mod skinning;
pub mod ssr;
pub mod taa;
pub mod timing;
pub mod uniforms;
pub mod upscale;
pub mod volumetric;

use std::time::Instant;

use wgpu::util::DeviceExt;

use crate::camera::Camera;
use crate::error::{Error, Result};
use crate::math::{Aabb, Frustum, Mat3, Mat4, Vec2, Vec3};
use crate::planar_reflection::{PlanarReflection, reflection_matrix};
use crate::renderer::decals::{DecalItem, Decals};
use crate::renderer::deferred::Deferred;
use crate::renderer::effects::{Effects, EffectsSettings};
use crate::renderer::occlusion::OcclusionCuller;
use crate::renderer::pipeline::{DEPTH_FORMAT, HDR_FORMAT, Layouts, PipelineCache, PipelineKey};
use crate::renderer::planar::PlanarPass;
use crate::renderer::post::{PostProcess, PostSettings};
use crate::renderer::raytrace::{RayTracer, RayTracingSettings};
use crate::renderer::resources::{DefaultTextures, MipmapGenerator, ResourceCache};
use crate::renderer::shadows::{LightSource, ShadowCaster, ShadowMaps, ShadowSettings};
use crate::renderer::sky::Sky;
use crate::renderer::ssao::{GBufferItem, Ssao, SsaoSettings};
use crate::renderer::ssgi::{Ssgi, SsgiSettings};
use crate::renderer::ssr::{Ssr, SsrSettings};
use crate::renderer::taa::{Taa, TaaSettings, jitter_projection};
use crate::light_probe::LightProbe;
use crate::renderer::timing::GpuTimer;
use crate::renderer::uniforms::{
    FrameUniform, LightUniform, LightsUniform, MAX_LIGHTS, ObjectLights, ObjectUniform,
};
use crate::renderer::upscale::{Upscaler, UpscalingSettings};
use crate::renderer::volumetric::{VolumetricFog, VolumetricFogSettings};
use crate::scene::{GeometryId, MaterialId, NodeId, Scene, TextureId};

pub use crate::renderer::post::ToneMapping;
pub use crate::renderer::raytrace::RayTracingMode;
pub use crate::renderer::upscale::UpscalingMode;

/// How opaque geometry is lit.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[repr(u32)]
pub enum RenderPath {
    /// Every fragment is lit while it is rasterised (supports MSAA).
    #[default]
    Forward = 0,
    /// Surfaces go to a G-buffer and are lit once per pixel afterwards.
    /// Cheaper with many lights and heavy overdraw; MSAA is not applied.
    Deferred = 1,
}

impl RenderPath {
    pub fn from_u32(value: u32) -> Self {
        match value {
            1 => RenderPath::Deferred,
            _ => RenderPath::Forward,
        }
    }
}

/// Replaces the shaded image with one channel of the surface, for inspecting
/// what the renderer fed the lighting. Tone mapping, exposure, bloom and the
/// camera effects are bypassed while a view other than [`DebugView::Off`] is
/// active, so the numbers reach the screen unchanged.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[repr(u32)]
pub enum DebugView {
    /// Normal shading.
    #[default]
    Off = 0,
    /// Albedo / diffuse colour, lighting removed.
    BaseColor = 1,
    /// World space shading normal, remapped to `0..1`.
    WorldNormal = 2,
    Roughness = 3,
    Metallic = 4,
    /// Material occlusion multiplied by SSAO when it is on.
    Occlusion = 5,
    Emissive = 6,
    /// Linear view depth over the camera range, square rooted for contrast.
    Depth = 7,
    /// Lighting with the albedo taken out (white surfaces).
    Lighting = 8,
    /// Shadow visibility of every shadow casting light.
    Shadow = 9,
    /// Texture coordinates; the deferred path draws magenta because the
    /// G-buffer does not carry UVs.
    Uv = 10,
}

impl DebugView {
    pub fn from_u32(value: u32) -> Self {
        match value {
            1 => DebugView::BaseColor,
            2 => DebugView::WorldNormal,
            3 => DebugView::Roughness,
            4 => DebugView::Metallic,
            5 => DebugView::Occlusion,
            6 => DebugView::Emissive,
            7 => DebugView::Depth,
            8 => DebugView::Lighting,
            9 => DebugView::Shadow,
            10 => DebugView::Uv,
            _ => DebugView::Off,
        }
    }

    /// True for every view that replaces the lit image.
    #[inline]
    pub fn is_active(self) -> bool {
        self != DebugView::Off
    }
}

/// What the GPU in use can do, for capability driven UI.
#[derive(Debug, Clone, Copy, Default)]
pub struct Capabilities {
    /// wgpu backend: 0 = none, 1 = Vulkan, 2 = Metal, 3 = D3D12, 4 = OpenGL, 5 = WebGPU.
    pub backend: u32,
    /// 0 = other, 1 = integrated GPU, 2 = discrete GPU, 3 = virtual GPU, 4 = CPU.
    pub device_type: u32,
    pub vendor_id: u32,
    pub device_id: u32,
    pub max_texture_size: u32,
    pub max_buffer_size: u64,
    pub max_bind_groups: u32,
    pub max_msaa_samples: u32,
    pub timestamp_queries: bool,
    /// BC (DXT / BPTC) compressed textures can be uploaded without decoding.
    pub texture_compression_bc: bool,
    pub texture_compression_etc2: bool,
    pub texture_compression_astc: bool,
    /// Wireframe rasterisation (`Material::wireframe`).
    pub polygon_mode_line: bool,
    /// Float textures can be filtered, not only sampled point wise.
    pub float32_filterable: bool,
}

/// Adapter selection hint.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
#[repr(u32)]
pub enum PowerPreference {
    #[default]
    HighPerformance = 0,
    LowPower = 1,
}

impl PowerPreference {
    pub fn from_u32(value: u32) -> Self {
        match value {
            1 => PowerPreference::LowPower,
            _ => PowerPreference::HighPerformance,
        }
    }

    fn to_wgpu(self) -> wgpu::PowerPreference {
        match self {
            PowerPreference::HighPerformance => wgpu::PowerPreference::HighPerformance,
            PowerPreference::LowPower => wgpu::PowerPreference::LowPower,
        }
    }
}

#[derive(Debug, Clone, Copy)]
pub struct RendererConfig {
    pub width: u32,
    pub height: u32,
    pub vsync: bool,
    /// 1, 2 or 4. Silently clamped to what the device will actually allow,
    /// which is the lower of the colour and depth targets and never more than
    /// the 4 WebGPU guarantees without an adapter specific feature.
    pub msaa_samples: u32,
    pub exposure: f32,
    pub tone_mapping: ToneMapping,
    pub bloom: bool,
    pub bloom_intensity: f32,
    pub bloom_threshold: f32,
    pub frustum_culling: bool,
    pub power_preference: PowerPreference,
    /// Offscreen renderers only: produce BGRA instead of RGBA pixels, which is
    /// what most UI toolkits (Avalonia, WPF, WinForms) expect from a bitmap.
    pub bgra_output: bool,
    /// Enables shadow maps for lights with `cast_shadow` set.
    pub shadows: bool,
    /// Resolution of each shadow map layer (256-8192).
    pub shadow_map_size: u32,
    /// How far from the camera directional light shadows reach.
    pub shadow_distance: f32,
    /// Cascades per directional light (1-4).
    pub shadow_cascades: u32,
    /// PCF radius in texels: 0 = hard, 1 = 3x3, 2 = 5x5, 3 = 7x7.
    pub shadow_softness: u32,
    /// Contact-hardening soft shadows (PCSS): sharp at contact, softer with distance.
    pub shadow_pcss: bool,
    /// Light source radius controlling PCSS penumbra growth.
    pub shadow_light_size: f32,
    /// Screen space ambient occlusion.
    pub ssao: bool,
    pub ssao_radius: f32,
    pub ssao_intensity: f32,
    pub ssao_bias: f32,
    pub ssao_samples: u32,
    /// How much AO also darkens direct light (0-1).
    pub ssao_direct_strength: f32,
    /// Screen space reflections. Needs the same normal and depth prepass SSAO
    /// uses, so turning this on turns that prepass on too.
    pub ssr: bool,
    /// How much of the reflection to keep before the Fresnel weighting (0-1).
    pub ssr_intensity: f32,
    /// How far a reflection ray may travel, in world units.
    pub ssr_max_distance: f32,
    /// How far behind a surface a ray may pass and still count as hitting it.
    pub ssr_thickness: f32,
    /// Coarse steps along the ray before the binary refinement (8-128).
    pub ssr_steps: u32,
    /// A colour lookup table the scene owns, laid out as a strip of `size`
    /// slices each `size` by `size`. 0 is no table.
    pub color_lut: u32,
    /// How much of the table to apply, 0 to 1.
    pub color_lut_strength: f32,
    /// Forward or deferred shading.
    pub render_path: RenderPath,
    /// Bokeh depth of field around a focus plane.
    pub depth_of_field: bool,
    /// Distance from the camera that stays sharp, in world units.
    pub dof_focus_distance: f32,
    /// Depth band around the focus distance that stays sharp.
    pub dof_focus_range: f32,
    /// Largest blur radius in pixels (at 1080p; scaled with the target height).
    pub dof_max_blur: f32,
    /// Camera motion blur reconstructed from depth and the previous frame's view.
    pub motion_blur: bool,
    /// Fraction of the frame-to-frame motion that is smeared (1 = full shutter).
    pub motion_blur_strength: f32,
    /// Samples along the motion vector (4-32).
    pub motion_blur_samples: u32,
    /// Replaces the image with one surface channel; see [`DebugView`].
    pub debug_view: DebugView,
    /// Draws every surface as lines, whatever its material says. Ignored on
    /// adapters without `POLYGON_MODE_LINE`.
    pub wireframe: bool,
    /// Up to four world space planes that cut the scene away where a fragment
    /// falls behind them: `xyz` is a unit normal, `w` the distance from the
    /// origin. A section through a model without opening the model.
    /// Fast approximate antialiasing on the finished image. The only
    /// antialiasing the deferred path can have, because MSAA needs a
    /// multisampled target and the G-buffer is resolved before lighting.
    pub fxaa: bool,
    /// Morphological antialiasing: three passes rather than FXAA's one, and it
    /// keeps edges that FXAA softens. Takes precedence when both are set.
    pub smaa: bool,
    /// Darkens the corners; 0 is off.
    pub vignette: f32,
    /// How far in from the corner the darkening starts, 0 to 1.
    pub vignette_softness: f32,
    /// Film grain; 0 is off.
    pub grain: f32,
    /// 1 leaves colour alone, 0 is greyscale, above 1 pushes it.
    pub saturation: f32,
    /// 1 leaves contrast alone.
    pub contrast: f32,
    /// Added last; 0 leaves brightness alone.
    pub brightness: f32,
    pub clip_planes: [[f32; 4]; 4],
    /// How many of [RendererConfig::clip_planes] are live.
    pub clip_plane_count: usize,
    /// Screen-space global illumination (real-time diffuse bounce light).
    pub ssgi: bool,
    pub ssgi_intensity: f32,
    pub ssgi_radius: f32,
    pub ssgi_steps: u32,
    pub ssgi_rays: u32,
    /// Volumetric lighting & fog (god rays).
    pub volumetric_fog: bool,
    pub volumetric_fog_density: f32,
    pub volumetric_fog_anisotropy: f32,
    pub volumetric_fog_intensity: f32,
    pub volumetric_fog_steps: u32,
    pub volumetric_fog_max_distance: f32,
    pub volumetric_fog_height_falloff: f32,
    pub volumetric_fog_color: [f32; 3],
    /// GPU compute BVH ray tracing mode.
    pub ray_tracing: RayTracingMode,
    pub ray_tracing_bounces: u32,
    pub ray_tracing_samples: u32,
    pub ray_tracing_max_distance: f32,
    pub ray_tracing_reflection_strength: f32,
    pub ray_tracing_gi_strength: f32,
    pub ray_tracing_shadow_strength: f32,
    /// Temporal anti-aliasing (TAA).
    pub taa: bool,
    pub taa_blend_factor: f32,
    pub taa_sharpness: f32,
    /// Radial lens chromatic aberration strength; 0 is off.
    pub chromatic_aberration: f32,
    /// Smart resolution upscaling mode (Off, Bilinear, Fsr1, Temporal).
    pub upscaling: UpscalingMode,
    /// Internal 3D render scale (`0.25..1.0`) when upscaling is enabled.
    pub render_scale: f32,
    /// Sharpening strength (`0..1`) for FSR1 / Temporal upscaling.
    pub upscale_sharpness: f32,
    /// Conservative hierarchical-Z occlusion culling (skips meshes hidden behind walls).
    pub occlusion_culling: bool,
    /// Real-time planar reflections on mirror / calm-water planes (re-renders scene from mirrored camera).
    pub planar_reflections: bool,
}

impl RendererConfig {
    pub fn shadow_settings(&self) -> ShadowSettings {
        ShadowSettings {
            enabled: self.shadows,
            map_size: self.shadow_map_size,
            distance: self.shadow_distance,
            cascades: self.shadow_cascades,
            softness: self.shadow_softness,
            pcss: self.shadow_pcss,
            light_size: self.shadow_light_size,
        }
    }

    pub fn ssgi_settings(&self) -> SsgiSettings {
        SsgiSettings {
            enabled: self.ssgi,
            intensity: self.ssgi_intensity,
            radius: self.ssgi_radius,
            steps: self.ssgi_steps,
            rays: self.ssgi_rays,
        }
    }

    pub fn volumetric_settings(&self) -> VolumetricFogSettings {
        VolumetricFogSettings {
            enabled: self.volumetric_fog,
            density: self.volumetric_fog_density,
            anisotropy: self.volumetric_fog_anisotropy,
            intensity: self.volumetric_fog_intensity,
            steps: self.volumetric_fog_steps,
            max_distance: self.volumetric_fog_max_distance,
            height_falloff: self.volumetric_fog_height_falloff,
            color: self.volumetric_fog_color,
        }
    }

    pub fn ray_tracing_settings(&self) -> RayTracingSettings {
        RayTracingSettings {
            mode: self.ray_tracing,
            bounces: self.ray_tracing_bounces,
            samples_per_pixel: self.ray_tracing_samples,
            max_distance: self.ray_tracing_max_distance,
            reflection_strength: self.ray_tracing_reflection_strength,
            gi_strength: self.ray_tracing_gi_strength,
            shadow_strength: self.ray_tracing_shadow_strength,
        }
    }

    pub fn taa_settings(&self) -> TaaSettings {
        TaaSettings {
            enabled: self.taa,
            blend_factor: self.taa_blend_factor,
            sharpness: self.taa_sharpness,
        }
    }

    pub fn upscaling_settings(&self) -> UpscalingSettings {
        UpscalingSettings {
            mode: self.upscaling,
            render_scale: self.render_scale,
            sharpness: self.upscale_sharpness,
        }
    }

    /// Internal 3D render resolution accounting for [`Self::upscaling`] and [`Self::render_scale`].
    pub fn render_dimensions(&self) -> (u32, u32) {
        let w = self.width.max(1);
        let h = self.height.max(1);
        if self.upscaling != UpscalingMode::Off
            && self.render_scale < 0.999
            && !self.debug_view.is_active()
        {
            let scale = self.render_scale.clamp(0.25, 1.0);
            let rw = ((w as f32 * scale).round() as u32).clamp(16.min(w), w);
            let rh = ((h as f32 * scale).round() as u32).clamp(16.min(h), h);
            (rw.max(1), rh.max(1))
        } else {
            (w, h)
        }
    }

    pub fn ssr_settings(&self) -> SsrSettings {
        SsrSettings {
            enabled: self.ssr,
            intensity: self.ssr_intensity,
            max_distance: self.ssr_max_distance,
            thickness: self.ssr_thickness,
            steps: self.ssr_steps,
        }
    }

    pub fn ssao_settings(&self) -> SsaoSettings {
        SsaoSettings {
            enabled: self.ssao,
            radius: self.ssao_radius,
            bias: self.ssao_bias,
            intensity: self.ssao_intensity,
            samples: self.ssao_samples,
            direct_strength: self.ssao_direct_strength,
        }
    }
}

impl Default for RendererConfig {
    fn default() -> Self {
        Self {
            width: 1280,
            height: 720,
            vsync: true,
            msaa_samples: 4,
            exposure: 1.0,
            tone_mapping: ToneMapping::Aces,
            bloom: false,
            bloom_intensity: 0.6,
            bloom_threshold: 1.0,
            frustum_culling: true,
            power_preference: PowerPreference::HighPerformance,
            bgra_output: false,
            shadows: false,
            shadow_map_size: 2048,
            shadow_distance: 60.0,
            shadow_cascades: 3,
            shadow_softness: 1,
            shadow_pcss: false,
            shadow_light_size: 0.025,
            ssao: false,
            ssao_radius: 0.5,
            ssao_intensity: 1.5,
            ssao_bias: 0.025,
            ssao_samples: 16,
            ssao_direct_strength: 0.25,
            ssr: false,
            ssr_intensity: 1.0,
            ssr_max_distance: 12.0,
            ssr_thickness: 0.5,
            ssr_steps: 32,
            color_lut: 0,
            color_lut_strength: 1.0,
            render_path: RenderPath::Forward,
            depth_of_field: false,
            dof_focus_distance: 10.0,
            dof_focus_range: 4.0,
            dof_max_blur: 14.0,
            motion_blur: false,
            motion_blur_strength: 0.6,
            motion_blur_samples: 12,
            debug_view: DebugView::Off,
            wireframe: false,
            fxaa: false,
            smaa: false,
            vignette: 0.0,
            vignette_softness: 0.5,
            grain: 0.0,
            saturation: 1.0,
            contrast: 1.0,
            brightness: 0.0,
            clip_planes: [[0.0; 4]; 4],
            clip_plane_count: 0,
            ssgi: false,
            ssgi_intensity: 1.0,
            ssgi_radius: 4.0,
            ssgi_steps: 16,
            ssgi_rays: 6,
            volumetric_fog: false,
            volumetric_fog_density: 0.025,
            volumetric_fog_anisotropy: 0.65,
            volumetric_fog_intensity: 1.0,
            volumetric_fog_steps: 32,
            volumetric_fog_max_distance: 60.0,
            volumetric_fog_height_falloff: 0.02,
            volumetric_fog_color: [1.0, 1.0, 1.0],
            ray_tracing: RayTracingMode::Off,
            ray_tracing_bounces: 2,
            ray_tracing_samples: 2,
            ray_tracing_max_distance: 100.0,
            ray_tracing_reflection_strength: 1.0,
            ray_tracing_gi_strength: 1.0,
            ray_tracing_shadow_strength: 1.0,
            taa: false,
            taa_blend_factor: 0.12,
            taa_sharpness: 0.25,
            chromatic_aberration: 0.0,
            upscaling: UpscalingMode::Off,
            render_scale: 1.0,
            upscale_sharpness: 0.5,
            occlusion_culling: false,
            planar_reflections: true,
        }
    }
}

/// Per frame counters, useful for the gallery HUD and for profiling.
#[derive(Debug, Clone, Copy, Default)]
pub struct FrameStats {
    pub draw_calls: u32,
    pub triangles: u32,
    pub visible_nodes: u32,
    pub culled_nodes: u32,
    pub lights: u32,
    /// Shadow map layers rendered this frame.
    pub shadow_layers: u32,
    /// Draw calls spent in the shadow and SSAO passes.
    pub shadow_draw_calls: u32,
    pub cpu_time_ms: f32,
    /// Time the GPU spent on the last timed frame; `0.0` when the adapter has
    /// no timestamp queries (see [`Capabilities::timestamp_queries`]).
    pub gpu_time_ms: f32,
}

#[derive(Debug, Clone, Copy)]
struct DrawItem {
    geometry: GeometryId,
    material: MaterialId,
    /// The node holding the instance buffer, when this item is instanced.
    instances: Option<crate::scene::NodeId>,
    world: Mat4,
    depth: f32,
    transparent: bool,
    render_order: i32,
    receive_shadow: bool,
    object_offset: u32,
    /// World bounding sphere, for picking the lights that reach the item.
    center: Vec3,
    radius: f32,
}

/// A shadow caster that may or may not be visible to the camera.
#[derive(Debug, Clone, Copy)]
struct CasterItem {
    geometry: GeometryId,
    instances: Option<crate::scene::NodeId>,
    world: Mat4,
    center: Vec3,
    radius: f32,
    /// Index into `draw_items` when the camera also draws it.
    draw_index: Option<usize>,
}

/// Active planar reflector resolved for the current frame.
#[derive(Debug, Clone, Copy)]
struct ActivePlanar {
    plane_point: Vec3,
    plane_normal: Vec3,
    reflector: PlanarReflection,
    refl_view: Mat4,
    refl_vp: Mat4,
    refl_cam_pos: Vec3,
    width: u32,
    height: u32,
}

/// Render targets that depend on the surface size.
#[derive(Debug)]
struct Targets {
    hdr: wgpu::TextureView,
    /// The HDR texture itself, so the opaque result can be copied out of it.
    hdr_texture: wgpu::Texture,
    /// What the opaque pass left behind, for a transmissive surface to refract.
    /// A surface cannot sample the target it is drawing into, so the colour has
    /// to be copied aside between the two halves of the scene pass.
    scene_color: wgpu::Texture,
    scene_color_view: wgpu::TextureView,
    depth: wgpu::TextureView,
    /// Multisampled colour buffer, resolved into `hdr`.
    msaa: Option<wgpu::TextureView>,
    /// Offscreen output plus its readback staging buffer.
    offscreen: Option<wgpu::Texture>,
    offscreen_view: Option<wgpu::TextureView>,
}

pub struct Renderer {
    instance: wgpu::Instance,
    adapter: wgpu::Adapter,
    device: wgpu::Device,
    queue: wgpu::Queue,
    surface: Option<wgpu::Surface<'static>>,
    surface_config: Option<wgpu::SurfaceConfiguration>,
    output_format: wgpu::TextureFormat,
    config: RendererConfig,
    samples: u32,
    layouts: Layouts,
    pipelines: PipelineCache,
    post: PostProcess,
    overlay: overlay::OverlayRenderer,
    mipmaps: MipmapGenerator,
    resources: ResourceCache,
    defaults: DefaultTextures,
    targets: Targets,
    frame_buffer: wgpu::Buffer,
    lights_buffer: wgpu::Buffer,
    object_buffer: wgpu::Buffer,
    object_capacity: u32,
    object_stride: u32,
    frame_bind_group: wgpu::BindGroup,
    /// Environment map, reflection probe map, shadow map generation, SSAO
    /// generation, targets generation and planar target generation.
    frame_bind_group_key: Option<(Option<u32>, Option<u32>, u64, u64, u32, u64)>,
    object_bind_group: wgpu::BindGroup,
    shadow_maps: ShadowMaps,
    ssao: Ssao,
    planar: PlanarPass,
    gpu_skinning: crate::renderer::skinning::GpuSkinning,
    ssr: Ssr,
    ssgi: Ssgi,
    volumetric: VolumetricFog,
    decals: Decals,
    raytracer: RayTracer,
    taa: Taa,
    upscaler: Upscaler,
    occlusion: OcclusionCuller,
    deferred: Deferred,
    /// Active local reflection probe picked for the current frame.
    active_probe_texture: Option<TextureId>,
    active_probe_uniforms: ([f32; 4], [f32; 4], [f32; 4], [f32; 4]),
    /// Active planar reflector (if any) and its mirrored draw list.
    active_planar: Option<ActivePlanar>,
    planar_draw_items: Vec<DrawItem>,
    decal_items: Vec<DecalItem>,
    /// Internal 3D render size currently allocated in `targets`.
    render_size: (u32, u32),
    /// Reused by `read_pixels`.
    readback: Option<wgpu::Buffer>,
    pipelined: readback::PipelinedReadback,
    /// This frame's light buffer contents, for per draw light lists.
    frame_lights: Vec<LightUniform>,
    /// Frame dependent shader features (`pipeline::features::FRAME` bits) of
    /// the frame being drawn; scene pipelines are keyed on them.
    frame_features: u32,
    sky: Sky,
    effects: Effects,
    /// View-projection of the previous frame, for motion blur.
    previous_view_projection: Option<Mat4>,
    draw_items: Vec<DrawItem>,
    caster_items: Vec<CasterItem>,
    shadow_casters: Vec<ShadowCaster>,
    caster_bounds: Aabb,
    light_sources: Vec<LightSource>,
    object_data: Vec<u8>,
    stats: FrameStats,
    gpu_timer: GpuTimer,
    start: Instant,
    /// Set by [Renderer::render_to_texture] for the length of one frame: the
    /// post chain lands here instead of in the surface or the offscreen buffer.
    render_target: Option<wgpu::TextureView>,
    /// Bumped whenever the targets are rebuilt, so the frame bind group knows
    /// its views went stale.
    targets_generation: u32,
}

impl std::fmt::Debug for Renderer {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("Renderer")
            .field("size", &(self.config.width, self.config.height))
            .field("format", &self.output_format)
            .field("samples", &self.samples)
            .field("offscreen", &self.surface.is_none())
            .finish()
    }
}

impl Renderer {
    /// Creates a renderer drawing into a platform window.
    pub fn new_with_surface(
        target: wgpu::SurfaceTarget<'static>,
        config: RendererConfig,
    ) -> Result<Self> {
        let instance = create_instance();
        let surface = instance
            .create_surface(target)
            .map_err(|e| Error::Surface(e.to_string()))?;
        Self::build(instance, Some(surface), config)
    }

    /// Creates a renderer drawing into a window identified by raw handles.
    /// Used by the .NET hosts (Avalonia, WinForms, WPF) which own the window.
    ///
    /// # Safety
    /// The handles must stay valid for the whole lifetime of the renderer.
    pub unsafe fn new_with_raw_handles(
        display: raw_window_handle::RawDisplayHandle,
        window: raw_window_handle::RawWindowHandle,
        config: RendererConfig,
    ) -> Result<Self> {
        let instance = create_instance();
        let surface = unsafe {
            instance.create_surface_unsafe(wgpu::SurfaceTargetUnsafe::RawHandle {
                raw_display_handle: Some(display),
                raw_window_handle: window,
            })
        }
        .map_err(|e| Error::Surface(e.to_string()))?;
        Self::build(instance, Some(surface), config)
    }

    /// Creates a headless renderer that draws into a texture. The result can be
    /// read back with [`Renderer::read_pixels`], which is how the Avalonia
    /// control and the screenshot tooling get their frames.
    pub fn new_offscreen(config: RendererConfig) -> Result<Self> {
        let instance = create_instance();
        Self::build(instance, None, config)
    }

    fn build(
        instance: wgpu::Instance,
        surface: Option<wgpu::Surface<'static>>,
        config: RendererConfig,
    ) -> Result<Self> {
        let adapter = pollster::block_on(instance.request_adapter(&wgpu::RequestAdapterOptions {
            power_preference: config.power_preference.to_wgpu(),
            compatible_surface: surface.as_ref(),
            // THREENET_FALLBACK_ADAPTER=1 picks the software adapter (WARP on
            // DX12), which is what GPU-less CI machines end up with.
            force_fallback_adapter: std::env::var_os("THREENET_FALLBACK_ADAPTER").is_some_and(|v| v != "0"),
            ..Default::default()
        }))
        .map_err(|_| Error::NoAdapter)?;

        let features = desired_features(adapter.features());
        let (device, queue) = pollster::block_on(adapter.request_device(&wgpu::DeviceDescriptor {
            label: Some("threenet.device"),
            required_features: features,
            required_limits: adapter.limits(),
            experimental_features: wgpu::ExperimentalFeatures::disabled(),
            memory_hints: memory_hints(),
            trace: wgpu::Trace::Off,
        }))
        .map_err(|e| Error::Device(e.to_string()))?;

        Self::assemble(instance, adapter, device, queue, surface, config, None)
    }

    /// Creates an offscreen renderer on a device somebody else created - the
    /// OpenXR session, whose runtime dictates the adapter (and on Vulkan the
    /// device itself). Frames go to [`Renderer::render_to_view`]; the output
    /// format must be the format of the views drawn into.
    pub fn from_device(
        instance: wgpu::Instance,
        adapter: wgpu::Adapter,
        device: wgpu::Device,
        queue: wgpu::Queue,
        config: RendererConfig,
        output_format: wgpu::TextureFormat,
    ) -> Result<Self> {
        Self::assemble(instance, adapter, device, queue, None, config, Some(output_format))
    }

    fn assemble(
        instance: wgpu::Instance,
        adapter: wgpu::Adapter,
        device: wgpu::Device,
        queue: wgpu::Queue,
        surface: Option<wgpu::Surface<'static>>,
        config: RendererConfig,
        output_override: Option<wgpu::TextureFormat>,
    ) -> Result<Self> {
        let polygon_mode_line = device.features().contains(wgpu::Features::POLYGON_MODE_LINE);
        let width = config.width.max(1);
        let height = config.height.max(1);

        let (surface_config, output_format) = match &surface {
            Some(surface) => {
                let caps = surface.get_capabilities(&adapter);
                let format = caps
                    .formats
                    .iter()
                    .copied()
                    .find(|f| f.is_srgb())
                    .unwrap_or(caps.formats[0]);
                let present_mode = if config.vsync {
                    wgpu::PresentMode::AutoVsync
                } else {
                    wgpu::PresentMode::AutoNoVsync
                };
                let surface_config = wgpu::SurfaceConfiguration {
                    usage: wgpu::TextureUsages::RENDER_ATTACHMENT,
                    format,
                    width,
                    height,
                    present_mode,
                    alpha_mode: caps.alpha_modes[0],
                    view_formats: vec![],
                    desired_maximum_frame_latency: 2,
                    color_space: wgpu::SurfaceColorSpace::Auto,
                };
                surface.configure(&device, &surface_config);
                (Some(surface_config), format)
            }
            None => match output_override {
                Some(format) => (None, format),
                None if config.bgra_output => (None, wgpu::TextureFormat::Bgra8UnormSrgb),
                None => (None, wgpu::TextureFormat::Rgba8UnormSrgb),
            },
        };

        let samples = clamp_samples(&adapter, config.msaa_samples);
        let layouts = Layouts::new(&device);
        let post_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("threenet.shader.post"),
            source: wgpu::ShaderSource::Wgsl(include_str!("../shaders/post.wgsl").into()),
        });
        let post_shader_for_mips = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("threenet.shader.mipmap"),
            source: wgpu::ShaderSource::Wgsl(include_str!("../shaders/post.wgsl").into()),
        });

        let pipelines = PipelineCache::new(&device, &layouts, polygon_mode_line);
        let mut post = PostProcess::new(&device, post_shader);
        post.resize(&device, width, height, config.bloom);
        let mipmaps = MipmapGenerator::new(&device, post_shader_for_mips);
        let defaults = DefaultTextures::new(&device, &queue);

        let frame_buffer = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.frame.uniform"),
            contents: bytemuck::bytes_of(&FrameUniform::zeroed()),
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
        });
        let lights_buffer = device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
            label: Some("threenet.lights.uniform"),
            contents: bytemuck::bytes_of(&LightsUniform::default()),
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
        });

        let object_stride = object_stride(&device);
        let object_capacity = 256u32;
        let object_buffer = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("threenet.object.uniform"),
            size: (object_stride * object_capacity) as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });

        let object_bind_group = create_object_bind_group(&device, &layouts, &object_buffer);
        let shadow_maps = ShadowMaps::new(&device, &layouts.object);
        let ssao = Ssao::new(&device, &queue, &layouts.object);
        let planar = PlanarPass::new(&device, &layouts, object_stride);
        let ssr = Ssr::new(&device);
        let ssgi = Ssgi::new(&device);
        let volumetric = VolumetricFog::new(&device, &layouts.frame);
        let decals = Decals::new(&device, &layouts.frame);
        let supports_compute = adapter
            .get_downlevel_capabilities()
            .flags
            .contains(wgpu::DownlevelFlags::COMPUTE_SHADERS);
        let raytracer = RayTracer::new(&device, supports_compute);
        let taa = Taa::new(&device);
        let upscaler = Upscaler::new(&device);
        let occlusion = OcclusionCuller::new();
        let gpu_skinning = crate::renderer::skinning::GpuSkinning::new(&device);
        let deferred = Deferred::new(&device, &layouts);
        let frame_features = crate::renderer::pipeline::features::FRAME;
        let sky = Sky::new(&device, &layouts);
        let effects = Effects::new(&device);
        let frame_bind_group = create_frame_bind_group(
            &device,
            &layouts,
            &frame_buffer,
            &lights_buffer,
            &defaults.black_srgb,
            &defaults.sampler,
            &shadow_maps,
            &defaults.white_linear,
            ssao.linear_sampler(),
            &defaults.black_cube,
            // A placeholder until the first frame, which rebuilds this anyway:
            // the targets do not exist yet here.
            &defaults.white_linear,
            &defaults.black_cube,
            &defaults.black_srgb,
        );

        let render_size = config.render_dimensions();
        let targets = create_targets(
            &device,
            render_size.0,
            render_size.1,
            width,
            height,
            samples,
            output_format,
            surface.is_none(),
        );

        let overlay_renderer = overlay::OverlayRenderer::new(&device);
        let gpu_timer = GpuTimer::new(&device, &queue);
        Ok(Self {
            instance,
            adapter,
            device,
            queue,
            surface,
            surface_config,
            output_format,
            config,
            samples,
            layouts,
            pipelines,
            post,
            overlay: overlay_renderer,
            render_target: None,
            targets_generation: 0,
            mipmaps,
            resources: ResourceCache::default(),
            defaults,
            targets,
            frame_buffer,
            lights_buffer,
            object_buffer,
            object_capacity,
            object_stride,
            frame_bind_group,
            frame_bind_group_key: None,
            object_bind_group,
            shadow_maps,
            ssao,
            planar,
            gpu_skinning,
            ssr,
            ssgi,
            volumetric,
            decals,
            raytracer,
            taa,
            upscaler,
            occlusion,
            deferred,
            active_probe_texture: None,
            active_probe_uniforms: ([0.0; 4], [0.0; 4], [0.0; 4], [1.0, 0.0, 0.0, 0.0]),
            active_planar: None,
            planar_draw_items: Vec::new(),
            decal_items: Vec::new(),
            render_size,
            readback: None,
            pipelined: readback::PipelinedReadback::default(),
            frame_lights: Vec::new(),
            frame_features,
            sky,
            effects,
            previous_view_projection: None,
            draw_items: Vec::new(),
            caster_items: Vec::new(),
            shadow_casters: Vec::new(),
            caster_bounds: Aabb::EMPTY,
            light_sources: Vec::new(),
            object_data: Vec::new(),
            stats: FrameStats::default(),
            gpu_timer,
            start: Instant::now(),
        })
    }

    #[inline]
    pub fn width(&self) -> u32 {
        self.config.width
    }

    #[inline]
    pub fn height(&self) -> u32 {
        self.config.height
    }

    #[inline]
    pub fn aspect_ratio(&self) -> f32 {
        self.config.width as f32 / self.config.height.max(1) as f32
    }

    #[inline]
    pub fn stats(&self) -> FrameStats {
        self.stats
    }

    #[inline]
    pub fn config(&self) -> RendererConfig {
        self.config
    }

    pub fn adapter_name(&self) -> String {
        let info = self.adapter.get_info();
        format!("{} ({:?}, {:?})", info.name, info.device_type, info.backend)
    }

    /// Driver name and version as the adapter reports them, empty when it
    /// reports neither.
    pub fn adapter_driver(&self) -> String {
        let info = self.adapter.get_info();
        match (info.driver.trim(), info.driver_info.trim()) {
            ("", "") => String::new(),
            ("", details) => details.to_string(),
            (driver, "") => driver.to_string(),
            (driver, details) => format!("{driver} {details}"),
        }
    }

    /// What this GPU and device can do, so a host can offer only the features
    /// that actually work here.
    pub fn capabilities(&self) -> Capabilities {
        let info = self.adapter.get_info();
        let features = self.device.features();
        let limits = self.device.limits();
        let mut max_msaa_samples = 1;
        for samples in [8u32, 4, 2] {
            if self
                .adapter
                .get_texture_format_features(HDR_FORMAT)
                .flags
                .sample_count_supported(samples)
            {
                max_msaa_samples = samples;
                break;
            }
        }
        Capabilities {
            backend: match info.backend {
                wgpu::Backend::Vulkan => 1,
                wgpu::Backend::Metal => 2,
                wgpu::Backend::Dx12 => 3,
                wgpu::Backend::Gl => 4,
                wgpu::Backend::BrowserWebGpu => 5,
                _ => 0,
            },
            device_type: match info.device_type {
                wgpu::DeviceType::IntegratedGpu => 1,
                wgpu::DeviceType::DiscreteGpu => 2,
                wgpu::DeviceType::VirtualGpu => 3,
                wgpu::DeviceType::Cpu => 4,
                _ => 0,
            },
            vendor_id: info.vendor,
            device_id: info.device,
            max_texture_size: limits.max_texture_dimension_2d,
            max_buffer_size: limits.max_buffer_size,
            max_bind_groups: limits.max_bind_groups,
            max_msaa_samples,
            timestamp_queries: self.gpu_timer.is_supported(),
            texture_compression_bc: features.contains(wgpu::Features::TEXTURE_COMPRESSION_BC),
            texture_compression_etc2: features.contains(wgpu::Features::TEXTURE_COMPRESSION_ETC2),
            texture_compression_astc: features.contains(wgpu::Features::TEXTURE_COMPRESSION_ASTC),
            polygon_mode_line: features.contains(wgpu::Features::POLYGON_MODE_LINE),
            float32_filterable: features.contains(wgpu::Features::FLOAT32_FILTERABLE),
        }
    }

    /// Applies new settings. Changing MSAA, render scale or bloom reallocates targets.
    pub fn set_config(&mut self, config: RendererConfig) {
        let samples = clamp_samples(&self.adapter, config.msaa_samples);
        let size_changed = config.width != self.config.width || config.height != self.config.height;
        let samples_changed = samples != self.samples;
        let vsync_changed = config.vsync != self.config.vsync;
        let new_render_size = config.render_dimensions();
        let render_size_changed = new_render_size != self.render_size;
        self.config = config;
        self.samples = samples;
        self.render_size = new_render_size;
        if samples_changed {
            // Pipelines bake the sample count in.
            self.pipelines.clear();
        }
        if size_changed || samples_changed || render_size_changed {
            self.rebuild_targets();
        }
        if vsync_changed && let Some(surface_config) = &mut self.surface_config {
            surface_config.present_mode = if self.config.vsync {
                wgpu::PresentMode::AutoVsync
            } else {
                wgpu::PresentMode::AutoNoVsync
            };
            if let Some(surface) = &self.surface {
                surface.configure(&self.device, surface_config);
            }
        }
        self.post.resize(
            &self.device,
            self.config.width,
            self.config.height,
            self.config.bloom,
        );
    }

    pub fn resize(&mut self, width: u32, height: u32) {
        let (width, height) = (width.max(1), height.max(1));
        if width == self.config.width && height == self.config.height {
            return;
        }
        self.config.width = width;
        self.config.height = height;
        self.render_size = self.config.render_dimensions();
        if let (Some(surface), Some(surface_config)) = (&self.surface, &mut self.surface_config) {
            surface_config.width = width;
            surface_config.height = height;
            surface.configure(&self.device, surface_config);
        }
        self.rebuild_targets();
        self.post
            .resize(&self.device, width, height, self.config.bloom);
    }

    fn rebuild_targets(&mut self) {
        // The frame bind group holds a view into the old targets, so it has to
        // be rebuilt too; the key carries this so that happens on its own.
        self.targets_generation = self.targets_generation.wrapping_add(1);
        let (rw, rh) = self.config.render_dimensions();
        self.render_size = (rw, rh);
        self.taa.reset();
        self.upscaler.reset();
        self.targets = create_targets(
            &self.device,
            rw,
            rh,
            self.config.width,
            self.config.height,
            self.samples,
            self.output_format,
            self.surface.is_none(),
        );
    }

    /// Drops every cached GPU resource; the next frame re-uploads what it needs.
    pub fn invalidate_resources(&mut self) {
        self.resources.clear();
    }

    /// Renders `scene` from `camera_node` (or the scene active camera).
    /// Captures the surroundings of a point into a cube texture: six renders,
    /// one per face, each with a ninety degree field of view. What comes out is
    /// a cube map any material can sample - a reflection probe, or the input to
    /// a light probe.
    ///
    /// The texture must come from `Texture::render_target_cube`, and the
    /// renderer must be square and the same size as a face, for the same reason
    /// [Renderer::render_to_texture] asks it: every pass before the post chain
    /// owns buffers sized to the renderer.
    ///
    /// This is a bake, not something to do every frame - it is six full frames.
    /// Anything that renders a camera node is rendered, so a probe sees the
    /// scene as a camera there would.
    /// True when this adapter can run compute at all. WebGL2 cannot, and some
    /// downlevel adapters report that they cannot either.
    pub fn supports_compute(&self) -> bool {
        self.adapter
            .get_downlevel_capabilities()
            .flags
            .contains(wgpu::DownlevelFlags::COMPUTE_SHADERS)
    }

    /// Runs a compute kernel over a set of storage buffers.
    ///
    /// The buffers are bound in the order given, at `@group(0) @binding(0)`
    /// upwards, each as `var<storage, read_write>`. The counts are workgroups,
    /// not threads: a kernel declaring `@workgroup_size(64)` dispatched with
    /// `groups = (4, 1, 1)` runs 256 invocations.
    ///
    /// Anything a kernel wrote is visible to the next dispatch and to any pass
    /// that reads the buffer afterwards, because the work is queued on the same
    /// device queue the frame uses.
    pub fn dispatch_compute(
        &mut self,
        scene: &mut Scene,
        kernel_id: crate::scene::ComputeKernelId,
        buffers: &[crate::scene::StorageBufferId],
        groups: [u32; 3],
    ) -> Result<()> {
        self.dispatch_compute_inner(scene, kernel_id, buffers, None, groups)
    }

    /// Runs a kernel that writes the vertices of `geometry`.
    ///
    /// The storage buffers bind first, in the order given, and the vertex
    /// buffer binds after them - so a kernel handed one buffer sees its state
    /// at binding 0 and the vertices at binding 1.
    ///
    /// The kernel declares the vertex layout itself, and there is a trap in it:
    /// a vertex is forty eight bytes - position, normal, uv, tangent - but WGSL
    /// aligns `vec3<f32>` to sixteen, so the struct that looks right
    /// (`vec3, vec3, vec2, vec4`) has a stride of sixty four and reads every
    /// vertex after the first from the wrong place. Declare the fields as
    /// scalars instead:
    ///
    /// ```wgsl
    /// struct Vertex {
    ///     px: f32, py: f32, pz: f32,
    ///     nx: f32, ny: f32, nz: f32,
    ///     u: f32, v: f32,
    ///     tx: f32, ty: f32, tz: f32, tw: f32,
    /// };
    /// ```
    ///
    /// Nothing may write the geometry from the CPU afterwards, or the upload
    /// will overwrite whatever the kernel produced. Build it at full size once
    /// and leave it to the GPU.
    pub fn dispatch_compute_to_geometry(
        &mut self,
        scene: &mut Scene,
        kernel_id: crate::scene::ComputeKernelId,
        buffers: &[crate::scene::StorageBufferId],
        geometry: GeometryId,
        groups: [u32; 3],
    ) -> Result<()> {
        self.dispatch_compute_inner(scene, kernel_id, buffers, Some(geometry), groups)
    }

    fn dispatch_compute_inner(
        &mut self,
        scene: &mut Scene,
        kernel_id: crate::scene::ComputeKernelId,
        buffers: &[crate::scene::StorageBufferId],
        geometry: Option<GeometryId>,
        groups: [u32; 3],
    ) -> Result<()> {
        if !self.supports_compute() {
            return Err(Error::Device(
                "this adapter cannot run compute shaders".into(),
            ));
        }
        let scene_id = scene.id();
        let Some(kernel) = scene.compute_kernel(kernel_id) else {
            return Err(Error::InvalidHandle("compute kernel"));
        };
        if buffers.is_empty() && geometry.is_none() {
            return Err(Error::InvalidArgument(
                "a dispatch needs at least one storage buffer to work on".into(),
            ));
        }
        let limit = self.device.limits().max_compute_workgroups_per_dimension;
        if groups.iter().any(|count| *count == 0) {
            return Err(Error::InvalidArgument(
                "a dispatch of zero workgroups does nothing; pass at least one in each dimension".into(),
            ));
        }
        if let Some(over) = groups.iter().find(|count| **count > limit) {
            return Err(Error::InvalidArgument(format!(
                "{over} workgroups is past this adapter's limit of {limit}"
            )));
        }

        let source = kernel.source.clone();
        let entry_point = kernel.entry_point.clone();
        let kernel_version = kernel.version;

        // Upload anything written since the last dispatch, and make sure every
        // buffer exists on the GPU.
        for id in buffers {
            let Some(buffer) = scene.storage_buffer(*id) else {
                return Err(Error::InvalidHandle("storage buffer"));
            };
            let size = buffer.size;
            let pending = buffer.pending.clone();
            let version = buffer.version;
            self.resources.ensure_storage_buffer(
                &self.device,
                &self.queue,
                scene_id,
                *id,
                size,
                pending.as_deref(),
                version,
            );
        }

        // Compiled once per kernel, edit and binding count, not once per
        // dispatch: a particle system steps every frame.
        if let Some(id) = geometry {
            let Some(mesh) = scene.geometry(id) else {
                return Err(Error::InvalidHandle("geometry"));
            };
            // Uploading here lets a kernel target a geometry that has not been
            // drawn yet, which is the usual order when a system is built and
            // stepped before its first frame.
            self.resources.ensure_mesh(&self.device, &self.queue, id, mesh);
        }

        let binding_count = buffers.len() as u32 + u32::from(geometry.is_some());
        let (pipeline, layout) = self.resources.compute_pipeline(
            &self.device,
            scene_id,
            kernel_id,
            kernel_version,
            binding_count,
            &source,
            &entry_point,
        );
        let pipeline = pipeline.clone();
        let layout = layout.clone();

        let mut resources = Vec::with_capacity(binding_count as usize);
        for id in buffers {
            let Some(gpu) = self.resources.storage_buffer(scene_id, *id) else {
                return Err(Error::InvalidHandle("storage buffer"));
            };
            resources.push(gpu.as_entire_binding());
        }
        if let Some(id) = geometry {
            let Some(vertices) = self.resources.mesh_vertex_buffer(id) else {
                return Err(Error::InvalidHandle("geometry vertex buffer"));
            };
            resources.push(vertices.as_entire_binding());
        }
        let bind_entries: Vec<wgpu::BindGroupEntry> = resources
            .into_iter()
            .enumerate()
            .map(|(binding, resource)| wgpu::BindGroupEntry {
                binding: binding as u32,
                resource,
            })
            .collect();
        let bind_group = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("threenet.bind_group.compute"),
            layout: &layout,
            entries: &bind_entries,
        });

        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("threenet.compute.encoder"),
            });
        {
            let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("threenet.pass.compute"),
                timestamp_writes: None,
            });
            pass.set_pipeline(&pipeline);
            pass.set_bind_group(0, &bind_group, &[]);
            pass.dispatch_workgroups(groups[0], groups[1], groups[2]);
        }
        self.queue.submit(Some(encoder.finish()));

        // The GPU copy is now ahead of anything the CPU staged.
        for id in buffers {
            if let Some(buffer) = scene.storage_buffer_mut(*id) {
                buffer.pending = None;
            }
        }
        Ok(())
    }

    /// Reads a storage buffer back into system memory.
    ///
    /// This waits for the queue to drain, so it is a debugging and baking tool
    /// rather than something to do every frame.
    pub fn read_storage_buffer(
        &mut self,
        scene: &Scene,
        id: crate::scene::StorageBufferId,
    ) -> Result<Vec<u8>> {
        let Some(buffer) = scene.storage_buffer(id) else {
            return Err(Error::InvalidHandle("storage buffer"));
        };
        let size = buffer.size;
        let Some(source) = self.resources.storage_buffer(scene.id(), id) else {
            // Nothing has been dispatched against it yet, so the only contents
            // are whatever the CPU staged.
            return Ok(buffer.pending.clone().unwrap_or_else(|| vec![0u8; size as usize]));
        };

        let staging = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("threenet.compute.readback"),
            size,
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("threenet.compute.readback.encoder"),
            });
        encoder.copy_buffer_to_buffer(source, 0, &staging, 0, size);
        self.queue.submit(Some(encoder.finish()));

        let slice = staging.slice(..);
        let (sender, receiver) = std::sync::mpsc::channel();
        slice.map_async(wgpu::MapMode::Read, move |result| {
            let _ = sender.send(result);
        });
        self.device
            .poll(wgpu::PollType::Wait {
                submission_index: None,
                timeout: None,
            })
            .map_err(|e| Error::Device(e.to_string()))?;
        receiver
            .recv()
            .map_err(|e| Error::Device(e.to_string()))?
            .map_err(|e| Error::Device(e.to_string()))?;
        let data = slice
            .get_mapped_range()
            .map_err(|e| Error::Device(e.to_string()))?;
        let out = data.to_vec();
        drop(data);
        staging.unmap();
        Ok(out)
    }

    /// Deforms every mesh that asked to be skinned on the GPU.
    ///
    /// Only the joint matrices travel each frame - a few kilobytes against a
    /// whole vertex buffer - and the kernel writes the result into the same
    /// buffer the draw will read, so nothing passes through system memory.
    fn run_gpu_skinning(&mut self, scene: &mut Scene, encoder: &mut wgpu::CommandEncoder) {
        if !self.supports_compute() {
            return;
        }

        // Collected first so the scene is not borrowed while dispatching.
        let work: Vec<(crate::scene::NodeId, GeometryId, crate::animation::SkinId)> = scene
            .nodes_iter()
            .filter_map(|(id, node)| {
                let mesh = node.mesh?;
                if !mesh.gpu_skin {
                    return None;
                }
                Some((id, mesh.geometry, mesh.skin?))
            })
            // Nobody sees a hidden mesh, and it catches up the frame it is shown.
            .filter(|(id, _, _)| scene.is_visible_in_hierarchy(*id))
            .collect();
        if work.is_empty() {
            return;
        }

        let scene_id = scene.id();
        let mut dispatches = Vec::with_capacity(work.len());
        for (node_id, geometry_id, skin_id) in work {
            let Some(matrices) = scene.joint_matrices(node_id, skin_id) else {
                continue;
            };
            let Some(geometry) = scene.geometry(geometry_id) else {
                continue;
            };
            let Some(skin_weights) = geometry.skin.as_ref() else {
                continue;
            };
            let version = geometry.version();

            // The vertex buffer has to exist before a kernel can write it.
            self.resources
                .ensure_mesh(&self.device, &self.queue, geometry_id, geometry);
            let Some(target) = self.resources.mesh_vertex_buffer(geometry_id).cloned() else {
                continue;
            };

            dispatches.extend(self.gpu_skinning.prepare(
                &self.device,
                &self.queue,
                scene_id,
                node_id,
                geometry_id,
                &skin_weights.bind_pose,
                &skin_weights.joints,
                &skin_weights.weights,
                version,
                &matrices,
                &target,
            ));
        }
        self.gpu_skinning.run(&self.device, encoder, &dispatches);
    }

    /// Bakes the light arriving at a point into a light probe: six renders, the
    /// same six a cube capture makes, projected onto spherical harmonics.
    ///
    /// Set the result as `scene.environment.light_probe` and every surface gets
    /// ambient light that knows which way it is facing - lit on the side towards
    /// the window, dark on the side away from it.
    ///
    /// The renderer has to be offscreen and square, because the faces are read
    /// back through the ordinary readback path. A small one is enough: the fit
    /// is three bands, so detail finer than a hemisphere cannot survive it
    /// anyway, and thirty two pixels a side is plenty.
    ///
    /// Tone mapping and exposure are turned off for the duration and put back
    /// afterwards, so what is projected is radiance rather than a picture of it.
    /// The readback is still eight bits a channel, so anything brighter than
    /// white clips - an indoor probe is faithful, and one staring into the sun
    /// records a sun no brighter than a sheet of paper.
    pub fn bake_light_probe(&mut self, scene: &mut Scene, position: Vec3) -> Result<LightProbe> {
        if self.targets.offscreen.is_none() {
            return Err(Error::Surface(
                "baking a light probe needs an offscreen renderer, because it reads the faces back".into(),
            ));
        }
        if self.config.width != self.config.height {
            return Err(Error::InvalidArgument(format!(
                "a light probe needs a square renderer, this one is {}x{}",
                self.config.width, self.config.height
            )));
        }

        // The capture wants linear radiance, not a photograph of it.
        let restore = (self.config.tone_mapping, self.config.exposure, self.config.fxaa);
        self.config.tone_mapping = ToneMapping::None;
        self.config.exposure = 1.0;
        // Antialiasing would blur across the seams between faces for no gain:
        // the fit is three bands wide.
        self.config.fxaa = false;

        let probe = self.bake_faces(scene, position);

        self.config.tone_mapping = restore.0;
        self.config.exposure = restore.1;
        self.config.fxaa = restore.2;
        probe
    }

    /// The six renders themselves, split out so the settings above are always
    /// put back even when a face fails.
    fn bake_faces(&mut self, scene: &mut Scene, position: Vec3) -> Result<LightProbe> {
        let probe_node = scene.create_node(None)?;
        {
            let node = scene
                .node_mut(probe_node)
                .ok_or(Error::InvalidHandle("probe node"))?;
            node.camera = Some(crate::camera::Camera::perspective(
                std::f32::consts::FRAC_PI_2,
                0.05,
                500.0,
            ));
            node.transform.translation = position;
        }

        const FACES: [(Vec3, Vec3); 6] = [
            (Vec3::X, Vec3::NEG_Y),
            (Vec3::NEG_X, Vec3::NEG_Y),
            (Vec3::Y, Vec3::Z),
            (Vec3::NEG_Y, Vec3::NEG_Z),
            (Vec3::Z, Vec3::NEG_Y),
            (Vec3::NEG_Z, Vec3::NEG_Y),
        ];

        let mut probe = LightProbe::DARK;
        let mut outcome = Ok(());
        for (direction, up) in FACES {
            if let Some(node) = scene.node_mut(probe_node) {
                node.transform.look_at(position + direction, up);
            }
            scene.mark_dirty(probe_node);

            outcome = self.render(scene, Some(probe_node));
            if outcome.is_err() {
                break;
            }

            // Take the basis from the matrix the render actually used rather
            // than from the direction above, so the sampled directions cannot
            // drift out of step with how look_at orients a camera.
            let world = match scene.node(probe_node) {
                Some(node) => node.world_matrix(),
                None => break,
            };
            let right = world.x_axis.truncate().normalize_or_zero();
            let face_up = world.y_axis.truncate().normalize_or_zero();
            // A camera looks down its own -Z.
            let forward = -world.z_axis.truncate().normalize_or_zero();

            let pixels = match self.read_pixels() {
                Ok(pixels) => pixels,
                Err(error) => {
                    outcome = Err(error);
                    break;
                }
            };
            crate::light_probe::project_face(
                &mut probe,
                &crate::light_probe::FaceSamples {
                    pixels: &pixels,
                    size: self.config.width,
                    forward,
                    right,
                    up: face_up,
                    bgra: self.config.bgra_output,
                },
            );
        }

        let _ = scene.remove_node(probe_node);
        outcome?;
        Ok(probe)
    }

    /// Captures a local [`crate::reflection_probe::ReflectionProbe`] node into
    /// its cube map texture (creating one if needed) at the renderer's square
    /// resolution and returns the cube texture handle.
    pub fn bake_reflection_probe(
        &mut self,
        scene: &mut Scene,
        probe_node: NodeId,
    ) -> Result<TextureId> {
        if self.config.width != self.config.height {
            return Err(Error::InvalidArgument(format!(
                "baking a reflection probe requires a square renderer, got {}x{}",
                self.config.width, self.config.height
            )));
        }
        scene.update_world_transforms();
        let (position, existing_tex, was_enabled) = {
            let node = scene
                .node(probe_node)
                .ok_or(Error::InvalidHandle("reflection probe node"))?;
            let probe = node.reflection_probe.ok_or_else(|| {
                Error::InvalidArgument("node has no reflection probe attached".into())
            })?;
            (node.world_matrix().w_axis.truncate(), probe.texture, probe.enabled)
        };
        let size = self.config.width;
        let tex_id = match existing_tex {
            Some(id)
                if scene
                    .texture(id)
                    .is_some_and(|t| t.render_target && t.is_cube() && t.width == size) =>
            {
                id
            }
            _ => {
                let id = scene.add_texture(crate::texture::Texture::render_target_cube(size)?);
                if let Some(node) = scene.node_mut(probe_node)
                    && let Some(probe) = &mut node.reflection_probe
                {
                    probe.texture = Some(id);
                }
                id
            }
        };

        // Temporarily disable this probe while capturing so it does not sample stale data.
        if let Some(node) = scene.node_mut(probe_node)
            && let Some(probe) = &mut node.reflection_probe
        {
            probe.enabled = false;
        }
        let result = self.render_to_cube(scene, position, tex_id);
        if let Some(node) = scene.node_mut(probe_node)
            && let Some(probe) = &mut node.reflection_probe
        {
            probe.enabled = was_enabled;
        }
        result?;
        Ok(tex_id)
    }

    pub fn render_to_cube(
        &mut self,
        scene: &mut Scene,
        position: Vec3,
        texture: TextureId,
    ) -> Result<()> {
        let Some(target) = scene.texture(texture) else {
            return Err(Error::InvalidHandle("texture"));
        };
        if !target.render_target || !target.is_cube() {
            return Err(Error::InvalidArgument(
                "that texture was not created as a cube render target".into(),
            ));
        }
        let size = target.width;
        if size != self.config.width || size != self.config.height {
            return Err(Error::InvalidArgument(format!(
                "a cube render target must match the renderer: face is {size}, renderer is {}x{}",
                self.config.width, self.config.height
            )));
        }

        let sampler = target.sampler;
        let faces = self.resources.ensure_render_target_cube(
            &self.device,
            texture,
            size,
            self.output_format,
            &sampler,
        );

        // A camera that exists only for the capture, so nothing in the scene
        // has to be disturbed and the ordinary render path can be reused.
        let probe = scene.create_node(None)?;
        {
            let node = scene.node_mut(probe).ok_or(Error::InvalidHandle("probe node"))?;
            node.camera = Some(crate::camera::Camera::perspective(
                std::f32::consts::FRAC_PI_2,
                0.05,
                500.0,
            ));
            node.transform.translation = position;
        }

        // The six directions a cube face looks, with the up vector each needs.
        // +Y and -Y use -Z and +Z as up, which is what keeps the seams aligned.
        const FACES: [(Vec3, Vec3); 6] = [
            (Vec3::X, Vec3::NEG_Y),
            (Vec3::NEG_X, Vec3::NEG_Y),
            (Vec3::Y, Vec3::Z),
            (Vec3::NEG_Y, Vec3::NEG_Z),
            (Vec3::Z, Vec3::NEG_Y),
            (Vec3::NEG_Z, Vec3::NEG_Y),
        ];

        let mut result = Ok(());
        for (face, (direction, up)) in FACES.iter().enumerate() {
            if let Some(node) = scene.node_mut(probe) {
                node.transform.look_at(position + *direction, *up);
            }
            scene.mark_dirty(probe);

            self.render_target = Some(faces[face].clone());
            result = self.render(scene, Some(probe));
            self.render_target = None;
            if result.is_err() {
                break;
            }
        }

        // The probe goes whether the capture worked or not, or a failed bake
        // would leave a stray camera in the scene.
        let _ = scene.remove_node(probe);
        result
    }

    /// Renders the scene into a texture the scene owns, which any material can

    /// then sample: a mirror, a portal, a security monitor, a minimap.
    ///
    /// The texture must have been made as a render target
    /// (`Texture::render_target`) and must be the same size as the renderer.
    /// That restriction is what keeps this cheap: every pass between here and
    /// the post chain - the shadow maps, the depth prepass, SSAO, the bloom
    /// chain - owns buffers sized to the renderer, and a different size would
    /// mean rebuilding all of them twice a frame. Rendering at another size
    /// wants a second renderer, or the size agreement relaxing later.
    ///
    /// Nothing goes through the CPU: the result is a GPU texture the material
    /// bind groups reference directly.
    pub fn render_to_texture(
        &mut self,
        scene: &mut Scene,
        camera_node: Option<NodeId>,
        texture: TextureId,
    ) -> Result<()> {
        let Some(target) = scene.texture(texture) else {
            return Err(Error::InvalidHandle("texture"));
        };
        if !target.render_target {
            return Err(Error::InvalidArgument(
                "that texture was not created as a render target".into(),
            ));
        }
        if target.width != self.config.width || target.height != self.config.height {
            return Err(Error::InvalidArgument(format!(
                "a render target must match the renderer: target is {}x{}, renderer is {}x{}",
                target.width, target.height, self.config.width, self.config.height
            )));
        }

        let sampler = target.sampler;
        let view = self.resources.ensure_render_target(
            &self.device,
            texture,
            self.config.width,
            self.config.height,
            self.output_format,
            &sampler,
        );

        self.render_target = Some(view);
        let result = self.render(scene, camera_node);
        // Cleared whatever happened, or every later frame would draw into the
        // texture instead of the window.
        self.render_target = None;
        result
    }

    /// Renders one frame into a view the caller owns - an OpenXR swapchain
    /// image wrapped as a wgpu texture. The view must have the renderer's size
    /// and [`Renderer::output_format`]; the post chain and the overlay land in
    /// it exactly as they would in a render target texture.
    pub fn render_to_view(
        &mut self,
        scene: &mut Scene,
        camera_node: Option<NodeId>,
        view: &wgpu::TextureView,
    ) -> Result<()> {
        self.render_target = Some(view.clone());
        let result = self.render(scene, camera_node);
        // Cleared whatever happened, as in render_to_texture.
        self.render_target = None;
        result
    }

    /// Format of the finished image (surface, offscreen texture or the views
    /// given to [`Renderer::render_to_view`]).
    #[inline]
    pub fn output_format(&self) -> wgpu::TextureFormat {
        self.output_format
    }

    #[inline]
    pub fn adapter(&self) -> &wgpu::Adapter {
        &self.adapter
    }

    pub fn render(&mut self, scene: &mut Scene, camera_node: Option<NodeId>) -> Result<()> {

        let cpu_start = Instant::now();
        scene.poll_streaming();
        let camera_node = camera_node
            .or_else(|| scene.active_camera())
            .or_else(|| {
                scene
                    .nodes()
                    .find(|(_, node)| node.camera.is_some())
                    .map(|(id, _)| id)
            })
            .ok_or(Error::InvalidArgument("the scene has no camera".into()))?;

        scene.update_world_transforms();
        let camera_world = scene
            .node(camera_node)
            .map(|node| node.world_matrix())
            .ok_or(Error::InvalidHandle("camera node"))?;
        let camera = scene
            .node(camera_node)
            .and_then(|node| node.camera)
            .unwrap_or_else(|| Camera::perspective(std::f32::consts::FRAC_PI_4, 0.1, 1000.0));
        let camera_layers = scene
            .node(camera_node)
            .map(|n| n.layers)
            .unwrap_or(u32::MAX);

        let view = camera_world.inverse();
        let debug = self.config.debug_view.is_active();
        let (render_w, render_h) = self.render_size;
        let is_perspective = matches!(
            camera.projection,
            crate::camera::Projection::Perspective { .. } | crate::camera::Projection::OffAxis { .. }
        );
        let unjittered_projection = camera.projection_matrix(self.aspect_ratio());
        let temporal_upscale = self.config.upscaling == UpscalingMode::Temporal
            && !debug
            && self.render_target.is_none();
        let taa_active = self.config.taa
            && !temporal_upscale
            && !debug
            && self.render_target.is_none();
        let jitter_px = if temporal_upscale {
            self.upscaler.next_jitter()
        } else if taa_active {
            self.taa.next_jitter()
        } else {
            Vec2::ZERO
        };
        let projection = if temporal_upscale || taa_active {
            jitter_projection(unjittered_projection, is_perspective, render_w, render_h, jitter_px)
        } else {
            unjittered_projection
        };
        let unjittered_vp = unjittered_projection * view;
        let frustum = Frustum::from_view_projection(&unjittered_vp);
        let camera_position = camera_world.w_axis.truncate();

        // ---------------------------------------------------------- gather
        let mut lights = self.collect_lights(scene);
        self.collect_decals(scene, camera_layers);
        self.collect_reflection_probe(scene, camera_position, camera_layers);
        self.collect_draw_items(scene, &frustum, &unjittered_vp, camera_position, camera_layers);
        if self.config.planar_reflections && !debug && self.render_target.is_none() {
            self.collect_planar_reflection(
                scene,
                &view,
                &unjittered_projection,
                camera_position,
                camera_layers,
                render_w,
                render_h,
            );
        } else {
            self.active_planar = None;
            self.planar_draw_items.clear();
        }
        let shadow_settings = self.config.shadow_settings();
        let ssao_settings = self.config.ssao_settings();
        let ssr_settings = self.config.ssr_settings();
        let ssgi_settings = self.config.ssgi_settings();
        let volumetric_settings = self.config.volumetric_settings();
        let rt_settings = self.config.ray_tracing_settings();
        let taa_settings = self.config.taa_settings();
        let upscale_settings = self.config.upscaling_settings();
        let required_layers = ShadowMaps::required_layers(&self.light_sources, &shadow_settings);
        self.shadow_maps
            .ensure_size(&self.device, &shadow_settings, required_layers);
        let deferred = self.config.render_path == RenderPath::Deferred;
        // The forward path needs the depth prepass for camera effects, TAA and TAAU too.
        let camera_effects = self.config.depth_of_field || self.config.motion_blur;
        let rt_needs_gbuffer = !debug
            && self.supports_compute()
            && !matches!(rt_settings.mode, RayTracingMode::Off | RayTracingMode::PathTrace);
        let has_decals = !self.decal_items.is_empty() && !debug;
        // Reflections, SSGI, volumetric fog, decals and hybrid ray tracing share the same prepass.
        let prepass = ssao_settings.enabled
            || (ssr_settings.enabled && !debug)
            || (ssgi_settings.enabled && !debug)
            || (volumetric_settings.enabled && !debug)
            || has_decals
            || rt_needs_gbuffer
            || (!deferred && (camera_effects || taa_active || temporal_upscale));
        self.ssao.ensure_targets(
            &self.device,
            prepass,
            ssao_settings.enabled,
            render_w,
            render_h,
        );
        self.deferred.ensure_targets(&self.device, deferred, render_w, render_h);

        // ------------------------------------------------------- gpu upload
        self.gpu_timer.poll(&self.device);
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("threenet.frame"),
            });
        let timed = self.gpu_timer.begin(&mut encoder);

        self.resources.retain_live(scene);
        self.upload_resources(scene, &mut encoder);
        let aspect = self.aspect_ratio();
        self.shadow_maps.plan(
            &self.queue,
            &shadow_settings,
            &self.light_sources,
            &mut lights,
            &camera,
            &camera_world,
            aspect,
            &self.caster_bounds,
        );
        self.upload_frame_uniforms(
            scene,
            &view,
            &projection,
            camera_position,
            camera.near(),
            camera.far(),
            render_w,
            render_h,
            &lights,
        );
        self.upload_object_uniforms();

        // Skinned meshes that asked for the GPU are deformed here, after the
        // world transforms are settled and before anything draws.
        self.run_gpu_skinning(scene, &mut encoder);

        // ------------------------------------------------ shadow + AO passes
        let mut shadow_draw_calls = self.shadow_maps.render(
            &self.queue,
            &mut encoder,
            &self.shadow_casters,
            &self.resources,
            &self.object_bind_group,
        );
        self.stats.shadow_layers = self.shadow_maps.layer_count() as u32;
        if prepass {
            let items: Vec<GBufferItem> = self
                .draw_items
                .iter()
                .filter(|item| !item.transparent)
                .map(|item| GBufferItem {
                    geometry: item.geometry,
                    instances: item.instances,
                    object_offset: item.object_offset,
                })
                .collect();
            shadow_draw_calls += self.ssao.render(
                &self.device,
                &self.queue,
                &mut encoder,
                &ssao_settings,
                &projection,
                &self.frame_buffer,
                &self.object_bind_group,
                &items,
                &self.resources,
            );
        }
        self.stats.shadow_draw_calls = shadow_draw_calls;

        // --------------------------------------------- planar reflection pass
        let planar_draws = if let Some(active) = self.active_planar {
            self.render_planar_reflection(
                scene,
                &mut encoder,
                active,
                &unjittered_projection,
                camera.near(),
                camera.far(),
                &lights,
            )
        } else {
            0
        };

        // ------------------------------------------------------- scene pass
        // A debug view shows surface channels, so the sky would only be noise
        // in the readings.
        let draw_sky = scene.environment.sky != crate::scene::SkyMode::Color
            && !self.config.debug_view.is_active();
        let background = scene.environment.background;
        let clear = wgpu::Color {
            r: background[0] as f64,
            g: background[1] as f64,
            b: background[2] as f64,
            a: background[3] as f64,
        };

        // Only pay for the split and the copy when something actually refracts.
        let needs_scene_color = self.draw_items.iter().any(|item| {
            scene
                .material(item.material)
                .is_some_and(|material| material.transmission > 0.0)
        });

        let (draw_calls, triangles) = if deferred && let Some(gbuffer) = self.deferred.targets() {
            // 1. Geometry: opaque surfaces into the G-buffer.
            let mut counts = {
                let color_attachments: Vec<Option<wgpu::RenderPassColorAttachment>> = gbuffer
                    .colors
                    .iter()
                    .map(|view| {
                        Some(wgpu::RenderPassColorAttachment {
                            view,
                            depth_slice: None,
                            resolve_target: None,
                            ops: wgpu::Operations {
                                load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                                store: wgpu::StoreOp::Store,
                            },
                        })
                    })
                    .collect();
                let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("threenet.pass.gbuffer_geometry"),
                    color_attachments: &color_attachments,
                    depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                        view: &gbuffer.depth,
                        depth_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Clear(1.0),
                            store: wgpu::StoreOp::Store,
                        }),
                        stencil_ops: None,
                    }),
                    timestamp_writes: None,
                    occlusion_query_set: None,
                    multiview_mask: None,
                });
                pass.set_bind_group(0, &self.frame_bind_group, &[]);
                draw_scene_items(
                    &mut pass,
                    &self.device,
                    &mut self.pipelines,
                    &self.resources,
                    &self.object_bind_group,
                    scene,
                    &self.draw_items,
                    1,
                    DrawFilter::DeferredOpaque,
                    self.config.wireframe,
                    self.frame_features,
                    false,
                )
            };

            // 2. Lighting: clear to the background, then shade covered pixels.
            encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("threenet.pass.deferred_clear"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &self.targets.hdr,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(clear),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                depth_stencil_attachment: None,
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            if draw_sky {
                // The G-buffer depth already holds the geometry, so the sky lands
                // exactly where nothing was drawn.
                self.sky.draw(
                    &self.device,
                    &mut encoder,
                    &self.targets.hdr,
                    None,
                    &gbuffer.depth,
                    &self.frame_bind_group,
                    1,
                );
            }
            self.deferred.light(&mut encoder, &self.targets.hdr, &self.frame_bind_group);

            // 3. Transparent (and unlit line/point) geometry, forward shaded on top.
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("threenet.pass.deferred_forward"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &self.targets.hdr,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Load,
                        store: wgpu::StoreOp::Store,
                    },
                })],
                depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                    view: &gbuffer.depth,
                    depth_ops: Some(wgpu::Operations {
                        load: wgpu::LoadOp::Load,
                        store: wgpu::StoreOp::Store,
                    }),
                    stencil_ops: None,
                }),
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            pass.set_bind_group(0, &self.frame_bind_group, &[]);
            let late = draw_scene_items(
                &mut pass,
                &self.device,
                &mut self.pipelines,
                &self.resources,
                &self.object_bind_group,
                scene,
                &self.draw_items,
                1,
                DrawFilter::DeferredForward,
                self.config.wireframe,
                self.frame_features,
                false,
            );
            counts.0 += late.0;
            counts.1 += late.1;
            counts
        } else {
            let (color_view, resolve_target) = match &self.targets.msaa {
                Some(msaa) => (msaa, Some(&self.targets.hdr)),
                None => (&self.targets.hdr, None),
            };
            if draw_sky {
                // Clear, then fill the whole frame with sky; the geometry pass
                // below loads that and draws over it.
                encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("threenet.pass.sky_clear"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: color_view,
                        depth_slice: None,
                        resolve_target: None,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Clear(clear),
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                        view: &self.targets.depth,
                        depth_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Clear(1.0),
                            store: wgpu::StoreOp::Store,
                        }),
                        stencil_ops: None,
                    }),
                    timestamp_writes: None,
                    occlusion_query_set: None,
                    multiview_mask: None,
                });
                self.sky.draw(
                    &self.device,
                    &mut encoder,
                    color_view,
                    None,
                    &self.targets.depth,
                    &self.frame_bind_group,
                    self.samples,
                );
            }

            let load = if draw_sky { wgpu::LoadOp::Load } else { wgpu::LoadOp::Clear(clear) };
            let depth_load = if draw_sky { wgpu::LoadOp::Load } else { wgpu::LoadOp::Clear(1.0) };
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("threenet.pass.forward"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: color_view,
                    depth_slice: None,
                    resolve_target,
                    ops: wgpu::Operations {
                        load,
                        store: wgpu::StoreOp::Store,
                    },
                })],
                depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                    view: &self.targets.depth,
                    depth_ops: Some(wgpu::Operations {
                        load: depth_load,
                        store: wgpu::StoreOp::Store,
                    }),
                    stencil_ops: None,
                }),
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            pass.set_bind_group(0, &self.frame_bind_group, &[]);
            let opaque = draw_scene_items(
                &mut pass,
                &self.device,
                &mut self.pipelines,
                &self.resources,
                &self.object_bind_group,
                scene,
                &self.draw_items,
                self.samples,
                // Split in two so a transmissive surface can sample what is
                // behind it. A pass cannot read the target it draws into, so
                // the opaque result is copied aside in between.
                if needs_scene_color { DrawFilter::ForwardOpaque } else { DrawFilter::All },
                self.config.wireframe,
                self.frame_features,
                false,
            );
            drop(pass);

            if !needs_scene_color {
                opaque
            } else {
                encoder.copy_texture_to_texture(
                    self.targets.hdr_texture.as_image_copy(),
                    self.targets.scene_color.as_image_copy(),
                    wgpu::Extent3d {
                        width: render_w,
                        height: render_h,
                        depth_or_array_layers: 1,
                    },
                );

                let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                    label: Some("threenet.pass.forward.blended"),
                    color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                        view: color_view,
                        depth_slice: None,
                        resolve_target,
                        ops: wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        },
                    })],
                    depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                        view: &self.targets.depth,
                        depth_ops: Some(wgpu::Operations {
                            load: wgpu::LoadOp::Load,
                            store: wgpu::StoreOp::Store,
                        }),
                        stencil_ops: None,
                    }),
                    timestamp_writes: None,
                    occlusion_query_set: None,
                    multiview_mask: None,
                });
                pass.set_bind_group(0, &self.frame_bind_group, &[]);
                let blended = draw_scene_items(
                    &mut pass,
                    &self.device,
                    &mut self.pipelines,
                    &self.resources,
                    &self.object_bind_group,
                    scene,
                    &self.draw_items,
                    self.samples,
                    DrawFilter::ForwardBlended,
                    self.config.wireframe,
                    self.frame_features,
                    false,
                );
                (opaque.0 + blended.0, opaque.1 + blended.1)
            }
        };

        // ----------------------------------------------------------- decals
        let decal_draws = if has_decals && rt_settings.mode != RayTracingMode::PathTrace {
            self.decals.render(
                &self.device,
                &self.queue,
                &mut encoder,
                &self.targets.hdr,
                self.ssao.gbuffer_view(),
                &self.frame_bind_group,
                &self.resources,
                &self.defaults,
                &self.decal_items,
                &camera_world,
                &projection,
                render_w,
                render_h,
            )
        } else {
            0
        };

        self.stats.draw_calls = draw_calls + decal_draws + planar_draws;
        self.stats.triangles = triangles;
        self.stats.lights = lights.len() as u32;

        // --------------------------------------------------- HDR passes + FX
        let prev_vp = self.previous_view_projection.unwrap_or(unjittered_vp);
        if self.render_target.is_none() {
            self.previous_view_projection = Some(unjittered_vp);
        }
        let effects_depth = if deferred {
            self.deferred.targets().map(|t| &t.depth)
        } else {
            self.ssao.depth_view()
        };

        let mut hdr_cur: &wgpu::TextureView = &self.targets.hdr;
        if !debug {
            // GPU BVH ray tracing (shadows / reflections / GI / hybrid / path tracing).
            hdr_cur = self.raytracer.run(
                &self.device,
                &self.queue,
                &mut encoder,
                scene,
                &lights,
                hdr_cur,
                self.ssao.gbuffer_view(),
                &camera_world,
                &unjittered_projection,
                render_w,
                render_h,
                &rt_settings,
            );

            // Real-time screen-space global illumination (diffuse bounce light).
            hdr_cur = self.ssgi.run(
                &self.device,
                &self.queue,
                &mut encoder,
                hdr_cur,
                self.ssao.gbuffer_view(),
                &projection,
                render_w,
                render_h,
                &ssgi_settings,
            );

            // Screen-space reflections with local reflection probe fallback.
            let probe_cube = self
                .active_probe_texture
                .and_then(|id| self.resources.texture(id))
                .map(|t| &t.view)
                .unwrap_or(&self.defaults.black_cube);
            hdr_cur = self.ssr.run(
                &self.device,
                &self.queue,
                &mut encoder,
                hdr_cur,
                self.ssao.gbuffer_view(),
                probe_cube,
                (
                    self.active_probe_uniforms.0,
                    self.active_probe_uniforms.1,
                    self.active_probe_uniforms.2,
                ),
                &camera_world,
                &projection,
                render_w,
                render_h,
                &ssr_settings,
            );

            // Volumetric lighting & fog (god rays).
            hdr_cur = self.volumetric.run(
                &self.device,
                &self.queue,
                &mut encoder,
                hdr_cur,
                self.ssao.gbuffer_view(),
                &self.frame_bind_group,
                &camera_world,
                &projection,
                render_w,
                render_h,
                &volumetric_settings,
            );
        }

        let effects_settings = EffectsSettings {
            depth_of_field: self.config.depth_of_field && !debug,
            focus_distance: self.config.dof_focus_distance,
            focus_range: self.config.dof_focus_range,
            max_blur: self.config.dof_max_blur,
            motion_blur: self.config.motion_blur && !debug,
            motion_strength: self.config.motion_blur_strength,
            motion_samples: self.config.motion_blur_samples,
            projection: unjittered_projection,
            view_projection: unjittered_vp,
            previous_view_projection: prev_vp,
        };
        hdr_cur = self.effects.run(
            &self.device,
            &self.queue,
            &mut encoder,
            hdr_cur,
            effects_depth,
            render_w,
            render_h,
            &effects_settings,
        );

        // Temporal anti-aliasing (at render resolution when not using temporal upscaling).
        if taa_active {
            hdr_cur = self.taa.run(
                &self.device,
                &self.queue,
                &mut encoder,
                hdr_cur,
                effects_depth,
                &unjittered_vp,
                &prev_vp,
                render_w,
                render_h,
                &taa_settings,
            );
        } else if !self.config.taa {
            self.taa.reset();
        }

        // Smart upscaling (Bilinear / FSR 1.0 EASU+RCAS / Temporal TAAU+RCAS).
        let hdr_source = if !debug {
            self.upscaler.run(
                &self.device,
                &self.queue,
                &mut encoder,
                hdr_cur,
                effects_depth,
                &unjittered_vp,
                &prev_vp,
                render_w,
                render_h,
                self.config.width,
                self.config.height,
                jitter_px,
                &upscale_settings,
            )
        } else {
            hdr_cur
        };

        // ---------------------------------------------------- post + present
        let settings = PostSettings {
            exposure: if debug { 1.0 } else { self.config.exposure },
            tone_mapping: if debug {
                ToneMapping::None
            } else {
                self.config.tone_mapping
            },
            bloom_intensity: if self.config.bloom && !debug {
                self.config.bloom_intensity
            } else {
                0.0
            },
            bloom_threshold: self.config.bloom_threshold,
            bloom_iterations: 2,
            // A debug view is meant to be read, not graded.
            vignette: if debug { 0.0 } else { self.config.vignette },
            vignette_softness: self.config.vignette_softness,
            grain: if debug { 0.0 } else { self.config.grain },
            time: self.start.elapsed().as_secs_f32(),
            saturation: if debug { 1.0 } else { self.config.saturation },
            contrast: if debug { 1.0 } else { self.config.contrast },
            brightness: if debug { 0.0 } else { self.config.brightness },
            fxaa: self.config.fxaa && !debug,
            smaa: self.config.smaa && !debug,
            // A debug view is meant to be read, not graded.
            color_lut_strength: if debug { 0.0 } else { self.config.color_lut_strength },
            chromatic_aberration: if debug { 0.0 } else { self.config.chromatic_aberration },
        };
        let color_lut = (self.config.color_lut != 0)
            .then(|| self.resources.texture(self.config.color_lut))
            .flatten()
            .map(|texture| &texture.view);

        // A render to texture frame ends here: the post chain and the overlay
        // land in the texture a material will sample, with no round trip
        // through the CPU.
        if let Some(target) = self.render_target.clone() {
            self.post.execute(
                &self.device,
                &self.queue,
                &mut encoder,
                hdr_source,
                &target,
                self.output_format,
                color_lut,
                settings,
            );
            self.overlay.draw(
                &self.device,
                &self.queue,
                &mut encoder,
                &target,
                self.output_format,
                self.config.width,
                self.config.height,
                scene,
                &self.resources,
                &self.defaults,
            );
            self.gpu_timer.end(&mut encoder, timed);
            self.queue.submit(Some(encoder.finish()));
            self.gpu_timer.after_submit(timed);
            self.stats.gpu_time_ms = self.gpu_timer.last_ms();
            self.stats.cpu_time_ms = cpu_start.elapsed().as_secs_f32() * 1000.0;
            return Ok(());
        }

        match &self.surface {
            Some(surface) => {
                let frame = match surface.get_current_texture() {
                    wgpu::CurrentSurfaceTexture::Success(frame) => Some(frame),
                    wgpu::CurrentSurfaceTexture::Suboptimal(frame) => Some(frame),
                    wgpu::CurrentSurfaceTexture::Outdated | wgpu::CurrentSurfaceTexture::Lost => {
                        if let Some(surface_config) = &self.surface_config {
                            surface.configure(&self.device, surface_config);
                        }
                        None
                    }
                    _ => None,
                };
                let Some(frame) = frame else {
                    // Skip this frame; the surface will be ready on the next one.
                    self.gpu_timer.end(&mut encoder, timed);
                    self.queue.submit(Some(encoder.finish()));
                    self.gpu_timer.after_submit(timed);
                    return Ok(());
                };
                let view = frame
                    .texture
                    .create_view(&wgpu::TextureViewDescriptor::default());
                self.post.execute(
                    &self.device,
                    &self.queue,
                    &mut encoder,
                    hdr_source,
                    &view,
                    self.output_format,
                    color_lut,
                    settings,
                );
                self.overlay.draw(
                    &self.device,
                    &self.queue,
                    &mut encoder,
                    &view,
                    self.output_format,
                    self.config.width,
                    self.config.height,
                    scene,
                    &self.resources,
                    &self.defaults,
                );
                self.gpu_timer.end(&mut encoder, timed);
                self.queue.submit(Some(encoder.finish()));
                self.gpu_timer.after_submit(timed);
                self.queue.present(frame);
            }
            None => {
                let output = self
                    .targets
                    .offscreen_view
                    .as_ref()
                    .ok_or(Error::Surface("offscreen target missing".into()))?;
                self.post.execute(
                    &self.device,
                    &self.queue,
                    &mut encoder,
                    hdr_source,
                    output,
                    self.output_format,
                    color_lut,
                    settings,
                );
                self.overlay.draw(
                    &self.device,
                    &self.queue,
                    &mut encoder,
                    output,
                    self.output_format,
                    self.config.width,
                    self.config.height,
                    scene,
                    &self.resources,
                    &self.defaults,
                );
                self.gpu_timer.end(&mut encoder, timed);
                self.queue.submit(Some(encoder.finish()));
                self.gpu_timer.after_submit(timed);
            }
        }

        self.stats.gpu_time_ms = self.gpu_timer.last_ms();
        self.stats.cpu_time_ms = cpu_start.elapsed().as_secs_f32() * 1000.0;
        Ok(())
    }

    fn collect_lights(&mut self, scene: &Scene) -> Vec<LightUniform> {
        let mut lights = Vec::new();
        self.light_sources.clear();
        for (id, node) in scene.nodes() {
            let Some(light) = node.light else { continue };
            if !light.enabled || !scene.is_visible_in_hierarchy(id) {
                continue;
            }
            if lights.len() >= MAX_LIGHTS {
                log::warn!(
                    "more than {MAX_LIGHTS} lights in the scene, the extra ones are ignored"
                );
                break;
            }
            let world = node.world_matrix();
            lights.push(LightUniform::new(&light, &world));
            self.light_sources.push(LightSource { light, world });
        }
        lights
    }

    fn collect_decals(&mut self, scene: &Scene, camera_layers: u32) {
        self.decal_items.clear();
        for (id, node) in scene.nodes() {
            let Some(decal) = node.decal else { continue };
            if !decal.enabled
                || decal.opacity <= 0.001
                || node.layers & camera_layers == 0
                || !scene.is_visible_in_hierarchy(id)
            {
                continue;
            }
            self.decal_items.push(DecalItem {
                decal,
                world: node.world_matrix(),
            });
        }
    }

    fn collect_reflection_probe(
        &mut self,
        scene: &Scene,
        camera_position: Vec3,
        camera_layers: u32,
    ) {
        self.active_probe_texture = None;
        self.active_probe_uniforms = ([0.0; 4], [0.0; 4], [0.0; 4], [1.0, 0.0, 0.0, 0.0]);
        let mut best_dist_sq = f32::INFINITY;

        for (id, node) in scene.nodes() {
            let Some(probe) = node.reflection_probe else { continue };
            if !probe.enabled
                || probe.intensity <= 0.0
                || node.layers & camera_layers == 0
                || !scene.is_visible_in_hierarchy(id)
            {
                continue;
            }
            let Some(tex_id) = probe.texture else { continue };
            if !scene.texture(tex_id).is_some_and(|t| t.is_cube()) {
                continue;
            }
            let world = node.world_matrix();
            let pos = world.w_axis.truncate();
            let sx = world.x_axis.truncate().length().max(1e-4);
            let sy = world.y_axis.truncate().length().max(1e-4);
            let sz = world.z_axis.truncate().length().max(1e-4);
            let extents = Vec3::new(
                probe.box_extents.x.abs() * sx,
                probe.box_extents.y.abs() * sy,
                probe.box_extents.z.abs() * sz,
            );
            let dist_sq = (pos - camera_position).length_squared();
            if dist_sq < best_dist_sq {
                best_dist_sq = dist_sq;
                let bmin = pos - extents;
                let bmax = pos + extents;
                self.active_probe_texture = Some(tex_id);
                self.active_probe_uniforms = (
                    [bmin.x, bmin.y, bmin.z, 1.0],
                    [bmax.x, bmax.y, bmax.z, probe.intensity.max(0.0)],
                    [pos.x, pos.y, pos.z, if probe.box_projection { 1.0 } else { 0.0 }],
                    [probe.blend_distance.max(0.001), 0.0, 0.0, 0.0],
                );
            }
        }
    }

    fn collect_draw_items(
        &mut self,
        scene: &Scene,
        frustum: &Frustum,
        view_projection: &Mat4,
        camera_position: Vec3,
        camera_layers: u32,
    ) {
        self.draw_items.clear();
        self.caster_items.clear();
        self.caster_bounds = Aabb::EMPTY;
        let shadows = self.config.shadows;
        let mut visible = 0u32;
        let mut culled = 0u32;

        for (id, node) in scene.nodes() {
            let Some(mut binding) = node.mesh else { continue };
            if node.layers & camera_layers == 0 || !scene.is_visible_in_hierarchy(id) {
                continue;
            }
            // Level of detail is picked before anything reads the geometry, so
            // the bounds, the culling and the shadow caster all agree on which
            // level this frame is drawing.
            if !node.lod.is_empty() {
                let distance = (node.world_matrix().w_axis.truncate() - camera_position).length();
                match node.lod_geometry(distance) {
                    Some(geometry) => binding.geometry = geometry,
                    None => continue,
                }
            }
            let Some(geometry) = scene.geometry(binding.geometry) else {
                continue;
            };
            let Some(material) = scene.material(binding.material) else {
                continue;
            };
            if geometry.vertices.is_empty() {
                continue;
            }
            let world = node.world_matrix();
            // An instanced node covers everywhere its copies are, not just
            // where its origin is: culling and the shadow caster both read
            // these bounds, and the node bounds alone would drop a forest the
            // moment its origin left the view.
            let bounds = if node.instances.is_empty() {
                geometry.bounds.transformed(&world)
            } else {
                let mut union = Aabb::EMPTY;
                for instance in &node.instances {
                    union = union.union(&geometry.bounds.transformed(&(world * *instance)));
                }
                union
            };
            // Casters are gathered before culling: an object behind the camera
            // can still throw a shadow into the view.
            let casts = shadows
                && binding.cast_shadow
                && !material.is_transparent()
                && geometry.topology == crate::geometry::Topology::TriangleList;
            if casts {
                self.caster_bounds = self.caster_bounds.union(&bounds);
                self.caster_items.push(CasterItem {
                    geometry: binding.geometry,
                    instances: (!node.instances.is_empty()).then_some(id),
                    world,
                    center: bounds.center(),
                    radius: bounds.radius(),
                    draw_index: None,
                });
            }
            if self.config.frustum_culling
                && !bounds.is_empty()
                && !frustum.intersects_sphere(bounds.center(), bounds.radius())
            {
                culled += 1;
                continue;
            }
            visible += 1;
            self.draw_items.push(DrawItem {
                geometry: binding.geometry,
                material: binding.material,
                instances: (!node.instances.is_empty()).then_some(id),
                world,
                depth: (bounds.center() - camera_position).length_squared(),
                transparent: material.is_transparent(),
                render_order: material.render_order,
                receive_shadow: binding.receive_shadow,
                object_offset: 0,
                center: bounds.center(),
                radius: if bounds.is_empty() { f32::INFINITY } else { bounds.radius() },
            });
            if casts && let Some(caster) = self.caster_items.last_mut() {
                // The unsorted index for now; remapped after sorting below.
                caster.draw_index = Some(self.draw_items.len() - 1);
            }
        }

        // Remember the pre-sort position so casters can find their draw item.
        for (index, item) in self.draw_items.iter_mut().enumerate() {
            item.object_offset = index as u32;
        }

        // Opaque front to back (early z), transparent back to front (blending).
        self.draw_items.sort_by(|a, b| {
            a.transparent
                .cmp(&b.transparent)
                .then(a.render_order.cmp(&b.render_order))
                .then_with(|| {
                    if a.transparent {
                        b.depth.total_cmp(&a.depth)
                    } else {
                        a.depth.total_cmp(&b.depth)
                    }
                })
        });

        // Conservative hierarchical-Z occlusion culling: rasterise the nearest
        // large opaque occluders front-to-back and skip meshes proven hidden
        // behind them.
        if self.config.occlusion_culling && self.draw_items.len() > 1 {
            self.occlusion.clear();
            let mut occluders = 0usize;
            for item in &self.draw_items {
                if item.transparent || item.instances.is_some() || occluders >= OcclusionCuller::max_occluders() {
                    continue;
                }
                let Some(material) = scene.material(item.material) else { continue };
                if material.alpha_mode == crate::material::AlphaMode::Mask
                    || material.displacement_scale.abs() > 1e-4
                {
                    continue;
                }
                let Some(geometry) = scene.geometry(item.geometry) else { continue };
                self.occlusion.rasterize_occluder(geometry, &item.world, view_projection);
                occluders += 1;
            }
            self.occlusion.build_pyramid();

            if self.occlusion.has_occluders() {
                let mut keep = vec![true; self.draw_items.len()];
                for (idx, item) in self.draw_items.iter().enumerate() {
                    if item.instances.is_some() {
                        continue;
                    }
                    let Some(geometry) = scene.geometry(item.geometry) else { continue };
                    let bounds = geometry.bounds.transformed(&item.world);
                    if self.occlusion.is_occluded(&bounds, view_projection) {
                        keep[idx] = false;
                        culled += 1;
                        visible = visible.saturating_sub(1);
                    }
                }
                let mut new_index = vec![None; self.draw_items.len()];
                let mut kept = Vec::with_capacity(self.draw_items.len());
                for (old_sorted, item) in self.draw_items.drain(..).enumerate() {
                    if keep[old_sorted] {
                        let ni = kept.len();
                        new_index[item.object_offset as usize] = Some(ni);
                        kept.push(item);
                    }
                }
                self.draw_items = kept;
                for (sorted, item) in self.draw_items.iter_mut().enumerate() {
                    item.object_offset = sorted as u32;
                }
                for caster in &mut self.caster_items {
                    caster.draw_index = caster.draw_index.and_then(|idx| new_index[idx]);
                }
                self.stats.visible_nodes = visible;
                self.stats.culled_nodes = culled;
                return;
            }
        }

        let mut sorted_position = vec![0usize; self.draw_items.len()];
        for (sorted, item) in self.draw_items.iter_mut().enumerate() {
            sorted_position[item.object_offset as usize] = sorted;
            item.object_offset = sorted as u32;
        }
        for caster in &mut self.caster_items {
            caster.draw_index = caster.draw_index.map(|index| sorted_position[index]);
        }
        self.stats.visible_nodes = visible;
        self.stats.culled_nodes = culled;
    }

    #[allow(clippy::too_many_arguments)]
    fn collect_planar_reflection(
        &mut self,
        scene: &Scene,
        view: &Mat4,
        projection: &Mat4,
        camera_position: Vec3,
        camera_layers: u32,
        render_w: u32,
        render_h: u32,
    ) {
        self.active_planar = None;
        self.planar_draw_items.clear();

        let mut best: Option<(f32, NodeId, Vec3, Vec3, PlanarReflection)> = None;
        for (id, node) in scene.nodes() {
            let Some(reflector) = node.planar_reflection else { continue };
            if !reflector.enabled
                || reflector.intensity <= 0.001
                || node.layers & camera_layers == 0
                || !scene.is_visible_in_hierarchy(id)
            {
                continue;
            }
            let world = node.world_matrix();
            let point = world.w_axis.truncate();
            let normal_mat = Mat3::from_mat4(world).inverse().transpose();
            let normal = normal_mat
                .mul_vec3(reflector.normal.normalize_or(Vec3::Y))
                .normalize_or(Vec3::Y);
            // Only activate when the main camera sits on the reflective front side.
            if (camera_position - point).dot(normal) <= 0.01 {
                continue;
            }
            let dist_sq = (point - camera_position).length_squared();
            if best.is_none_or(|(d, ..)| dist_sq < d) {
                best = Some((dist_sq, id, point, normal, reflector));
            }
        }

        let Some((_, node_id, plane_point, plane_normal, reflector)) = best else {
            return;
        };

        let refl_mat = reflection_matrix(plane_point, plane_normal);
        let refl_view = *view * refl_mat;
        let refl_vp = *projection * refl_view;
        let refl_cam_pos = refl_mat.transform_point3(camera_position);
        let refl_frustum = Frustum::from_view_projection(&refl_vp);
        let scale = reflector.resolution_scale.clamp(0.25, 1.0);
        let width = ((render_w as f32 * scale).round() as u32).max(16);
        let height = ((render_h as f32 * scale).round() as u32).max(16);
        self.planar.ensure_targets(&self.device, width, height);

        // Gather visible meshes from the mirrored viewpoint (including off-screen
        // geometry above/behind the main frustum), skipping the reflector itself
        // and any mesh completely behind the mirror plane.
        for (id, node) in scene.nodes() {
            if id == node_id {
                continue;
            }
            let Some(mut binding) = node.mesh else { continue };
            if node.layers & camera_layers == 0 || !scene.is_visible_in_hierarchy(id) {
                continue;
            }
            if !node.lod.is_empty() {
                let distance = (node.world_matrix().w_axis.truncate() - refl_cam_pos).length();
                match node.lod_geometry(distance) {
                    Some(geometry) => binding.geometry = geometry,
                    None => continue,
                }
            }
            let Some(geometry) = scene.geometry(binding.geometry) else { continue };
            let Some(material) = scene.material(binding.material) else { continue };
            if geometry.vertices.is_empty() {
                continue;
            }
            let world = node.world_matrix();
            let bounds = if node.instances.is_empty() {
                geometry.bounds.transformed(&world)
            } else {
                let mut union = Aabb::EMPTY;
                for instance in &node.instances {
                    union = union.union(&geometry.bounds.transformed(&(world * *instance)));
                }
                union
            };
            if !bounds.is_empty() {
                // Skip meshes wholly behind the reflective plane.
                let signed_dist = (bounds.center() - plane_point).dot(plane_normal);
                if signed_dist + bounds.radius() < -reflector.clip_bias.abs() - 0.05 {
                    continue;
                }
                if self.config.frustum_culling
                    && !refl_frustum.intersects_sphere(bounds.center(), bounds.radius())
                {
                    continue;
                }
            }
            self.planar_draw_items.push(DrawItem {
                geometry: binding.geometry,
                material: binding.material,
                instances: (!node.instances.is_empty()).then_some(id),
                world,
                depth: (bounds.center() - refl_cam_pos).length_squared(),
                transparent: material.is_transparent(),
                render_order: material.render_order,
                receive_shadow: binding.receive_shadow,
                object_offset: 0,
                center: bounds.center(),
                radius: if bounds.is_empty() { f32::INFINITY } else { bounds.radius() },
            });
        }

        self.planar_draw_items.sort_by(|a, b| {
            a.transparent
                .cmp(&b.transparent)
                .then(a.render_order.cmp(&b.render_order))
                .then_with(|| {
                    if a.transparent {
                        b.depth.total_cmp(&a.depth)
                    } else {
                        a.depth.total_cmp(&b.depth)
                    }
                })
        });

        self.active_planar = Some(ActivePlanar {
            plane_point,
            plane_normal,
            reflector,
            refl_view,
            refl_vp,
            refl_cam_pos,
            width,
            height,
        });
    }

    #[allow(clippy::too_many_arguments)]
    fn render_planar_reflection(
        &mut self,
        scene: &Scene,
        encoder: &mut wgpu::CommandEncoder,
        active: ActivePlanar,
        projection: &Mat4,
        near: f32,
        far: f32,
        lights: &[LightUniform],
    ) -> u32 {
        let has_environment = match scene
            .environment
            .environment_map
            .and_then(|id| scene.texture(id))
        {
            Some(texture) if texture.is_cube() => 2.0,
            Some(_) => 1.0,
            None => 0.0,
        };

        // Append the reflector clip plane so geometry below/behind the mirror never
        // leaks into the reflection image.
        let mut clip_planes = Vec::with_capacity(4);
        for plane in &self.config.clip_planes[..self.config.clip_plane_count.min(3)] {
            clip_planes.push(*plane);
        }
        let d = -(active.plane_normal.dot(active.plane_point) - active.reflector.clip_bias);
        clip_planes.push([
            active.plane_normal.x,
            active.plane_normal.y,
            active.plane_normal.z,
            d,
        ]);

        let planar_frame = FrameUniform::new(
            active.refl_view,
            *projection,
            active.refl_cam_pos,
            self.config.exposure,
            &scene.environment,
            lights.len() as u32,
            has_environment,
            near,
            far,
            self.start.elapsed().as_secs_f32(),
            [active.width as f32, active.height as f32, 0.0, 0.0],
            0,
            {
                let sun = scene.environment.sun_direction.normalize_or(Vec3::Y);
                [sun.x, sun.y, sun.z, scene.environment.sky as u32 as f32]
            },
            [
                scene.environment.sky_intensity,
                scene.environment.sky_haze,
                scene.environment.sky_clouds,
                scene.environment.sky_rotation,
            ],
            &clip_planes,
            self.active_probe_uniforms,
            (Mat4::IDENTITY.to_cols_array_2d(), [0.0; 4], [0.0; 4]),
        );
        self.planar.write_frame(&self.queue, &planar_frame);
        let planar_features = planar_frame.features(self.config.shadows);

        // Upload reflected object uniforms into the planar pass's own dynamic buffer.
        let uniforms: Vec<ObjectUniform> = self
            .planar_draw_items
            .iter()
            .map(|item| {
                let obj_lights = ObjectLights::select(&self.frame_lights, item.center, item.radius);
                ObjectUniform::with_lights(&item.world, item.receive_shadow, obj_lights)
            })
            .collect();
        let offsets = self
            .planar
            .upload_objects(&self.device, &self.queue, &self.layouts, &uniforms);
        for (item, offset) in self.planar_draw_items.iter_mut().zip(offsets) {
            item.object_offset = offset;
        }

        let is_cube = scene
            .environment
            .environment_map
            .and_then(|id| scene.texture(id))
            .is_some_and(|texture| texture.is_cube());
        let bound = scene
            .environment
            .environment_map
            .and_then(|id| self.resources.texture(id))
            .map(|t| &t.view);
        let environment_view = if is_cube {
            &self.defaults.black_srgb
        } else {
            bound.unwrap_or(&self.defaults.black_srgb)
        };
        let environment_cube = if is_cube {
            bound.unwrap_or(&self.defaults.black_cube)
        } else {
            &self.defaults.black_cube
        };
        let probe_cube = self
            .active_probe_texture
            .and_then(|id| self.resources.texture(id))
            .map(|t| &t.view)
            .unwrap_or(&self.defaults.black_cube);
        let environment_sampler = scene
            .environment
            .environment_map
            .and_then(|id| self.resources.texture(id))
            .map(|t| &t.sampler)
            .unwrap_or(&self.defaults.sampler);

        let bg_key = (
            scene.environment.environment_map,
            self.active_probe_texture,
            self.shadow_maps.generation(),
            self.targets_generation,
        );
        self.planar.ensure_frame_bind_group(
            &self.device,
            &self.layouts,
            bg_key,
            &self.lights_buffer,
            environment_view,
            environment_sampler,
            &self.shadow_maps,
            &self.defaults.white_linear,
            self.ssao.linear_sampler(),
            environment_cube,
            &self.defaults.black_srgb,
            probe_cube,
        );
        let Some((color_view, depth_view)) = self.planar.targets() else {
            return 0;
        };
        let color_view = color_view.clone();
        let depth_view = depth_view.clone();
        let Some(frame_bg) = self.planar.frame_bind_group() else {
            return 0;
        };

        let background = scene.environment.background;
        let clear = wgpu::Color {
            r: background[0] as f64,
            g: background[1] as f64,
            b: background[2] as f64,
            a: background[3] as f64,
        };
        let draw_sky = scene.environment.sky != crate::scene::SkyMode::Color;

        if draw_sky {
            encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("threenet.pass.planar_sky_clear"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &color_view,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(clear),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                    view: &depth_view,
                    depth_ops: Some(wgpu::Operations {
                        load: wgpu::LoadOp::Clear(1.0),
                        store: wgpu::StoreOp::Store,
                    }),
                    stencil_ops: None,
                }),
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            self.sky.draw(
                &self.device,
                encoder,
                &color_view,
                None,
                &depth_view,
                frame_bg,
                1,
            );
        }

        let load = if draw_sky { wgpu::LoadOp::Load } else { wgpu::LoadOp::Clear(clear) };
        let depth_load = if draw_sky { wgpu::LoadOp::Load } else { wgpu::LoadOp::Clear(1.0) };
        let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
            label: Some("threenet.pass.planar_reflection"),
            color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                view: &color_view,
                depth_slice: None,
                resolve_target: None,
                ops: wgpu::Operations {
                    load,
                    store: wgpu::StoreOp::Store,
                },
            })],
            depth_stencil_attachment: Some(wgpu::RenderPassDepthStencilAttachment {
                view: &depth_view,
                depth_ops: Some(wgpu::Operations {
                    load: depth_load,
                    store: wgpu::StoreOp::Store,
                }),
                stencil_ops: None,
            }),
            timestamp_writes: None,
            occlusion_query_set: None,
            multiview_mask: None,
        });
        pass.set_bind_group(0, frame_bg, &[]);
        let (draws, _) = draw_scene_items(
            &mut pass,
            &self.device,
            &mut self.pipelines,
            &self.resources,
            self.planar.object_bind_group(),
            scene,
            &self.planar_draw_items,
            1,
            DrawFilter::All,
            self.config.wireframe,
            planar_features,
            true,
        );
        draws
    }

    fn upload_resources(&mut self, scene: &Scene, encoder: &mut wgpu::CommandEncoder) {
        // Textures first: materials bind their views.
        let mut used_textures: Vec<u32> = Vec::new();
        for item in self.draw_items.iter().chain(self.planar_draw_items.iter()) {
            if let Some(material) = scene.material(item.material) {
                for slot in [
                    material.textures.base_color,
                    material.textures.normal,
                    material.textures.metallic_roughness,
                    material.textures.emissive,
                    material.textures.occlusion,
                    material.textures.custom,
                    material.textures.height,
                    material.textures.lightmap,
                ]
                .into_iter()
                .flatten()
                {
                    used_textures.push(slot);
                }
            }
        }
        if let Some(environment) = scene.environment.environment_map {
            used_textures.push(environment);
        }
        if let Some(probe_tex) = self.active_probe_texture {
            used_textures.push(probe_tex);
        }
        for decal in &self.decal_items {
            if let Some(id) = decal.decal.base_color_texture {
                used_textures.push(id);
            }
            if let Some(id) = decal.decal.normal_texture {
                used_textures.push(id);
            }
        }
        // The colour table is referenced by the renderer rather than by the
        // scene, so nothing above would have found it and the grade would
        // quietly do nothing.
        if self.config.color_lut != 0 {
            used_textures.push(self.config.color_lut);
        }
        used_textures.extend(scene.overlay.texture_ids());
        used_textures.sort_unstable();
        used_textures.dedup();
        for id in used_textures {
            if let Some(texture) = scene.texture(id) {
                self.resources.ensure_texture(
                    &self.device,
                    &self.queue,
                    encoder,
                    &mut self.mipmaps,
                    id,
                    texture,
                );
            }
        }

        // Instance buffers, for the nodes whose draw items, shadow casters or planar items asked for one.
        let mut instanced: Vec<crate::scene::NodeId> = self
            .draw_items
            .iter()
            .chain(self.planar_draw_items.iter())
            .filter_map(|item| item.instances)
            .chain(self.caster_items.iter().filter_map(|c| c.instances))
            .collect();
        instanced.sort_unstable();
        instanced.dedup();
        for id in instanced {
            if let Some(node) = scene.node(id) {
                self.resources.ensure_instances(
                    &self.device,
                    &self.queue,
                    id,
                    &node.instances,
                    node.instance_version(),
                );
            }
        }

        for caster in &self.caster_items {
            if let Some(geometry) = scene.geometry(caster.geometry) {
                self.resources
                    .ensure_mesh(&self.device, &self.queue, caster.geometry, geometry);
            }
        }
        let items: Vec<(GeometryId, MaterialId)> = self
            .draw_items
            .iter()
            .chain(self.planar_draw_items.iter())
            .map(|item| (item.geometry, item.material))
            .collect();
        for (geometry_id, material_id) in items {
            if let Some(geometry) = scene.geometry(geometry_id) {
                self.resources
                    .ensure_mesh(&self.device, &self.queue, geometry_id, geometry);
            }
            if let Some(material) = scene.material(material_id) {
                self.resources.ensure_material(
                    &self.device,
                    &self.queue,
                    &self.layouts.material,
                    &self.defaults,
                    material_id,
                    material,
                );
            }
        }

        // Rebuild the frame bind group when the environment map, the local
        // reflection probe, the shadow maps, the SSAO targets, planar target or targets change.
        let key = (
            scene.environment.environment_map,
            self.active_probe_texture,
            self.shadow_maps.generation(),
            self.ssao.generation(),
            self.targets_generation,
            self.planar.generation(),
        );
        if self.frame_bind_group_key != Some(key) {
            // One environment map, bound to whichever of the two slots suits
            // its shape: the flat one if it is equirectangular, the cube one if
            // it has six faces. The other slot takes a default, because a
            // layout entry with nothing in it is a validation error.
            let is_cube = scene
                .environment
                .environment_map
                .and_then(|id| scene.texture(id))
                .is_some_and(|texture| texture.is_cube());
            let bound = scene
                .environment
                .environment_map
                .and_then(|id| self.resources.texture(id))
                .map(|t| &t.view);
            let environment_view = if is_cube {
                &self.defaults.black_srgb
            } else {
                bound.unwrap_or(&self.defaults.black_srgb)
            };
            let environment_cube = if is_cube {
                bound.unwrap_or(&self.defaults.black_cube)
            } else {
                &self.defaults.black_cube
            };
            let probe_cube = self
                .active_probe_texture
                .and_then(|id| self.resources.texture(id))
                .map(|t| &t.view)
                .unwrap_or(&self.defaults.black_cube);
            let environment_sampler = scene
                .environment
                .environment_map
                .and_then(|id| self.resources.texture(id))
                .map(|t| &t.sampler)
                .unwrap_or(&self.defaults.sampler);
            let planar_view = self
                .planar
                .color_view()
                .unwrap_or(&self.defaults.black_srgb);
            self.frame_bind_group = create_frame_bind_group(
                &self.device,
                &self.layouts,
                &self.frame_buffer,
                &self.lights_buffer,
                environment_view,
                environment_sampler,
                &self.shadow_maps,
                self.ssao.ao_view().unwrap_or(&self.defaults.white_linear),
                self.ssao.linear_sampler(),
                environment_cube,
                &self.targets.scene_color_view,
                probe_cube,
                planar_view,
            );
            self.frame_bind_group_key = Some(key);
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn upload_frame_uniforms(
        &mut self,
        scene: &Scene,
        view: &Mat4,
        projection: &Mat4,
        camera_position: Vec3,
        near: f32,
        far: f32,
        render_width: u32,
        render_height: u32,
        lights: &[LightUniform],
    ) {
        // 0 = no environment map, 1 = equirectangular, 2 = cube.
        let has_environment = match scene
            .environment
            .environment_map
            .and_then(|id| scene.texture(id))
        {
            Some(texture) if texture.is_cube() => 2.0,
            Some(_) => 1.0,
            None => 0.0,
        };
        let planar_uniforms = match self.active_planar {
            Some(active) => {
                let d = -active.plane_normal.dot(active.plane_point);
                (
                    active.refl_vp.to_cols_array_2d(),
                    [
                        active.plane_normal.x,
                        active.plane_normal.y,
                        active.plane_normal.z,
                        d,
                    ],
                    [
                        active.reflector.intensity.clamp(0.0, 2.0),
                        active.reflector.distortion.clamp(0.0, 0.25),
                        active.reflector.max_roughness.clamp(0.02, 1.0),
                        active.reflector.plane_tolerance.clamp(0.01, 20.0),
                    ],
                )
            }
            None => (Mat4::IDENTITY.to_cols_array_2d(), [0.0; 4], [0.0; 4]),
        };
        let frame = FrameUniform::new(
            *view,
            *projection,
            camera_position,
            self.config.exposure,
            &scene.environment,
            lights.len() as u32,
            has_environment,
            near,
            far,
            self.start.elapsed().as_secs_f32(),
            [
                render_width as f32,
                render_height as f32,
                if self.ssao.ao_view().is_some() {
                    1.0
                } else {
                    0.0
                },
                self.config.ssao_direct_strength.clamp(0.0, 1.0),
            ],
            self.config.debug_view as u32,
            {
                let sun = scene.environment.sun_direction.normalize_or(Vec3::Y);
                [sun.x, sun.y, sun.z, scene.environment.sky as u32 as f32]
            },
            [
                scene.environment.sky_intensity,
                scene.environment.sky_haze,
                scene.environment.sky_clouds,
                scene.environment.sky_rotation,
            ],
            &self.config.clip_planes[..self.config.clip_plane_count.min(4)],
            self.active_probe_uniforms,
            planar_uniforms,
        );
        self.queue
            .write_buffer(&self.frame_buffer, 0, bytemuck::bytes_of(&frame));
        self.frame_features = frame.features(self.config.shadows);

        self.frame_lights.clear();
        self.frame_lights.extend_from_slice(lights);
        let mut buffer = LightsUniform::default();
        buffer.lights[..lights.len()].copy_from_slice(lights);
        self.queue
            .write_buffer(&self.lights_buffer, 0, bytemuck::bytes_of(&buffer));
    }

    fn upload_object_uniforms(&mut self) {
        let extra_casters = self
            .caster_items
            .iter()
            .filter(|caster| caster.draw_index.is_none())
            .count();
        let count = (self.draw_items.len() + extra_casters) as u32;
        self.shadow_casters.clear();
        if count == 0 {
            return;
        }
        if count > self.object_capacity {
            // Grow geometrically so long scenes stop reallocating quickly.
            self.object_capacity = count.next_power_of_two();
            self.object_buffer = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("threenet.object.uniform"),
                size: (self.object_stride * self.object_capacity) as u64,
                usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            });
            self.object_bind_group =
                create_object_bind_group(&self.device, &self.layouts, &self.object_buffer);
        }

        let stride = self.object_stride as usize;
        self.object_data.clear();
        self.object_data.resize(stride * count as usize, 0);
        for (index, item) in self.draw_items.iter_mut().enumerate() {
            let lights = ObjectLights::select(&self.frame_lights, item.center, item.radius);
            let uniform = ObjectUniform::with_lights(&item.world, item.receive_shadow, lights);
            let offset = index * stride;
            self.object_data[offset..offset + size_of::<ObjectUniform>()]
                .copy_from_slice(bytemuck::bytes_of(&uniform));
            item.object_offset = (offset) as u32;
        }
        // Off screen casters get their own slots after the draw items.
        let mut next_slot = self.draw_items.len();
        for caster in &self.caster_items {
            let object_offset = match caster.draw_index {
                Some(index) => self.draw_items[index].object_offset,
                None => {
                    let offset = next_slot * stride;
                    let uniform = ObjectUniform::new(&caster.world, false);
                    self.object_data[offset..offset + size_of::<ObjectUniform>()]
                        .copy_from_slice(bytemuck::bytes_of(&uniform));
                    next_slot += 1;
                    offset as u32
                }
            };
            self.shadow_casters.push(ShadowCaster {
                geometry: caster.geometry,
                instances: caster.instances,
                object_offset,
                center: caster.center,
                radius: caster.radius,
            });
        }
        self.queue
            .write_buffer(&self.object_buffer, 0, &self.object_data);
    }

    /// Scene pipelines compiled so far and still kept, for tests and tuning.
    pub fn cached_pipelines(&self) -> usize {
        self.pipelines.len()
    }

    #[inline]
    pub fn device(&self) -> &wgpu::Device {
        &self.device
    }

    #[inline]
    pub fn queue(&self) -> &wgpu::Queue {
        &self.queue
    }

    #[inline]
    pub fn instance(&self) -> &wgpu::Instance {
        &self.instance
    }
}

/// Which draw items a scene pass renders.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum DrawFilter {
    /// Forward rendering: everything.
    All,
    /// Deferred geometry pass: opaque triangle meshes.
    DeferredOpaque,
    /// Deferred late pass: transparent meshes, lines and points.
    DeferredForward,
    /// Forward pass, first half: everything that is not blended.
    ForwardOpaque,
    /// Forward pass, second half: the blended surfaces, which may refract what
    /// the first half left behind.
    ForwardBlended,
}

/// Issues the draw calls of one scene pass. Returns (draw calls, triangles).
#[allow(clippy::too_many_arguments)]
fn draw_scene_items(
    pass: &mut wgpu::RenderPass<'_>,
    device: &wgpu::Device,
    pipelines: &mut PipelineCache,
    resources: &ResourceCache,
    object_bind_group: &wgpu::BindGroup,
    scene: &Scene,
    items: &[DrawItem],
    samples: u32,
    filter: DrawFilter,
    force_wireframe: bool,
    frame_features: u32,
    invert_winding: bool,
) -> (u32, u32) {
    let mut draw_calls = 0u32;
    let mut triangles = 0u32;
    let mut current_material = u32::MAX;
    let mut current_pipeline = None;

    for item in items {
        let Some(mesh) = resources.mesh(item.geometry) else {
            continue;
        };
        let Some(material) = scene.material(item.material) else {
            continue;
        };
        let Some(gpu_material) = resources.material(item.material) else {
            continue;
        };

        let deferrable = !item.transparent && mesh.topology == crate::geometry::Topology::TriangleList;
        match filter {
            DrawFilter::DeferredOpaque if !deferrable => continue,
            DrawFilter::DeferredForward if deferrable => continue,
            DrawFilter::ForwardOpaque if item.transparent => continue,
            DrawFilter::ForwardBlended if !item.transparent => continue,
            _ => {}
        }

        // An item is instanced only if its buffer actually made it to the GPU.
        let instances = item.instances.and_then(|id| resources.instances(id));
        let custom = material.shader.and_then(|id| scene.shader(id));
        let mut key = PipelineKey::for_material(material, mesh.topology, samples, HDR_FORMAT, custom);
        key.wireframe |= force_wireframe;
        key.instanced = instances.is_some();
        key.invert_winding = invert_winding;
        key.features |= frame_features;
        if filter == DrawFilter::DeferredOpaque {
            key = key.gbuffer();
        }
        if current_pipeline != Some(key) {
            pass.set_pipeline(pipelines.get(device, key, custom));
            current_pipeline = Some(key);
        }
        if current_material != item.material {
            pass.set_bind_group(1, &gpu_material.bind_group, &[]);
            current_material = item.material;
        }
        pass.set_bind_group(2, object_bind_group, &[item.object_offset]);
        pass.set_vertex_buffer(0, mesh.vertex_buffer.slice(..));
        let copies = match instances {
            Some(gpu) => {
                pass.set_vertex_buffer(1, gpu.buffer.slice(..));
                gpu.count
            }
            None => 1,
        };
        match &mesh.index_buffer {
            Some(index_buffer) => {
                pass.set_index_buffer(index_buffer.slice(..), wgpu::IndexFormat::Uint32);
                pass.draw_indexed(0..mesh.index_count, 0, 0..copies);
            }
            None => pass.draw(0..mesh.vertex_count, 0..copies),
        }
        draw_calls += 1;
        triangles += (mesh.index_count / 3) * copies;
    }

    (draw_calls, triangles)
}

/// The optional device features the renderer asks for, out of what an adapter
/// offers. Shared with the OpenXR path, which has to name the same features
/// when it opens a Vulkan device through the runtime.
pub(crate) fn desired_features(available: wgpu::Features) -> wgpu::Features {
    let mut features = available & wgpu::Features::POLYGON_MODE_LINE;
    // Compressed texture formats are uploaded natively whenever the adapter
    // supports them (KTX2 blocks, transcoded Basis Universal).
    features |= available
        & (wgpu::Features::TEXTURE_COMPRESSION_BC
            | wgpu::Features::TEXTURE_COMPRESSION_ETC2
            | wgpu::Features::TEXTURE_COMPRESSION_ASTC);
    // Frame timing is optional: ask for it only when both halves are there,
    // since an encoder timestamp needs the second one.
    if available.contains(timing::required_features()) {
        features |= timing::required_features();
    }
    features
}

/// Graphics memory in blocks that start small and grow with the scene. The
/// default hint reserves 256 MB at a time, so that an empty scene costs as much
/// as a full one, and on integrated graphics that is the machine's own memory.
fn memory_hints() -> wgpu::MemoryHints {
    const MB: u64 = 1024 * 1024;
    wgpu::MemoryHints::Manual {
        suballocated_device_memory_block_size: 16 * MB..128 * MB,
    }
}

/// Creates the wgpu instance with the platform default backends.
///
/// `WGPU_BACKEND` overrides the selection. On Windows the default is DX12
/// only: enumerating Vulkan there depends on the vendor loader entries and
/// crashes outright on machines with a stale registry, while DX12 is always
/// present.
fn create_instance() -> wgpu::Instance {
    let mut descriptor = wgpu::InstanceDescriptor::new_without_display_handle();
    descriptor.backends = match wgpu::Backends::from_env() {
        Some(backends) => backends,
        None if cfg!(target_os = "windows") => wgpu::Backends::DX12,
        None => wgpu::Backends::PRIMARY,
    };
    wgpu::Instance::new(descriptor)
}

fn clamp_samples(adapter: &wgpu::Adapter, requested: u32) -> u32 {
    // Two traps here, and both produced a validation panic rather than the
    // "silently clamped" the option documents.
    //
    // The first is that colour and depth are separate: an adapter can
    // multisample the HDR format at a count it refuses for the depth format.
    //
    // The second is that `get_texture_format_features` reports what the
    // *adapter* can do, including counts that need
    // TEXTURE_ADAPTER_SPECIFIC_FORMAT_FEATURES to actually use. This renderer
    // never asks for that feature, so anything beyond the WebGPU guarantee of
    // 4 is reported as available and then refused by the device.
    const GUARANTEED: u32 = 4;
    let colour = adapter.get_texture_format_features(HDR_FORMAT).flags;
    let depth = adapter.get_texture_format_features(DEPTH_FORMAT).flags;
    let mut samples = match requested {
        0 | 1 => 1,
        2 | 3 => 2,
        _ => GUARANTEED,
    };
    while samples > 1
        && !(colour.sample_count_supported(samples) && depth.sample_count_supported(samples))
    {
        samples /= 2;
    }
    samples
}

fn object_stride(device: &wgpu::Device) -> u32 {
    let alignment = device.limits().min_uniform_buffer_offset_alignment;
    let size = size_of::<ObjectUniform>() as u32;
    size.div_ceil(alignment) * alignment
}

fn create_object_bind_group(
    device: &wgpu::Device,
    layouts: &Layouts,
    buffer: &wgpu::Buffer,
) -> wgpu::BindGroup {
    device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("threenet.bind_group.object"),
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

#[allow(clippy::too_many_arguments)]
fn create_frame_bind_group(
    device: &wgpu::Device,
    layouts: &Layouts,
    frame: &wgpu::Buffer,
    lights: &wgpu::Buffer,
    environment: &wgpu::TextureView,
    sampler: &wgpu::Sampler,
    shadow_maps: &ShadowMaps,
    ao: &wgpu::TextureView,
    ao_sampler: &wgpu::Sampler,
    environment_cube: &wgpu::TextureView,
    scene_color: &wgpu::TextureView,
    reflection_probe_cube: &wgpu::TextureView,
    planar_reflection: &wgpu::TextureView,
) -> wgpu::BindGroup {
    device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("threenet.bind_group.frame"),
        layout: &layouts.frame,
        entries: &[
            wgpu::BindGroupEntry {
                binding: 0,
                resource: frame.as_entire_binding(),
            },
            wgpu::BindGroupEntry {
                binding: 1,
                resource: lights.as_entire_binding(),
            },
            wgpu::BindGroupEntry {
                binding: 2,
                resource: wgpu::BindingResource::TextureView(environment),
            },
            wgpu::BindGroupEntry {
                binding: 3,
                resource: wgpu::BindingResource::Sampler(sampler),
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
                resource: wgpu::BindingResource::TextureView(ao),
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
                resource: wgpu::BindingResource::TextureView(scene_color),
            },
            wgpu::BindGroupEntry {
                binding: 11,
                resource: wgpu::BindingResource::TextureView(reflection_probe_cube),
            },
            wgpu::BindGroupEntry {
                binding: 12,
                resource: wgpu::BindingResource::Sampler(shadow_maps.depth_sampler()),
            },
            wgpu::BindGroupEntry {
                binding: 13,
                resource: wgpu::BindingResource::TextureView(planar_reflection),
            },
        ],
    })
}

#[allow(clippy::too_many_arguments)]
fn create_targets(
    device: &wgpu::Device,
    render_width: u32,
    render_height: u32,
    output_width: u32,
    output_height: u32,
    samples: u32,
    output_format: wgpu::TextureFormat,
    offscreen: bool,
) -> Targets {
    let size = wgpu::Extent3d {
        width: render_width.max(1),
        height: render_height.max(1),
        depth_or_array_layers: 1,
    };
    let output_size = wgpu::Extent3d {
        width: output_width.max(1),
        height: output_height.max(1),
        depth_or_array_layers: 1,
    };
    let hdr_texture = device.create_texture(&wgpu::TextureDescriptor {
        label: Some("threenet.target.hdr"),
        size,
        mip_level_count: 1,
        sample_count: 1,
        dimension: wgpu::TextureDimension::D2,
        format: HDR_FORMAT,
        usage: wgpu::TextureUsages::RENDER_ATTACHMENT
            | wgpu::TextureUsages::TEXTURE_BINDING
            | wgpu::TextureUsages::COPY_SRC,
        view_formats: &[],
    });
    let hdr = hdr_texture.create_view(&wgpu::TextureViewDescriptor::default());

    let scene_color = device.create_texture(&wgpu::TextureDescriptor {
        label: Some("threenet.target.scene_color"),
        size,
        mip_level_count: 1,
        sample_count: 1,
        dimension: wgpu::TextureDimension::D2,
        format: HDR_FORMAT,
        usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
        view_formats: &[],
    });
    let scene_color_view = scene_color.create_view(&wgpu::TextureViewDescriptor::default());

    let depth = device
        .create_texture(&wgpu::TextureDescriptor {
            label: Some("threenet.target.depth"),
            size,
            mip_level_count: 1,
            sample_count: samples,
            dimension: wgpu::TextureDimension::D2,
            format: DEPTH_FORMAT,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT,
            view_formats: &[],
        })
        .create_view(&wgpu::TextureViewDescriptor::default());

    let msaa = (samples > 1).then(|| {
        device
            .create_texture(&wgpu::TextureDescriptor {
                label: Some("threenet.target.msaa"),
                size,
                mip_level_count: 1,
                sample_count: samples,
                dimension: wgpu::TextureDimension::D2,
                format: HDR_FORMAT,
                usage: wgpu::TextureUsages::RENDER_ATTACHMENT,
                view_formats: &[],
            })
            .create_view(&wgpu::TextureViewDescriptor::default())
    });

    let (offscreen_texture, offscreen_view) = if offscreen {
        let texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("threenet.target.offscreen"),
            size: output_size,
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: output_format,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT
                | wgpu::TextureUsages::TEXTURE_BINDING
                | wgpu::TextureUsages::COPY_SRC,
            view_formats: &[],
        });
        let view = texture.create_view(&wgpu::TextureViewDescriptor::default());
        (Some(texture), Some(view))
    } else {
        (None, None)
    };

    Targets {
        hdr,
        hdr_texture,
        scene_color,
        scene_color_view,
        depth,
        msaa,
        offscreen: offscreen_texture,
        offscreen_view,
    }
}

impl FrameUniform {
    fn zeroed() -> Self {
        bytemuck::Zeroable::zeroed()
    }
}

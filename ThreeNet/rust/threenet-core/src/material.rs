//! Material definitions. A single uber shader implements every shading model,
//! selected per draw call through a specialisation constant-like flag.

use crate::math::{Vec2, Vec3, Vec4};
use crate::scene::{ShaderId, TextureId};

/// Shading models available out of the box, mirroring the Three.js material set.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[repr(u32)]
pub enum ShadingModel {
    /// Unlit, base colour only (`MeshBasicMaterial`).
    Basic = 0,
    /// Lambert diffuse (`MeshLambertMaterial`).
    Lambert = 1,
    /// Blinn-Phong specular (`MeshPhongMaterial`).
    Phong = 2,
    /// Metallic-roughness physically based shading (`MeshStandardMaterial`).
    Pbr = 3,
    /// Diffuse quantised into bands (`MeshToonMaterial`). The band count is
    /// [Material::shininess], which no other toon parameter needs.
    Toon = 4,
    /// Unlit view depth over the camera range (`MeshDepthMaterial`).
    Depth = 5,
    /// Unlit world normal as colour (`MeshNormalMaterial`).
    Normal = 6,
}

impl ShadingModel {
    pub fn from_u32(value: u32) -> Self {
        match value {
            1 => ShadingModel::Lambert,
            2 => ShadingModel::Phong,
            3 => ShadingModel::Pbr,
            4 => ShadingModel::Toon,
            5 => ShadingModel::Depth,
            6 => ShadingModel::Normal,
            _ => ShadingModel::Basic,
        }
    }
}

/// How the fragment alpha is resolved.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[repr(u32)]
pub enum AlphaMode {
    Opaque = 0,
    /// Alpha tested against [`Material::alpha_cutoff`].
    Mask = 1,
    /// Sorted back to front and alpha blended.
    Blend = 2,
    /// Sorted back to front and added to what is already there. Fire, sparks
    /// and glows read as light rather than as paint, so they never darken the
    /// background and never need to be sorted among themselves.
    Additive = 3,
}

impl AlphaMode {
    pub fn from_u32(value: u32) -> Self {
        match value {
            1 => AlphaMode::Mask,
            2 => AlphaMode::Blend,
            3 => AlphaMode::Additive,
            _ => AlphaMode::Opaque,
        }
    }

    /// Whether this mode has to be drawn in the sorted transparent pass.
    #[inline]
    pub fn is_blended(self) -> bool {
        matches!(self, AlphaMode::Blend | AlphaMode::Additive)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
#[repr(u32)]
pub enum CullMode {
    None = 0,
    Back = 1,
    Front = 2,
}

impl CullMode {
    pub fn from_u32(value: u32) -> Self {
        match value {
            1 => CullMode::Back,
            2 => CullMode::Front,
            _ => CullMode::None,
        }
    }

    pub(crate) fn to_wgpu(self) -> Option<wgpu::Face> {
        match self {
            CullMode::None => None,
            CullMode::Back => Some(wgpu::Face::Back),
            CullMode::Front => Some(wgpu::Face::Front),
        }
    }
}

/// Optional texture slots. `None` falls back to a 1x1 default texture so the
/// bind group layout stays identical for every material.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct MaterialTextures {
    pub base_color: Option<TextureId>,
    pub normal: Option<TextureId>,
    /// Green channel = roughness, blue channel = metallic (glTF convention).
    pub metallic_roughness: Option<TextureId>,
    pub emissive: Option<TextureId>,
    pub occlusion: Option<TextureId>,
    /// A slot the built-in shading never reads, for custom shaders to sample
    /// however they like: a wave height field, a flow map, a gradient ramp.
    pub custom: Option<TextureId>,
    /// Grayscale height / displacement map (0 = valley, 1 = peak). Drives
    /// vertex displacement (`displacement_scale`) and parallax occlusion
    /// mapping (`parallax_scale`).
    pub height: Option<TextureId>,
    /// Pre-baked direct + indirect lighting irradiance texture. Added to
    /// diffuse lighting scaled by `lightmap_intensity`.
    pub lightmap: Option<TextureId>,
}

#[derive(Debug, Clone, PartialEq)]
pub struct Material {
    pub name: String,
    pub shading: ShadingModel,
    pub alpha_mode: AlphaMode,
    pub cull_mode: CullMode,
    /// Linear RGBA base colour (albedo / diffuse).
    pub base_color: Vec4,
    pub emissive: Vec3,
    pub emissive_intensity: f32,
    pub metallic: f32,
    pub roughness: f32,
    /// Blinn-Phong specular colour and exponent, ignored by the PBR model.
    pub specular: Vec3,
    pub shininess: f32,
    pub reflectance: f32,
    /// A thin glossy layer over the whole surface - car paint, lacquer, a
    /// varnished floor. 0 is off. Forward path only: the G-buffer has no room.
    pub clearcoat: f32,
    pub clearcoat_roughness: f32,
    /// Retroreflective rim for cloth - velvet, satin, brushed wool. Black is
    /// off. Forward path only, for the same reason.
    pub sheen: Vec3,
    pub sheen_roughness: f32,
    /// How much light passes through rather than reflecting off: glass, water,
    /// a gemstone. 0 is opaque. Forward path only - a transmissive surface has
    /// to sample what the opaque pass left, which the deferred lighting pass
    /// has already consumed.
    pub transmission: f32,
    /// Index of refraction, which decides how far the view bends: 1.0 is air,
    /// 1.33 water, 1.5 window glass, 2.4 diamond.
    pub ior: f32,
    /// How thick the glass is, in metres. Thicker glass bends further and
    /// absorbs more.
    pub thickness: f32,
    /// A thin film over the surface, thin enough that the light bouncing off
    /// its top interferes with the light bouncing off the base underneath: a
    /// soap bubble, an oil slick, anodised metal, the inside of a shell. The
    /// hue swings with the viewing angle rather than being a colour the
    /// material has. 0 is off. Forward path only, like the other extended
    /// lobes.
    pub iridescence: f32,
    /// Index of refraction of the film itself. 1.3 is a soap bubble, and the
    /// further it sits from the surrounding air the stronger the colours.
    pub iridescence_ior: f32,
    /// How thick the film is, in nanometres - a few hundred, since that is the
    /// scale visible light works at. This is what the hue is a function of:
    /// 100nm is a pale gold, 400nm cycles through a full set of bands.
    pub iridescence_thickness: f32,
    /// Stretches the highlight along the surface grain: brushed metal, hair, a
    /// vinyl record. 0 is off, 1 stretches along the tangent, -1 across it.
    /// Forward path only, like the other extended lobes.
    pub anisotropy: f32,
    /// Turns the grain within the tangent plane, in radians.
    pub anisotropy_rotation: f32,
    /// Depth scale for parallax occlusion mapping driven by `textures.height`.
    /// 0 disables parallax mapping (tricks the eye without altering geometry).
    pub parallax_scale: f32,
    /// Layer count for parallax occlusion mapping (4-64).
    pub parallax_steps: u32,
    /// Vertex displacement amplitude along the vertex normal driven by
    /// `textures.height` (alters geometry silhouette). 0 disables displacement.
    pub displacement_scale: f32,
    /// Midpoint height value that maps to zero displacement (e.g. 0.5).
    pub displacement_bias: f32,
    /// Thin-surface backlit light transmission (leaves, curtains, paper), 0..1.
    /// Distinct from alpha transparency: objects behind are not clearly visible.
    pub translucency: f32,
    /// Tint applied to light transmitted through a translucent surface.
    pub translucency_color: Vec3,
    /// Subsurface scattering strength (skin, wax, marble), 0..1. Forward path only.
    pub subsurface: f32,
    /// Chromatic scatter colour bleeding across shadow terminators (e.g. warm red for skin).
    pub subsurface_color: Vec3,
    /// Wrap width / scattering softness for subsurface scattering (0.1..1.5).
    pub subsurface_radius: f32,
    /// Multiplier applied to `textures.lightmap` irradiance.
    pub lightmap_intensity: f32,
    pub normal_scale: f32,
    pub occlusion_strength: f32,
    pub alpha_cutoff: f32,
    pub uv_scale: Vec2,
    pub uv_offset: Vec2,
    pub depth_write: bool,
    pub depth_test: bool,
    pub wireframe: bool,
    /// Rendering order override for transparent objects (higher renders later).
    pub render_order: i32,
    pub textures: MaterialTextures,
    /// Custom shader hooks (`None` = built-in shading).
    pub shader: Option<ShaderId>,
    /// Sixteen free parameters readable by custom shaders as `custom0`..`custom3`.
    pub custom: [f32; 16],
    pub(crate) version: u32,
}

impl Default for Material {
    fn default() -> Self {
        Self {
            name: String::new(),
            shading: ShadingModel::Pbr,
            alpha_mode: AlphaMode::Opaque,
            cull_mode: CullMode::Back,
            base_color: Vec4::ONE,
            emissive: Vec3::ZERO,
            emissive_intensity: 1.0,
            metallic: 0.0,
            roughness: 0.5,
            specular: Vec3::splat(0.04),
            shininess: 32.0,
            reflectance: 0.5,
            clearcoat: 0.0,
            clearcoat_roughness: 0.1,
            sheen: Vec3::ZERO,
            sheen_roughness: 0.3,
            transmission: 0.0,
            ior: 1.5,
            thickness: 0.0,
            iridescence: 0.0,
            iridescence_ior: 1.3,
            iridescence_thickness: 400.0,
            anisotropy: 0.0,
            anisotropy_rotation: 0.0,
            parallax_scale: 0.0,
            parallax_steps: 16,
            displacement_scale: 0.0,
            displacement_bias: 0.0,
            translucency: 0.0,
            translucency_color: Vec3::ONE,
            subsurface: 0.0,
            subsurface_color: Vec3::new(1.0, 0.35, 0.2),
            subsurface_radius: 0.5,
            lightmap_intensity: 1.0,
            normal_scale: 1.0,
            occlusion_strength: 1.0,
            alpha_cutoff: 0.5,
            uv_scale: Vec2::ONE,
            uv_offset: Vec2::ZERO,
            depth_write: true,
            depth_test: true,
            wireframe: false,
            render_order: 0,
            textures: MaterialTextures::default(),
            shader: None,
            custom: [0.0; 16],
            version: crate::next_resource_version(),
        }
    }
}

impl Material {
    pub fn basic(color: Vec4) -> Self {
        Self {
            shading: ShadingModel::Basic,
            base_color: color,
            ..Default::default()
        }
    }

    pub fn pbr(color: Vec4, metallic: f32, roughness: f32) -> Self {
        Self {
            shading: ShadingModel::Pbr,
            base_color: color,
            metallic,
            roughness,
            ..Default::default()
        }
    }

    #[inline]
    pub fn is_transparent(&self) -> bool {
        self.alpha_mode.is_blended() || self.base_color.w < 1.0
    }

    /// Marks the material dirty so its GPU uniform and bind group are rebuilt.
    #[inline]
    pub fn touch(&mut self) {
        self.version = crate::next_resource_version();
    }

    #[inline]
    pub fn version(&self) -> u32 {
        self.version
    }
}

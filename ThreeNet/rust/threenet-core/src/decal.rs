//! Projected decals: stickers, bullet holes, stains and road markings projected
//! onto any underlying opaque geometry through an oriented box volume.

use crate::math::{Vec3, Vec4};
use crate::scene::TextureId;

/// A screen-space projected decal attached to a scene [`crate::scene::Node`].
///
/// The decal projects along the node's local Z axis across an oriented box of
/// dimensions [`Decal::size`] (also affected by the node's transform scale).
/// Any opaque surface intersecting that box receives the decal's colour, normal
/// and roughness, blended with full PBR lighting and shadows.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Decal {
    /// Linear RGBA tint; alpha multiplies both the texture alpha and [`Decal::opacity`].
    pub base_color: Vec4,
    /// Optional albedo / mask texture.
    pub base_color_texture: Option<TextureId>,
    /// Optional tangent-space normal map blended onto the receiving surface normal.
    pub normal_texture: Option<TextureId>,
    /// Linear emissive radiance added by the decal.
    pub emissive: Vec3,
    /// Overall blend opacity (`0..1`).
    pub opacity: f32,
    /// Surface roughness of the decal (`0.04..1.0`).
    pub roughness: f32,
    /// Metallic factor of the decal (`0..1`).
    pub metallic: f32,
    /// Cosine threshold of the angle between surface normal and decal projection
    /// axis below which the decal fades out (`0..0.95`), avoiding stretching on
    /// perpendicular faces.
    pub fade_angle: f32,
    /// Blend weight of [`Decal::normal_texture`] (`0..1`).
    pub normal_strength: f32,
    /// Local-space projection box extents `(width, height, depth)`.
    pub size: Vec3,
    pub enabled: bool,
}

impl Default for Decal {
    fn default() -> Self {
        Self {
            base_color: Vec4::ONE,
            base_color_texture: None,
            normal_texture: None,
            emissive: Vec3::ZERO,
            opacity: 1.0,
            roughness: 0.5,
            metallic: 0.0,
            fade_angle: 0.25,
            normal_strength: 1.0,
            size: Vec3::ONE,
            enabled: true,
        }
    }
}

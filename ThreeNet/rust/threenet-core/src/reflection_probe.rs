//! Local reflection probes with optional parallax box projection.
//!
//! A reflection probe captures a cube map of its surroundings and provides
//! cheap local reflections inside a bounded volume, both directly in the PBR
//! shader and as a fallback when screen space reflections (SSR) miss or exit
//! the viewport.

use crate::math::Vec3;
use crate::scene::TextureId;

/// A local reflection probe attached to a scene [`crate::scene::Node`].
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct ReflectionProbe {
    /// Cube map texture storing the captured environment.
    pub texture: Option<TextureId>,
    /// Half-extents of the probe's influence and box-projection volume, in
    /// world units (also scaled by the node transform scale).
    pub box_extents: Vec3,
    /// Reflection brightness multiplier.
    pub intensity: f32,
    /// Soft falloff band at the boundary of the box volume, in world units.
    pub blend_distance: f32,
    /// Enables parallax correction against the probe's box bounds so indoor
    /// walls and floors reflect at their true spatial positions.
    pub box_projection: bool,
    pub enabled: bool,
}

impl Default for ReflectionProbe {
    fn default() -> Self {
        Self {
            texture: None,
            box_extents: Vec3::splat(10.0),
            intensity: 1.0,
            blend_distance: 1.0,
            box_projection: true,
            enabled: true,
        }
    }
}

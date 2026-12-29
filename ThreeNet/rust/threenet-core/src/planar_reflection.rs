//! Planar reflection component: attaches a mirror / calm-water reflection plane
//! to a scene node. Unlike screen-space reflections (SSR), planar reflections
//! re-render the scene from a mirrored camera view so off-screen objects and
//! geometry above/behind the main frustum reflect accurately.

use crate::math::{Mat4, Vec3, Vec4};

/// A planar reflection surface attached to a scene [`Node`](crate::scene::Node).
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct PlanarReflection {
    /// Plane normal in the node's local space (default `+Y` for horizontal
    /// water/floors; use `+Z` for built-in `PlaneGeometry`/`CircleGeometry`).
    pub normal: Vec3,
    /// Reflection render target resolution relative to the main render size (0.25..1.0).
    pub resolution_scale: f32,
    /// Reflection brightness multiplier (0..2).
    pub intensity: f32,
    /// UV distortion driven by surface normal ripples (0 = flat mirror, 0.02..0.06 = calm water).
    pub distortion: f32,
    /// Small offset along the plane normal applied to the clip plane to prevent shoreline seams.
    pub clip_bias: f32,
    /// Surface roughness above which planar reflections smoothly fade out.
    pub max_roughness: f32,
    /// Maximum world-space distance from the plane that receives the planar reflection.
    pub plane_tolerance: f32,
    pub enabled: bool,
}

impl Default for PlanarReflection {
    fn default() -> Self {
        Self {
            normal: Vec3::Y,
            resolution_scale: 0.5,
            intensity: 1.0,
            distortion: 0.02,
            clip_bias: 0.02,
            max_roughness: 0.45,
            plane_tolerance: 0.35,
            enabled: true,
        }
    }
}

/// Builds the exact Householder reflection matrix across the plane passing
/// through `plane_point` with unit normal `plane_normal`.
///
/// The matrix is an involution (`M * M == I`) with determinant `-1`. Points on
/// the plane are fixed (`M * p == p`), and points on the front side mirror to
/// the opposite side at equal distance.
pub fn reflection_matrix(plane_point: Vec3, plane_normal: Vec3) -> Mat4 {
    let n = plane_normal.normalize_or(Vec3::Y);
    let d = -n.dot(plane_point);
    Mat4::from_cols(
        Vec4::new(1.0 - 2.0 * n.x * n.x, -2.0 * n.x * n.y, -2.0 * n.x * n.z, 0.0),
        Vec4::new(-2.0 * n.y * n.x, 1.0 - 2.0 * n.y * n.y, -2.0 * n.y * n.z, 0.0),
        Vec4::new(-2.0 * n.z * n.x, -2.0 * n.z * n.y, 1.0 - 2.0 * n.z * n.z, 0.0),
        Vec4::new(-2.0 * d * n.x, -2.0 * d * n.y, -2.0 * d * n.z, 1.0),
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn reflection_matrix_mirrors_across_horizontal_and_tilted_planes() {
        let point = Vec3::new(1.0, 3.5, -2.0);
        let normal = Vec3::Y;
        let m = reflection_matrix(point, normal);

        // Points on the plane remain fixed.
        let on_plane = Vec3::new(-4.0, 3.5, 9.0);
        assert!((m.transform_point3(on_plane) - on_plane).length() < 1e-5);

        // Points above the plane mirror below at equal distance.
        let above = Vec3::new(2.0, 6.0, 1.0);
        let mirrored = m.transform_point3(above);
        assert!((mirrored - Vec3::new(2.0, 1.0, 1.0)).length() < 1e-5);

        // Reflection applied twice is the identity.
        let round_trip = (m * m).transform_point3(above);
        assert!((round_trip - above).length() < 1e-5);

        // Arbitrary oblique mirror plane.
        let oblique_n = Vec3::new(0.6, 0.8, 0.0).normalize();
        let oblique_p = Vec3::new(2.0, 1.0, 0.0);
        let om = reflection_matrix(oblique_p, oblique_n);
        let probe = oblique_p + oblique_n * 3.0;
        let expected = oblique_p - oblique_n * 3.0;
        assert!((om.transform_point3(probe) - expected).length() < 1e-4);
        assert!(((om * om).transform_point3(probe) - probe).length() < 1e-4);
    }
}

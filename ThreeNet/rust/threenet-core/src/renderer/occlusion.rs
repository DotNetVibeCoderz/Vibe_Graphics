//! Conservative hierarchical-Z (Hi-Z) software occlusion culling.
//!
//! Rasterises the largest front-to-back opaque occluders into a compact
//! `128x64` depth buffer using inner-conservative coverage (a coarse pixel is
//! marked occluded only when all four of its corners lie inside a triangle, and
//! stores the maximum Z across the pixel), then builds a max-Z mip pyramid.
//! Any subsequent mesh whose projected AABB minimum Z lies strictly behind the
//! pyramid's maximum Z over its screen footprint is guaranteed hidden and
//! skipped before draw submission.

use crate::geometry::{Geometry, Topology};
use crate::math::{Aabb, Mat4, Vec3, Vec4};

const WIDTH: usize = 128;
const HEIGHT: usize = 64;
const MAX_OCCLUDERS: usize = 32;
const MAX_OCCLUDER_TRIANGLES: usize = 2048;

#[derive(Debug, Clone)]
pub struct OcclusionCuller {
    /// Level 0 (`128x64`) down to `4x2`, each texel holding the conservative
    /// *maximum* (farthest) occluder depth across its footprint. `1.0` = open.
    mips: Vec<(usize, usize, Vec<f32>)>,
    has_occluders: bool,
}

impl Default for OcclusionCuller {
    fn default() -> Self {
        Self::new()
    }
}

impl OcclusionCuller {
    pub fn new() -> Self {
        let mut mips = Vec::new();
        let mut w = WIDTH;
        let mut h = HEIGHT;
        while w >= 4 && h >= 2 {
            mips.push((w, h, vec![1.0; w * h]));
            w /= 2;
            h /= 2;
        }
        Self {
            mips,
            has_occluders: false,
        }
    }

    pub fn clear(&mut self) {
        self.mips[0].2.fill(1.0);
        self.has_occluders = false;
    }

    #[inline]
    pub fn has_occluders(&self) -> bool {
        self.has_occluders
    }

    /// Rasterises an opaque mesh into level 0 using inner-conservative triangle
    /// coverage so no coarse pixel can ever claim more coverage than the real
    /// GPU depth buffer.
    pub fn rasterize_occluder(
        &mut self,
        geometry: &Geometry,
        world: &Mat4,
        view_projection: &Mat4,
    ) {
        if geometry.topology != Topology::TriangleList || geometry.vertices.is_empty() {
            return;
        }
        let index_count = if geometry.indices.is_empty() {
            geometry.vertices.len()
        } else {
            geometry.indices.len()
        };
        let tri_count = index_count / 3;
        if tri_count == 0 || tri_count > MAX_OCCLUDER_TRIANGLES {
            return;
        }

        let mvp = *view_projection * *world;
        let fw = WIDTH as f32;
        let fh = HEIGHT as f32;
        let depth_buf = &mut self.mips[0].2;

        for t in 0..tri_count {
            let (i0, i1, i2) = if geometry.indices.is_empty() {
                (t * 3, t * 3 + 1, t * 3 + 2)
            } else {
                (
                    geometry.indices[t * 3] as usize,
                    geometry.indices[t * 3 + 1] as usize,
                    geometry.indices[t * 3 + 2] as usize,
                )
            };
            if i0 >= geometry.vertices.len()
                || i1 >= geometry.vertices.len()
                || i2 >= geometry.vertices.len()
            {
                continue;
            }
            let c0 = mvp * Vec4::from((Vec3::from_array(geometry.vertices[i0].position), 1.0));
            let c1 = mvp * Vec4::from((Vec3::from_array(geometry.vertices[i1].position), 1.0));
            let c2 = mvp * Vec4::from((Vec3::from_array(geometry.vertices[i2].position), 1.0));
            // Skip triangles intersecting the near plane to stay strictly conservative.
            if c0.w <= 0.01 || c1.w <= 0.01 || c2.w <= 0.01 {
                continue;
            }
            let ndc0 = c0.truncate() / c0.w;
            let ndc1 = c1.truncate() / c1.w;
            let ndc2 = c2.truncate() / c2.w;

            let s0 = Vec3::new((ndc0.x * 0.5 + 0.5) * fw, (0.5 - ndc0.y * 0.5) * fh, ndc0.z);
            let s1 = Vec3::new((ndc1.x * 0.5 + 0.5) * fw, (0.5 - ndc1.y * 0.5) * fh, ndc1.z);
            let s2 = Vec3::new((ndc2.x * 0.5 + 0.5) * fw, (0.5 - ndc2.y * 0.5) * fh, ndc2.z);

            let area = edge_2d(s0, s1, s2);
            if area.abs() < 1.0 {
                continue;
            }
            // Normalise winding so inside is >= 0 for all three edges.
            let (p0, p1, p2, area) = if area < 0.0 {
                (s0, s2, s1, -area)
            } else {
                (s0, s1, s2, area)
            };
            let inv_area = 1.0 / area;

            let min_x = p0.x.min(p1.x).min(p2.x).floor().max(0.0) as usize;
            let max_x = p0.x.max(p1.x).max(p2.x).ceil().min(fw) as usize;
            let min_y = p0.y.min(p1.y).min(p2.y).floor().max(0.0) as usize;
            let max_y = p0.y.max(p1.y).max(p2.y).ceil().min(fh) as usize;
            if min_x >= max_x || min_y >= max_y {
                continue;
            }

            for y in min_y..max_y.min(HEIGHT) {
                for x in min_x..max_x.min(WIDTH) {
                    // Inner-conservative test: all 4 pixel corners must lie inside the triangle.
                    let mut z_max = 0.0f32;
                    let mut all_inside = true;
                    for (ox, oy) in [(0.0f32, 0.0f32), (1.0, 0.0), (0.0, 1.0), (1.0, 1.0)] {
                        let px = x as f32 + ox;
                        let py = y as f32 + oy;
                        let w0 = edge_pt(p1, p2, px, py);
                        let w1 = edge_pt(p2, p0, px, py);
                        let w2 = edge_pt(p0, p1, px, py);
                        if w0 < 0.0 || w1 < 0.0 || w2 < 0.0 {
                            all_inside = false;
                            break;
                        }
                        let z = (w0 * p0.z + w1 * p1.z + w2 * p2.z) * inv_area;
                        z_max = z_max.max(z);
                    }
                    if all_inside && z_max < 1.0 && z_max > 0.0 {
                        let idx = y * WIDTH + x;
                        if z_max < depth_buf[idx] {
                            depth_buf[idx] = z_max;
                            self.has_occluders = true;
                        }
                    }
                }
            }
        }
    }

    /// Builds the hierarchical max-Z pyramid from level 0.
    pub fn build_pyramid(&mut self) {
        if !self.has_occluders {
            return;
        }
        for level in 1..self.mips.len() {
            let (pw, _ph, prev) = &self.mips[level - 1];
            let pw = *pw;
            let prev_copy = prev.clone();
            let (w, h, cur) = &mut self.mips[level];
            for y in 0..*h {
                for x in 0..*w {
                    let sx = x * 2;
                    let sy = y * 2;
                    let d00 = prev_copy[sy * pw + sx];
                    let d10 = prev_copy[sy * pw + sx + 1];
                    let d01 = prev_copy[(sy + 1) * pw + sx];
                    let d11 = prev_copy[(sy + 1) * pw + sx + 1];
                    cur[y * *w + x] = d00.max(d10).max(d01).max(d11);
                }
            }
        }
    }

    /// Maximum number of large occluder meshes rasterised per frame.
    pub const fn max_occluders() -> usize {
        MAX_OCCLUDERS
    }

    /// Returns true if the world-space `bounds` is guaranteed 100% occluded by
    /// the current Hi-Z pyramid.
    pub fn is_occluded(&self, bounds: &Aabb, view_projection: &Mat4) -> bool {
        if !self.has_occluders || bounds.is_empty() {
            return false;
        }
        let corners = [
            Vec3::new(bounds.min.x, bounds.min.y, bounds.min.z),
            Vec3::new(bounds.max.x, bounds.min.y, bounds.min.z),
            Vec3::new(bounds.min.x, bounds.max.y, bounds.min.z),
            Vec3::new(bounds.max.x, bounds.max.y, bounds.min.z),
            Vec3::new(bounds.min.x, bounds.min.y, bounds.max.z),
            Vec3::new(bounds.max.x, bounds.min.y, bounds.max.z),
            Vec3::new(bounds.min.x, bounds.max.y, bounds.max.z),
            Vec3::new(bounds.max.x, bounds.max.y, bounds.max.z),
        ];

        let mut min_x = f32::INFINITY;
        let mut max_x = f32::NEG_INFINITY;
        let mut min_y = f32::INFINITY;
        let mut max_y = f32::NEG_INFINITY;
        let mut min_z = f32::INFINITY;

        for corner in corners {
            let clip = *view_projection * Vec4::from((corner, 1.0));
            // Any corner behind or on the near plane is never culled.
            if clip.w <= 0.05 {
                return false;
            }
            let ndc = clip.truncate() / clip.w;
            let sx = ndc.x * 0.5 + 0.5;
            let sy = 0.5 - ndc.y * 0.5;
            min_x = min_x.min(sx);
            max_x = max_x.max(sx);
            min_y = min_y.min(sy);
            max_y = max_y.max(sy);
            min_z = min_z.min(ndc.z);
        }

        if min_z <= 0.0 {
            return false;
        }

        let x0 = (min_x.clamp(0.0, 1.0) * WIDTH as f32).floor() as usize;
        let x1 = ((max_x.clamp(0.0, 1.0) * WIDTH as f32).ceil() as usize).min(WIDTH);
        let y0 = (min_y.clamp(0.0, 1.0) * HEIGHT as f32).floor() as usize;
        let y1 = ((max_y.clamp(0.0, 1.0) * HEIGHT as f32).ceil() as usize).min(HEIGHT);
        if x0 >= x1 || y0 >= y1 {
            return false;
        }

        let span = (x1 - x0).max(y1 - y0);
        let level = (usize::BITS - span.leading_zeros())
            .saturating_sub(2)
            .min((self.mips.len() - 1) as u32) as usize;
        let (mw, mh, mip) = &self.mips[level];
        let mx0 = (x0 >> level).min(*mw - 1);
        let mx1 = ((x1 - 1) >> level).min(*mw - 1);
        let my0 = (y0 >> level).min(*mh - 1);
        let my1 = ((y1 - 1) >> level).min(*mh - 1);

        let mut hiz_max = 0.0f32;
        for y in my0..=my1 {
            for x in mx0..=mx1 {
                hiz_max = hiz_max.max(mip[y * *mw + x]);
            }
        }
        // Conservative depth epsilon avoids precision issues on coplanar faces.
        min_z > hiz_max + 1e-4
    }
}

#[inline]
fn edge_2d(a: Vec3, b: Vec3, c: Vec3) -> f32 {
    (c.x - a.x) * (b.y - a.y) - (c.y - a.y) * (b.x - a.x)
}

#[inline]
fn edge_pt(a: Vec3, b: Vec3, px: f32, py: f32) -> f32 {
    (px - a.x) * (b.y - a.y) - (py - a.y) * (b.x - a.x)
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::camera::Camera;
    use crate::geometry::primitives;

    #[test]
    fn wall_occludes_box_behind_it_but_not_box_in_front() {
        let mut culler = OcclusionCuller::new();
        let cam = Camera::perspective(std::f32::consts::FRAC_PI_3, 0.1, 100.0);
        let view = glam::camera::rh::view::look_at_mat4(
            Vec3::new(0.0, 0.0, 5.0),
            Vec3::ZERO,
            Vec3::Y,
        );
        let vp = cam.projection_matrix(16.0 / 9.0) * view;

        let wall = primitives::cuboid(8.0, 8.0, 0.2, 1);
        culler.clear();
        culler.rasterize_occluder(&wall, &Mat4::IDENTITY, &vp);
        culler.build_pyramid();

        let behind = Aabb {
            min: Vec3::new(-0.5, -0.5, -4.0),
            max: Vec3::new(0.5, 0.5, -3.0),
        };
        let in_front = Aabb {
            min: Vec3::new(-0.5, -0.5, 1.5),
            max: Vec3::new(0.5, 0.5, 2.5),
        };

        assert!(culler.is_occluded(&behind, &vp), "box behind large wall should be occluded");
        assert!(!culler.is_occluded(&in_front, &vp), "box in front of wall must not be occluded");
    }
}

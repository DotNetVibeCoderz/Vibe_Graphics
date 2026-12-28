//! Flat Bounding Volume Hierarchy (BVH) shared by the CPU lightmap baker and
//! the GPU compute ray tracer.
//!
//! Every struct is explicitly 16-byte aligned and `bytemuck::Pod` so the built
//! tree uploads straight into wgpu storage buffers without repacking.

use bytemuck::{Pod, Zeroable};

use crate::geometry::Topology;
use crate::math::{Mat3, Mat4, Vec3};
use crate::scene::Scene;

/// One world-space triangle with vertex normals and material index.
/// Layout matches `struct RtTriangle` in `shaders/raytrace.wgsl` (96 bytes).
#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct RtTriangle {
    /// `xyz` = vertex 0 world position, `w` = material index as f32.
    pub v0: [f32; 4],
    /// `xyz` = edge `v1 - v0`, `w` = unused.
    pub e1: [f32; 4],
    /// `xyz` = edge `v2 - v0`, `w` = unused.
    pub e2: [f32; 4],
    /// `xyz` = vertex 0 world normal, `w` = unused.
    pub n0: [f32; 4],
    /// `xyz` = vertex 1 world normal, `w` = unused.
    pub n1: [f32; 4],
    /// `xyz` = vertex 2 world normal, `w` = unused.
    pub n2: [f32; 4],
}

/// Flattened material parameters for ray tracing (48 bytes).
#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct RtMaterial {
    /// `rgb` = linear base colour, `w` = metallic.
    pub albedo_metallic: [f32; 4],
    /// `rgb` = emissive * intensity, `w` = roughness.
    pub emissive_roughness: [f32; 4],
    /// `x` = ior, `y` = transmission, `z` = translucency, `w` = alpha.
    pub extra: [f32; 4],
}

/// Flat binary BVH node (32 bytes).
/// If `count > 0`, this is a leaf covering `triangles[left_or_first .. left_or_first + count]`.
/// If `count == 0`, this is an internal node with children `left_or_first` and `left_or_first + 1`.
#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct BvhNode {
    pub min: [f32; 3],
    pub left_or_first: u32,
    pub max: [f32; 3],
    pub count: u32,
}

/// Closest ray hit against a [`SceneBvh`].
#[derive(Debug, Clone, Copy)]
pub struct BvhHit {
    pub t: f32,
    pub u: f32,
    pub v: f32,
    pub triangle: usize,
    pub position: Vec3,
    pub normal: Vec3,
    pub material: usize,
}

/// Flat world-space BVH of all visible opaque triangle meshes in a [`Scene`].
#[derive(Debug, Clone, Default)]
pub struct SceneBvh {
    pub nodes: Vec<BvhNode>,
    pub triangles: Vec<RtTriangle>,
    pub materials: Vec<RtMaterial>,
}

impl SceneBvh {
    /// Builds a world-space BVH over all visible triangle meshes in `scene`
    /// with a default safety budget of 500,000 triangles.
    pub fn from_scene(scene: &mut Scene) -> Self {
        Self::from_scene_with_budget(scene, 500_000)
    }

    /// Builds a world-space BVH over all visible triangle meshes in `scene`,
    /// preferring coarsest LOD geometries and deterministically subsampling
    /// very dense meshes so total triangles never exceed `max_triangles`.
    pub fn from_scene_with_budget(scene: &mut Scene, max_triangles: usize) -> Self {
        scene.update_world_transforms();
        let max_triangles = max_triangles.max(1);

        struct Entry {
            geometry: u32,
            material: u32,
            transforms: Vec<Mat4>,
            tri_count: usize,
        }

        let mut entries = Vec::new();
        let mut total_tris: usize = 0;

        for (node_id, node) in scene.nodes() {
            let Some(binding) = node.mesh else { continue };
            if !scene.is_visible_in_hierarchy(node_id) {
                continue;
            }
            // Prefer the coarsest non-empty LOD mesh when available so foliage
            // and distant props keep BVH build and GPU storage fast.
            let geo_id = node
                .lod
                .iter()
                .rev()
                .find_map(|&(id, _)| (id != 0).then_some(id))
                .unwrap_or(binding.geometry);
            let Some(geometry) = scene.geometry(geo_id) else {
                continue;
            };
            if geometry.topology != Topology::TriangleList || geometry.vertices.is_empty() {
                continue;
            }
            if scene.material(binding.material).is_none() {
                continue;
            }

            let base_world = node.world_matrix();
            let transforms: Vec<Mat4> = if node.instances.is_empty() {
                vec![base_world]
            } else {
                node.instances.iter().map(|m| base_world * *m).collect()
            };
            let index_count = if geometry.indices.is_empty() {
                geometry.vertices.len()
            } else {
                geometry.indices.len()
            };
            let tri_count = index_count / 3;
            if tri_count == 0 {
                continue;
            }
            total_tris = total_tris.saturating_add(tri_count.saturating_mul(transforms.len()));
            entries.push(Entry {
                geometry: geo_id,
                material: binding.material,
                transforms,
                tri_count,
            });
        }

        let global_stride = if total_tris > max_triangles {
            total_tris.div_ceil(max_triangles)
        } else {
            1
        };

        let mut triangles = Vec::with_capacity(total_tris.min(max_triangles));
        let mut materials = Vec::new();
        let mut material_map = std::collections::HashMap::<u32, usize>::new();

        'outer: for entry in entries {
            let Some(geometry) = scene.geometry(entry.geometry) else {
                continue;
            };
            let Some(material) = scene.material(entry.material) else {
                continue;
            };

            let mat_index = *material_map.entry(entry.material).or_insert_with(|| {
                let idx = materials.len();
                materials.push(RtMaterial {
                    albedo_metallic: [
                        material.base_color.x,
                        material.base_color.y,
                        material.base_color.z,
                        material.metallic.clamp(0.0, 1.0),
                    ],
                    emissive_roughness: [
                        material.emissive.x * material.emissive_intensity,
                        material.emissive.y * material.emissive_intensity,
                        material.emissive.z * material.emissive_intensity,
                        material.roughness.clamp(0.02, 1.0),
                    ],
                    extra: [
                        material.ior,
                        material.transmission,
                        material.translucency,
                        material.base_color.w,
                    ],
                });
                idx
            });

            // Keep small architectural meshes exact; subsample dense organic/terrain meshes.
            let stride = if entry.tri_count * entry.transforms.len() <= 64 {
                1
            } else {
                global_stride
            };

            for world in entry.transforms {
                let normal_mat = Mat3::from_mat4(world).inverse().transpose();
                let mut t = 0;
                while t < entry.tri_count {
                    if triangles.len() >= max_triangles {
                        break 'outer;
                    }
                    let (i0, i1, i2) = if geometry.indices.is_empty() {
                        (t * 3, t * 3 + 1, t * 3 + 2)
                    } else {
                        (
                            geometry.indices[t * 3] as usize,
                            geometry.indices[t * 3 + 1] as usize,
                            geometry.indices[t * 3 + 2] as usize,
                        )
                    };
                    t += stride;
                    if i0 >= geometry.vertices.len()
                        || i1 >= geometry.vertices.len()
                        || i2 >= geometry.vertices.len()
                    {
                        continue;
                    }
                    let v0 = world.transform_point3(Vec3::from_array(geometry.vertices[i0].position));
                    let v1 = world.transform_point3(Vec3::from_array(geometry.vertices[i1].position));
                    let v2 = world.transform_point3(Vec3::from_array(geometry.vertices[i2].position));
                    let e1 = v1 - v0;
                    let e2 = v2 - v0;
                    let face_n = e1.cross(e2);
                    if face_n.length_squared() <= 1e-14 {
                        continue;
                    }
                    let fallback = face_n.normalize();
                    let n0 = normal_mat
                        .mul_vec3(Vec3::from_array(geometry.vertices[i0].normal))
                        .normalize_or(fallback);
                    let n1 = normal_mat
                        .mul_vec3(Vec3::from_array(geometry.vertices[i1].normal))
                        .normalize_or(fallback);
                    let n2 = normal_mat
                        .mul_vec3(Vec3::from_array(geometry.vertices[i2].normal))
                        .normalize_or(fallback);

                    triangles.push(RtTriangle {
                        v0: [v0.x, v0.y, v0.z, mat_index as f32],
                        e1: [e1.x, e1.y, e1.z, 0.0],
                        e2: [e2.x, e2.y, e2.z, 0.0],
                        n0: [n0.x, n0.y, n0.z, 0.0],
                        n1: [n1.x, n1.y, n1.z, 0.0],
                        n2: [n2.x, n2.y, n2.z, 0.0],
                    });
                }
            }
        }

        if triangles.is_empty() {
            return Self::default();
        }

        let mut bvh = Self {
            nodes: Vec::with_capacity(triangles.len() * 2),
            triangles,
            materials,
        };
        bvh.build();
        bvh
    }

    fn build(&mut self) {
        let count = self.triangles.len();
        let mut centroids: Vec<Vec3> = self
            .triangles
            .iter()
            .map(|t| {
                let v0 = Vec3::new(t.v0[0], t.v0[1], t.v0[2]);
                let e1 = Vec3::new(t.e1[0], t.e1[1], t.e1[2]);
                let e2 = Vec3::new(t.e2[0], t.e2[1], t.e2[2]);
                v0 + (e1 + e2) * (1.0 / 3.0)
            })
            .collect();

        // Reserve root node at index 0.
        self.nodes.push(BvhNode {
            min: [0.0; 3],
            left_or_first: 0,
            max: [0.0; 3],
            count: count as u32,
        });
        self.update_bounds(0);
        self.subdivide(0, &mut centroids, 0);
    }

    fn update_bounds(&mut self, node_idx: usize) {
        let node = self.nodes[node_idx];
        let first = node.left_or_first as usize;
        let count = node.count as usize;
        let mut min = Vec3::splat(f32::INFINITY);
        let mut max = Vec3::splat(f32::NEG_INFINITY);
        for t in &self.triangles[first..first + count] {
            let v0 = Vec3::new(t.v0[0], t.v0[1], t.v0[2]);
            let v1 = v0 + Vec3::new(t.e1[0], t.e1[1], t.e1[2]);
            let v2 = v0 + Vec3::new(t.e2[0], t.e2[1], t.e2[2]);
            min = min.min(v0).min(v1).min(v2);
            max = max.max(v0).max(v1).max(v2);
        }
        // Slight epsilon padding prevents flat axis-aligned quads from having zero slab thickness.
        let eps = Vec3::splat(1e-5);
        self.nodes[node_idx].min = (min - eps).to_array();
        self.nodes[node_idx].max = (max + eps).to_array();
    }

    fn subdivide(&mut self, node_idx: usize, centroids: &mut [Vec3], depth: u32) {
        let first = self.nodes[node_idx].left_or_first as usize;
        let count = self.nodes[node_idx].count as usize;
        if count <= 4 || depth >= 28 {
            return;
        }

        // Compute centroid bounds for midpoint / longest-axis split.
        let mut cmin = Vec3::splat(f32::INFINITY);
        let mut cmax = Vec3::splat(f32::NEG_INFINITY);
        for c in &centroids[first..first + count] {
            cmin = cmin.min(*c);
            cmax = cmax.max(*c);
        }
        let extent = cmax - cmin;
        let axis = if extent.y > extent.x && extent.y > extent.z {
            1
        } else if extent.z > extent.x {
            2
        } else {
            0
        };
        let axis_extent = match axis {
            0 => extent.x,
            1 => extent.y,
            _ => extent.z,
        };
        if axis_extent <= 1e-6 {
            return;
        }
        let split_pos = match axis {
            0 => (cmin.x + cmax.x) * 0.5,
            1 => (cmin.y + cmax.y) * 0.5,
            _ => (cmin.z + cmax.z) * 0.5,
        };

        let mut i = first;
        let mut j = first + count - 1;
        while i <= j {
            let val = match axis {
                0 => centroids[i].x,
                1 => centroids[i].y,
                _ => centroids[i].z,
            };
            if val < split_pos {
                i += 1;
            } else {
                self.triangles.swap(i, j);
                centroids.swap(i, j);
                if j == 0 {
                    break;
                }
                j -= 1;
            }
        }

        let left_count = i - first;
        if left_count == 0 || left_count == count {
            return;
        }

        let left_idx = self.nodes.len();
        let right_idx = left_idx + 1;
        self.nodes.push(BvhNode {
            min: [0.0; 3],
            left_or_first: first as u32,
            max: [0.0; 3],
            count: left_count as u32,
        });
        self.nodes.push(BvhNode {
            min: [0.0; 3],
            left_or_first: i as u32,
            max: [0.0; 3],
            count: (count - left_count) as u32,
        });

        self.nodes[node_idx].left_or_first = left_idx as u32;
        self.nodes[node_idx].count = 0;

        self.update_bounds(left_idx);
        self.update_bounds(right_idx);
        self.subdivide(left_idx, centroids, depth + 1);
        self.subdivide(right_idx, centroids, depth + 1);
    }

    #[inline]
    pub fn is_empty(&self) -> bool {
        self.nodes.is_empty() || self.triangles.is_empty()
    }

    /// Finds the closest ray-triangle intersection in `(t_min, t_max)`.
    pub fn intersect_closest(&self, origin: Vec3, direction: Vec3, t_min: f32, mut t_max: f32) -> Option<BvhHit> {
        if self.is_empty() {
            return None;
        }
        let inv_dir = Vec3::new(
            if direction.x.abs() > 1e-8 { 1.0 / direction.x } else { 1e8 },
            if direction.y.abs() > 1e-8 { 1.0 / direction.y } else { 1e8 },
            if direction.z.abs() > 1e-8 { 1.0 / direction.z } else { 1e8 },
        );

        let mut stack = [0u32; 64];
        let mut sp = 1usize;
        let mut best: Option<(usize, f32, f32, f32)> = None;

        while sp > 0 {
            sp -= 1;
            let node = self.nodes[stack[sp] as usize];
            if !hit_aabb(origin, inv_dir, Vec3::from_array(node.min), Vec3::from_array(node.max), t_min, t_max) {
                continue;
            }
            if node.count > 0 {
                let start = node.left_or_first as usize;
                let end = start + node.count as usize;
                for idx in start..end {
                    let tri = &self.triangles[idx];
                    if let Some((t, u, v)) = hit_triangle(origin, direction, tri, t_min, t_max) {
                        t_max = t;
                        best = Some((idx, t, u, v));
                    }
                }
            } else if sp + 2 <= stack.len() {
                stack[sp] = node.left_or_first;
                stack[sp + 1] = node.left_or_first + 1;
                sp += 2;
            }
        }

        best.map(|(triangle, t, u, v)| {
            let tri = &self.triangles[triangle];
            let w = 1.0 - u - v;
            let n0 = Vec3::new(tri.n0[0], tri.n0[1], tri.n0[2]);
            let n1 = Vec3::new(tri.n1[0], tri.n1[1], tri.n1[2]);
            let n2 = Vec3::new(tri.n2[0], tri.n2[1], tri.n2[2]);
            let mut normal = (n0 * w + n1 * u + n2 * v).normalize_or(Vec3::Y);
            if normal.dot(direction) > 0.0 {
                normal = -normal;
            }
            BvhHit {
                t,
                u,
                v,
                triangle,
                position: origin + direction * t,
                normal,
                material: tri.v0[3] as usize,
            }
        })
    }

    /// Returns true if any triangle blocks the ray in `(t_min, t_max)`.
    pub fn intersect_any(&self, origin: Vec3, direction: Vec3, t_min: f32, t_max: f32) -> bool {
        if self.is_empty() {
            return false;
        }
        let inv_dir = Vec3::new(
            if direction.x.abs() > 1e-8 { 1.0 / direction.x } else { 1e8 },
            if direction.y.abs() > 1e-8 { 1.0 / direction.y } else { 1e8 },
            if direction.z.abs() > 1e-8 { 1.0 / direction.z } else { 1e8 },
        );

        let mut stack = [0u32; 64];
        let mut sp = 1usize;

        while sp > 0 {
            sp -= 1;
            let node = self.nodes[stack[sp] as usize];
            if !hit_aabb(origin, inv_dir, Vec3::from_array(node.min), Vec3::from_array(node.max), t_min, t_max) {
                continue;
            }
            if node.count > 0 {
                let start = node.left_or_first as usize;
                let end = start + node.count as usize;
                for idx in start..end {
                    if hit_triangle(origin, direction, &self.triangles[idx], t_min, t_max).is_some() {
                        return true;
                    }
                }
            } else if sp + 2 <= stack.len() {
                stack[sp] = node.left_or_first;
                stack[sp + 1] = node.left_or_first + 1;
                sp += 2;
            }
        }
        false
    }
}

#[inline]
fn hit_aabb(origin: Vec3, inv_dir: Vec3, min: Vec3, max: Vec3, t_min: f32, t_max: f32) -> bool {
    let t0 = (min - origin) * inv_dir;
    let t1 = (max - origin) * inv_dir;
    let t_small = t0.min(t1);
    let t_big = t0.max(t1);
    let enter = t_small.x.max(t_small.y).max(t_small.z).max(t_min);
    let exit = t_big.x.min(t_big.y).min(t_big.z).min(t_max);
    exit >= enter
}

#[inline]
fn hit_triangle(
    origin: Vec3,
    direction: Vec3,
    tri: &RtTriangle,
    t_min: f32,
    t_max: f32,
) -> Option<(f32, f32, f32)> {
    let v0 = Vec3::new(tri.v0[0], tri.v0[1], tri.v0[2]);
    let e1 = Vec3::new(tri.e1[0], tri.e1[1], tri.e1[2]);
    let e2 = Vec3::new(tri.e2[0], tri.e2[1], tri.e2[2]);
    let p = direction.cross(e2);
    let det = e1.dot(p);
    if det.abs() < 1e-8 {
        return None;
    }
    let inv_det = 1.0 / det;
    let s = origin - v0;
    let u = s.dot(p) * inv_det;
    if !(0.0..=1.0).contains(&u) {
        return None;
    }
    let q = s.cross(e1);
    let v = direction.dot(q) * inv_det;
    if v < 0.0 || u + v > 1.0 {
        return None;
    }
    let t = e2.dot(q) * inv_det;
    if t > t_min && t < t_max {
        Some((t, u, v))
    } else {
        None
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::geometry::primitives;
    use crate::material::Material;
    use crate::math::Vec4;

    #[test]
    fn bvh_hits_scene_box_and_misses_away() {
        let mut scene = Scene::new();
        let mesh = scene.add_geometry(primitives::cuboid(2.0, 2.0, 2.0, 1));
        let mat = scene.add_material(Material::pbr(Vec4::ONE, 0.0, 0.5));
        let _node = scene.add_mesh(None, mesh, mat).unwrap();

        let bvh = SceneBvh::from_scene(&mut scene);
        assert!(!bvh.is_empty());

        let hit = bvh.intersect_closest(Vec3::new(0.0, 0.0, 5.0), Vec3::NEG_Z, 0.001, 100.0);
        let hit = hit.expect("ray towards box should hit");
        assert!((hit.t - 4.0).abs() < 0.01, "expected hit at t=4, got {}", hit.t);
        assert!(hit.normal.z > 0.99);

        let miss = bvh.intersect_closest(Vec3::new(0.0, 0.0, 5.0), Vec3::Z, 0.001, 100.0);
        assert!(miss.is_none());
    }
}

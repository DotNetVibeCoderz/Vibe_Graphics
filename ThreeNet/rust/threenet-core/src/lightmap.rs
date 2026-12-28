//! CPU raytraced lightmap baker with direct soft shadows, multi-bounce diffuse
//! global illumination (GI), ambient occlusion and UV gutter dilation.
//!
//! Bakes irradiance into a [`Texture`] owned by the scene so that runtime
//! rendering pays only a single texture lookup per fragment.

use std::f32::consts::PI;

use crate::bvh::SceneBvh;
use crate::error::{Error, Result};
use crate::geometry::Topology;
use crate::light::{Light, LightKind};
use crate::math::{Mat3, Vec2, Vec3};
use crate::scene::{NodeId, Scene, TextureId};
use crate::texture::{SamplerDesc, Texture, TextureFormat, WrapMode};

/// Settings controlling a lightmap bake.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct LightmapOptions {
    pub width: u32,
    pub height: u32,
    /// Indirect GI / soft-shadow samples per texel (higher = less noise).
    pub samples: u32,
    /// Number of indirect diffuse light bounces (`0` = direct only, `1..4` = GI).
    pub bounces: u32,
    /// Include direct scene lights and raytraced shadows in the lightmap.
    pub direct_lighting: bool,
    /// Modulate ambient / sky light with raytraced hemisphere ambient occlusion.
    pub ambient_occlusion: bool,
    /// Maximum ray distance for ambient occlusion queries.
    pub ao_distance: f32,
    /// Angular softness for raytraced shadow rays (`0` = hard shadows).
    pub shadow_softness: f32,
    /// Gutter dilation iterations to prevent dark seams across UV island borders.
    pub dilation_pixels: u32,
    /// Output `Rgba32Float` HDR lightmap when true, `Rgba8UnormSrgb` when false.
    pub hdr: bool,
}

impl Default for LightmapOptions {
    fn default() -> Self {
        Self {
            width: 256,
            height: 256,
            samples: 32,
            bounces: 2,
            direct_lighting: true,
            ambient_occlusion: true,
            ao_distance: 2.5,
            shadow_softness: 0.04,
            dilation_pixels: 4,
            hdr: true,
        }
    }
}

#[derive(Debug, Clone, Copy)]
struct BakedLight {
    light: Light,
    position: Vec3,
    direction: Vec3,
}

/// Bakes direct lighting, shadows and multi-bounce diffuse global illumination
/// for `target_node`'s mesh into a new scene texture and returns its handle.
pub fn bake_lightmap(
    scene: &mut Scene,
    target_node: NodeId,
    options: LightmapOptions,
) -> Result<TextureId> {
    let width = options.width.clamp(8, 2048);
    let height = options.height.clamp(8, 2048);
    let samples = options.samples.clamp(1, 512);
    let bounces = options.bounces.min(4);

    scene.update_world_transforms();

    let (world, geometry_id) = {
        let node = scene
            .node(target_node)
            .ok_or(Error::InvalidHandle("target node"))?;
        let binding = node.mesh.ok_or_else(|| {
            Error::InvalidArgument("target node has no mesh to bake a lightmap for".into())
        })?;
        (node.world_matrix(), binding.geometry)
    };

    let geometry = scene
        .geometry(geometry_id)
        .ok_or(Error::InvalidHandle("geometry"))?
        .clone();
    if geometry.topology != Topology::TriangleList || geometry.vertices.is_empty() {
        return Err(Error::InvalidArgument(
            "lightmap baking requires a non-empty triangle list geometry".into(),
        ));
    }

    // Collect enabled lights.
    let mut lights = Vec::new();
    for (id, node) in scene.nodes() {
        let Some(light) = node.light else { continue };
        if !light.enabled || !scene.is_visible_in_hierarchy(id) {
            continue;
        }
        let w = node.world_matrix();
        let basis = Mat3::from_mat4(w);
        let direction = if light.kind == LightKind::Hemisphere {
            basis.mul_vec3(Vec3::Y).normalize_or(Vec3::Y)
        } else {
            basis.mul_vec3(Vec3::NEG_Z).normalize_or(Vec3::NEG_Z)
        };
        lights.push(BakedLight {
            light,
            position: w.w_axis.truncate(),
            direction,
        });
    }

    let ambient = scene.environment.ambient_color * scene.environment.ambient_intensity;
    let bvh = SceneBvh::from_scene_with_budget(scene, 150_000);

    // ------------------------------------------------- 1. UV rasterisation
    let texel_count = (width * height) as usize;
    let mut positions = vec![Vec3::ZERO; texel_count];
    let mut normals = vec![Vec3::ZERO; texel_count];
    let mut covered = vec![false; texel_count];

    let normal_mat = Mat3::from_mat4(world).inverse().transpose();
    let index_count = if geometry.indices.is_empty() {
        geometry.vertices.len()
    } else {
        geometry.indices.len()
    };
    let tri_count = index_count / 3;
    let fw = width as f32;
    let fh = height as f32;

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
        let v0 = &geometry.vertices[i0];
        let v1 = &geometry.vertices[i1];
        let v2 = &geometry.vertices[i2];

        let p0 = world.transform_point3(Vec3::from_array(v0.position));
        let p1 = world.transform_point3(Vec3::from_array(v1.position));
        let p2 = world.transform_point3(Vec3::from_array(v2.position));
        let fallback_n = (p1 - p0).cross(p2 - p0).normalize_or(Vec3::Y);
        let n0 = normal_mat
            .mul_vec3(Vec3::from_array(v0.normal))
            .normalize_or(fallback_n);
        let n1 = normal_mat
            .mul_vec3(Vec3::from_array(v1.normal))
            .normalize_or(fallback_n);
        let n2 = normal_mat
            .mul_vec3(Vec3::from_array(v2.normal))
            .normalize_or(fallback_n);

        let uv0 = Vec2::new(v0.uv[0] * fw, v0.uv[1] * fh);
        let uv1 = Vec2::new(v1.uv[0] * fw, v1.uv[1] * fh);
        let uv2 = Vec2::new(v2.uv[0] * fw, v2.uv[1] * fh);

        let min_x = uv0.x.min(uv1.x).min(uv2.x).floor().max(0.0) as u32;
        let max_x = uv0.x.max(uv1.x).max(uv2.x).ceil().min(fw - 1.0) as u32;
        let min_y = uv0.y.min(uv1.y).min(uv2.y).floor().max(0.0) as u32;
        let max_y = uv0.y.max(uv1.y).max(uv2.y).ceil().min(fh - 1.0) as u32;

        let area = edge_fn(uv0, uv1, uv2);
        if area.abs() < 1e-6 {
            continue;
        }
        let inv_area = 1.0 / area;

        for y in min_y..=max_y {
            for x in min_x..=max_x {
                let sample = Vec2::new(x as f32 + 0.5, y as f32 + 0.5);
                let w0 = edge_fn(uv1, uv2, sample) * inv_area;
                let w1 = edge_fn(uv2, uv0, sample) * inv_area;
                let w2 = edge_fn(uv0, uv1, sample) * inv_area;
                // Slight conservative tolerance covers boundary texels cleanly.
                if w0 >= -0.02 && w1 >= -0.02 && w2 >= -0.02 {
                    let b0 = w0.clamp(0.0, 1.0);
                    let b1 = w1.clamp(0.0, 1.0);
                    let b2 = w2.clamp(0.0, 1.0);
                    let sum = (b0 + b1 + b2).max(1e-6);
                    let idx = (y * width + x) as usize;
                    positions[idx] = (p0 * b0 + p1 * b1 + p2 * b2) / sum;
                    normals[idx] = (n0 * b0 + n1 * b1 + n2 * b2).normalize_or(fallback_n);
                    covered[idx] = true;
                }
            }
        }
    }

    // --------------------------------------------------- 2. Trace lighting
    let mut irradiance = vec![Vec3::ZERO; texel_count];

    for y in 0..height {
        for x in 0..width {
            let idx = (y * width + x) as usize;
            if !covered[idx] {
                continue;
            }
            let pos = positions[idx];
            let normal = normals[idx];
            let mut rng = PcgRng::new((y * width + x).wrapping_mul(747796405).wrapping_add(2891336453));

            let mut total = Vec3::ZERO;

            // Direct illumination with optional multi-sample soft shadows.
            if options.direct_lighting {
                let shadow_samples = if options.shadow_softness > 0.001 {
                    (samples / 4).clamp(1, 16)
                } else {
                    1
                };
                total += evaluate_direct(
                    &bvh,
                    &lights,
                    pos,
                    normal,
                    shadow_samples,
                    options.shadow_softness,
                    &mut rng,
                );
            }

            // Ambient / Hemisphere light + multi-bounce diffuse GI.
            let mut indirect_sum = Vec3::ZERO;
            let mut ao_open = 0.0f32;
            let hemi_ambient = ambient + evaluate_ambient_lights(&lights, normal);

            for _ in 0..samples {
                let u1 = rng.next_f32();
                let u2 = rng.next_f32();
                let dir = cosine_hemisphere(u1, u2, normal);
                let ray_origin = pos + normal * 1e-3;

                if options.ambient_occlusion {
                    if !bvh.intersect_any(ray_origin, dir, 1e-3, options.ao_distance.max(0.05)) {
                        ao_open += 1.0;
                    }
                } else {
                    ao_open += 1.0;
                }

                if bounces > 0 {
                    indirect_sum += trace_gi_path(
                        &bvh,
                        &lights,
                        hemi_ambient,
                        ray_origin,
                        dir,
                        bounces,
                        &mut rng,
                    );
                }
            }

            let inv_samples = 1.0 / samples as f32;
            let ao = ao_open * inv_samples;
            total += hemi_ambient * ao;
            if bounces > 0 {
                total += indirect_sum * inv_samples;
            }

            irradiance[idx] = total.max(Vec3::ZERO);
        }
    }

    // --------------------------------------------------- 3. Gutter dilation
    let mut filled = covered;
    for _ in 0..options.dilation_pixels.min(16) {
        let prev_irr = irradiance.clone();
        let prev_filled = filled.clone();
        for y in 0..height as i32 {
            for x in 0..width as i32 {
                let idx = (y as u32 * width + x as u32) as usize;
                if prev_filled[idx] {
                    continue;
                }
                let mut sum = Vec3::ZERO;
                let mut count = 0u32;
                for dy in -1..=1 {
                    for dx in -1..=1 {
                        if dx == 0 && dy == 0 {
                            continue;
                        }
                        let nx = x + dx;
                        let ny = y + dy;
                        if nx >= 0 && nx < width as i32 && ny >= 0 && ny < height as i32 {
                            let nidx = (ny as u32 * width + nx as u32) as usize;
                            if prev_filled[nidx] {
                                sum += prev_irr[nidx];
                                count += 1;
                            }
                        }
                    }
                }
                if count > 0 {
                    irradiance[idx] = sum / count as f32;
                    filled[idx] = true;
                }
            }
        }
    }

    // ------------------------------------------------- 4. Pack into Texture
    let mut texture = if options.hdr {
        let mut floats = Vec::with_capacity(texel_count * 4);
        for c in &irradiance {
            floats.push(c.x);
            floats.push(c.y);
            floats.push(c.z);
            floats.push(1.0);
        }
        Texture::new(
            width,
            height,
            TextureFormat::Rgba32Float,
            bytemuck::cast_slice(&floats).to_vec(),
        )?
    } else {
        let mut bytes = Vec::with_capacity(texel_count * 4);
        for c in &irradiance {
            bytes.push(linear_to_srgb_u8(c.x));
            bytes.push(linear_to_srgb_u8(c.y));
            bytes.push(linear_to_srgb_u8(c.z));
            bytes.push(255);
        }
        Texture::new(width, height, TextureFormat::Rgba8UnormSrgb, bytes)?
    };
    texture.name = format!("lightmap.node.{target_node}");
    texture.sampler = SamplerDesc {
        wrap_u: WrapMode::ClampToEdge,
        wrap_v: WrapMode::ClampToEdge,
        linear_filter: true,
        mipmaps: false,
        anisotropy: 1,
    };

    Ok(scene.add_texture(texture))
}

fn evaluate_ambient_lights(lights: &[BakedLight], normal: Vec3) -> Vec3 {
    let mut sum = Vec3::ZERO;
    for bl in lights {
        match bl.light.kind {
            LightKind::Ambient => {
                sum += bl.light.color * bl.light.intensity;
            }
            LightKind::Hemisphere => {
                let up = normal.dot(bl.direction).clamp(-1.0, 1.0);
                let col = bl.light.ground_color.lerp(bl.light.color, up * 0.5 + 0.5);
                sum += col * bl.light.intensity;
            }
            _ => {}
        }
    }
    sum
}

fn evaluate_direct(
    bvh: &SceneBvh,
    lights: &[BakedLight],
    pos: Vec3,
    normal: Vec3,
    shadow_samples: u32,
    softness: f32,
    rng: &mut PcgRng,
) -> Vec3 {
    let mut sum = Vec3::ZERO;
    let origin = pos + normal * 2e-3;

    for bl in lights {
        let light = &bl.light;
        if matches!(light.kind, LightKind::Ambient | LightKind::Hemisphere) {
            continue;
        }
        let (base_dir, max_dist, atten) = match light.kind {
            LightKind::Directional => (-bl.direction.normalize_or(Vec3::NEG_Y), 1e5f32, 1.0f32),
            LightKind::Point | LightKind::Spot | LightKind::Area => {
                let delta = bl.position - pos;
                let dist = delta.length();
                if dist < 1e-4 {
                    continue;
                }
                let dir = delta / dist;
                let mut a = distance_attenuation(dist, light.range);
                if light.kind == LightKind::Spot {
                    let cos_a = bl.direction.dot(-dir);
                    let inner = light.inner_cone_angle.cos();
                    let outer = light.outer_cone_angle.cos();
                    let spot = ((cos_a - outer) / (inner - outer).max(1e-4)).clamp(0.0, 1.0);
                    a *= spot * spot;
                } else if light.kind == LightKind::Area {
                    let facing = bl.direction.dot(-dir).clamp(0.0, 1.0);
                    a *= facing * light.size.0 * light.size.1;
                }
                (dir, (dist - 2e-3).max(1e-3), a)
            }
            _ => continue,
        };

        let n_dot_l = normal.dot(base_dir);
        if n_dot_l <= 0.0 || atten <= 0.0 {
            continue;
        }

        let vis = if shadow_samples <= 1 || softness <= 0.001 {
            if bvh.intersect_any(origin, base_dir, 1e-3, max_dist) {
                0.0
            } else {
                1.0
            }
        } else {
            let mut lit = 0.0f32;
            let (t, b) = tangent_basis(base_dir);
            for _ in 0..shadow_samples {
                let angle = rng.next_f32() * 2.0 * PI;
                let r = rng.next_f32().sqrt() * softness;
                let jitter_dir = (base_dir + t * (angle.cos() * r) + b * (angle.sin() * r))
                    .normalize_or(base_dir);
                if !bvh.intersect_any(origin, jitter_dir, 1e-3, max_dist) {
                    lit += 1.0;
                }
            }
            lit / shadow_samples as f32
        };

        let vis_applied = 1.0 - (1.0 - vis) * light.shadow_strength.clamp(0.0, 1.0);
        sum += light.color * light.intensity * atten * n_dot_l * vis_applied / PI;
    }
    sum
}

fn trace_gi_path(
    bvh: &SceneBvh,
    lights: &[BakedLight],
    ambient: Vec3,
    mut origin: Vec3,
    mut dir: Vec3,
    bounces: u32,
    rng: &mut PcgRng,
) -> Vec3 {
    let mut throughput = Vec3::ONE;
    let mut radiance = Vec3::ZERO;

    for _ in 0..bounces {
        let Some(hit) = bvh.intersect_closest(origin, dir, 1e-3, 1e4) else {
            radiance += throughput * ambient;
            break;
        };
        let mat = bvh.materials[hit.material];
        let emissive = Vec3::new(
            mat.emissive_roughness[0],
            mat.emissive_roughness[1],
            mat.emissive_roughness[2],
        );
        let albedo = Vec3::new(
            mat.albedo_metallic[0],
            mat.albedo_metallic[1],
            mat.albedo_metallic[2],
        );
        let metallic = mat.albedo_metallic[3];
        let diffuse_albedo = albedo * (1.0 - metallic);

        // Emissive contribution from hit surface.
        radiance += throughput * emissive;

        // Next-event direct illumination at bounce point (fast single shadow ray).
        let direct = evaluate_direct(bvh, lights, hit.position, hit.normal, 1, 0.0, rng);
        radiance += throughput * diffuse_albedo * direct;

        // Continue random walk along cosine-weighted hemisphere (PDF = cos(theta)/PI
        // cancels the diffuse BRDF albedo/PI * cos(theta), leaving simply albedo).
        throughput *= diffuse_albedo;
        if throughput.max_element() < 0.01 {
            break;
        }
        origin = hit.position + hit.normal * 2e-3;
        dir = cosine_hemisphere(rng.next_f32(), rng.next_f32(), hit.normal);
    }

    radiance
}

#[inline]
fn distance_attenuation(distance: f32, range: f32) -> f32 {
    let inv_sq = 1.0 / (distance * distance).max(1e-4);
    if range <= 0.0 {
        return inv_sq;
    }
    let r = distance / range;
    let w = (1.0 - r * r * r * r).clamp(0.0, 1.0);
    inv_sq * w * w
}

#[inline]
fn edge_fn(a: Vec2, b: Vec2, c: Vec2) -> f32 {
    (c.x - a.x) * (b.y - a.y) - (c.y - a.y) * (b.x - a.x)
}

#[inline]
fn tangent_basis(n: Vec3) -> (Vec3, Vec3) {
    let up = if n.z.abs() > 0.99 { Vec3::X } else { Vec3::Z };
    let t = up.cross(n).normalize();
    let b = n.cross(t);
    (t, b)
}

#[inline]
fn cosine_hemisphere(u1: f32, u2: f32, normal: Vec3) -> Vec3 {
    let r = u1.clamp(0.0, 1.0).sqrt();
    let phi = 2.0 * PI * u2;
    let x = r * phi.cos();
    let y = r * phi.sin();
    let z = (1.0 - u1).max(0.0).sqrt();
    let (t, b) = tangent_basis(normal);
    (t * x + b * y + normal * z).normalize_or(normal)
}

#[inline]
fn linear_to_srgb_u8(v: f32) -> u8 {
    let c = v.clamp(0.0, 1.0);
    let s = if c <= 0.0031308 {
        c * 12.92
    } else {
        1.055 * c.powf(1.0 / 2.4) - 0.055
    };
    (s.clamp(0.0, 1.0) * 255.0 + 0.5) as u8
}

struct PcgRng {
    state: u32,
}

impl PcgRng {
    fn new(seed: u32) -> Self {
        Self { state: seed | 1 }
    }

    #[inline]
    fn next_u32(&mut self) -> u32 {
        let old = self.state;
        self.state = old.wrapping_mul(747796405).wrapping_add(2891336453);
        let word = ((old >> ((old >> 28).wrapping_add(4))) ^ old).wrapping_mul(277803737);
        (word >> 22) ^ word
    }

    #[inline]
    fn next_f32(&mut self) -> f32 {
        (self.next_u32() >> 8) as f32 * (1.0 / 16_777_216.0)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::geometry::primitives;
    use crate::material::Material;
    use crate::math::Vec4;

    #[test]
    fn baked_lightmap_shows_shadow_and_red_bounce_gi() {
        let mut scene = Scene::new();
        scene.environment.ambient_intensity = 0.0;

        // Floor sitting on XZ (plane rotated -90 deg around X).
        let floor_geo = scene.add_geometry(primitives::plane(6.0, 6.0, 1, 1));
        let floor_mat = scene.add_material(Material::pbr(Vec4::ONE, 0.0, 0.9));
        let floor = scene.add_mesh(None, floor_geo, floor_mat).unwrap();
        scene.node_mut(floor).unwrap().transform.rotation =
            crate::math::Quat::from_rotation_x(-std::f32::consts::FRAC_PI_2);

        // Tall bright red wall on the +X side to bounce red GI onto the floor.
        let wall_geo = scene.add_geometry(primitives::cuboid(0.5, 4.0, 6.0, 1));
        let wall_mat = scene.add_material(Material::pbr(Vec4::new(0.95, 0.05, 0.05, 1.0), 0.0, 0.9));
        let wall = scene.add_mesh(None, wall_geo, wall_mat).unwrap();
        scene.node_mut(wall).unwrap().transform.translation = Vec3::new(2.0, 2.0, 0.0);

        // Directional light shining downward & toward +X (hitting the red wall and floor).
        let sun = scene.create_node(None).unwrap();
        let sun_node = scene.node_mut(sun).unwrap();
        sun_node.light = Some(Light::directional(Vec3::ONE, 4.0));
        sun_node.transform.translation = Vec3::new(-4.0, 6.0, 0.0);
        sun_node.transform.look_at(Vec3::new(1.0, 0.0, 0.0), Vec3::Y);

        let tex_id = bake_lightmap(
            &mut scene,
            floor,
            LightmapOptions {
                width: 32,
                height: 32,
                samples: 32,
                bounces: 2,
                direct_lighting: true,
                ambient_occlusion: false,
                hdr: true,
                ..Default::default()
            },
        )
        .unwrap();

        let tex = scene.texture(tex_id).unwrap();
        assert_eq!(tex.width, 32);
        assert_eq!(tex.height, 32);
        let floats: &[f32] = bytemuck::cast_slice(&tex.pixels);
        // Near the red wall (+X side of floor, x ~ 22, y ~ 16), red channel should exceed blue channel due to GI bounce!
        let near_wall_idx = (16 * 32 + 22) * 4;
        let r = floats[near_wall_idx];
        let b = floats[near_wall_idx + 2];
        assert!(
            r > b + 0.02,
            "expected warm red GI bounce near red wall (r={r}, b={b})"
        );
    }
}

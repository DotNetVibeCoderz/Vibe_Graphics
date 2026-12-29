//! GPU uniform layouts. Every struct is explicitly padded to 16 byte
//! boundaries so it can be memcopied straight into a WGSL `uniform` block.

use bytemuck::{Pod, Zeroable};

use crate::light::Light;
use crate::material::{Material, ShadingModel};
use crate::math::{Mat3, Mat4, Vec3, Vec4};
use crate::scene::Environment;

/// Maximum number of lights uploaded per frame; matches `MAX_LIGHTS` in the shader.
pub const MAX_LIGHTS: usize = 128;

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct FrameUniform {
    pub view: [[f32; 4]; 4],
    pub projection: [[f32; 4]; 4],
    pub view_projection: [[f32; 4]; 4],
    pub inverse_view_projection: [[f32; 4]; 4],
    /// `xyz` = camera world position, `w` = exposure.
    pub camera_position: [f32; 4],
    /// `xyz` = ambient colour, `w` = ambient intensity.
    pub ambient: [f32; 4],
    /// `xyz` = fog colour, `w` = fog density (`0` disables fog).
    pub fog_color: [f32; 4],
    /// `x` = fog start, `y` = fog end, `z` = elapsed time, `w` = environment intensity.
    pub fog_params: [f32; 4],
    /// `x` = light count, `y` = has environment map, `z` = near, `w` = far.
    pub misc: [f32; 4],
    /// `xy` = render target size in pixels, `z` = SSAO enabled, `w` = SSAO strength on direct light.
    pub screen: [f32; 4],
    /// `x` = active debug view (`0` = off), `yzw` reserved.
    pub debug: [f32; 4],
    /// `xyz` = direction towards the sun, `w` = sky mode.
    pub sky_sun: [f32; 4],
    /// `x` = intensity, `y` = haze, `z` = cloud cover, `w` = rotation in radians.
    pub sky_params: [f32; 4],
    /// Up to four world space planes; a fragment is cut away where it falls
    /// behind any of them. `xyz` = unit normal, `w` = distance from the origin.
    pub clip_planes: [[f32; 4]; 4],
    /// `x` = how many of `clip_planes` are live, `yzw` reserved.
    pub clip_count: [f32; 4],
    /// Light probe irradiance: nine spherical harmonic coefficients, `xyz` of
    /// each holding one colour. `w` of the first says whether there is a probe
    /// at all.
    pub light_probe: [[f32; 4]; 9],
    /// Local reflection probe world box minimum (`xyz`), `w` = enabled (1 or 0).
    pub probe_box_min: [f32; 4],
    /// Local reflection probe world box maximum (`xyz`), `w` = intensity.
    pub probe_box_max: [f32; 4],
    /// Local reflection probe world centre (`xyz`), `w` = box_projection (1 or 0).
    pub probe_position: [f32; 4],
    /// `x` = blend distance, `yzw` reserved.
    pub probe_extra: [f32; 4],
    /// Planar reflection mirrored view-projection matrix.
    pub planar_view_proj: [[f32; 4]; 4],
    /// Planar reflection world plane: `xyz` = unit normal, `w` = `-dot(normal, point)`.
    pub planar_plane: [f32; 4],
    /// `x` = intensity (>0 enabled), `y` = normal distortion, `z` = max roughness, `w` = plane tolerance.
    pub planar_params: [f32; 4],
}

impl FrameUniform {
    #[allow(clippy::too_many_arguments)]
    pub fn new(
        view: Mat4,
        projection: Mat4,
        camera_position: Vec3,
        exposure: f32,
        environment: &Environment,
        light_count: u32,
        // 0 = none, 1 = equirectangular, 2 = cube.
        environment_kind: f32,
        near: f32,
        far: f32,
        time: f32,
        screen: [f32; 4],
        debug_view: u32,
        sky_sun: [f32; 4],
        sky_params: [f32; 4],
        clip_planes: &[[f32; 4]],
        reflection_probe: ([f32; 4], [f32; 4], [f32; 4], [f32; 4]),
        planar: ([[f32; 4]; 4], [f32; 4], [f32; 4]),
    ) -> Self {
        let view_projection = projection * view;
        Self {
            view: view.to_cols_array_2d(),
            projection: projection.to_cols_array_2d(),
            view_projection: view_projection.to_cols_array_2d(),
            inverse_view_projection: view_projection.inverse().to_cols_array_2d(),
            camera_position: camera_position.extend(exposure).to_array(),
            ambient: environment
                .ambient_color
                .extend(environment.ambient_intensity)
                .to_array(),
            fog_color: environment
                .fog_color
                .extend(environment.fog_density)
                .to_array(),
            fog_params: [
                environment.fog_start,
                environment.fog_end,
                time,
                environment.environment_intensity,
            ],
            misc: [
                light_count as f32,
                environment_kind,
                near,
                far,
            ],
            screen,
            debug: [debug_view as f32, 0.0, 0.0, 0.0],
            sky_sun,
            sky_params,
            clip_planes: {
                let mut planes = [[0.0f32; 4]; 4];
                for (slot, plane) in planes.iter_mut().zip(clip_planes) {
                    *slot = *plane;
                }
                planes
            },
            clip_count: [clip_planes.len().min(4) as f32, 0.0, 0.0, 0.0],
            light_probe: {
                let mut packed = [[0.0f32; 4]; 9];
                let probe = environment.light_probe.scaled(environment.light_probe_intensity);
                // A probe of all zeroes is indistinguishable from no probe, so
                // the flag rides in w rather than being inferred.
                let live = environment.light_probe_intensity > 0.0
                    && probe.coefficients.iter().any(|c| *c != crate::math::Vec3::ZERO);
                for (slot, coefficient) in packed.iter_mut().zip(probe.coefficients) {
                    *slot = [coefficient.x, coefficient.y, coefficient.z, 0.0];
                }
                packed[0][3] = if live { 1.0 } else { 0.0 };
                packed
            },
            probe_box_min: reflection_probe.0,
            probe_box_max: reflection_probe.1,
            probe_position: reflection_probe.2,
            probe_extra: reflection_probe.3,
            planar_view_proj: planar.0,
            planar_plane: planar.1,
            planar_params: planar.2,
        }
    }

    /// The frame dependent shader features this frame needs, read back from
    /// the values the shaders branch on.
    pub fn features(&self, shadows: bool) -> u32 {
        use crate::renderer::pipeline::features::*;
        let mut mask = 0;
        // Environment map (misc.y), procedural sky (sky_sun.w = 2), local probe, or planar reflection.
        if self.misc[1] > 0.5
            || self.sky_sun[3] > 1.5
            || self.probe_box_min[3] > 0.5
            || self.planar_params[0] > 0.001
        {
            mask |= IBL;
        }
        if self.debug[0] > 0.5 {
            mask |= DEBUG;
        }
        if shadows {
            mask |= SHADOWS;
        }
        if self.clip_count[0] > 0.5 {
            mask |= CLIP;
        }
        if self.light_probe[0][3] > 0.5 {
            mask |= PROBE;
        }
        if self.screen[2] > 0.5 {
            mask |= SSAO;
        }
        mask
    }
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct LightUniform {
    /// `xyz` = world position, `w` = light kind.
    pub position: [f32; 4],
    /// `xyz` = world direction (node `-Z`), `w` = range (`0` = infinite).
    pub direction: [f32; 4],
    /// `xyz` = linear colour, `w` = intensity.
    pub color: [f32; 4],
    /// `x` = cos(inner), `y` = cos(outer), `z` = width, `w` = height.
    pub params: [f32; 4],
    /// `x` = first shadow map layer (`-1` = no shadow), `y` = cascade count, `z` = depth bias, `w` = normal bias.
    pub shadow: [f32; 4],
    /// `x` = shadow strength, `yzw` reserved.
    pub shadow_extra: [f32; 4],
}

impl Default for LightUniform {
    fn default() -> Self {
        Self::zeroed()
    }
}

impl LightUniform {
    pub fn new(light: &Light, world: &Mat4) -> Self {
        let position = world.w_axis.truncate();
        // Node local `-Z` is the emission direction, matching glTF and Three.js.
        let basis = Mat3::from_mat4(*world);
        // A hemisphere light has no beam: what it needs is which way is up, so
        // it carries the node local `+Y` where the others carry `-Z`.
        let direction = if light.kind == crate::light::LightKind::Hemisphere {
            basis.mul_vec3(Vec3::Y).normalize_or(Vec3::Y)
        } else {
            basis.mul_vec3(Vec3::NEG_Z).normalize_or(Vec3::NEG_Z)
        };
        // The cone and size slots are free for a hemisphere light, so the
        // ground colour rides in them.
        let params = if light.kind == crate::light::LightKind::Hemisphere {
            [
                light.ground_color.x,
                light.ground_color.y,
                light.ground_color.z,
                0.0,
            ]
        } else {
            [
                light.inner_cone_angle.cos(),
                light.outer_cone_angle.cos(),
                light.size.0,
                light.size.1,
            ]
        };
        Self {
            position: position.extend(light.kind as u32 as f32).to_array(),
            direction: direction.extend(light.range).to_array(),
            color: light.color.extend(light.intensity).to_array(),
            params,
            shadow: [-1.0, 0.0, light.shadow_bias, light.shadow_normal_bias],
            shadow_extra: [light.shadow_strength, 0.0, 0.0, 0.0],
        }
    }
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct LightsUniform {
    pub lights: [LightUniform; MAX_LIGHTS],
}

impl Default for LightsUniform {
    fn default() -> Self {
        Self::zeroed()
    }
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct MaterialUniform {
    pub base_color: [f32; 4],
    /// `xyz` = emissive colour, `w` = emissive intensity.
    pub emissive: [f32; 4],
    /// `x` = metallic, `y` = roughness, `z` = reflectance, `w` = shininess.
    pub params0: [f32; 4],
    /// `x` = normal scale, `y` = occlusion strength, `z` = alpha cutoff, `w` = shading model.
    pub params1: [f32; 4],
    /// `xyz` = specular colour, `w` = alpha mode.
    pub specular: [f32; 4],
    /// `xy` = uv scale, `zw` = uv offset.
    pub uv_transform: [f32; 4],
    /// Texture presence flags: base colour, normal, metallic-roughness, emissive.
    pub texture_flags: [f32; 4],
    /// `x` = occlusion map flag, `y` = custom map flag, `z` = height map flag, `w` = lightmap flag.
    pub texture_flags2: [f32; 4],
    /// Free parameters for custom shaders.
    pub custom0: [f32; 4],
    pub custom1: [f32; 4],
    pub custom2: [f32; 4],
    pub custom3: [f32; 4],
    /// `x` = clearcoat, `y` = clearcoat roughness, `z` = anisotropy, `w` = grain angle.
    pub extended0: [f32; 4],
    /// `xyz` = sheen colour, `w` = sheen roughness.
    pub extended1: [f32; 4],
    /// `x` = transmission, `y` = index of refraction, `z` = thickness, `w` reserved.
    pub extended2: [f32; 4],
    /// `x` = iridescence, `y` = film index of refraction, `z` = film thickness
    /// in nanometres, `w` reserved.
    pub extended3: [f32; 4],
    /// `x` = parallax scale, `y` = parallax steps, `z` = displacement scale, `w` = displacement bias.
    pub extended4: [f32; 4],
    /// `xyz` = translucency colour, `w` = translucency strength.
    pub extended5: [f32; 4],
    /// `xyz` = subsurface scatter colour, `w` = subsurface strength.
    pub extended6: [f32; 4],
    /// `x` = subsurface radius, `y` = lightmap intensity, `zw` reserved.
    pub extended7: [f32; 4],
}

impl Default for MaterialUniform {
    fn default() -> Self {
        Self::zeroed()
    }
}

impl From<&Material> for MaterialUniform {
    fn from(material: &Material) -> Self {
        let flag = |value: bool| if value { 1.0 } else { 0.0 };
        Self {
            base_color: material.base_color.to_array(),
            emissive: material
                .emissive
                .extend(material.emissive_intensity)
                .to_array(),
            params0: [
                material.metallic,
                material.roughness.clamp(0.015, 1.0),
                material.reflectance,
                material.shininess.max(1.0),
            ],
            params1: [
                material.normal_scale,
                material.occlusion_strength,
                material.alpha_cutoff,
                material.shading as u32 as f32,
            ],
            specular: material
                .specular
                .extend(material.alpha_mode as u32 as f32)
                .to_array(),
            uv_transform: [
                material.uv_scale.x,
                material.uv_scale.y,
                material.uv_offset.x,
                material.uv_offset.y,
            ],
            texture_flags: [
                flag(material.textures.base_color.is_some()),
                flag(material.textures.normal.is_some()),
                flag(material.textures.metallic_roughness.is_some()),
                flag(material.textures.emissive.is_some()),
            ],
            texture_flags2: [
                flag(material.textures.occlusion.is_some()),
                flag(material.textures.custom.is_some()),
                flag(material.textures.height.is_some()),
                flag(material.textures.lightmap.is_some()),
            ],
            custom0: [material.custom[0], material.custom[1], material.custom[2], material.custom[3]],
            custom1: [material.custom[4], material.custom[5], material.custom[6], material.custom[7]],
            custom2: [material.custom[8], material.custom[9], material.custom[10], material.custom[11]],
            custom3: [material.custom[12], material.custom[13], material.custom[14], material.custom[15]],
            extended0: [
                material.clearcoat,
                material.clearcoat_roughness,
                material.anisotropy,
                material.anisotropy_rotation,
            ],
            extended1: [
                material.sheen.x,
                material.sheen.y,
                material.sheen.z,
                material.sheen_roughness,
            ],
            extended2: [
                material.transmission,
                material.ior,
                material.thickness,
                0.0,
            ],
            extended3: [
                material.iridescence,
                material.iridescence_ior,
                material.iridescence_thickness,
                0.0,
            ],
            extended4: [
                material.parallax_scale.max(0.0),
                material.parallax_steps.clamp(4, 64) as f32,
                material.displacement_scale,
                material.displacement_bias,
            ],
            extended5: [
                material.translucency_color.x,
                material.translucency_color.y,
                material.translucency_color.z,
                material.translucency.clamp(0.0, 1.0),
            ],
            extended6: [
                material.subsurface_color.x,
                material.subsurface_color.y,
                material.subsurface_color.z,
                material.subsurface.clamp(0.0, 1.0),
            ],
            extended7: [
                material.subsurface_radius.clamp(0.05, 2.0),
                material.lightmap_intensity.max(0.0),
                0.0,
                0.0,
            ],
        }
    }
}

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct ObjectUniform {
    pub model: [[f32; 4]; 4],
    /// Inverse transpose of the model matrix, padded to `mat4` for alignment.
    pub normal_matrix: [[f32; 4]; 4],
    /// `x` = receives shadows (0 or 1), `yzw` reserved.
    pub flags: [f32; 4],
    /// Indices of the lights that reach the object, 8 bits each, four per
    /// word (see [`ObjectLights`]).
    pub lights: [u32; 4],
    /// `x` = light count + 1, or 0 for every light; `yzw` reserved.
    pub light_info: [u32; 4],
}

/// Most lights one object is shaded with; matches the 16 indices that fit in
/// `ObjectUniform::lights`.
pub const MAX_OBJECT_LIGHTS: usize = 16;

/// The lights one draw is shaded with.
///
/// A forward pass that loops over every light in the scene for every pixel
/// costs lights x pixels, which on a mobile GPU is most of the frame once a
/// house has a lamp per room. Most of those lights cannot reach a given mesh
/// (their range ends long before it), so each draw gets the list of lights
/// whose range overlaps its bounding sphere. Lights without a range
/// (directional, ambient, hemisphere, or a point light with range 0) reach
/// everything and are always listed.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct ObjectLights {
    pub packed: [u32; 4],
    /// Count + 1; 0 = shade with every light.
    pub info: u32,
}

impl ObjectLights {
    /// Shade with every light in the buffer.
    pub const ALL: Self = Self { packed: [0; 4], info: 0 };

    /// Picks the lights that reach a sphere. Falls back to every light when
    /// the bounds are unknown or the buffer has more lights than an index
    /// can address; past `MAX_OBJECT_LIGHTS` reaching lights, the weakest
    /// local ones at the sphere are dropped.
    pub fn select(lights: &[LightUniform], center: Vec3, radius: f32) -> Self {
        if !radius.is_finite() || lights.len() > 256 {
            return Self::ALL;
        }
        if lights.len() <= MAX_OBJECT_LIGHTS && lights.iter().all(|l| !is_local(l)) {
            // Nothing to cull: skip the list.
            return Self::ALL;
        }
        let mut global: [u8; MAX_OBJECT_LIGHTS] = [0; MAX_OBJECT_LIGHTS];
        let mut global_count = 0usize;
        let mut local: Vec<(f32, u8)> = Vec::new();
        for (index, light) in lights.iter().enumerate() {
            if !is_local(light) {
                if global_count == MAX_OBJECT_LIGHTS {
                    return Self::ALL;
                }
                global[global_count] = index as u8;
                global_count += 1;
                continue;
            }
            let position = Vec3::new(light.position[0], light.position[1], light.position[2]);
            let range = light.direction[3];
            let gap = (position - center).length() - radius;
            if gap >= range || light.color[3] <= 0.0 {
                continue;
            }
            // Brightness at the nearest point of the sphere, for ranking only.
            let near = gap.max(0.5);
            local.push((light.color[3] / (near * near), index as u8));
        }
        let room = MAX_OBJECT_LIGHTS - global_count;
        if local.len() > room {
            local.sort_by(|a, b| b.0.total_cmp(&a.0));
            local.truncate(room);
        }
        let mut result = Self::default();
        let indices = global[..global_count].iter().copied().chain(local.iter().map(|(_, i)| *i));
        let mut count = 0usize;
        for (slot, index) in indices.enumerate() {
            result.packed[slot / 4] |= (index as u32) << ((slot % 4) * 8);
            count += 1;
        }
        result.info = count as u32 + 1;
        result
    }
}

/// Lights with a finite range: point, spot and area lights with range > 0.
fn is_local(light: &LightUniform) -> bool {
    let kind = light.position[3];
    (kind == 1.0 || kind == 2.0 || kind == 3.0) && light.direction[3] > 0.0
}

impl Default for ObjectUniform {
    fn default() -> Self {
        Self {
            model: Mat4::IDENTITY.to_cols_array_2d(),
            normal_matrix: Mat4::IDENTITY.to_cols_array_2d(),
            flags: [1.0, 0.0, 0.0, 0.0],
            lights: [0; 4],
            light_info: [0; 4],
        }
    }
}

impl ObjectUniform {
    pub fn new(model: &Mat4, receive_shadow: bool) -> Self {
        Self::with_lights(model, receive_shadow, ObjectLights::ALL)
    }

    pub fn with_lights(model: &Mat4, receive_shadow: bool, lights: ObjectLights) -> Self {
        let normal = Mat3::from_mat4(*model).inverse().transpose();
        Self {
            model: model.to_cols_array_2d(),
            normal_matrix: Mat4::from_cols(
                normal.x_axis.extend(0.0),
                normal.y_axis.extend(0.0),
                normal.z_axis.extend(0.0),
                Vec4::W,
            )
            .to_cols_array_2d(),
            flags: [if receive_shadow { 1.0 } else { 0.0 }, 0.0, 0.0, 0.0],
            lights: lights.packed,
            light_info: [lights.info, 0, 0, 0],
        }
    }
}

/// Shadow map layers available per frame; matches `MAX_SHADOW_LAYERS` in the shader.
pub const MAX_SHADOW_LAYERS: usize = 16;

/// Maximum cascades for one directional light.
pub const MAX_CASCADES: usize = 4;

/// Everything the lighting shader needs to sample the shadow map array.
#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct ShadowUniform {
    /// World to shadow clip space, one per shadow map layer.
    pub matrices: [[[f32; 4]; 4]; MAX_SHADOW_LAYERS],
    /// View space far distance of each directional cascade.
    pub cascade_splits: [f32; 4],
    /// `x` = texel size (1 / map size), `y` = PCF radius in texels, `z` = cascade blend width (0..1), `w` = enabled.
    pub params: [f32; 4],
    /// World space size of one shadow texel for each layer, used to scale the normal bias.
    pub texel_world: [[f32; 4]; MAX_SHADOW_LAYERS / 4],
    /// `x` = PCSS enabled, `y` = light size, `z` = max filter radius (texels), `w` = blocker search radius (texels).
    pub pcss: [f32; 4],
}

impl Default for ShadowUniform {
    fn default() -> Self {
        Self::zeroed()
    }
}

/// View-projection used while rendering one shadow map layer.
#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct ShadowPassUniform {
    pub view_projection: [[f32; 4]; 4],
}

/// SSAO kernel size; matches `MAX_SSAO_SAMPLES` in the shader.
pub const MAX_SSAO_SAMPLES: usize = 32;

#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable)]
pub struct SsaoUniform {
    pub projection: [[f32; 4]; 4],
    /// Hemisphere samples in tangent space (`xyz`), `w` unused.
    pub kernel: [[f32; 4]; MAX_SSAO_SAMPLES],
    /// `x` = radius, `y` = bias, `z` = intensity (power), `w` = sample count.
    pub params: [f32; 4],
    /// `xy` = noise uv scale (target size / noise size), `zw` = texel size of the AO target.
    pub noise: [f32; 4],
}

/// Parameters of one bilateral blur pass.
#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable, Default)]
pub struct BlurUniform {
    /// `xy` = texel step (direction scaled by texel size), `z` = depth sharpness, `w` unused.
    pub params: [f32; 4],
}
/// Parameters shared by the post-processing passes.
#[repr(C)]
#[derive(Debug, Clone, Copy, Pod, Zeroable, Default)]
pub struct PostUniform {
    /// `x` = exposure, `y` = tone mapping operator, `z` = bloom intensity, `w` = bloom threshold.
    pub params: [f32; 4],
    /// `xy` = texel size of the source texture, `zw` = blur direction.
    pub texel: [f32; 4],
    /// `x` = vignette strength, `y` = vignette softness, `z` = film grain,
    /// `w` = seconds, so the grain moves instead of sitting still.
    pub grade: [f32; 4],
    /// `x` = saturation, `y` = contrast, `z` = brightness, `w` = colour LUT strength.
    pub grade2: [f32; 4],
    /// `x` = chromatic aberration strength, `yzw` reserved.
    pub grade3: [f32; 4],
}

/// Shading model helper used when sorting draw calls.
pub fn shading_sort_key(model: ShadingModel) -> u32 {
    model as u32
}

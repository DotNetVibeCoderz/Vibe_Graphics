// Volumetric lighting and fog (god rays): ray-marches through participating
// media against the scene depth and shadow maps using Henyey-Greenstein Mie
// scattering, then composites transmittance and in-scattering onto the HDR image.

struct VolumetricUniform {
    camera_world: mat4x4<f32>,
    inverse_projection: mat4x4<f32>,
    // x = density, y = anisotropy (g), z = intensity, w = steps
    params0: vec4<f32>,
    // x = max_distance, y = height_falloff, zw = half-res texel size
    params1: vec4<f32>,
    // xyz = fog scattering colour tint, w = ambient fog term
    fog_color: vec4<f32>,
};

@group(1) @binding(0) var hdr_texture: texture_2d<f32>;
@group(1) @binding(1) var gbuffer_texture: texture_2d<f32>;
@group(1) @binding(2) var linear_sampler: sampler;
@group(1) @binding(3) var<uniform> vol: VolumetricUniform;

struct FullscreenVertex {
    @builtin(position) clip_position: vec4<f32>,
    @location(0) uv: vec2<f32>,
};

@vertex
fn vs_fullscreen(@builtin(vertex_index) index: u32) -> FullscreenVertex {
    let x = f32((index << 1u) & 2u);
    let y = f32(index & 2u);
    var out: FullscreenVertex;
    out.uv = vec2<f32>(x, 1.0 - y);
    out.clip_position = vec4<f32>(x * 2.0 - 1.0, y * 2.0 - 1.0, 0.0, 1.0);
    return out;
}

fn vol_load_depth(uv: vec2<f32>) -> f32 {
    let size = vec2<f32>(textureDimensions(gbuffer_texture, 0));
    let pixel = clamp(vec2<i32>(uv * size), vec2<i32>(0), vec2<i32>(size) - vec2<i32>(1));
    return textureLoad(gbuffer_texture, pixel, 0).w;
}

/// Henyey-Greenstein phase function for anisotropic Mie scattering (god rays).
fn henyey_greenstein(cos_theta: f32, g: f32) -> f32 {
    let g2 = g * g;
    let denom = max(1.0 + g2 - 2.0 * g * cos_theta, 1.0e-4);
    return (1.0 - g2) / (4.0 * PI * denom * sqrt(denom));
}

/// Interleaved gradient noise for banding-free ray-march jitter.
fn interleaved_gradient_noise(pixel: vec2<f32>) -> f32 {
    return fract(52.9829189 * fract(dot(pixel, vec2<f32>(0.06711056, 0.00583715))));
}

/// Fast single-tap shadow lookup for volumetric ray marching.
fn vol_shadow_visibility(light: Light, world_pos: vec3<f32>, view_depth: f32) -> f32 {
    if (shadows.params.w < 0.5 || light.shadow.x < 0.0) {
        return 1.0;
    }
    let kind = light.position.w;
    var layer = i32(light.shadow.x);
    let cascades = i32(light.shadow.y);
    if (kind == LIGHT_POINT) {
        let delta = world_pos - light.position.xyz;
        let mag = abs(delta);
        var face = 0;
        if (mag.x >= mag.y && mag.x >= mag.z) {
            face = select(1, 0, delta.x > 0.0);
        } else if (mag.y >= mag.z) {
            face = select(3, 2, delta.y > 0.0);
        } else {
            face = select(5, 4, delta.z > 0.0);
        }
        layer = layer + face;
    } else if (kind == LIGHT_DIRECTIONAL) {
        let last_split = shadows.cascade_splits[max(cascades - 1, 0)];
        if (view_depth > last_split) {
            return 1.0;
        }
        var cascade = 0;
        for (var c: i32 = 0; c < cascades - 1; c = c + 1) {
            if (view_depth > shadows.cascade_splits[c]) {
                cascade = c + 1;
            }
        }
        layer = layer + cascade;
    }
    let clip = shadows.matrices[layer] * vec4<f32>(world_pos, 1.0);
    let ndc = clip.xyz / clip.w;
    let uv = vec2<f32>(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
    if (any(uv < vec2<f32>(0.0)) || any(uv > vec2<f32>(1.0)) || ndc.z < 0.0 || ndc.z > 1.0) {
        return 1.0;
    }
    return textureSampleCompareLevel(shadow_map, shadow_sampler, uv, layer, ndc.z - light.shadow.z);
}

@fragment
fn fs_volumetric_march(input: FullscreenVertex) -> @location(0) vec4<f32> {
    let ndc = vec4<f32>(input.uv.x * 2.0 - 1.0, 1.0 - input.uv.y * 2.0, 1.0, 1.0);
    let unprojected = vol.inverse_projection * ndc;
    let ray_view = normalize(unprojected.xyz / unprojected.w);
    let ray_world = normalize((vol.camera_world * vec4<f32>(ray_view, 0.0)).xyz);
    let origin = frame.camera_position.xyz;

    let max_dist = max(vol.params1.x, 1.0);
    let scene_z = vol_load_depth(input.uv);
    // Convert linear view-Z depth to ray distance along ray_view.
    var march_dist = max_dist;
    if (scene_z > 0.0) {
        let ray_dist = scene_z / max(-ray_view.z, 1.0e-4);
        march_dist = min(ray_dist, max_dist);
    }

    let steps = clamp(i32(vol.params0.w), 8, 128);
    let step_len = march_dist / f32(steps);
    let jitter = interleaved_gradient_noise(input.clip_position.xy);
    let base_density = max(vol.params0.x, 0.0);
    let g = clamp(vol.params0.y, -0.9, 0.95);
    let height_falloff = max(vol.params1.y, 0.0);
    let light_count = min(u32(frame.misc.x), 32u);

    var scattered = vec3<f32>(0.0);
    var transmittance = 1.0;

    for (var s: i32 = 0; s < steps; s = s + 1) {
        let t = (f32(s) + jitter) * step_len;
        let sample_pos = origin + ray_world * t;
        let sample_view_z = -ray_view.z * t;
        let local_density = base_density * exp(-max(sample_pos.y, 0.0) * height_falloff);
        if (local_density <= 1.0e-5) {
            continue;
        }

        var step_light = frame.ambient.rgb * frame.ambient.w * vol.fog_color.w;
        for (var i: u32 = 0u; i < light_count; i = i + 1u) {
            let light = light_buffer.lights[i];
            let kind = light.position.w;
            if (kind == LIGHT_AMBIENT || kind == LIGHT_HEMISPHERE) {
                continue;
            }
            var to_light = -normalize(light.direction.xyz);
            var atten = 1.0;
            if (kind == LIGHT_POINT || kind == LIGHT_SPOT || kind == LIGHT_AREA) {
                let delta = light.position.xyz - sample_pos;
                let dist = length(delta);
                if (dist < 1.0e-4) {
                    continue;
                }
                to_light = delta / dist;
                atten = distance_attenuation(dist, light.direction.w);
                if (kind == LIGHT_SPOT) {
                    let cos_a = dot(normalize(light.direction.xyz), -to_light);
                    let spot = clamp((cos_a - light.params.y) / max(light.params.x - light.params.y, 1.0e-4), 0.0, 1.0);
                    atten = atten * spot * spot;
                }
            }
            if (atten <= 1.0e-5) {
                continue;
            }
            let vis = vol_shadow_visibility(light, sample_pos, sample_view_z);
            if (vis <= 0.0) {
                continue;
            }
            // Light travels along -to_light; phase angle is between view ray and light propagation.
            let cos_theta = dot(ray_world, to_light);
            let phase = henyey_greenstein(cos_theta, g);
            step_light = step_light + light.color.rgb * light.color.w * atten * vis * phase;
        }

        let extinction = local_density * step_len;
        let step_trans = exp(-extinction);
        // Energy-conserving integration over the step segment.
        let integ = (1.0 - step_trans) / max(local_density, 1.0e-5);
        scattered = scattered + transmittance * step_light * local_density * integ;
        transmittance = transmittance * step_trans;
        if (transmittance < 0.01) {
            break;
        }
    }

    return vec4<f32>(scattered * vol.fog_color.rgb * vol.params0.z, transmittance);
}

@fragment
fn fs_volumetric_composite(input: FullscreenVertex) -> @location(0) vec4<f32> {
    let scene = textureSampleLevel(hdr_texture, linear_sampler, input.uv, 0.0);
    let texel = vol.params1.zw;
    // 5-tap spatial smoothing over the half-res volumetric buffer to dissolve
    // the interleaved-gradient-noise jitter into silky light shafts.
    var v = textureSampleLevel(gbuffer_texture, linear_sampler, input.uv, 0.0) * 0.4;
    v = v + textureSampleLevel(gbuffer_texture, linear_sampler, input.uv + vec2<f32>(texel.x, 0.0), 0.0) * 0.15;
    v = v + textureSampleLevel(gbuffer_texture, linear_sampler, input.uv - vec2<f32>(texel.x, 0.0), 0.0) * 0.15;
    v = v + textureSampleLevel(gbuffer_texture, linear_sampler, input.uv + vec2<f32>(0.0, texel.y), 0.0) * 0.15;
    v = v + textureSampleLevel(gbuffer_texture, linear_sampler, input.uv - vec2<f32>(0.0, texel.y), 0.0) * 0.15;
    let transmittance = clamp(v.a, 0.0, 1.0);
    return vec4<f32>(scene.rgb * transmittance + v.rgb, scene.a);
}

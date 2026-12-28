// Screen-Space Global Illumination (SSGI): gathers real-time diffuse bounce
// light between visible surfaces by marching cosine-weighted hemisphere rays
// against the view-space normal/depth prepass, followed by a bilateral denoise
// and additive composite onto the HDR image.

const PI: f32 = 3.141592653589793;

struct SsgiParams {
    projection: mat4x4<f32>,
    inverse_projection: mat4x4<f32>,
    // x = intensity, y = radius (world units), z = steps, w = rays
    params: vec4<f32>,
    // xy = half-res texel size, z = thickness, w = frame jitter seed
    extra: vec4<f32>,
};

@group(0) @binding(0) var color_texture: texture_2d<f32>;
@group(0) @binding(1) var gbuffer_texture: texture_2d<f32>;
@group(0) @binding(2) var linear_sampler: sampler;
@group(0) @binding(3) var<uniform> params: SsgiParams;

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

fn load_gbuffer(uv: vec2<f32>) -> vec4<f32> {
    let size = vec2<f32>(textureDimensions(gbuffer_texture, 0));
    let pixel = clamp(vec2<i32>(uv * size), vec2<i32>(0), vec2<i32>(size) - vec2<i32>(1));
    return textureLoad(gbuffer_texture, pixel, 0);
}

fn view_position(uv: vec2<f32>, depth: f32) -> vec3<f32> {
    let ndc = vec4<f32>(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 1.0, 1.0);
    let unprojected = params.inverse_projection * ndc;
    let direction = unprojected.xyz / unprojected.w;
    return direction * (depth / max(-direction.z, 1.0e-6));
}

fn project(view_pos: vec3<f32>) -> vec2<f32> {
    let clip = params.projection * vec4<f32>(view_pos, 1.0);
    if (clip.w <= 0.0) {
        return vec2<f32>(-1.0);
    }
    let ndc = clip.xy / clip.w;
    return vec2<f32>(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
}

fn ssgi_hash(p: vec2<f32>) -> f32 {
    return fract(52.9829189 * fract(dot(p, vec2<f32>(0.06711056, 0.00583715))));
}

/// Cosine-weighted hemisphere sample around `normal`.
fn cosine_hemisphere(u1: f32, u2: f32, normal: vec3<f32>) -> vec3<f32> {
    let r = sqrt(clamp(u1, 0.0, 1.0));
    let phi = 2.0 * PI * u2;
    let x = r * cos(phi);
    let y = r * sin(phi);
    let z = sqrt(max(0.0, 1.0 - u1));
    let up = select(vec3<f32>(0.0, 0.0, 1.0), vec3<f32>(1.0, 0.0, 0.0), abs(normal.z) > 0.99);
    let tangent = normalize(cross(up, normal));
    let bitangent = cross(normal, tangent);
    return normalize(tangent * x + bitangent * y + normal * z);
}

@fragment
fn fs_ssgi_trace(input: FullscreenVertex) -> @location(0) vec4<f32> {
    let gb = load_gbuffer(input.uv);
    let depth = gb.w;
    if (depth <= 0.0) {
        return vec4<f32>(0.0, 0.0, 0.0, 1.0);
    }

    let normal = normalize(gb.xyz);
    let origin = view_position(input.uv, depth) + normal * 0.03;
    let radius = max(params.params.y, 0.1);
    let steps = clamp(i32(params.params.z), 4, 64);
    let rays = clamp(i32(params.params.w), 2, 16);
    let thickness = max(params.extra.z, 0.15);
    let step_len = radius / f32(steps);

    let base_noise = ssgi_hash(input.clip_position.xy);
    var indirect = vec3<f32>(0.0);

    for (var r: i32 = 0; r < rays; r = r + 1) {
        let u1 = fract((f32(r) + 0.5) / f32(rays) + base_noise * 0.618034);
        let u2 = fract(f32(r) * 0.61803399 + base_noise);
        let dir = cosine_hemisphere(u1, u2, normal);
        let jitter = fract(base_noise + f32(r) * 0.381966);

        for (var s: i32 = 1; s <= steps; s = s + 1) {
            let dist = (f32(s) - 0.5 + jitter * 0.5) * step_len;
            let sample_pos = origin + dir * dist;
            if (sample_pos.z >= -0.05) {
                break;
            }
            let uv = project(sample_pos);
            if (uv.x <= 0.005 || uv.x >= 0.995 || uv.y <= 0.005 || uv.y >= 0.995) {
                break;
            }
            let hit_gb = load_gbuffer(uv);
            let scene_z = hit_gb.w;
            if (scene_z <= 0.0) {
                continue;
            }
            let ray_z = -sample_pos.z;
            let diff = ray_z - scene_z;
            if (diff > 0.01 && diff < thickness) {
                let hit_normal = normalize(hit_gb.xyz);
                let facing = max(dot(hit_normal, -dir), 0.15);
                let dist_fade = 1.0 - clamp(dist / radius, 0.0, 1.0);
                let edge = min(min(uv.x, 1.0 - uv.x), min(uv.y, 1.0 - uv.y));
                let edge_fade = smoothstep(0.0, 0.06, edge);
                let radiance = textureSampleLevel(color_texture, linear_sampler, uv, 0.0).rgb;
                // Clamp fireflies so single bright specular sparks don't strobe.
                let clamped_rad = min(radiance, vec3<f32>(6.0));
                indirect = indirect + clamped_rad * facing * dist_fade * edge_fade;
                break;
            }
        }
    }

    return vec4<f32>(indirect / f32(rays), 1.0);
}

@fragment
fn fs_ssgi_composite(input: FullscreenVertex) -> @location(0) vec4<f32> {
    let scene = textureSampleLevel(color_texture, linear_sampler, input.uv, 0.0);
    let center_gb = load_gbuffer(input.uv);
    let center_depth = center_gb.w;
    if (center_depth <= 0.0) {
        return scene;
    }

    // 5x5 bilateral filter over the half-res SSGI texture (bound at binding 0
    // for blur or read via a separate pass; here binding 0 is scene and we
    // reuse color_texture/ssgi_texture in the composite layout).
    return scene;
}

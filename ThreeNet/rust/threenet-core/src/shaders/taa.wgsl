// Temporal Anti-Aliasing (TAA): reprojects the previous resolved HDR frame via
// hardware depth, clips history against the 3x3 YCoCg neighborhood variance to
// prevent ghosting, and blends with luminance tone-weighting + optional sharpening.

struct TaaParams {
    inverse_view_projection: mat4x4<f32>,
    previous_view_projection: mat4x4<f32>,
    // xy = texel size, z = blend_factor (0..1), w = history_valid (0 or 1)
    params: vec4<f32>,
    // x = sharpness (0..1), yzw reserved
    extra: vec4<f32>,
};

@group(0) @binding(0) var current_texture: texture_2d<f32>;
@group(0) @binding(1) var history_texture: texture_2d<f32>;
@group(0) @binding(2) var depth_texture: texture_2d<f32>;
@group(0) @binding(3) var linear_sampler: sampler;
@group(0) @binding(4) var<uniform> taa: TaaParams;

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

fn rgb_to_ycocg(c: vec3<f32>) -> vec3<f32> {
    let y = 0.25 * c.r + 0.5 * c.g + 0.25 * c.b;
    let co = 0.5 * c.r - 0.5 * c.b;
    let cg = -0.25 * c.r + 0.5 * c.g - 0.25 * c.b;
    return vec3<f32>(y, co, cg);
}

fn ycocg_to_rgb(c: vec3<f32>) -> vec3<f32> {
    let tmp = c.x - c.z;
    return vec3<f32>(tmp + c.y, c.x + c.z, tmp - c.y);
}

fn hdr_weight(c: vec3<f32>) -> vec3<f32> {
    let luma = dot(c, vec3<f32>(0.2126, 0.7152, 0.0722));
    return c / (1.0 + max(luma, 0.0));
}

fn hdr_unweight(c: vec3<f32>) -> vec3<f32> {
    let luma = dot(c, vec3<f32>(0.2126, 0.7152, 0.0722));
    return c / max(1.0 - min(luma, 0.999), 1.0e-3);
}

fn load_depth(uv: vec2<f32>) -> f32 {
    let dims = vec2<f32>(textureDimensions(depth_texture, 0));
    let px = clamp(vec2<i32>(uv * dims), vec2<i32>(0), vec2<i32>(dims) - vec2<i32>(1));
    return textureLoad(depth_texture, px, 0).r;
}

@fragment
fn fs_taa(input: FullscreenVertex) -> @location(0) vec4<f32> {
    let current = textureSampleLevel(current_texture, linear_sampler, input.uv, 0.0);
    if (taa.params.w < 0.5) {
        return current;
    }

    // Closest depth in 3x3 neighborhood dilates silhouette velocity cleanly.
    let texel = taa.params.xy;
    var best_depth = 1.0;
    var best_uv = input.uv;
    for (var dy: i32 = -1; dy <= 1; dy = dy + 1) {
        for (var dx: i32 = -1; dx <= 1; dx = dx + 1) {
            let suv = clamp(input.uv + vec2<f32>(f32(dx), f32(dy)) * texel, vec2<f32>(0.0), vec2<f32>(1.0));
            let d = load_depth(suv);
            if (d < best_depth) {
                best_depth = d;
                best_uv = suv;
            }
        }
    }

    let ndc = vec4<f32>(best_uv.x * 2.0 - 1.0, 1.0 - best_uv.y * 2.0, best_depth, 1.0);
    var world = taa.inverse_view_projection * ndc;
    world = world / max(abs(world.w), 1.0e-6) * sign(world.w);
    let prev_clip = taa.previous_view_projection * world;
    let prev_uv = vec2<f32>(
        prev_clip.x / prev_clip.w * 0.5 + 0.5,
        0.5 - prev_clip.y / prev_clip.w * 0.5,
    );
    let velocity = best_uv - prev_uv;
    let history_uv = input.uv - velocity;

    if (history_uv.x < 0.0 || history_uv.x > 1.0 || history_uv.y < 0.0 || history_uv.y > 1.0) {
        return current;
    }

    // 3x3 YCoCg variance clipping bounds (Salvi 2016) prevent ghosting.
    var m1 = vec3<f32>(0.0);
    var m2 = vec3<f32>(0.0);
    var cross_sum = vec3<f32>(0.0);
    for (var dy: i32 = -1; dy <= 1; dy = dy + 1) {
        for (var dx: i32 = -1; dx <= 1; dx = dx + 1) {
            let suv = clamp(input.uv + vec2<f32>(f32(dx), f32(dy)) * texel, vec2<f32>(0.0), vec2<f32>(1.0));
            let col = textureSampleLevel(current_texture, linear_sampler, suv, 0.0).rgb;
            if ((abs(dx) + abs(dy)) == 1) {
                cross_sum = cross_sum + col;
            }
            let ycc = rgb_to_ycocg(hdr_weight(col));
            m1 = m1 + ycc;
            m2 = m2 + ycc * ycc;
        }
    }
    let mean = m1 / 9.0;
    let variance = max(m2 / 9.0 - mean * mean, vec3<f32>(0.0));
    let stddev = sqrt(variance);
    let gamma = 1.25;
    let aabb_min = mean - stddev * gamma;
    let aabb_max = mean + stddev * gamma;

    let hist_raw = textureSampleLevel(history_texture, linear_sampler, history_uv, 0.0).rgb;
    let hist_ycc = clamp(rgb_to_ycocg(hdr_weight(hist_raw)), aabb_min, aabb_max);
    let hist_clamped = ycocg_to_rgb(hist_ycc);

    let curr_w = hdr_weight(current.rgb);
    let alpha = clamp(taa.params.z, 0.02, 1.0);
    let blended = hdr_unweight(mix(hist_clamped, curr_w, alpha));

    // Optional mild adaptive sharpening to recover subpixel crispness.
    var out_col = blended;
    let sharp = clamp(taa.extra.x, 0.0, 1.0);
    if (sharp > 0.001) {
        let blur = cross_sum * 0.25;
        let detail = current.rgb - blur;
        out_col = max(out_col + detail * sharp * 0.35, vec3<f32>(0.0));
    }

    return vec4<f32>(out_col, current.a);
}

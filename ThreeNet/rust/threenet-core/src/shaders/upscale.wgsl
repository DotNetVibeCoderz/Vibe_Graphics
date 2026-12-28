// Smart upscaling shaders:
// 1. Bilinear fallback
// 2. FSR 1.0 EASU (Edge-Adaptive Spatial Upsampling: 12-tap directional gradient
//    estimation + anisotropic Lanczos2 filter + ringing clamp)
// 3. FSR 1.0 RCAS (Robust Contrast-Adaptive Sharpening)
// 4. Temporal Super Resolution (TAAU: subpixel accumulation of jittered low-res
//    frames into native resolution history with depth reprojection & YCoCg clamp)

struct UpscaleParams {
    inverse_view_projection: mat4x4<f32>,
    previous_view_projection: mat4x4<f32>,
    // xy = source (low-res) size, zw = output (native) size
    sizes: vec4<f32>,
    // x = sharpness (0..1), y = jitter_x (low-res px), z = jitter_y (low-res px), w = history_valid
    params: vec4<f32>,
};

@group(0) @binding(0) var src_texture: texture_2d<f32>;
@group(0) @binding(1) var history_texture: texture_2d<f32>;
@group(0) @binding(2) var depth_texture: texture_2d<f32>;
@group(0) @binding(3) var linear_sampler: sampler;
@group(0) @binding(4) var<uniform> up: UpscaleParams;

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

fn luma(c: vec3<f32>) -> f32 {
    return dot(c, vec3<f32>(0.2126, 0.7152, 0.0722));
}

fn sample_src(px: vec2<f32>) -> vec3<f32> {
    let uv = clamp((px + vec2<f32>(0.5)) / up.sizes.xy, vec2<f32>(0.0), vec2<f32>(1.0));
    return textureSampleLevel(src_texture, linear_sampler, uv, 0.0).rgb;
}

// ----------------------------------------------------------------- Bilinear

@fragment
fn fs_bilinear(input: FullscreenVertex) -> @location(0) vec4<f32> {
    return textureSampleLevel(src_texture, linear_sampler, input.uv, 0.0);
}

// ------------------------------------------------------------ FSR 1.0 EASU

/// Directional gradient accumulation from a 4-point cross around a texel.
fn easu_dir_len(
    b: f32, d: f32, e: f32, f: f32, h: f32,
    weight: f32,
    dir: ptr<function, vec2<f32>>,
    len_acc: ptr<function, f32>,
) {
    let dc = f - d;
    let dx = (f - e) + (e - d);
    let dy = (h - e) + (e - b);
    let max_x = max(abs(f - e), abs(e - d));
    let max_y = max(abs(h - e), abs(e - b));
    let len_x = clamp(abs(dc) / max(max_x, 1.0e-4), 0.0, 1.0);
    let len_y = clamp(abs(h - b) / max(max_y, 1.0e-4), 0.0, 1.0);
    *dir = *dir + vec2<f32>(dx, dy) * weight;
    *len_acc = *len_acc + (len_x * len_x + len_y * len_y) * 0.5 * weight;
}

/// Fast rational Lanczos2 approximation used by FidelityFX EASU.
fn easu_tap(
    offset: vec2<f32>,
    dir: vec2<f32>,
    stretch: vec2<f32>,
    lob: f32,
    clp: f32,
    col: vec3<f32>,
    acc: ptr<function, vec3<f32>>,
    w_sum: ptr<function, f32>,
) {
    // Rotate offset into edge-aligned coordinates and stretch along the edge.
    let v = vec2<f32>(
        offset.x * dir.x + offset.y * dir.y,
        -offset.x * dir.y + offset.y * dir.x,
    ) * stretch;
    let d2 = min(dot(v, v), clp);
    let w_b = 0.4 * d2 - 1.0;
    let w_a = lob * d2 - 1.0;
    let w = (w_b * w_b * (25.0 / 16.0) - (25.0 / 16.0 - 1.0)) * (w_a * w_a);
    *acc = *acc + col * w;
    *w_sum = *w_sum + w;
}

@fragment
fn fs_fsr_easu(input: FullscreenVertex) -> @location(0) vec4<f32> {
    // Source pixel coordinate corresponding to this native output pixel.
    let pp = input.uv * up.sizes.xy - vec2<f32>(0.5);
    let fp = floor(pp);
    let frac = pp - fp;

    // 12-tap EASU cross footprint:
    //       b c
    //     e f g h
    //     i j k l
    //       n o
    let cb = sample_src(fp + vec2<f32>(0.0, -1.0));
    let cc = sample_src(fp + vec2<f32>(1.0, -1.0));
    let ce = sample_src(fp + vec2<f32>(-1.0, 0.0));
    let cf = sample_src(fp + vec2<f32>(0.0, 0.0));
    let cg = sample_src(fp + vec2<f32>(1.0, 0.0));
    let ch = sample_src(fp + vec2<f32>(2.0, 0.0));
    let ci = sample_src(fp + vec2<f32>(-1.0, 1.0));
    let cj = sample_src(fp + vec2<f32>(0.0, 1.0));
    let ck = sample_src(fp + vec2<f32>(1.0, 1.0));
    let cl = sample_src(fp + vec2<f32>(2.0, 1.0));
    let cn = sample_src(fp + vec2<f32>(0.0, 2.0));
    let co = sample_src(fp + vec2<f32>(1.0, 2.0));

    let lb = luma(cb); let lc = luma(cc);
    let le = luma(ce); let lf = luma(cf); let lg = luma(cg); let lh = luma(ch);
    let li = luma(ci); let lj = luma(cj); let lk = luma(ck); let ll = luma(cl);
    let ln = luma(cn); let lo = luma(co);

    var dir = vec2<f32>(0.0);
    var len_acc = 0.0;
    easu_dir_len(lb, le, lf, lg, lj, (1.0 - frac.x) * (1.0 - frac.y), &dir, &len_acc);
    easu_dir_len(lc, lf, lg, lh, lk, frac.x * (1.0 - frac.y), &dir, &len_acc);
    easu_dir_len(lf, li, lj, lk, ln, (1.0 - frac.x) * frac.y, &dir, &len_acc);
    easu_dir_len(lg, lj, lk, ll, lo, frac.x * frac.y, &dir, &len_acc);

    let dir_len2 = dot(dir, dir);
    if (dir_len2 < 1.0e-5) {
        dir = vec2<f32>(1.0, 0.0);
    } else {
        dir = dir * inverseSqrt(dir_len2);
    }

    let len = clamp(len_acc, 0.0, 1.0);
    let stretch_factor = 1.0 / max(max(abs(dir.x), abs(dir.y)), 0.5);
    let stretch = vec2<f32>(
        1.0 + (stretch_factor - 1.0) * len,
        1.0 - 0.5 * len,
    );
    let lob = 0.5 + ((1.0 / 4.0 - 0.04) - 0.5) * len;
    let clp = 1.0 / lob;

    var acc = vec3<f32>(0.0);
    var w_sum = 0.0;
    easu_tap(vec2<f32>(0.0, -1.0) - frac, dir, stretch, lob, clp, cb, &acc, &w_sum);
    easu_tap(vec2<f32>(1.0, -1.0) - frac, dir, stretch, lob, clp, cc, &acc, &w_sum);
    easu_tap(vec2<f32>(-1.0, 0.0) - frac, dir, stretch, lob, clp, ce, &acc, &w_sum);
    easu_tap(vec2<f32>(0.0, 0.0) - frac, dir, stretch, lob, clp, cf, &acc, &w_sum);
    easu_tap(vec2<f32>(1.0, 0.0) - frac, dir, stretch, lob, clp, cg, &acc, &w_sum);
    easu_tap(vec2<f32>(2.0, 0.0) - frac, dir, stretch, lob, clp, ch, &acc, &w_sum);
    easu_tap(vec2<f32>(-1.0, 1.0) - frac, dir, stretch, lob, clp, ci, &acc, &w_sum);
    easu_tap(vec2<f32>(0.0, 1.0) - frac, dir, stretch, lob, clp, cj, &acc, &w_sum);
    easu_tap(vec2<f32>(1.0, 1.0) - frac, dir, stretch, lob, clp, ck, &acc, &w_sum);
    easu_tap(vec2<f32>(2.0, 1.0) - frac, dir, stretch, lob, clp, cl, &acc, &w_sum);
    easu_tap(vec2<f32>(0.0, 2.0) - frac, dir, stretch, lob, clp, cn, &acc, &w_sum);
    easu_tap(vec2<f32>(1.0, 2.0) - frac, dir, stretch, lob, clp, co, &acc, &w_sum);

    // Clamp against inner 2x2 neighborhood to eliminate negative-lobe ringing halos.
    let min4 = min(min(cf, cg), min(cj, ck));
    let max4 = max(max(cf, cg), max(cj, ck));
    let out_col = clamp(acc / max(w_sum, 1.0e-5), min4, max4);
    return vec4<f32>(out_col, 1.0);
}

// ------------------------------------------------------------ FSR 1.0 RCAS

@fragment
fn fs_fsr_rcas(input: FullscreenVertex) -> @location(0) vec4<f32> {
    let texel = vec2<f32>(1.0) / max(up.sizes.zw, vec2<f32>(1.0));
    let e = textureSampleLevel(src_texture, linear_sampler, input.uv, 0.0);
    let sharp = clamp(up.params.x, 0.0, 1.0);
    if (sharp <= 0.001) {
        return e;
    }

    let b = textureSampleLevel(src_texture, linear_sampler, clamp(input.uv + vec2<f32>(0.0, -texel.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0).rgb;
    let d = textureSampleLevel(src_texture, linear_sampler, clamp(input.uv + vec2<f32>(-texel.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0).rgb;
    let f = textureSampleLevel(src_texture, linear_sampler, clamp(input.uv + vec2<f32>(texel.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0).rgb;
    let h = textureSampleLevel(src_texture, linear_sampler, clamp(input.uv + vec2<f32>(0.0, texel.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0).rgb;

    let lb = luma(b);
    let ld = luma(d);
    let le = luma(e.rgb);
    let lf = luma(f);
    let lh = luma(h);

    let mn4 = min(min(lb, ld), min(lf, lh));
    let mx4 = max(max(lb, ld), max(lf, lh));
    let hit_min = mn4 / max(4.0 * mx4, 1.0e-4);
    let hit_max = (1.0 - mx4) / max(4.0 * mn4 - 4.0, -1.0e-4);
    let lobe = max(-hit_min, hit_max);
    // RCAS limits sharpening lobe to -0.1875 so high-contrast edges never ring.
    let w = clamp(lobe, -0.1875, 0.0) * sharp;

    let out_col = ((b + d + f + h) * w + e.rgb) / max(1.0 + 4.0 * w, 1.0e-4);
    return vec4<f32>(max(out_col, vec3<f32>(0.0)), e.a);
}

// --------------------------------------- Temporal Super Resolution (TAAU)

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

fn load_low_depth(uv: vec2<f32>) -> f32 {
    let dims = vec2<f32>(textureDimensions(depth_texture, 0));
    let px = clamp(vec2<i32>(uv * dims), vec2<i32>(0), vec2<i32>(dims) - vec2<i32>(1));
    return textureLoad(depth_texture, px, 0).r;
}

@fragment
fn fs_taau(input: FullscreenVertex) -> @location(0) vec4<f32> {
    let low_texel = vec2<f32>(1.0) / max(up.sizes.xy, vec2<f32>(1.0));
    // Un-jitter the low-res lookup so the sample lands at its true native subpixel coordinate.
    let jitter_uv = up.params.yz * low_texel;
    let unjittered_uv = clamp(input.uv - jitter_uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let current = textureSampleLevel(src_texture, linear_sampler, unjittered_uv, 0.0);

    if (up.params.w < 0.5) {
        return current;
    }

    let depth = load_low_depth(input.uv);
    let ndc = vec4<f32>(input.uv.x * 2.0 - 1.0, 1.0 - input.uv.y * 2.0, depth, 1.0);
    var world = up.inverse_view_projection * ndc;
    world = world / max(abs(world.w), 1.0e-6) * sign(world.w);
    let prev_clip = up.previous_view_projection * world;
    let prev_uv = vec2<f32>(
        prev_clip.x / prev_clip.w * 0.5 + 0.5,
        0.5 - prev_clip.y / prev_clip.w * 0.5,
    );

    if (prev_uv.x < 0.0 || prev_uv.x > 1.0 || prev_uv.y < 0.0 || prev_uv.y > 1.0) {
        return current;
    }

    // 3x3 low-res YCoCg neighborhood variance clamp prevents ghosting.
    var m1 = vec3<f32>(0.0);
    var m2 = vec3<f32>(0.0);
    for (var dy: i32 = -1; dy <= 1; dy = dy + 1) {
        for (var dx: i32 = -1; dx <= 1; dx = dx + 1) {
            let suv = clamp(unjittered_uv + vec2<f32>(f32(dx), f32(dy)) * low_texel, vec2<f32>(0.0), vec2<f32>(1.0));
            let col = textureSampleLevel(src_texture, linear_sampler, suv, 0.0).rgb;
            let ycc = rgb_to_ycocg(col);
            m1 = m1 + ycc;
            m2 = m2 + ycc * ycc;
        }
    }
    let mean = m1 / 9.0;
    let stddev = sqrt(max(m2 / 9.0 - mean * mean, vec3<f32>(0.0)));
    let hist_raw = textureSampleLevel(history_texture, linear_sampler, prev_uv, 0.0).rgb;
    let hist_clamped = ycocg_to_rgb(clamp(rgb_to_ycocg(hist_raw), mean - stddev * 1.25, mean + stddev * 1.25));

    // Distance from this native pixel to the nearest jittered low-res sample
    // weights how strongly the new sample updates the high-res pixel.
    let low_coord = input.uv * up.sizes.xy - vec2<f32>(0.5) - up.params.yz;
    let d = length(low_coord - round(low_coord));
    let sample_weight = clamp(0.08 + 0.16 * max(1.0 - d * 1.5, 0.0), 0.06, 0.25);
    return vec4<f32>(mix(hist_clamped, current.rgb, sample_weight), current.a);
}

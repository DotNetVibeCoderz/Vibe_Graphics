// Blitz.Net GPU: full-screen passes (upload blit, resolve/tonemap, post effects, light composite, present).
// Every effect mirrors the CPU implementation in Blitz.Net.Graphics.PostProcessing / Lighting so both
// paths look the same; byte quantisation is reproduced where the CPU truncates.

struct Post {
    // (dst width, dst height, src width, src height)
    size: vec4<f32>,
    p0: vec4<f32>,
    p1: vec4<f32>,
    p2: vec4<f32>,
};

@group(0) @binding(0) var<uniform> post: Post;
@group(1) @binding(0) var tex_a: texture_2d<f32>;
@group(1) @binding(1) var tex_b: texture_2d<f32>;
@group(1) @binding(2) var samp: sampler;

struct VsOut {
    @builtin(position) pos: vec4<f32>,
};

@vertex
fn vs_full(@builtin(vertex_index) vi: u32) -> VsOut {
    var out: VsOut;
    let x = f32((vi << 1u) & 2u);
    let y = f32(vi & 2u);
    out.pos = vec4<f32>(x * 2.0 - 1.0, 1.0 - y * 2.0, 0.0, 1.0);
    return out;
}

fn pixel(pos: vec4<f32>) -> vec2<i32> {
    return vec2<i32>(floor(pos.xy));
}

fn tonemap(c: vec3<f32>, mode: f32, exposure: f32) -> vec3<f32> {
    let x = max(c * exposure, vec3<f32>(0.0));
    if mode < 0.5 {
        return min(x, vec3<f32>(1.0));
    } else if mode < 1.5 {
        return x / (vec3<f32>(1.0) + x);
    }
    // ACES filmic fit (Narkowicz 2015).
    let a = 2.51;
    let b = 0.03;
    let cc = 2.43;
    let d = 0.59;
    let e = 0.14;
    return clamp((x * (a * x + b)) / (x * (cc * x + d) + e), vec3<f32>(0.0), vec3<f32>(1.0));
}

// Copies tex_a 1:1 (used to move uploaded LDR pixels into the HDR target).
@fragment
fn fs_copy(in: VsOut) -> @location(0) vec4<f32> {
    return textureLoad(tex_a, pixel(in.pos), 0);
}

// HDR -> LDR resolve. p0 = (mode, exposure).
@fragment
fn fs_resolve(in: VsOut) -> @location(0) vec4<f32> {
    let c = textureLoad(tex_a, pixel(in.pos), 0);
    return vec4<f32>(tonemap(c.rgb, post.p0.x, post.p0.y), clamp(c.a, 0.0, 1.0));
}

// VignetteEffect. p0 = (strength, radius).
@fragment
fn fs_vignette(in: VsOut) -> @location(0) vec4<f32> {
    let p = pixel(in.pos);
    let c = textureLoad(tex_a, p, 0);
    let w = post.size.x;
    let h = post.size.y;
    let dx = (f32(p.x) / w - 0.5) * 2.0;
    let dy = (f32(p.y) / h - 0.5) * 2.0;
    let d = sqrt(dx * dx + dy * dy) / 1.4142;
    let r = post.p0.y * 0.7071;
    let k = clamp((d - r) / (1.0 - r), 0.0, 1.0);
    let s = floor(255.0 * (1.0 - post.p0.x * k * k)) / 255.0;
    return vec4<f32>(c.rgb * s, c.a);
}

// ColorGradeEffect. p0 = (brightness, contrast, saturation), p1 = tint rgb (0..1).
@fragment
fn fs_grade(in: VsOut) -> @location(0) vec4<f32> {
    let c = textureLoad(tex_a, pixel(in.pos), 0);
    let i = round(clamp(c.rgb, vec3<f32>(0.0), vec3<f32>(1.0)) * 255.0);
    var v = clamp(floor(((i / 255.0 - 0.5) * post.p0.y + 0.5 + post.p0.x) * 255.0), vec3<f32>(0.0), vec3<f32>(255.0));
    let sat = post.p0.z;
    if sat != 1.0 {
        let lum = v.r * 0.299 + v.g * 0.587 + v.b * 0.114;
        v = vec3<f32>(lum) + (v - vec3<f32>(lum)) * sat;
    }
    v = floor(clamp(v * post.p1.rgb, vec3<f32>(0.0), vec3<f32>(255.0)));
    return vec4<f32>(v / 255.0, c.a);
}

// ScanlineEffect. p0.x = strength. Odd rows are darkened.
@fragment
fn fs_scanlines(in: VsOut) -> @location(0) vec4<f32> {
    let p = pixel(in.pos);
    let c = textureLoad(tex_a, p, 0);
    if (p.y & 1) == 0 {
        return c;
    }
    let s = floor(255.0 * (1.0 - post.p0.x)) / 255.0;
    return vec4<f32>(c.rgb * s, c.a);
}

// Bloom bright pass at half resolution. p0.x = threshold (0..1).
@fragment
fn fs_bright(in: VsOut) -> @location(0) vec4<f32> {
    let p = pixel(in.pos) * 2;
    let maxp = vec2<i32>(post.size.zw) - vec2<i32>(1);
    let c = (textureLoad(tex_a, min(p, maxp), 0) + textureLoad(tex_a, min(p + vec2<i32>(1, 0), maxp), 0)
           + textureLoad(tex_a, min(p + vec2<i32>(0, 1), maxp), 0) + textureLoad(tex_a, min(p + vec2<i32>(1, 1), maxp), 0)).rgb * 0.25;
    let lum = c.r * 0.2126 + c.g * 0.7152 + c.b * 0.0722;
    let thr = post.p0.x;
    var k = 0.0;
    if lum > thr {
        k = (lum - thr) / max(1.0 / 255.0, 1.0 - thr);
    }
    return vec4<f32>(c * k, 1.0);
}

// Dual-filter (Kawase) downsample of tex_a.
@fragment
fn fs_down(in: VsOut) -> @location(0) vec4<f32> {
    let uv = in.pos.xy / post.size.xy;
    let o = 1.0 / post.size.zw;
    var s = textureSampleLevel(tex_a, samp, uv, 0.0) * 4.0;
    s += textureSampleLevel(tex_a, samp, uv - o, 0.0);
    s += textureSampleLevel(tex_a, samp, uv + o, 0.0);
    s += textureSampleLevel(tex_a, samp, uv + vec2<f32>(o.x, -o.y), 0.0);
    s += textureSampleLevel(tex_a, samp, uv - vec2<f32>(o.x, -o.y), 0.0);
    return s / 8.0;
}

// Dual-filter (Kawase) upsample of tex_a.
@fragment
fn fs_up(in: VsOut) -> @location(0) vec4<f32> {
    let uv = in.pos.xy / post.size.xy;
    let o = 1.0 / post.size.zw;
    var s = textureSampleLevel(tex_a, samp, uv + vec2<f32>(-o.x * 2.0, 0.0), 0.0);
    s += textureSampleLevel(tex_a, samp, uv + vec2<f32>(-o.x, o.y), 0.0) * 2.0;
    s += textureSampleLevel(tex_a, samp, uv + vec2<f32>(0.0, o.y * 2.0), 0.0);
    s += textureSampleLevel(tex_a, samp, uv + vec2<f32>(o.x, o.y), 0.0) * 2.0;
    s += textureSampleLevel(tex_a, samp, uv + vec2<f32>(o.x * 2.0, 0.0), 0.0);
    s += textureSampleLevel(tex_a, samp, uv + vec2<f32>(o.x, -o.y), 0.0) * 2.0;
    s += textureSampleLevel(tex_a, samp, uv + vec2<f32>(0.0, -o.y * 2.0), 0.0);
    s += textureSampleLevel(tex_a, samp, uv + vec2<f32>(-o.x, -o.y), 0.0) * 2.0;
    return s / 12.0;
}

// Adds the blurred bloom (tex_b) to the frame (tex_a). p0 = (intensity, ldr flag).
@fragment
fn fs_bloom_add(in: VsOut) -> @location(0) vec4<f32> {
    let c = textureLoad(tex_a, pixel(in.pos), 0);
    let uv = in.pos.xy / post.size.xy;
    let b = textureSampleLevel(tex_b, samp, uv, 0.0).rgb * post.p0.x;
    var rgb = c.rgb + b;
    if post.p0.y > 0.5 {
        rgb = floor(min(rgb * 255.0, vec3<f32>(255.0)) + vec3<f32>(0.001)) / 255.0;
    }
    return vec4<f32>(rgb, c.a);
}

// Multiplies the frame (tex_a) by the bilinearly upsampled light map (tex_b), exactly like
// LightingSystem.Composite. p0 = (downscale, map width, map height, ldr flag).
@fragment
fn fs_light_composite(in: VsOut) -> @location(0) vec4<f32> {
    let p = pixel(in.pos);
    let c = textureLoad(tex_a, p, 0);
    let inv = 1.0 / post.p0.x;
    let mw = i32(post.p0.y);
    let mh = i32(post.p0.z);
    let fx = f32(p.x) * inv;
    let fy = f32(p.y) * inv;
    let mx = min(i32(fx), mw - 2);
    let my = min(i32(fy), mh - 2);
    let tx = fx - f32(mx);
    let ty = fy - f32(my);
    let l00 = textureLoad(tex_b, vec2<i32>(mx, my), 0).rgb;
    let l10 = textureLoad(tex_b, vec2<i32>(mx + 1, my), 0).rgb;
    let l01 = textureLoad(tex_b, vec2<i32>(mx, my + 1), 0).rgb;
    let l11 = textureLoad(tex_b, vec2<i32>(mx + 1, my + 1), 0).rgb;
    let l = l00 * ((1.0 - tx) * (1.0 - ty)) + l10 * (tx * (1.0 - ty)) + l01 * ((1.0 - tx) * ty) + l11 * (tx * ty);
    var rgb = c.rgb * l;
    if post.p0.w > 0.5 {
        // The CPU truncates: (uint)min(255, p * l).
        rgb = floor(min(round(c.rgb * 255.0) * l, vec3<f32>(255.0)) + vec3<f32>(0.0005)) / 255.0;
    }
    return vec4<f32>(rgb, c.a);
}

fn srgb_to_linear(c: vec3<f32>) -> vec3<f32> {
    let lo = c / 12.92;
    let hi = pow((c + vec3<f32>(0.055)) / 1.055, vec3<f32>(2.4));
    return select(hi, lo, c <= vec3<f32>(0.04045));
}

// Presents the target into a window surface, letterboxed. p0 = dest rect (x, y, w, h) in surface pixels,
// p1 = (tonemap mode, exposure, surface-is-sRGB flag). Nearest filtering keeps pixel art crisp.
@fragment
fn fs_present(in: VsOut) -> @location(0) vec4<f32> {
    let uv = (in.pos.xy - post.p0.xy) / post.p0.zw;
    let src = post.size.zw;
    let t = clamp(vec2<i32>(floor(uv * src)), vec2<i32>(0), vec2<i32>(src) - vec2<i32>(1));
    let c = textureLoad(tex_a, t, 0);
    var rgb = tonemap(c.rgb, post.p1.x, post.p1.y);
    if post.p1.z > 0.5 {
        rgb = srgb_to_linear(rgb);
    }
    return vec4<f32>(rgb, 1.0);
}

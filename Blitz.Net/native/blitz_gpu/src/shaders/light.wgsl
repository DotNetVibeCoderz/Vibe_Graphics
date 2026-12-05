// Blitz.Net GPU: 2D lighting. Mirrors Blitz.Net.Graphics.Lighting.LightingSystem.
//
// 1. Shadow pass: every (light, occluder segment) pair covering a range of angle bins is drawn into a
//    Depth32Float "1D shadow map" atlas (one row per shadow-casting light). Each fragment is one bin; it
//    intersects the bin's centre ray with the segment and writes distance / maxDistance as depth, so the
//    depth test (Less) keeps the nearest occluder: the same thing BuildShadowMap computes on the CPU.
// 2. Light pass: each light is one instance drawn additively into a low-resolution Rgba16Float light map
//    that was cleared to the ambient color. Texel (mx, my) is the screen point (mx * ds, my * ds).
// 3. The composite lives in post.wgsl (fs_light_composite).

const PI: f32 = 3.14159265358979;
const TAU: f32 = 6.28318530717959;

struct LightGlobals {
    // (map width, map height, downscale, shadow bins)
    map: vec4<f32>,
    // (camera rotation, camera zoom, shadow softness, shadow rows)
    view: vec4<f32>,
};

@group(0) @binding(0) var<uniform> lg: LightGlobals;
@group(1) @binding(0) var shadow_map: texture_depth_2d;

fn wrap_angle(a: f32) -> f32 {
    var x = (a + PI) % TAU;
    if x < 0.0 {
        x += TAU;
    }
    return x - PI;
}

fn cross2(a: vec2<f32>, b: vec2<f32>) -> f32 {
    return a.x * b.y - a.y * b.x;
}

// ------------------------------------------------------------------ shadow pass

struct ShadowInstance {
    // Segment endpoints relative to the light, in world units.
    @location(0) seg: vec4<f32>,
    // (first bin, last bin inclusive, row, max distance)
    @location(1) range: vec4<f32>,
};

struct ShadowOut {
    @builtin(position) pos: vec4<f32>,
    @location(0) @interpolate(flat) seg: vec4<f32>,
    @location(1) @interpolate(flat) max_dist: f32,
};

@vertex
fn vs_shadow(@builtin(vertex_index) vi: u32, inst: ShadowInstance) -> ShadowOut {
    var quad = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 0.0), vec2<f32>(1.0, 1.0),
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 1.0), vec2<f32>(0.0, 1.0));
    let q = quad[vi];
    let x = mix(inst.range.x, inst.range.y + 1.0, q.x);
    let y = inst.range.z + q.y;
    var out: ShadowOut;
    out.pos = vec4<f32>(x / lg.map.w * 2.0 - 1.0, 1.0 - y / lg.view.w * 2.0, 0.0, 1.0);
    out.seg = inst.seg;
    out.max_dist = inst.range.w;
    return out;
}

struct DepthOut {
    @builtin(frag_depth) depth: f32,
};

@fragment
fn fs_shadow(in: ShadowOut) -> DepthOut {
    let bins = lg.map.w;
    let bin = floor(in.pos.x);
    let bin_size = TAU / bins;
    let ang = -PI + (bin + 0.5) * bin_size;
    let dir = vec2<f32>(cos(ang), sin(ang));
    let a = in.seg.xy;
    let e = in.seg.zw - in.seg.xy;
    let denom = cross2(dir, e);
    if abs(denom) < 1e-8 {
        discard;
    }
    let t = cross2(a, e) / denom;
    let s = cross2(a, dir) / denom;
    if !(t > 0.0 && s >= -0.001 && s <= 1.001) {
        discard;
    }
    let d = t / in.max_dist;
    if d >= 1.0 {
        discard;
    }
    var out: DepthOut;
    out.depth = d;
    return out;
}

// ------------------------------------------------------------------ light pass

struct LightInstance {
    // (screen x, screen y, screen radius, kind: 0 point, 1 spot)
    @location(0) l0: vec4<f32>,
    // (r, g, b, falloff) with intensity and flicker applied
    @location(1) l1: vec4<f32>,
    // (spot direction, half cone, edge softness, shadow row or -1)
    @location(2) l2: vec4<f32>,
    // (shadow max distance in world units, 0, 0, 0)
    @location(3) l3: vec4<f32>,
};

struct LightOut {
    @builtin(position) pos: vec4<f32>,
    @location(0) @interpolate(flat) l0: vec4<f32>,
    @location(1) @interpolate(flat) l1: vec4<f32>,
    @location(2) @interpolate(flat) l2: vec4<f32>,
    @location(3) @interpolate(flat) l3: vec4<f32>,
};

@vertex
fn vs_light(@builtin(vertex_index) vi: u32, inst: LightInstance) -> LightOut {
    var quad = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 0.0), vec2<f32>(1.0, 1.0),
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 1.0), vec2<f32>(0.0, 1.0));
    let ds = lg.map.z;
    let lo = floor((inst.l0.xy - vec2<f32>(inst.l0.z)) / ds) - vec2<f32>(1.0);
    let hi = ceil((inst.l0.xy + vec2<f32>(inst.l0.z)) / ds) + vec2<f32>(2.0);
    let p = mix(lo, hi, quad[vi]);
    var out: LightOut;
    out.pos = vec4<f32>(p.x / lg.map.x * 2.0 - 1.0, 1.0 - p.y / lg.map.y * 2.0, 0.0, 1.0);
    out.l0 = inst.l0;
    out.l1 = inst.l1;
    out.l2 = inst.l2;
    out.l3 = inst.l3;
    return out;
}

fn shadow_depth(bin: i32, row: i32) -> f32 {
    let bins = i32(lg.map.w);
    var b = bin % bins;
    if b < 0 {
        b += bins;
    }
    return textureLoad(shadow_map, vec2<i32>(b, row), 0);
}

// LightingSystem.ShadowFactor.
fn shadow_factor(angle: f32, dist: f32, row: i32, max_dist: f32) -> f32 {
    let bins = lg.map.w;
    let f = (wrap_angle(angle) + PI) / TAU * bins;
    let bin = i32(f);
    let soft = i32(lg.view.z);
    if soft == 0 {
        return select(0.0, 1.0, dist <= shadow_depth(bin, row) * max_dist);
    }
    var lit = 0.0;
    for (var i = -soft; i <= soft; i++) {
        if dist <= shadow_depth(bin + i, row) * max_dist + 2.0 {
            lit += 1.0;
        }
    }
    return lit / f32(soft * 2 + 1);
}

@fragment
fn fs_light(in: LightOut) -> @location(0) vec4<f32> {
    let ds = lg.map.z;
    let m = floor(in.pos.xy);
    let d = m * ds - in.l0.xy;
    let sr = in.l0.z;
    let dist = sqrt(d.x * d.x + d.y * d.y);
    if dist >= sr {
        discard;
    }
    let t = dist / sr;
    // atan2(0, 0) is undefined in WGSL; .NET returns 0.
    let screen_angle = select(atan2(d.y, d.x), 0.0, dist == 0.0);
    var k: f32;
    let cam_rot = lg.view.x;
    if in.l0.w > 0.5 {
        let ang = wrap_angle(screen_angle - in.l2.x + cam_rot);
        let half = in.l2.y;
        let a = abs(ang);
        if a > half {
            discard;
        }
        let edge = clamp((half - a) / max(1e-4, half * in.l2.z), 0.0, 1.0);
        k = pow(1.0 - t, in.l1.w) * edge;
    } else {
        k = pow(1.0 - t, in.l1.w);
    }
    if in.l2.w >= 0.0 {
        k *= shadow_factor(screen_angle + cam_rot, dist / lg.view.y, i32(in.l2.w), in.l3.x);
    }
    if k <= 0.001 {
        discard;
    }
    return vec4<f32>(in.l1.rgb * k, 0.0);
}

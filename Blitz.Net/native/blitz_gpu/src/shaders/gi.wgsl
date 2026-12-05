// Blitz.Net GPU: 2D global illumination with radiance cascades.
//
// Passes (all full-screen except the geometry pass), in GI pixels (target / downscale):
//   fs_geo       occluder segments (opaque black) and light discs (opaque emitters)   -> geo
//   fs_compose   geo + emissive map + occlusion mask + one bounce from last frame      -> scene (rgb radiance, a opacity)
//   fs_seed      opaque pixels seed a jump-flood                                        -> jfa
//   fs_jfa       jump flooding (log2 passes): nearest opaque pixel per pixel           -> jfa
//   fs_cascade   per cascade, top to bottom: sphere-trace each probe ray over its interval with the JFA
//                distance field, then merge with the 4 child directions of the cascade above (bilinear probes)
//   fs_fluence   average cascade 0 over its directions                                 -> gi (fluence)
//   fs_gi_composite  target.rgb *= ambient + gi * intensity                            -> target
//
// Cascade texture layout is direction-first: the texture is split into side x side tiles, one per direction,
// each holding every probe of the cascade. Cascade n has spacing 2^n, side = sqrt(base rays) * 2^n, and casts
// over [L (4^n - 1) / 3, L (4^(n+1) - 1) / 3].

struct GiU {
    // gi w, gi h, target w, target h
    size: vec4<f32>,
    // cascade index, cascade count, side (directions per axis), probe spacing
    cascade: vec4<f32>,
    // probes x/y of this cascade, probes x/y of the cascade above
    probes: vec4<f32>,
    // interval start, interval end, side above, spacing above
    ray: vec4<f32>,
    // jfa step, bounce, downscale, ldr (1 = truncate like the CPU)
    misc: vec4<f32>,
    // ambient rgb, gi intensity
    ambient: vec4<f32>,
    // has emissive, has mask, emissive scale, has previous gi
    flags: vec4<f32>,
};

@group(0) @binding(0) var<uniform> u: GiU;
@group(1) @binding(0) var t0: texture_2d<f32>;
@group(1) @binding(1) var t1: texture_2d<f32>;
@group(1) @binding(2) var t2: texture_2d<f32>;
@group(1) @binding(3) var t3: texture_2d<f32>;
@group(1) @binding(4) var t4: texture_2d<f32>;

struct FullOut {
    @builtin(position) pos: vec4<f32>,
};

@vertex
fn vs_full(@builtin(vertex_index) vi: u32) -> FullOut {
    let p = vec2<f32>(f32((vi << 1u) & 2u), f32(vi & 2u));
    var o: FullOut;
    o.pos = vec4<f32>(p * 2.0 - 1.0, 0.0, 1.0);
    return o;
}

// ---------------------------------------------------------------- geometry

struct GeoIn {
    // segment: (p0, p1); disc: (center, 0, 0)
    @location(0) a: vec4<f32>,
    // rgb radiance, kind (0 segment, 1 disc)
    @location(1) b: vec4<f32>,
    // half width / radius
    @location(2) c: vec4<f32>,
};

struct GeoOut {
    @builtin(position) pos: vec4<f32>,
    @location(0) color: vec4<f32>,
    @location(1) local: vec2<f32>,
    @location(2) @interpolate(flat) shape: vec2<f32>,
};

@vertex
fn vs_geo(@builtin(vertex_index) vi: u32, i: GeoIn) -> GeoOut {
    var quad = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 0.0), vec2<f32>(1.0, 1.0),
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 1.0), vec2<f32>(0.0, 1.0));
    let q = quad[vi];
    let s = q * 2.0 - 1.0;
    var o: GeoOut;
    var p: vec2<f32>;
    if i.b.w < 0.5 {
        let p0 = i.a.xy;
        let p1 = i.a.zw;
        let d = p1 - p0;
        let len = length(d);
        var dir = vec2<f32>(1.0, 0.0);
        if len > 1e-4 {
            dir = d / len;
        }
        let n = vec2<f32>(-dir.y, dir.x);
        let hw = i.c.x;
        p = mix(p0 - dir * hw, p1 + dir * hw, q.x) + n * hw * s.y;
        o.local = vec2<f32>(0.0);
    } else {
        let r = i.c.x + 1.0;
        p = i.a.xy + s * r;
        o.local = s * r;
    }
    o.shape = vec2<f32>(i.b.w, i.c.x);
    o.color = vec4<f32>(i.b.rgb, 1.0);
    o.pos = vec4<f32>(p.x / u.size.x * 2.0 - 1.0, 1.0 - p.y / u.size.y * 2.0, 0.0, 1.0);
    return o;
}

@fragment
fn fs_geo(in: GeoOut) -> @location(0) vec4<f32> {
    if in.shape.x > 0.5 && length(in.local) > in.shape.y {
        discard;
    }
    return in.color;
}

// ---------------------------------------------------------------- scene

fn target_pixel(gi: vec2<f32>) -> vec2<i32> {
    let t = vec2<i32>(floor(gi * u.misc.z));
    return clamp(t, vec2<i32>(0), vec2<i32>(u.size.zw) - vec2<i32>(1));
}

fn gi_clamp(p: vec2<i32>) -> vec2<i32> {
    return clamp(p, vec2<i32>(0), vec2<i32>(u.size.xy) - vec2<i32>(1));
}

// t0 geo, t1 emissive map, t2 occlusion mask, t3 previous gi, t4 target (albedo)
@fragment
fn fs_compose(in: FullOut) -> @location(0) vec4<f32> {
    let p = vec2<i32>(in.pos.xy);
    var c = textureLoad(t0, p, 0);
    let tp = target_pixel(in.pos.xy);
    if u.flags.x > 0.5 {
        let e = textureLoad(t1, tp, 0);
        if e.a > 0.1 {
            c = vec4<f32>(max(c.rgb, e.rgb / e.a * u.flags.z), 1.0);
        }
    }
    if u.flags.y > 0.5 {
        let m = textureLoad(t2, tp, 0);
        if m.a > 0.5 {
            c.a = 1.0;
        }
    }
    if c.a > 0.5 && u.misc.y > 0.0 && u.flags.w > 0.5 {
        // One bounce: light that reached the free space next to this wall last frame, tinted by the wall's
        // own (unlit) color.
        var inc = vec3<f32>(0.0);
        inc = max(inc, textureLoad(t3, gi_clamp(p + vec2<i32>(2, 0)), 0).rgb);
        inc = max(inc, textureLoad(t3, gi_clamp(p - vec2<i32>(2, 0)), 0).rgb);
        inc = max(inc, textureLoad(t3, gi_clamp(p + vec2<i32>(0, 2)), 0).rgb);
        inc = max(inc, textureLoad(t3, gi_clamp(p - vec2<i32>(0, 2)), 0).rgb);
        let albedo = textureLoad(t4, tp, 0).rgb;
        c = vec4<f32>(c.rgb + albedo * inc * u.misc.y, 1.0);
    }
    return c;
}

// ---------------------------------------------------------------- distance field

@fragment
fn fs_seed(in: FullOut) -> @location(0) vec4<f32> {
    let s = textureLoad(t0, vec2<i32>(in.pos.xy), 0);
    if s.a > 0.5 {
        return vec4<f32>(in.pos.xy, 0.0, 1.0);
    }
    return vec4<f32>(-10000.0, -10000.0, 0.0, 0.0);
}

@fragment
fn fs_jfa(in: FullOut) -> @location(0) vec4<f32> {
    let p = vec2<i32>(in.pos.xy);
    let step = i32(u.misc.x);
    var best = textureLoad(t0, p, 0);
    var bd = 1e9;
    if best.w > 0.5 {
        bd = distance(best.xy, in.pos.xy);
    }
    for (var dy = -1; dy <= 1; dy = dy + 1) {
        for (var dx = -1; dx <= 1; dx = dx + 1) {
            let q = p + vec2<i32>(dx, dy) * step;
            if q.x < 0 || q.y < 0 || q.x >= i32(u.size.x) || q.y >= i32(u.size.y) {
                continue;
            }
            let s = textureLoad(t0, q, 0);
            if s.w > 0.5 {
                let d = distance(s.xy, in.pos.xy);
                if d < bd {
                    bd = d;
                    best = s;
                }
            }
        }
    }
    return best;
}

// ---------------------------------------------------------------- cascades

// t0 scene, t1 jfa, t2 cascade above
@fragment
fn fs_cascade(in: FullOut) -> @location(0) vec4<f32> {
    let tx = vec2<i32>(in.pos.xy);
    let side = i32(u.cascade.z);
    let probes = vec2<i32>(u.probes.xy);
    let d2 = tx / probes;
    if d2.x >= side || d2.y >= side {
        return vec4<f32>(0.0);
    }
    let probe = tx - d2 * probes;
    let ndirs = side * side;
    let idx = d2.y * side + d2.x;
    let ang = (f32(idx) + 0.5) * 6.28318531 / f32(ndirs);
    let dir = vec2<f32>(cos(ang), sin(ang));
    let center = (vec2<f32>(probe) + 0.5) * u.cascade.w;

    var rad = vec3<f32>(0.0);
    var vis = 1.0;
    var t = u.ray.x;
    let end = u.ray.y;
    for (var i = 0; i < 64; i = i + 1) {
        if t >= end {
            break;
        }
        let p = center + dir * t;
        if p.x < 0.0 || p.y < 0.0 || p.x >= u.size.x || p.y >= u.size.y {
            break;
        }
        let s = textureLoad(t1, vec2<i32>(p), 0);
        var d = 1e4;
        if s.w > 0.5 {
            d = distance(s.xy, p);
        }
        if d < 0.75 {
            rad = textureLoad(t0, vec2<i32>(s.xy), 0).rgb;
            vis = 0.0;
            break;
        }
        t = t + max(d - 0.5, 0.5);
    }

    if vis > 0.0 && u.cascade.x < u.cascade.y - 1.0 {
        let up_side = i32(u.ray.z);
        let up_probes = vec2<i32>(u.probes.zw);
        let q = center / u.ray.w - 0.5;
        let qf = floor(q);
        let f = q - qf;
        let q0 = vec2<i32>(qf);
        var acc = vec3<f32>(0.0);
        for (var k = 0; k < 4; k = k + 1) {
            let child = idx * 4 + k;
            let cd = vec2<i32>(child % up_side, child / up_side) * up_probes;
            let p00 = clamp(q0, vec2<i32>(0), up_probes - vec2<i32>(1));
            let p11 = clamp(q0 + vec2<i32>(1), vec2<i32>(0), up_probes - vec2<i32>(1));
            let a = textureLoad(t2, cd + p00, 0).rgb;
            let b = textureLoad(t2, cd + vec2<i32>(p11.x, p00.y), 0).rgb;
            let c = textureLoad(t2, cd + vec2<i32>(p00.x, p11.y), 0).rgb;
            let e = textureLoad(t2, cd + p11, 0).rgb;
            acc = acc + mix(mix(a, b, f.x), mix(c, e, f.x), f.y);
        }
        rad = rad + vis * acc * 0.25;
    }
    return vec4<f32>(rad, 1.0);
}

// t0 cascade 0
@fragment
fn fs_fluence(in: FullOut) -> @location(0) vec4<f32> {
    let p = vec2<i32>(in.pos.xy);
    let side = i32(u.cascade.z);
    let probes = vec2<i32>(u.probes.xy);
    let probe = vec2<i32>(vec2<f32>(p) / u.cascade.w);
    var sum = vec3<f32>(0.0);
    for (var y = 0; y < side; y = y + 1) {
        for (var x = 0; x < side; x = x + 1) {
            sum = sum + textureLoad(t0, vec2<i32>(x, y) * probes + probe, 0).rgb;
        }
    }
    return vec4<f32>(sum / f32(side * side), 1.0);
}

// t0 target, t1 gi
@fragment
fn fs_gi_composite(in: FullOut) -> @location(0) vec4<f32> {
    let p = vec2<i32>(in.pos.xy);
    let c = textureLoad(t0, p, 0);
    let g = (in.pos.xy) / u.misc.z - 0.5;
    let g0 = floor(g);
    let f = g - g0;
    let a = gi_clamp(vec2<i32>(g0));
    let b = gi_clamp(vec2<i32>(g0) + vec2<i32>(1));
    let l00 = textureLoad(t1, a, 0).rgb;
    let l10 = textureLoad(t1, vec2<i32>(b.x, a.y), 0).rgb;
    let l01 = textureLoad(t1, vec2<i32>(a.x, b.y), 0).rgb;
    let l11 = textureLoad(t1, b, 0).rgb;
    let gi = mix(mix(l00, l10, f.x), mix(l01, l11, f.x), f.y);
    let light = u.ambient.rgb + gi * u.ambient.w;
    var rgb = c.rgb * light;
    if u.misc.w > 0.5 {
        rgb = floor(min(round(c.rgb * 255.0) * light, vec3<f32>(255.0)) + vec3<f32>(0.0005)) / 255.0;
    }
    return vec4<f32>(rgb, c.a);
}

// Plain copy (fluence readback into RGBA32F).
@fragment
fn fs_copy_f32(in: FullOut) -> @location(0) vec4<f32> {
    return textureLoad(t0, vec2<i32>(in.pos.xy), 0);
}

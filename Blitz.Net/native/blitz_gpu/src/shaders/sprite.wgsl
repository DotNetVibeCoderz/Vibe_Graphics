// Blitz.Net GPU: the instanced 2D primitive shader.
//
// One instance per SpriteBatch command, six vertices (two triangles) each. Three primitive kinds share
// the pipeline so that interleaved shapes, text and sprites do not break batches:
//   kind 0  sprite  : a = (m11, m12, m21, m22), b = (m31, m32, srcW, srcH), c.xy = src origin
//   kind 1  convex  : a = (p0, p1), b = (p2, p3)   (triangles repeat p2 as p3)
//   kind 2  circle  : a = (cx, cy, radius, innerRadius)   (SDF coverage, matches the CPU rasterizer)
// c.z is the premultiplied RGBA tint (R in the low byte), c.w = kind | flags << 8 (flag 1 = opaque).
//
// Colors are premultiplied end to end; blending is configured per pipeline (Alpha/Additive/Multiply/Opaque).

struct Globals {
    size: vec2<f32>,
    inv_size: vec2<f32>,
    time: f32,
    _pad0: f32,
    _pad1: vec2<f32>,
};

@group(0) @binding(0) var<uniform> globals: Globals;
@group(1) @binding(0) var base_texture: texture_2d<f32>;

struct Instance {
    @location(0) a: vec4<f32>,
    @location(1) b: vec4<f32>,
    @location(2) c: vec4<u32>,
};

struct VsOut {
    @builtin(position) pos: vec4<f32>,
    // Sprites: position in region pixels. Circles: offset from the centre in target pixels.
    @location(0) local: vec2<f32>,
    @location(1) @interpolate(flat) color: vec4<f32>,
    // Sprites: (srcX, srcY, srcW, srcH). Circles: (radius, inner, 0, 0).
    @location(2) @interpolate(flat) src: vec4<f32>,
    @location(3) @interpolate(flat) kind: u32,
    @location(4) @interpolate(flat) flags: u32,
};

fn to_clip(p: vec2<f32>) -> vec4<f32> {
    return vec4<f32>(p.x * globals.inv_size.x * 2.0 - 1.0, 1.0 - p.y * globals.inv_size.y * 2.0, 0.0, 1.0);
}

@vertex
fn vs_main(@builtin(vertex_index) vi: u32, inst: Instance) -> VsOut {
    var quad = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 0.0), vec2<f32>(1.0, 1.0),
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 1.0), vec2<f32>(0.0, 1.0));
    var out: VsOut;
    let kind = inst.c.w & 0xffu;
    out.kind = kind;
    out.flags = inst.c.w >> 8u;
    out.color = unpack4x8unorm(inst.c.z);
    var p: vec2<f32>;
    if kind == 0u {
        let size = inst.b.zw;
        let local = quad[vi] * size;
        p = vec2<f32>(local.x * inst.a.x + local.y * inst.a.z + inst.b.x,
                      local.x * inst.a.y + local.y * inst.a.w + inst.b.y);
        out.local = local;
        out.src = vec4<f32>(f32(inst.c.x), f32(inst.c.y), size);
    } else if kind == 1u {
        var pts = array<vec2<f32>, 4>(inst.a.xy, inst.a.zw, inst.b.xy, inst.b.zw);
        var idx = array<u32, 6>(0u, 1u, 2u, 0u, 2u, 3u);
        p = pts[idx[vi]];
        out.local = vec2<f32>(0.0, 0.0);
        out.src = vec4<f32>(0.0);
    } else {
        let r = inst.a.z + 1.0;
        let off = (quad[vi] * 2.0 - 1.0) * r;
        p = inst.a.xy + off;
        out.local = off;
        out.src = vec4<f32>(inst.a.z, inst.a.w, 0.0, 0.0);
    }
    out.pos = to_clip(p);
    return out;
}

// Nearest-neighbour texel fetch inside the source rectangle, exactly like the CPU rasterizer.
fn load_texel(local: vec2<f32>, src: vec4<f32>) -> vec4<f32> {
    let t = clamp(floor(local), vec2<f32>(0.0), src.zw - vec2<f32>(1.0)) + src.xy;
    return textureLoad(base_texture, vec2<i32>(t), 0);
}

// Anti-aliased disc/ring coverage, identical to Rasterizer.FillCircle.
fn circle_coverage(offset: vec2<f32>, radius: f32, inner: f32) -> f32 {
    let d = length(offset);
    var cov = clamp(radius - d + 0.5, 0.0, 1.0);
    if inner > 0.0 {
        cov = min(cov, clamp(d - inner + 0.5, 0.0, 1.0));
    }
    return cov;
}

fn finish(col_in: vec4<f32>, flags: u32) -> vec4<f32> {
    var col = col_in;
    if (flags & 1u) != 0u {
        col.a = 1.0;
    }
    return col;
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    var col: vec4<f32>;
    if in.kind == 0u {
        col = load_texel(in.local, in.src) * in.color;
    } else if in.kind == 1u {
        col = in.color;
    } else {
        let cov = circle_coverage(in.local, in.src.x, in.src.y);
        if cov <= 0.0 {
            discard;
        }
        // The CPU scales by a byte: (uint)(cov * 255).
        col = in.color * (floor(cov * 255.0) / 255.0);
    }
    return finish(col, in.flags);
}

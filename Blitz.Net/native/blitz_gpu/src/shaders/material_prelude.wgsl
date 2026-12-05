// ---- Blitz.Net material prelude (appended after sprite.wgsl) ----
//
// A material is a WGSL function
//     fn material(input: MaterialInput) -> vec4<f32>
// returning a PREMULTIPLIED color. Everything below is available to it.

struct MaterialInput {
    // 0..1 across the sprite's source region.
    uv: vec2<f32>,
    // Position inside the region, in texture pixels (0..size).
    local: vec2<f32>,
    // Region size in texture pixels.
    size: vec2<f32>,
    // Region origin in the texture, in pixels.
    origin: vec2<f32>,
    // Target pixel coordinate (pixel centres at .5).
    screen: vec2<f32>,
    // Premultiplied tint passed to SpriteBatch.
    color: vec4<f32>,
    // The sprite texel under this pixel (premultiplied, untinted).
    texel: vec4<f32>,
    // Seconds, from GpuRenderBackend.Time.
    time: f32,
};

@group(2) @binding(1) var material_tex0: texture_2d<f32>;
@group(2) @binding(2) var material_tex1: texture_2d<f32>;
@group(2) @binding(3) var material_tex2: texture_2d<f32>;
@group(2) @binding(4) var material_tex3: texture_2d<f32>;
// Linear filtering, repeat addressing.
@group(2) @binding(5) var material_sampler: sampler;

// Nearest texel of the sprite's own region at uv (0..1, wraps), for distortion effects.
fn sample_base(input: MaterialInput, uv: vec2<f32>) -> vec4<f32> {
    let p = fract(uv) * input.size;
    let t = clamp(floor(p), vec2<f32>(0.0), input.size - vec2<f32>(1.0)) + input.origin;
    return textureLoad(base_texture, vec2<i32>(t), 0);
}

// Screen-space projected decals: renders oriented box volumes over the HDR
// image, reconstructing world position and normal from the prepass G-buffer
// and shading the projected decal with the shared PBR library in `common.wgsl`.

struct DecalUniform {
    model: mat4x4<f32>,
    inverse_model: mat4x4<f32>,
    camera_world: mat4x4<f32>,
    inverse_projection: mat4x4<f32>,
    base_color: vec4<f32>,
    // xyz = emissive, w = opacity
    emissive: vec4<f32>,
    // x = roughness, y = metallic, z = fade_angle, w = normal_strength
    params: vec4<f32>,
    // x = has_base_color_tex, y = has_normal_tex, zw = target size
    flags: vec4<f32>,
    // xyz = unit world projection axis (+Z of decal), w unused
    axis_z: vec4<f32>,
    // xyz = unit world +X tangent of decal, w unused
    axis_x: vec4<f32>,
    // xyz = unit world +Y bitangent of decal, w unused
    axis_y: vec4<f32>,
};

@group(1) @binding(0) var<uniform> decal: DecalUniform;
@group(1) @binding(1) var gbuffer_texture: texture_2d<f32>;
@group(1) @binding(2) var decal_base_texture: texture_2d<f32>;
@group(1) @binding(3) var decal_normal_texture: texture_2d<f32>;
@group(1) @binding(4) var decal_sampler: sampler;

struct DecalVertexOutput {
    @builtin(position) clip_position: vec4<f32>,
};

@vertex
fn vs_decal(@location(0) position: vec3<f32>) -> DecalVertexOutput {
    var out: DecalVertexOutput;
    let world = decal.model * vec4<f32>(position, 1.0);
    out.clip_position = frame.view_projection * world;
    return out;
}

fn load_decal_gbuffer(pixel: vec2<i32>) -> vec4<f32> {
    let dims = vec2<i32>(textureDimensions(gbuffer_texture, 0));
    let clamped = clamp(pixel, vec2<i32>(0), dims - vec2<i32>(1));
    return textureLoad(gbuffer_texture, clamped, 0);
}

fn reconstruct_view_position(uv: vec2<f32>, linear_depth: f32) -> vec3<f32> {
    let ndc = vec4<f32>(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 1.0, 1.0);
    let unprojected = decal.inverse_projection * ndc;
    let direction = unprojected.xyz / unprojected.w;
    return direction * (linear_depth / max(-direction.z, 1.0e-6));
}

@fragment
fn fs_decal(input: DecalVertexOutput) -> @location(0) vec4<f32> {
    let pixel = vec2<i32>(input.clip_position.xy);
    let gbuffer = load_decal_gbuffer(pixel);
    let view_depth = gbuffer.w;
    if (view_depth <= 0.0) {
        discard;
    }

    let screen_uv = input.clip_position.xy / decal.flags.zw;
    let view_pos = reconstruct_view_position(screen_uv, view_depth);
    let world_pos = (decal.camera_world * vec4<f32>(view_pos, 1.0)).xyz;
    if (is_clipped(world_pos)) {
        discard;
    }

    let local_pos = (decal.inverse_model * vec4<f32>(world_pos, 1.0)).xyz;
    if (abs(local_pos.x) > 0.5 || abs(local_pos.y) > 0.5 || abs(local_pos.z) > 0.5) {
        discard;
    }

    let world_normal = normalize((decal.camera_world * vec4<f32>(normalize(gbuffer.xyz), 0.0)).xyz);
    let alignment = abs(dot(world_normal, normalize(decal.axis_z.xyz)));
    let angle_fade = smoothstep(decal.params.z, min(decal.params.z + 0.25, 1.0), alignment);
    if (angle_fade <= 0.001) {
        discard;
    }

    // Soft fade near the front/back faces of the projection box to avoid hard clipping cuts.
    let depth_fade = 1.0 - smoothstep(0.35, 0.5, abs(local_pos.z));

    let uv = vec2<f32>(local_pos.x + 0.5, 0.5 - local_pos.y);
    var color = decal.base_color;
    if (decal.flags.x > 0.5) {
        color = color * textureSampleLevel(decal_base_texture, decal_sampler, uv, 0.0);
    }

    let alpha = clamp(color.a * decal.emissive.w * angle_fade * depth_fade, 0.0, 1.0);
    if (alpha <= 0.002) {
        discard;
    }

    var normal = world_normal;
    if (decal.flags.y > 0.5 && decal.params.w > 0.001) {
        let sampled = textureSampleLevel(decal_normal_texture, decal_sampler, uv, 0.0).xyz * 2.0 - 1.0;
        let tn = normalize(vec3<f32>(sampled.xy * decal.params.w, max(sampled.z, 0.01)));
        let t = normalize(decal.axis_x.xyz - normal * dot(normal, decal.axis_x.xyz));
        let b = normalize(cross(normal, t));
        normal = normalize(mat3x3<f32>(t, b, normal) * tn);
    }

    var surface: Surface;
    surface.albedo = color.rgb;
    surface.alpha = alpha;
    surface.normal = normal;
    surface.metallic = clamp(decal.params.y, 0.0, 1.0);
    surface.roughness = clamp(decal.params.x, 0.04, 1.0);
    surface.emissive = decal.emissive.rgb;
    surface.specular = vec3<f32>(0.04);
    surface.occlusion = 1.0;
    surface.shininess = 32.0;
    surface.reflectance = 0.5;
    surface.shading_model = SHADING_PBR;
    surface.receive_shadow = 1.0;
    surface.light_list = vec4<u32>(0u);
    surface.light_count = 0u;
    surface.clearcoat = 0.0;
    surface.clearcoat_roughness = 0.1;
    surface.sheen = vec3<f32>(0.0);
    surface.sheen_roughness = 0.3;
    surface.anisotropy = 0.0;
    surface.tangent = vec3<f32>(0.0);
    surface.transmission = 0.0;
    surface.ior = 1.5;
    surface.thickness = 0.0;
    surface.iridescence = 0.0;
    surface.iridescence_ior = 1.3;
    surface.iridescence_thickness = 0.0;
    surface.translucency = 0.0;
    surface.translucency_color = vec3<f32>(1.0);
    surface.subsurface = 0.0;
    surface.subsurface_color = vec3<f32>(1.0);
    surface.subsurface_radius = 0.5;
    surface.baked_light = vec3<f32>(0.0);
    surface.screen_uv = screen_uv;

    let shaded = shade_surface(surface, world_pos, view_depth, input.clip_position.xy);
    let view_dist = length(world_pos - frame.camera_position.xyz);
    return vec4<f32>(apply_fog(shaded, view_dist), alpha);
}

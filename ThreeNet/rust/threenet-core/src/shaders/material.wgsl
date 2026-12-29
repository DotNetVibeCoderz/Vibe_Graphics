// Material and object data, the vertex stage and the surface evaluation that
// turns material parameters and textures into a `Surface`. Custom shaders plug
// in through `user_vertex` and `user_surface`.

struct MaterialData {
    base_color: vec4<f32>,
    // xyz = emissive, w = emissive intensity
    emissive: vec4<f32>,
    // x = metallic, y = roughness, z = reflectance, w = shininess
    params0: vec4<f32>,
    // x = normal scale, y = occlusion strength, z = alpha cutoff, w = shading model
    params1: vec4<f32>,
    // xyz = specular colour, w = alpha mode
    specular: vec4<f32>,
    // xy = uv scale, zw = uv offset
    uv_transform: vec4<f32>,
    // base colour, normal, metallic-roughness, emissive
    texture_flags: vec4<f32>,
    // x = occlusion, y = custom, z = height, w = lightmap
    texture_flags2: vec4<f32>,
    // Free parameters for custom shaders.
    custom0: vec4<f32>,
    custom1: vec4<f32>,
    custom2: vec4<f32>,
    custom3: vec4<f32>,
    // x = clearcoat, y = clearcoat roughness, z = anisotropy, w = grain angle
    extended0: vec4<f32>,
    // xyz = sheen colour, w = sheen roughness
    extended1: vec4<f32>,
    // x = transmission, y = ior, z = thickness, w reserved
    extended2: vec4<f32>,
    // x = iridescence, y = film ior, z = film thickness in nanometres
    extended3: vec4<f32>,
    // x = parallax scale, y = parallax steps, z = displacement scale, w = displacement bias
    extended4: vec4<f32>,
    // xyz = translucency colour, w = translucency strength
    extended5: vec4<f32>,
    // xyz = subsurface colour, w = subsurface strength
    extended6: vec4<f32>,
    // x = subsurface radius, y = lightmap intensity, zw reserved
    extended7: vec4<f32>,
};

struct ObjectData {
    model: mat4x4<f32>,
    normal_matrix: mat4x4<f32>,
    // x = receives shadows
    flags: vec4<f32>,
    // Packed 8 bit light indices, see Surface.light_list.
    lights: vec4<u32>,
    // x = light count + 1 (0 = every light)
    light_info: vec4<u32>,
};

@group(1) @binding(0) var<uniform> material: MaterialData;
@group(1) @binding(1) var base_color_texture: texture_2d<f32>;
@group(1) @binding(2) var normal_texture: texture_2d<f32>;
@group(1) @binding(3) var metallic_roughness_texture: texture_2d<f32>;
@group(1) @binding(4) var emissive_texture: texture_2d<f32>;
@group(1) @binding(5) var occlusion_texture: texture_2d<f32>;
@group(1) @binding(6) var material_sampler: sampler;
// Never read by the built-in shading: a custom shader samples it for whatever
// it needs - a wave height field, a flow map, a gradient ramp.
@group(1) @binding(7) var custom_texture: texture_2d<f32>;
// Height / displacement map: sampled with textureLoad so both 8-bit and
// Rgba32Float textures work in both vertex and fragment stages on every GPU.
@group(1) @binding(8) var height_texture: texture_2d<f32>;
// Pre-baked lightmap irradiance texture (supports HDR Rgba32Float and LDR).
@group(1) @binding(9) var lightmap_texture: texture_2d<f32>;

@group(2) @binding(0) var<uniform> object: ObjectData;

/// Bilinear wrapped sample for non-filterable textures (height maps).
fn sample_raw_bilinear_wrap(tex: texture_2d<f32>, uv: vec2<f32>) -> vec4<f32> {
    let dims = vec2<f32>(textureDimensions(tex, 0));
    let idims = vec2<i32>(dims);
    let coord = fract(uv) * dims - vec2<f32>(0.5);
    let p0 = vec2<i32>(floor(coord));
    let f = fract(coord);
    let x0 = ((p0.x % idims.x) + idims.x) % idims.x;
    let y0 = ((p0.y % idims.y) + idims.y) % idims.y;
    let x1 = (x0 + 1) % idims.x;
    let y1 = (y0 + 1) % idims.y;
    let c00 = textureLoad(tex, vec2<i32>(x0, y0), 0);
    let c10 = textureLoad(tex, vec2<i32>(x1, y0), 0);
    let c01 = textureLoad(tex, vec2<i32>(x0, y1), 0);
    let c11 = textureLoad(tex, vec2<i32>(x1, y1), 0);
    return mix(mix(c00, c10, f.x), mix(c01, c11, f.x), f.y);
}

/// Bilinear clamped sample for non-filterable textures (lightmaps).
fn sample_raw_bilinear_clamp(tex: texture_2d<f32>, uv: vec2<f32>) -> vec4<f32> {
    let dims = vec2<f32>(textureDimensions(tex, 0));
    let max_p = vec2<i32>(dims) - vec2<i32>(1);
    let coord = clamp(uv, vec2<f32>(0.0), vec2<f32>(1.0)) * dims - vec2<f32>(0.5);
    let p0 = vec2<i32>(floor(coord));
    let f = fract(coord);
    let p0c = clamp(p0, vec2<i32>(0), max_p);
    let p1c = clamp(p0 + vec2<i32>(1), vec2<i32>(0), max_p);
    let c00 = textureLoad(tex, vec2<i32>(p0c.x, p0c.y), 0);
    let c10 = textureLoad(tex, vec2<i32>(p1c.x, p0c.y), 0);
    let c01 = textureLoad(tex, vec2<i32>(p0c.x, p1c.y), 0);
    let c11 = textureLoad(tex, vec2<i32>(p1c.x, p1c.y), 0);
    return mix(mix(c00, c10, f.x), mix(c01, c11, f.x), f.y);
}

/// Input of the `user_vertex` hook, in object space.
struct VertexContext {
    position: vec3<f32>,
    normal: vec3<f32>,
    uv: vec2<f32>,
    time: f32,
    custom0: vec4<f32>,
    custom1: vec4<f32>,
    custom2: vec4<f32>,
    custom3: vec4<f32>,
};

/// Input of the `user_surface` hook, in world space.
struct SurfaceContext {
    world_position: vec3<f32>,
    world_normal: vec3<f32>,
    view_direction: vec3<f32>,
    uv: vec2<f32>,
    screen_uv: vec2<f32>,
    time: f32,
    custom0: vec4<f32>,
    custom1: vec4<f32>,
    custom2: vec4<f32>,
    custom3: vec4<f32>,
};

struct VertexInput {
    @location(0) position: vec3<f32>,
    @location(1) normal: vec3<f32>,
    @location(2) uv: vec2<f32>,
    @location(3) tangent: vec4<f32>,
};

struct VertexOutput {
    @builtin(position) clip_position: vec4<f32>,
    @location(0) world_position: vec3<f32>,
    @location(1) world_normal: vec3<f32>,
    @location(2) uv: vec2<f32>,
    @location(3) world_tangent: vec4<f32>,
    @location(4) view_distance: f32,
    // Linear depth along the camera axis, used to pick a shadow cascade.
    @location(5) view_depth: f32,
    @location(6) receive_shadow: f32,
    @location(7) @interpolate(flat) light_list: vec4<u32>,
    @location(8) @interpolate(flat) light_count: u32,
};

@vertex
fn vs_main(input: VertexInput) -> VertexOutput {
    var context: VertexContext;
    context.position = input.position;
    context.normal = input.normal;
    context.uv = input.uv;
    context.time = frame.fog_params.z;
    context.custom0 = material.custom0;
    context.custom1 = material.custom1;
    context.custom2 = material.custom2;
    context.custom3 = material.custom3;
    let local_position = user_vertex(context);
    let uv = input.uv * material.uv_transform.xy + material.uv_transform.zw;
    var displaced_position = local_position;
    if (material.texture_flags2.z > 0.5 && abs(material.extended4.z) > 1.0e-5) {
        let h = sample_raw_bilinear_wrap(height_texture, uv).r;
        let offset = (h - material.extended4.w) * material.extended4.z;
        let n_len = length(input.normal);
        if (n_len > 1.0e-5) {
            displaced_position = displaced_position + (input.normal / n_len) * offset;
        }
    }

    var out: VertexOutput;
    let world_position = object.model * vec4<f32>(displaced_position, 1.0);
    out.world_position = world_position.xyz;
    out.clip_position = frame.view_projection * world_position;
    let normal_matrix = mat3x3<f32>(
        object.normal_matrix[0].xyz,
        object.normal_matrix[1].xyz,
        object.normal_matrix[2].xyz,
    );
    out.world_normal = normalize(normal_matrix * input.normal);
    let tangent = normal_matrix * input.tangent.xyz;
    out.world_tangent = vec4<f32>(tangent, input.tangent.w);
    out.uv = uv;
    out.view_distance = length(world_position.xyz - frame.camera_position.xyz);
    out.view_depth = -(frame.view * world_position).z;
    out.receive_shadow = object.flags.x;
    out.light_list = object.lights;
    out.light_count = object.light_info.x;
    return out;
}


/// The instanced vertex stage. One extra vertex buffer carries a transform per
/// instance, as four columns, and it is applied inside the node transform - so
/// moving the node still moves every instance with it.
///
/// This entry point lives beside `vs_main` in the same module. An entry point
/// nothing calls places no demand on the pipeline layout, so the ordinary
/// pipelines are unaffected by the attributes declared here.
struct InstanceInput {
    @location(4) model_0: vec4<f32>,
    @location(5) model_1: vec4<f32>,
    @location(6) model_2: vec4<f32>,
    @location(7) model_3: vec4<f32>,
};

@vertex
fn vs_instanced(input: VertexInput, instance: InstanceInput) -> VertexOutput {
    let instance_model = mat4x4<f32>(
        instance.model_0,
        instance.model_1,
        instance.model_2,
        instance.model_3,
    );

    var context: VertexContext;
    context.position = input.position;
    context.normal = input.normal;
    context.uv = input.uv;
    context.time = frame.fog_params.z;
    context.custom0 = material.custom0;
    context.custom1 = material.custom1;
    context.custom2 = material.custom2;
    context.custom3 = material.custom3;
    let local_position = user_vertex(context);
    let uv = input.uv * material.uv_transform.xy + material.uv_transform.zw;
    var displaced_position = local_position;
    if (material.texture_flags2.z > 0.5 && abs(material.extended4.z) > 1.0e-5) {
        let h = sample_raw_bilinear_wrap(height_texture, uv).r;
        let offset = (h - material.extended4.w) * material.extended4.z;
        let n_len = length(input.normal);
        if (n_len > 1.0e-5) {
            displaced_position = displaced_position + (input.normal / n_len) * offset;
        }
    }

    var out: VertexOutput;
    let model = object.model * instance_model;
    let world_position = model * vec4<f32>(displaced_position, 1.0);
    out.world_position = world_position.xyz;
    out.clip_position = frame.view_projection * world_position;
    // Inverse-transpose upper 3x3 for rigid rotation * (possibly non-uniform) scale:
    // dividing each column by its squared length gives R * diag(1/sx, 1/sy, 1/sz),
    // keeping normals exact for stretched procedural instances (grass tufts, rocks).
    let ic0 = instance_model[0].xyz;
    let ic1 = instance_model[1].xyz;
    let ic2 = instance_model[2].xyz;
    let normal_matrix = mat3x3<f32>(
        object.normal_matrix[0].xyz,
        object.normal_matrix[1].xyz,
        object.normal_matrix[2].xyz,
    ) * mat3x3<f32>(
        ic0 / max(dot(ic0, ic0), 1.0e-8),
        ic1 / max(dot(ic1, ic1), 1.0e-8),
        ic2 / max(dot(ic2, ic2), 1.0e-8),
    );
    out.world_normal = normalize(normal_matrix * input.normal);
    let tangent = normal_matrix * input.tangent.xyz;
    out.world_tangent = vec4<f32>(tangent, input.tangent.w);
    out.uv = uv;
    out.view_distance = length(world_position.xyz - frame.camera_position.xyz);
    out.view_depth = -(frame.view * world_position).z;
    out.receive_shadow = object.flags.x;
    out.light_list = object.lights;
    out.light_count = object.light_info.x;
    return out;
}

/// Steep parallax occlusion mapping: shifts texture coordinates along the
/// tangent-space view ray according to `height_texture` without changing geometry.
fn parallax_uv(input: VertexOutput, front_facing: bool) -> vec2<f32> {
    var uv = input.uv;
    if (!TN_EXTENDED || material.texture_flags2.z < 0.5 || material.extended4.x <= 1.0e-5) {
        return uv;
    }
    var n = normalize(input.world_normal);
    if (!front_facing) {
        n = -n;
    }
    if (length(input.world_tangent.xyz) <= 1.0e-5) {
        return uv;
    }
    let t = normalize(input.world_tangent.xyz - n * dot(n, input.world_tangent.xyz));
    let b = cross(n, t) * input.world_tangent.w;
    let view_world = normalize(frame.camera_position.xyz - input.world_position);
    let view_ts = normalize(vec3<f32>(dot(view_world, t), dot(view_world, b), dot(view_world, n)));

    let scale = material.extended4.x;
    let num_layers = clamp(material.extended4.y, 4.0, 64.0);
    let layer_depth = 1.0 / num_layers;
    let p = (view_ts.xy / max(abs(view_ts.z), 0.15)) * scale;
    let delta_uv = p / num_layers;

    var current_uv = uv;
    var current_depth = 0.0;
    var current_map_depth = 1.0 - sample_raw_bilinear_wrap(height_texture, current_uv).r;
    let steps = i32(num_layers);
    for (var i: i32 = 0; i < steps; i = i + 1) {
        if (current_depth >= current_map_depth) {
            break;
        }
        current_uv = current_uv - delta_uv;
        current_map_depth = 1.0 - sample_raw_bilinear_wrap(height_texture, current_uv).r;
        current_depth = current_depth + layer_depth;
    }

    let prev_uv = current_uv + delta_uv;
    let after_depth = current_map_depth - current_depth;
    let before_depth = (1.0 - sample_raw_bilinear_wrap(height_texture, prev_uv).r) - (current_depth - layer_depth);
    let denom = after_depth - before_depth;
    let weight = select(0.0, clamp(after_depth / denom, 0.0, 1.0), abs(denom) > 1.0e-5);
    return mix(current_uv, prev_uv, weight);
}

fn shading_normal(input: VertexOutput, front_facing: bool, uv: vec2<f32>) -> vec3<f32> {

    var normal = normalize(input.world_normal);
    if (!front_facing) {
        normal = -normal;
    }
    if (material.texture_flags.y > 0.5) {
        let tangent_sample = textureSample(normal_texture, material_sampler, uv).xyz;
        var tangent_normal = tangent_sample * 2.0 - 1.0;
        tangent_normal = vec3<f32>(tangent_normal.xy * material.params1.x, tangent_normal.z);
        let t = normalize(input.world_tangent.xyz - normal * dot(normal, input.world_tangent.xyz));
        if (length(input.world_tangent.xyz) > 1e-5) {
            let b = cross(normal, t) * input.world_tangent.w;
            normal = normalize(mat3x3<f32>(t, b, normal) * tangent_normal);
        }
    }
    return normal;
}

/// Evaluates the material (and the custom surface hook) for one fragment.
/// Discards alpha masked fragments.
fn material_surface(input: VertexOutput, front_facing: bool) -> Surface {
    let uv = parallax_uv(input, front_facing);

    var base_color = material.base_color;
    if (material.texture_flags.x > 0.5) {
        base_color = base_color * textureSample(base_color_texture, material_sampler, uv);
    }

    var metallic = material.params0.x;
    var roughness = material.params0.y;
    if (material.texture_flags.z > 0.5) {
        let mr = textureSample(metallic_roughness_texture, material_sampler, uv);
        roughness = roughness * mr.g;
        metallic = metallic * mr.b;
    }

    var occlusion = 1.0;
    if (material.texture_flags2.x > 0.5) {
        let ao = textureSample(occlusion_texture, material_sampler, uv).r;
        occlusion = mix(1.0, ao, material.params1.y);
    }

    var emissive = material.emissive.rgb * material.emissive.w;
    if (material.texture_flags.w > 0.5) {
        emissive = emissive * textureSample(emissive_texture, material_sampler, uv).rgb;
    }

    var baked_light = vec3<f32>(0.0);
    if (material.texture_flags2.w > 0.5) {
        baked_light = sample_raw_bilinear_clamp(lightmap_texture, input.uv).rgb * material.extended7.y;
    }

    var surface: Surface;
    surface.albedo = base_color.rgb;
    surface.alpha = base_color.a;
    surface.normal = shading_normal(input, front_facing, uv);
    surface.metallic = clamp(metallic, 0.0, 1.0);
    surface.roughness = roughness;
    surface.occlusion = occlusion;
    surface.emissive = emissive;
    surface.specular = material.specular.rgb;
    surface.shininess = material.params0.w;
    surface.reflectance = material.params0.z;
    surface.shading_model = material.params1.w;
    surface.receive_shadow = input.receive_shadow;
    surface.light_list = input.light_list;
    surface.light_count = input.light_count;
    surface.clearcoat = material.extended0.x;
    surface.clearcoat_roughness = material.extended0.y;
    surface.sheen = material.extended1.rgb;
    surface.sheen_roughness = max(material.extended1.w, 0.07);
    surface.anisotropy = material.extended0.z;
    surface.transmission = material.extended2.x;
    surface.ior = material.extended2.y;
    surface.thickness = material.extended2.z;
    surface.iridescence = material.extended3.x;
    surface.iridescence_ior = material.extended3.y;
    surface.iridescence_thickness = material.extended3.z;
    surface.translucency = material.extended5.w;
    surface.translucency_color = material.extended5.rgb;
    surface.subsurface = material.extended6.w;
    surface.subsurface_color = material.extended6.rgb;
    surface.subsurface_radius = material.extended7.x;
    surface.baked_light = baked_light;
    surface.screen_uv = input.clip_position.xy / frame.screen.xy;
    // The grain runs along the tangent, turned in the tangent plane by the
    // angle in w - so a brushed disc can have its grain go round rather than
    // along the uv.
    let grain = material.extended0.w;
    let base_tangent = input.world_tangent.xyz;
    if (TN_EXTENDED && abs(grain) > 0.0001 && length(base_tangent) > 1.0e-5) {
        let n = surface.normal;
        let t = normalize(base_tangent - n * dot(n, base_tangent));
        let b = cross(n, t) * input.world_tangent.w;
        surface.tangent = t * cos(grain) + b * sin(grain);
    } else {
        surface.tangent = base_tangent;
    }

    var context: SurfaceContext;
    context.world_position = input.world_position;
    context.world_normal = surface.normal;
    context.view_direction = normalize(frame.camera_position.xyz - input.world_position);
    context.uv = input.uv;
    context.screen_uv = input.clip_position.xy / frame.screen.xy;
    context.time = frame.fog_params.z;
    context.custom0 = material.custom0;
    context.custom1 = material.custom1;
    context.custom2 = material.custom2;
    context.custom3 = material.custom3;
    surface = user_surface(context, surface);
    surface.roughness = clamp(surface.roughness, 0.015, 1.0);
    surface.metallic = clamp(surface.metallic, 0.0, 1.0);

    if (TN_MASK && material.specular.w == ALPHA_MASK && surface.alpha < material.params1.z) {
        discard;
    }
    return surface;
}

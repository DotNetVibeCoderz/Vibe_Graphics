// SSAO prepass: view space normal (rgb) and linear view depth (a).

struct Frame {
    view: mat4x4<f32>,
    projection: mat4x4<f32>,
    view_projection: mat4x4<f32>,
    inverse_view_projection: mat4x4<f32>,
    camera_position: vec4<f32>,
    ambient: vec4<f32>,
    fog_color: vec4<f32>,
    fog_params: vec4<f32>,
    misc: vec4<f32>,
    screen: vec4<f32>,
    debug: vec4<f32>,
    sky_sun: vec4<f32>,
    sky_params: vec4<f32>,
    // Kept in step with common.wgsl: this prepass binds the same buffer.
    clip_planes: array<vec4<f32>, 4>,
    clip_count: vec4<f32>,
    light_probe: array<vec4<f32>, 9>,
};

struct ObjectData {
    model: mat4x4<f32>,
    normal_matrix: mat4x4<f32>,
    flags: vec4<f32>,
};

@group(0) @binding(0) var<uniform> frame: Frame;
@group(1) @binding(0) var<uniform> object: ObjectData;

struct GBufferVertex {
    @builtin(position) clip_position: vec4<f32>,
    @location(0) view_normal: vec3<f32>,
    @location(1) view_depth: f32,
    @location(2) world_position: vec3<f32>,
};

struct InstanceInput {
    @location(4) model_0: vec4<f32>,
    @location(5) model_1: vec4<f32>,
    @location(6) model_2: vec4<f32>,
    @location(7) model_3: vec4<f32>,
};

@vertex
fn vs_gbuffer(@location(0) position: vec3<f32>, @location(1) normal: vec3<f32>) -> GBufferVertex {
    var out: GBufferVertex;
    let world = object.model * vec4<f32>(position, 1.0);
    let view_position = frame.view * world;
    out.clip_position = frame.projection * view_position;
    let normal_matrix = mat3x3<f32>(
        object.normal_matrix[0].xyz,
        object.normal_matrix[1].xyz,
        object.normal_matrix[2].xyz,
    );
    out.view_normal = (frame.view * vec4<f32>(normal_matrix * normal, 0.0)).xyz;
    out.view_depth = -view_position.z;
    out.world_position = world.xyz;
    return out;
}

@vertex
fn vs_gbuffer_instanced(
    @location(0) position: vec3<f32>,
    @location(1) normal: vec3<f32>,
    instance: InstanceInput,
) -> GBufferVertex {
    let instance_model = mat4x4<f32>(
        instance.model_0,
        instance.model_1,
        instance.model_2,
        instance.model_3,
    );
    var out: GBufferVertex;
    let world = (object.model * instance_model) * vec4<f32>(position, 1.0);
    let view_position = frame.view * world;
    out.clip_position = frame.projection * view_position;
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
    out.view_normal = (frame.view * vec4<f32>(normal_matrix * normal, 0.0)).xyz;
    out.view_depth = -view_position.z;
    out.world_position = world.xyz;
    return out;
}

@fragment
fn fs_gbuffer(input: GBufferVertex, @builtin(front_facing) front_facing: bool) -> @location(0) vec4<f32> {
    // The prepass has to cut the same geometry away as the colour pass, or SSAO
    // and depth of field occlude against surfaces nothing draws.
    let count = i32(frame.clip_count.x);
    for (var i: i32 = 0; i < count; i = i + 1) {
        let plane = frame.clip_planes[i];
        if (dot(plane.xyz, input.world_position) + plane.w < 0.0) {
            discard;
        }
    }
    var normal = normalize(input.view_normal);
    if (!front_facing) {
        normal = -normal;
    }
    return vec4<f32>(normal, input.view_depth);
}

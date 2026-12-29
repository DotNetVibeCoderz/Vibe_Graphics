// Three.Net shading library shared by the forward pass, the deferred G-buffer
// and the deferred lighting pass: frame and light data, BRDFs, shadows, image
// based lighting and fog.
// Made by Gravicode Studios - led by Kang Fadhil.

const PI: f32 = 3.141592653589793;
const MAX_LIGHTS: u32 = 128u;
const MAX_SHADOW_LAYERS: u32 = 16u;

const SHADING_BASIC: f32 = 0.0;
const SHADING_LAMBERT: f32 = 1.0;
const SHADING_PHONG: f32 = 2.0;
const SHADING_PBR: f32 = 3.0;
const SHADING_TOON: f32 = 4.0;
const SHADING_DEPTH: f32 = 5.0;
const SHADING_NORMAL: f32 = 6.0;

const LIGHT_DIRECTIONAL: f32 = 0.0;
const LIGHT_POINT: f32 = 1.0;
const LIGHT_SPOT: f32 = 2.0;
const LIGHT_AREA: f32 = 3.0;
const LIGHT_AMBIENT: f32 = 4.0;
const LIGHT_HEMISPHERE: f32 = 5.0;

const ALPHA_MASK: f32 = 1.0;

// Feature switches. Scene pipelines rewrite the ones their material and the
// frame do not use to `false` (`pipeline::features::apply`, keyed by
// `PipelineKey::features`), so the driver drops that code; small mobile GPUs
// pay for the register pressure of the full shader even when a branch is never
// taken. Every other pass keeps the defaults, which leave everything on.
const TN_EXTENDED: bool = true; // clearcoat, sheen, anisotropy, iridescence, transmission
const TN_IBL: bool = true;      // image based light from the environment map or procedural sky
const TN_DEBUG: bool = true;    // debug views
const TN_SHADOWS: bool = true;  // shadow map lookups
const TN_CLIP: bool = true;     // clipping planes
const TN_PROBE: bool = true;    // spherical harmonic light probe
const TN_SSAO: bool = true;     // screen space ambient occlusion
const TN_MASK: bool = true;     // alpha masking; a shader that may discard loses the early depth test

struct Frame {
    view: mat4x4<f32>,
    projection: mat4x4<f32>,
    view_projection: mat4x4<f32>,
    inverse_view_projection: mat4x4<f32>,
    // xyz = camera position, w = exposure
    camera_position: vec4<f32>,
    // xyz = ambient colour, w = ambient intensity
    ambient: vec4<f32>,
    // xyz = fog colour, w = fog density
    fog_color: vec4<f32>,
    // x = fog start, y = fog end, z = time, w = environment intensity
    fog_params: vec4<f32>,
    // x = light count, y = environment kind (0 none, 1 equirect, 2 cube), z = near, w = far
    misc: vec4<f32>,
    // xy = target size, z = SSAO enabled, w = SSAO strength on direct light
    screen: vec4<f32>,
    // x = debug view (0 = off), yzw reserved
    debug: vec4<f32>,
    // xyz = direction towards the sun, w = sky mode
    sky_sun: vec4<f32>,
    // x = intensity, y = haze, z = cloud cover, w = rotation
    sky_params: vec4<f32>,
    // Up to four world space planes: xyz = unit normal, w = distance from the
    // origin. A fragment behind any live plane is cut away.
    clip_planes: array<vec4<f32>, 4>,
    // x = how many planes are live, yzw reserved
    clip_count: vec4<f32>,
    // Nine spherical harmonic coefficients of the light probe; w of the first
    // is 1 when a probe is set.
    light_probe: array<vec4<f32>, 9>,
    // Local reflection probe world box min (xyz), w = enabled
    probe_box_min: vec4<f32>,
    // Local reflection probe world box max (xyz), w = intensity
    probe_box_max: vec4<f32>,
    // Local reflection probe world position (xyz), w = box_projection
    probe_position: vec4<f32>,
    // x = blend distance, yzw reserved
    probe_extra: vec4<f32>,
    // Planar reflection mirrored view-projection matrix
    planar_view_proj: mat4x4<f32>,
    // Planar reflection world plane: xyz = unit normal, w = -dot(normal, point)
    planar_plane: vec4<f32>,
    // x = intensity (>0 enabled), y = normal distortion, z = max roughness, w = plane tolerance
    planar_params: vec4<f32>,
};

/// True where a fragment falls behind one of the clipping planes. Called at the
/// top of every fragment stage, before anything is shaded that would be thrown
/// away - a section through a model without opening the model.
fn is_clipped(world_position: vec3<f32>) -> bool {
    if (!TN_CLIP) {
        return false;
    }
    let count = i32(frame.clip_count.x);
    for (var i: i32 = 0; i < count; i = i + 1) {
        let plane = frame.clip_planes[i];
        if (dot(plane.xyz, world_position) + plane.w < 0.0) {
            return true;
        }
    }
    return false;
}

struct Light {
    // xyz = position, w = kind
    position: vec4<f32>,
    // xyz = direction, w = range
    direction: vec4<f32>,
    // xyz = colour, w = intensity
    color: vec4<f32>,
    // x = cos(inner), y = cos(outer), z = width, w = height
    params: vec4<f32>,
    // x = first shadow layer (-1 = none), y = cascades (or 6 cube faces), z = depth bias, w = normal bias
    shadow: vec4<f32>,
    // x = shadow strength
    shadow_extra: vec4<f32>,
};

struct LightBuffer {
    lights: array<Light, MAX_LIGHTS>,
};

struct ShadowData {
    matrices: array<mat4x4<f32>, MAX_SHADOW_LAYERS>,
    cascade_splits: vec4<f32>,
    // x = texel size, y = PCF radius, z = cascade blend, w = enabled
    params: vec4<f32>,
    // World space size of one shadow texel, per layer (MAX_SHADOW_LAYERS values).
    texel_world: array<vec4<f32>, 4>,
    // x = PCSS enabled, y = light size, z = max filter radius (texels), w = blocker search radius (texels)
    pcss: vec4<f32>,
};

@group(0) @binding(0) var<uniform> frame: Frame;
@group(0) @binding(1) var<uniform> light_buffer: LightBuffer;
@group(0) @binding(2) var environment_texture: texture_2d<f32>;
@group(0) @binding(3) var environment_sampler: sampler;
@group(0) @binding(4) var shadow_map: texture_depth_2d_array;
@group(0) @binding(5) var shadow_sampler: sampler_comparison;
@group(0) @binding(6) var<uniform> shadows: ShadowData;
@group(0) @binding(7) var ao_texture: texture_2d<f32>;
@group(0) @binding(8) var ao_sampler: sampler;
@group(0) @binding(9) var environment_cube: texture_cube<f32>;
@group(0) @binding(10) var scene_color_texture: texture_2d<f32>;
@group(0) @binding(11) var reflection_probe_cube: texture_cube<f32>;
@group(0) @binding(12) var shadow_depth_sampler: sampler;
@group(0) @binding(13) var planar_reflection_texture: texture_2d<f32>;

/// Everything the lighting needs about one shaded point. Custom surface
/// shaders receive and return this struct.
struct Surface {
    albedo: vec3<f32>,
    alpha: f32,
    normal: vec3<f32>,
    metallic: f32,
    emissive: vec3<f32>,
    roughness: f32,
    specular: vec3<f32>,
    occlusion: f32,
    shininess: f32,
    reflectance: f32,
    shading_model: f32,
    receive_shadow: f32,
    /// The lights that reach this object, as 8 bit indices into the light
    /// buffer, four per component. Only the first `light_count - 1` are used;
    /// `light_count == 0` (a zeroed surface, the deferred pass) means every light.
    light_list: vec4<u32>,
    light_count: u32,
    /// A thin glossy layer over the whole surface: car paint, lacquer, a
    /// varnished floor. 0 is off.
    clearcoat: f32,
    clearcoat_roughness: f32,
    /// Retroreflective rim for cloth - velvet, satin, brushed wool. Black is off.
    sheen: vec3<f32>,
    sheen_roughness: f32,
    /// Stretches the highlight along the surface grain: brushed metal, hair,
    /// a vinyl record. 0 is off, 1 stretches along the tangent, -1 across it.
    anisotropy: f32,
    /// The surface tangent, which is the direction the grain runs.
    tangent: vec3<f32>,
    /// How much light passes through rather than reflecting: glass, water, a
    /// gemstone. 0 is opaque.
    transmission: f32,
    /// Index of refraction: 1.0 air, 1.33 water, 1.5 window glass, 2.4 diamond.
    ior: f32,
    /// Thickness of the glass in metres. Thicker bends further and absorbs more.
    thickness: f32,
    /// A thin film over the surface: soap bubble, oil slick, anodised metal.
    /// 0 is off.
    iridescence: f32,
    /// Index of refraction of the film.
    iridescence_ior: f32,
    /// Thickness of the film in nanometres, which is what sets the hue.
    iridescence_thickness: f32,
    /// Thin-surface backlit light transmission (leaves, curtains, paper), 0..1.
    translucency: f32,
    /// Tint applied to light passing through a translucent surface.
    translucency_color: vec3<f32>,
    /// Subsurface scattering strength (skin, wax, marble), 0..1.
    subsurface: f32,
    /// Warm scatter colour bleeding across shadow terminators.
    subsurface_color: vec3<f32>,
    /// Wrap width / scattering softness for subsurface scattering.
    subsurface_radius: f32,
    /// Pre-baked diffuse irradiance from the material lightmap.
    baked_light: vec3<f32>,
    /// Where this fragment is on screen, for sampling what is behind it.
    screen_uv: vec2<f32>,
};

fn distribution_ggx(n_dot_h: f32, roughness: f32) -> f32 {
    let a = roughness * roughness;
    let a2 = a * a;
    let denom = n_dot_h * n_dot_h * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denom * denom, 1e-7);
}

fn geometry_smith(n_dot_v: f32, n_dot_l: f32, roughness: f32) -> f32 {
    // Schlick-GGX with the direct lighting remapping of the roughness.
    let r = roughness + 1.0;
    let k = (r * r) / 8.0;
    let gv = n_dot_v / (n_dot_v * (1.0 - k) + k);
    let gl = n_dot_l / (n_dot_l * (1.0 - k) + k);
    return gv * gl;
}

fn fresnel_schlick(cos_theta: f32, f0: vec3<f32>) -> vec3<f32> {
    return f0 + (vec3<f32>(1.0) - f0) * pow(clamp(1.0 - cos_theta, 0.0, 1.0), 5.0);
}

fn fresnel_schlick_roughness(cos_theta: f32, f0: vec3<f32>, roughness: f32) -> vec3<f32> {
    let inv_rough = vec3<f32>(1.0 - roughness);
    return f0 + (max(inv_rough, f0) - f0) * pow(clamp(1.0 - cos_theta, 0.0, 1.0), 5.0);
}

// Windowed inverse square falloff (Karis, "Real Shading in Unreal Engine 4").
fn distance_attenuation(distance: f32, range: f32) -> f32 {
    let inv_square = 1.0 / max(distance * distance, 1e-4);
    if (range <= 0.0) {
        return inv_square;
    }
    let ratio = distance / range;
    let window = clamp(1.0 - ratio * ratio * ratio * ratio, 0.0, 1.0);
    return inv_square * window * window;
}

fn sample_environment(direction: vec3<f32>, lod: f32) -> vec3<f32> {
    // A cube is sampled by direction outright, which is even everywhere. The
    // equirectangular path has to go through angles, and crowds its samples at
    // the poles - misc.y says which one is bound: 2 is a cube, 1 is flat.
    if (frame.misc.y > 1.5) {
        return textureSampleLevel(environment_cube, environment_sampler, direction, lod).rgb;
    }
    let uv = vec2<f32>(
        atan2(direction.z, direction.x) / (2.0 * PI) + 0.5,
        acos(clamp(direction.y, -1.0, 1.0)) / PI,
    );
    return textureSampleLevel(environment_texture, environment_sampler, uv, lod).rgb;
}

// ---------------------------------------------------------------------- sky

fn sky_hash(p: vec2<f32>) -> f32 {
    return fract(sin(dot(p, vec2<f32>(127.1, 311.7))) * 43758.5453);
}

fn sky_value(p: vec2<f32>) -> f32 {
    let i = floor(p);
    let f = fract(p);
    let w = f * f * (3.0 - 2.0 * f);
    let a = mix(sky_hash(i), sky_hash(i + vec2<f32>(1.0, 0.0)), w.x);
    let b = mix(sky_hash(i + vec2<f32>(0.0, 1.0)), sky_hash(i + vec2<f32>(1.0, 1.0)), w.x);
    return mix(a, b, w.y);
}

fn sky_fbm(p: vec2<f32>) -> f32 {
    var sum = 0.0;
    var amplitude = 0.5;
    var point = p;
    for (var i: i32 = 0; i < 5; i = i + 1) {
        sum = sum + sky_value(point) * amplitude;
        amplitude = amplitude * 0.5;
        point = point * 2.02;
    }
    return sum;
}

/// A sky from the sun direction alone: height gradient, horizon haze, forward
/// scattering around the sun, a sun disc bright enough for bloom, and an
/// optional cloud sheet.
fn procedural_sky(
    direction: vec3<f32>,
    sun: vec3<f32>,
    haze: f32,
    clouds: f32,
    time: f32,
    // 1 draws the sky as it is; towards 0 the small bright things - the discs,
    // the stars - fade out, which is what a rough reflection of it looks like.
    sharp: f32,
) -> vec3<f32> {
    let up = clamp(direction.y, -1.0, 1.0);
    // Night is simply the sun being below the horizon.
    let night = 1.0 - clamp((sun.y + 0.12) / 0.32, 0.0, 1.0);
    let daylight = 1.0 - night;

    let zenith = mix(vec3<f32>(0.035, 0.115, 0.40), vec3<f32>(0.004, 0.009, 0.035), night);
    let horizon = mix(vec3<f32>(0.42, 0.56, 0.80), vec3<f32>(0.022, 0.035, 0.085), night);
    let blend = pow(clamp(1.0 - max(up, 0.0), 0.0, 1.0), max(4.5 - haze * 3.0 - clouds * 2.5, 0.6));
    var color = mix(zenith, horizon, blend);

    // Below the horizon the sky carries on as haze, so whatever the scene puts
    // there - ground, water, nothing - meets it without a seam.
    let ground = mix(horizon * 0.72, vec3<f32>(0.012, 0.016, 0.03), night);
    color = mix(ground, color, smoothstep(-0.12, 0.0, up));

    let sun_dot = max(dot(direction, sun), 0.0);
    let warm = mix(vec3<f32>(1.0, 0.42, 0.13), vec3<f32>(1.0, 0.88, 0.68), clamp(sun.y * 2.5, 0.0, 1.0));
    color = color + warm * pow(sun_dot, 5.0) * 0.6 * daylight;
    color = color + warm * pow(sun_dot, 64.0) * 1.4 * daylight;
    color = color + vec3<f32>(1.0, 0.95, 0.86) * smoothstep(0.99955, 0.99975, sun_dot) * 26.0 * daylight * sharp;

    let moon_dot = max(dot(direction, -sun), 0.0);
    color = color + vec3<f32>(0.78, 0.84, 1.0) * smoothstep(0.9992, 0.9996, moon_dot) * 7.0 * night * sharp;

    if (night > 0.02 && up > -0.02 && sharp > 0.01) {
        let cell = floor(direction.xz * 260.0 / max(abs(direction.y) + 0.35, 0.35));
        let twinkle = sky_hash(cell);
        let spark = step(0.9975, twinkle) * (0.6 + 0.4 * sin(time * 2.0 + twinkle * 40.0));
        color = color + vec3<f32>(0.9, 0.93, 1.0) * spark * night * 3.0 * sharp;
    }

    if (clouds > 0.01 && up > 0.005) {
        // A plane at altitude, projected onto the view ray and drifting.
        let plane = direction.xz / max(direction.y, 0.06) * 0.35 + vec2<f32>(time * 0.004, time * 0.002);
        let density = sky_fbm(plane);
        let cover = smoothstep(1.0 - clouds * 1.45, 1.0 - clouds * 0.55, density);
        let top = mix(vec3<f32>(0.30, 0.31, 0.35), vec3<f32>(1.10, 1.06, 1.00), clamp(sun.y * 1.6, 0.0, 1.0));
        let base = mix(vec3<f32>(0.10, 0.11, 0.14), vec3<f32>(0.48, 0.47, 0.50), clamp(sun.y * 1.6, 0.0, 1.0));
        let lit = mix(base, top, clamp(density * 1.6, 0.0, 1.0)) * mix(1.0, 0.18, night);
        color = mix(color, lit, cover * smoothstep(0.005, 0.20, up));
    }

    return color;
}

/// The sky in a direction, as the sky pass draws it. Material shaders call this
/// for reflections, so what a lake mirrors is the sky actually overhead.
fn sky_color(direction: vec3<f32>) -> vec3<f32> {
    let mode = u32(frame.sky_sun.w);
    var color: vec3<f32>;
    if (mode == 1u) {
        // The environment map, spun around the vertical axis if asked.
        let rotation = frame.sky_params.w;
        let c = cos(rotation);
        let s = sin(rotation);
        let spun = vec3<f32>(
            direction.x * c - direction.z * s,
            direction.y,
            direction.x * s + direction.z * c,
        );
        color = sample_environment(spun, 0.0) * frame.fog_params.w;
    } else {
        color = procedural_sky(
            direction,
            normalize(frame.sky_sun.xyz),
            frame.sky_params.y,
            frame.sky_params.z,
            frame.fog_params.z,
            1.0,
        );
    }
    return color * frame.sky_params.x;
}

/// The procedural sky as a surface of the given roughness sees it. There is no
/// mip chain to blur a generated sky with, so the parts that would disappear
/// into a blur - the sun and moon discs, the stars - are faded out instead.
fn sky_radiance(direction: vec3<f32>, roughness: f32) -> vec3<f32> {
    let sky = procedural_sky(
        direction,
        normalize(frame.sky_sun.xyz),
        frame.sky_params.y,
        frame.sky_params.z,
        frame.fog_params.z,
        clamp(1.0 - roughness, 0.0, 1.0),
    );
    return sky * frame.sky_params.x;
}

// ------------------------------------------------------------------ shadows

const POISSON_DISK_16 = array<vec2<f32>, 16>(
    vec2<f32>(-0.94201624, -0.39906216),
    vec2<f32>(0.94558609, -0.76890725),
    vec2<f32>(-0.09418410, -0.92938870),
    vec2<f32>(0.34495938, 0.29387760),
    vec2<f32>(-0.91588581, 0.45771432),
    vec2<f32>(-0.81544232, -0.87912464),
    vec2<f32>(-0.38277543, 0.27676845),
    vec2<f32>(0.97484398, 0.75648379),
    vec2<f32>(0.44323325, -0.97511554),
    vec2<f32>(0.53742981, -0.47373420),
    vec2<f32>(-0.26496911, -0.41893023),
    vec2<f32>(0.79197514, 0.19090188),
    vec2<f32>(-0.24188840, 0.99706507),
    vec2<f32>(-0.81409955, 0.91437590),
    vec2<f32>(0.19984126, 0.78641367),
    vec2<f32>(0.14383161, -0.14100790),
);

fn sample_shadow_layer(layer: i32, world_position: vec3<f32>, bias: f32) -> f32 {
    let clip = shadows.matrices[layer] * vec4<f32>(world_position, 1.0);
    let ndc = clip.xyz / clip.w;
    let uv = vec2<f32>(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
    if (any(uv < vec2<f32>(0.0)) || any(uv > vec2<f32>(1.0)) || ndc.z < 0.0 || ndc.z > 1.0) {
        return 1.0;
    }

    let reference = ndc.z - bias;
    let texel = shadows.params.x;

    // Contact-hardening soft shadows (PCSS): search for blockers around the
    // receiver, estimate penumbra width from blocker-to-receiver depth distance,
    // then run a variable-radius Poisson PCF filter.
    if (shadows.pcss.x > 0.5) {
        let search_radius = shadows.pcss.w * texel;
        let angle = fract(sin(dot(world_position.xz * 31.7 + world_position.y * 17.3, vec2<f32>(12.9898, 78.233))) * 43758.5453) * 6.2831853;
        let ca = cos(angle);
        let sa = sin(angle);
        var blocker_sum = 0.0;
        var blocker_count = 0.0;
        for (var i: i32 = 0; i < 16; i = i + 1) {
            let p = POISSON_DISK_16[i];
            let rot = vec2<f32>(p.x * ca - p.y * sa, p.x * sa + p.y * ca);
            let sample_depth = textureSampleLevel(shadow_map, shadow_depth_sampler, uv + rot * search_radius, layer, 0);
            if (sample_depth < reference) {
                blocker_sum = blocker_sum + sample_depth;
                blocker_count = blocker_count + 1.0;
            }
        }
        if (blocker_count < 0.5) {
            return 1.0;
        }
        let avg_blocker = blocker_sum / blocker_count;
        let receiver_distance = max(reference - avg_blocker, 0.0);
        // Penumbra scales with distance between occluder and receiver: sharp at
        // contact (receiver_distance ~ 0) and progressively softer further away.
        let penumbra_texels = clamp(
            receiver_distance * shadows.pcss.y * (1.0 / max(texel, 1e-5)) * 2.5,
            0.5,
            shadows.pcss.z,
        );
        let filter_radius = penumbra_texels * texel;
        var lit = 0.0;
        for (var i: i32 = 0; i < 16; i = i + 1) {
            let p = POISSON_DISK_16[i];
            let rot = vec2<f32>(p.x * ca - p.y * sa, p.x * sa + p.y * ca);
            lit = lit + textureSampleCompareLevel(shadow_map, shadow_sampler, uv + rot * filter_radius, layer, reference);
        }
        return lit / 16.0;
    }

    // Percentage closer filtering over a (2r+1)^2 texel footprint.
    let radius = i32(shadows.params.y);
    var lit = 0.0;
    var taps = 0.0;
    for (var y: i32 = -radius; y <= radius; y = y + 1) {
        for (var x: i32 = -radius; x <= radius; x = x + 1) {
            let offset = vec2<f32>(f32(x), f32(y)) * texel;
            lit = lit + textureSampleCompareLevel(shadow_map, shadow_sampler, uv + offset, layer, reference);
            taps = taps + 1.0;
        }
    }
    return lit / max(taps, 1.0);
}

fn shadow_visibility(light: Light, world_position: vec3<f32>, normal: vec3<f32>, view_depth: f32, receive: f32) -> f32 {
    if (shadows.params.w < 0.5 || light.shadow.x < 0.0 || receive < 0.5) {
        return 1.0;
    }

    let kind = light.position.w;
    var to_light = -normalize(light.direction.xyz);
    if (kind != LIGHT_DIRECTIONAL) {
        to_light = normalize(light.position.xyz - world_position);
    }
    let n_dot_l = clamp(dot(normal, to_light), 0.0, 1.0);

    var layer = i32(light.shadow.x);
    let cascades = i32(light.shadow.y);
    var fade = 0.0;

    if (kind == LIGHT_POINT) {
        // Cube shadow: six layers, picked by the major axis of the light to
        // fragment vector, in the order the planner writes them.
        let offset_to_fragment = world_position - light.position.xyz;
        let magnitude = abs(offset_to_fragment);
        var face = 0;
        if (magnitude.x >= magnitude.y && magnitude.x >= magnitude.z) {
            face = select(1, 0, offset_to_fragment.x > 0.0);
        } else if (magnitude.y >= magnitude.z) {
            face = select(3, 2, offset_to_fragment.y > 0.0);
        } else {
            face = select(5, 4, offset_to_fragment.z > 0.0);
        }
        layer = layer + face;
    }

    if (kind == LIGHT_DIRECTIONAL) {
        let last_split = shadows.cascade_splits[max(cascades - 1, 0)];
        if (view_depth > last_split) {
            return 1.0;
        }
        var cascade = 0;
        for (var i: i32 = 0; i < cascades - 1; i = i + 1) {
            if (view_depth > shadows.cascade_splits[i]) {
                cascade = i + 1;
            }
        }
        layer = layer + cascade;
        // Fade the far edge of the last cascade instead of cutting it off.
        fade = smoothstep(last_split * (1.0 - shadows.params.z), last_split, view_depth);
    }

    // Normal offset, measured in shadow texels of the chosen layer and grown at
    // grazing angles where acne shows first.
    let texel_world = shadows.texel_world[layer / 4][layer % 4];
    let offset = normal * light.shadow.w * texel_world * (1.5 - n_dot_l);
    let visibility = sample_shadow_layer(layer, world_position + offset, light.shadow.z);
    return mix(1.0, mix(visibility, 1.0, fade), light.shadow_extra.x);
}

// ------------------------------------------------------------------ lights

/// The Charlie distribution Estevez and Kulla use for cloth: unlike GGX it
/// peaks at grazing angles, which is why velvet lights up around its edge
/// instead of in the middle.
/// GGX with a different width along and across the grain. A circular highlight
/// becomes a streak, which is the whole of what brushed metal looks like.
fn distribution_ggx_anisotropic(
    n_dot_h: f32,
    t_dot_h: f32,
    b_dot_h: f32,
    roughness_t: f32,
    roughness_b: f32,
) -> f32 {
    let at = max(roughness_t * roughness_t, 1.0e-4);
    let ab = max(roughness_b * roughness_b, 1.0e-4);
    // The isotropic GGX denominator with the two axes separated out.
    let d = t_dot_h * t_dot_h / (at * at) + b_dot_h * b_dot_h / (ab * ab) + n_dot_h * n_dot_h;
    return 1.0 / max(PI * at * ab * d * d, 1.0e-7);
}

fn distribution_charlie(n_dot_h: f32, roughness: f32) -> f32 {
    let alpha = max(roughness * roughness, 1.0e-3);
    let inv = 1.0 / alpha;
    let sin2 = max(1.0 - n_dot_h * n_dot_h, 1.0e-6);
    return (2.0 + inv) * pow(sin2, inv * 0.5) / (2.0 * PI);
}

/// A cheap visibility term for the sheen lobe (Ashikhmin), which keeps it from
/// blowing up at the rim where the Charlie lobe is strongest.
fn visibility_sheen(n_dot_v: f32, n_dot_l: f32) -> f32 {
    return 1.0 / (4.0 * (n_dot_l + n_dot_v - n_dot_l * n_dot_v) + 1.0e-4);
}

// ----------------------------------------------------- thin film iridescence

/// A film only hundreds of nanometres thick makes the light reflected off its
/// top surface interfere with the light reflected off the base underneath.
/// Which wavelengths cancel and which reinforce depends on how much further
/// the second ray travelled, so the hue swings with the viewing angle instead
/// of being a colour the material has. This is the Belcour-Barla model, the
/// one KHR_materials_iridescence specifies.
const XYZ_TO_REC709 = mat3x3<f32>(
    vec3<f32>(3.2404542, -0.9692660, 0.0556434),
    vec3<f32>(-1.5371385, 1.8760108, -0.2040259),
    vec3<f32>(-0.4985314, 0.0415560, 1.0572252),
);

/// The index of refraction a dielectric with this normal incidence
/// reflectance would have, which is what the second interface is described in.
fn fresnel0_to_ior(fresnel0: vec3<f32>) -> vec3<f32> {
    let sqrt_f0 = sqrt(clamp(fresnel0, vec3<f32>(0.0), vec3<f32>(0.9999)));
    return (vec3<f32>(1.0) + sqrt_f0) / max(vec3<f32>(1.0) - sqrt_f0, vec3<f32>(1.0e-4));
}

fn ior_to_fresnel0(transmitted: vec3<f32>, incident: f32) -> vec3<f32> {
    let r = (transmitted - vec3<f32>(incident)) / (transmitted + vec3<f32>(incident));
    return r * r;
}

/// How much colour a given optical path difference is worth to the eye, as a
/// sum of Gaussians fitted to the CIE colour matching curves. This is where
/// the rainbow comes from: the phase shift is one number, and this is what
/// turns it into a hue.
fn eval_sensitivity(opd: f32, shift: vec3<f32>) -> vec3<f32> {
    let phase = 2.0 * PI * opd * 1.0e-9;
    let val = vec3<f32>(5.4856e-13, 4.4201e-13, 5.2481e-13);
    let pos = vec3<f32>(1.6810e+06, 1.7953e+06, 2.2084e+06);
    let variance = vec3<f32>(4.3278e+09, 9.3046e+09, 6.6121e+09);

    var xyz = val * sqrt(2.0 * PI * variance) * cos(pos * phase + shift)
        * exp(-(phase * phase) * variance);
    xyz.x = xyz.x + 9.7470e-14 * sqrt(2.0 * PI * 4.5282e+09)
        * cos(2.2399e+06 * phase + shift.x) * exp(-4.5282e+09 * phase * phase);
    xyz = xyz / 1.0685e-7;
    return XYZ_TO_REC709 * xyz;
}

/// The reflectance of a thin film sitting on a base of reflectance `base_f0`,
/// seen at `cos_theta1`. It returns a colour rather than a scalar, which is
/// the entire point of the effect.
fn eval_iridescence(
    outside_ior: f32,
    film_ior: f32,
    cos_theta1: f32,
    thickness: f32,
    base_f0: vec3<f32>,
) -> vec3<f32> {
    // A film of no thickness is not a film: fade its index back towards the
    // air around it so that turning thickness down turns the effect off
    // instead of leaving a flat tint behind.
    let iridescence_ior = mix(outside_ior, film_ior, smoothstep(0.0, 0.03, thickness));
    let ratio = outside_ior / iridescence_ior;
    let sin_theta2_sq = ratio * ratio * (1.0 - cos_theta1 * cos_theta1);
    let cos_theta2_sq = 1.0 - sin_theta2_sq;
    if (cos_theta2_sq < 0.0) {
        // Total internal reflection: all of it comes back, none of it interferes.
        return vec3<f32>(1.0);
    }
    let cos_theta2 = sqrt(cos_theta2_sq);

    // First interface: the air against the film.
    let r0 = ior_to_fresnel0(vec3<f32>(iridescence_ior), outside_ior).x;
    let r12 = fresnel_schlick(cos_theta1, vec3<f32>(r0)).x;
    let t121 = 1.0 - r12;
    var phi12 = 0.0;
    if (iridescence_ior < outside_ior) {
        phi12 = PI;
    }
    let phi21 = PI - phi12;

    // Second interface: the film against whatever the surface is made of.
    let base_ior = fresnel0_to_ior(base_f0);
    let r23 = fresnel_schlick(cos_theta2, ior_to_fresnel0(base_ior, iridescence_ior));
    var phi23 = vec3<f32>(0.0);
    if (base_ior.x < iridescence_ior) { phi23.x = PI; }
    if (base_ior.y < iridescence_ior) { phi23.y = PI; }
    if (base_ior.z < iridescence_ior) { phi23.z = PI; }

    // How much further the ray that went through the film had to travel.
    let opd = 2.0 * iridescence_ior * thickness * cos_theta2;
    let phi = vec3<f32>(phi21) + phi23;

    let r123 = clamp(r12 * r23, vec3<f32>(1.0e-5), vec3<f32>(0.9999));
    let r123_root = sqrt(r123);
    let rs = (t121 * t121) * r23 / (vec3<f32>(1.0) - r123);

    // The constant term, then two orders of the interference series. The terms
    // shrink by a factor of r123 each time, and by the third the difference is
    // below what a display can show, so the reference implementations stop at
    // two as well.
    var result = r12 + rs;
    var cm = rs - vec3<f32>(t121);
    for (var m = 1; m <= 2; m = m + 1) {
        cm = cm * r123_root;
        result = result + cm * 2.0 * eval_sensitivity(f32(m) * opd, f32(m) * phi);
    }

    // Interference can land outside the gamut and the Gaussian fit can dip
    // slightly below zero; a negative reflectance is not a colour.
    return max(result, vec3<f32>(0.0));
}

/// The Fresnel term a surface shows once a thin film is over it, faded in by
/// how much film there is. With `iridescence` at 0 this is exactly the plain
/// Schlick term, so a material that does not ask for it pays only a branch.
fn iridescent_fresnel(surface: Surface, f0: vec3<f32>, cos_theta: f32) -> vec3<f32> {
    let base = fresnel_schlick(cos_theta, f0);
    if (!TN_EXTENDED || surface.iridescence <= 0.0) {
        return base;
    }
    let film = eval_iridescence(
        1.0,
        max(surface.iridescence_ior, 1.0),
        cos_theta,
        max(surface.iridescence_thickness, 0.0),
        f0,
    );
    return mix(base, film, clamp(surface.iridescence, 0.0, 1.0));
}

/// What a Lambertian surface facing `normal` reflects from the light probe,
/// per unit albedo. The band weights are the cosine lobe the surface
/// integrates over - pi, two thirds of pi and a quarter of pi - each already
/// divided by the pi that turns irradiance into reflected radiance.
fn light_probe_irradiance(normal: vec3<f32>) -> vec3<f32> {
    let x = normal.x;
    let y = normal.y;
    let z = normal.z;
    var total = frame.light_probe[0].rgb * 0.282095;
    total = total + frame.light_probe[1].rgb * (0.488603 * y * (2.0 / 3.0));
    total = total + frame.light_probe[2].rgb * (0.488603 * z * (2.0 / 3.0));
    total = total + frame.light_probe[3].rgb * (0.488603 * x * (2.0 / 3.0));
    total = total + frame.light_probe[4].rgb * (1.092548 * x * y * 0.25);
    total = total + frame.light_probe[5].rgb * (1.092548 * y * z * 0.25);
    total = total + frame.light_probe[6].rgb * (0.315392 * (3.0 * z * z - 1.0) * 0.25);
    total = total + frame.light_probe[7].rgb * (1.092548 * x * z * 0.25);
    total = total + frame.light_probe[8].rgb * (0.546274 * (x * x - y * y) * 0.25);
    // A three band fit of a dark room with a bright window in it can ring below
    // zero. Negative light is not light.
    return max(total, vec3<f32>(0.0));
}

fn surface_f0(surface: Surface) -> vec3<f32> {
    let dielectric = vec3<f32>(0.16 * surface.reflectance * surface.reflectance);
    return mix(dielectric, surface.albedo, surface.metallic);
}

fn evaluate_light(light: Light, surface: Surface, view: vec3<f32>, world_position: vec3<f32>, visibility: f32) -> vec3<f32> {
    let kind = light.position.w;
    var to_light = -normalize(light.direction.xyz);
    var attenuation = 1.0;

    if (kind == LIGHT_POINT || kind == LIGHT_SPOT || kind == LIGHT_AREA) {
        let delta = light.position.xyz - world_position;
        let distance = length(delta);
        if (distance < 1e-5) {
            return vec3<f32>(0.0);
        }
        to_light = delta / distance;
        attenuation = distance_attenuation(distance, light.direction.w);
        if (kind == LIGHT_SPOT) {
            let cos_angle = dot(normalize(light.direction.xyz), -to_light);
            let spot = clamp(
                (cos_angle - light.params.y) / max(light.params.x - light.params.y, 1e-4),
                0.0,
                1.0,
            );
            attenuation = attenuation * spot * spot;
        } else if (kind == LIGHT_AREA) {
            // Diffuse disc approximation: fade by the angle to the light plane.
            let facing = clamp(dot(normalize(light.direction.xyz), -to_light), 0.0, 1.0);
            attenuation = attenuation * facing * light.params.z * light.params.w;
        }
    }

    let n_dot_l = dot(surface.normal, to_light);
    if (attenuation <= 0.0) {
        return vec3<f32>(0.0);
    }

    var total = vec3<f32>(0.0);

    if (n_dot_l > 0.0 && visibility > 0.0) {
        let radiance = light.color.rgb * light.color.w * attenuation * visibility;

        if (surface.shading_model == SHADING_LAMBERT) {
            return surface.albedo * radiance * n_dot_l;
        }

        if (surface.shading_model == SHADING_TOON) {
            // Diffuse quantised into bands, which is the whole of the cel look.
            // The band count rides in shininess, free here because only the Phong
            // model reads it and a material is one model at a time.
            let bands = max(floor(surface.shininess), 2.0);
            let stepped = floor(n_dot_l * bands) / (bands - 1.0);
            return surface.albedo * radiance * clamp(stepped, 0.0, 1.0);
        }

        if (surface.shading_model == SHADING_PHONG) {
            let half_vector = normalize(to_light + view);
            let specular_term = pow(max(dot(surface.normal, half_vector), 0.0), surface.shininess);
            return (surface.albedo + surface.specular * specular_term) * radiance * n_dot_l;
        }

        // Cook-Torrance microfacet BRDF.
        let f0 = surface_f0(surface);
        let half_vector = normalize(to_light + view);
        let n_dot_v = max(dot(surface.normal, view), 1e-4);
        let n_dot_h = max(dot(surface.normal, half_vector), 0.0);
        let v_dot_h = max(dot(view, half_vector), 0.0);

        var d = distribution_ggx(n_dot_h, surface.roughness);
        if (TN_EXTENDED && abs(surface.anisotropy) > 0.001 && length(surface.tangent) > 1.0e-4) {
            // Orthonormalise against the shading normal, which a normal map moves.
            let tangent = normalize(surface.tangent - surface.normal * dot(surface.normal, surface.tangent));
            let bitangent = cross(surface.normal, tangent);
            // Widen one axis and narrow the other, keeping the mean roughness, so
            // turning anisotropy up does not also make the surface look rougher.
            let stretch = sqrt(1.0 - clamp(abs(surface.anisotropy), 0.0, 0.98));
            let along = select(surface.roughness / stretch, surface.roughness * stretch, surface.anisotropy < 0.0);
            let across = select(surface.roughness * stretch, surface.roughness / stretch, surface.anisotropy < 0.0);
            d = distribution_ggx_anisotropic(
                n_dot_h,
                dot(tangent, half_vector),
                dot(bitangent, half_vector),
                clamp(along, 0.01, 1.0),
                clamp(across, 0.01, 1.0),
            );
        }
        let g = geometry_smith(n_dot_v, n_dot_l, surface.roughness);
        let f = iridescent_fresnel(surface, f0, v_dot_h);

        let specular = (d * g * f) / max(4.0 * n_dot_v * n_dot_l, 1e-4);
        let kd = (vec3<f32>(1.0) - f) * (1.0 - surface.metallic);
        let diffuse = kd * surface.albedo / PI;
        var result = diffuse + specular;

        // Cloth: a wide retroreflective lobe over the top, strongest at the rim.
        if (TN_EXTENDED && any(surface.sheen > vec3<f32>(0.0))) {
            let sheen_d = distribution_charlie(n_dot_h, surface.sheen_roughness);
            let sheen_v = visibility_sheen(n_dot_v, n_dot_l);
            result = result + surface.sheen * sheen_d * sheen_v;
        }

        // A clear lacquer over everything: its own narrow lobe, always dielectric,
        // and what it reflects it also takes away from the layer underneath.
        if (TN_EXTENDED && surface.clearcoat > 0.0) {
            let coat_roughness = clamp(surface.clearcoat_roughness, 0.03, 1.0);
            let coat_d = distribution_ggx(n_dot_h, coat_roughness);
            let coat_g = geometry_smith(n_dot_v, n_dot_l, coat_roughness);
            // 0.04 is the Fresnel reflectance of a clear coat at normal incidence.
            let coat_f = 0.04 + 0.96 * pow(clamp(1.0 - v_dot_h, 0.0, 1.0), 5.0);
            let coat = (coat_d * coat_g * coat_f) / max(4.0 * n_dot_v * n_dot_l, 1e-4);
            let attenuation_coat = 1.0 - surface.clearcoat * coat_f;
            result = result * attenuation_coat + vec3<f32>(coat * surface.clearcoat);
        }

        total = total + result * radiance * n_dot_l;
    }

    // Thin-surface translucency (leaves, curtains, paper): light passing through
    // from behind illuminates the surface without making objects behind visible.
    if (TN_EXTENDED && surface.translucency > 0.0 && surface.shading_model == SHADING_PBR) {
        let back_radiance = light.color.rgb * light.color.w * attenuation * visibility;
        let back_diffuse = max(dot(-surface.normal, to_light), 0.0);
        let scatter_dir = normalize(to_light + surface.normal * 0.35);
        let forward_scatter = pow(clamp(dot(view, -scatter_dir), 0.0, 1.0), 4.0);
        let trans_term = (back_diffuse * 0.65 + forward_scatter * 0.85) * (1.0 - surface.metallic) / PI;
        total = total + surface.albedo * surface.translucency_color * surface.translucency * trans_term * back_radiance;
    }

    // Subsurface scattering (skin, wax, jade): light wraps softly past the
    // shadow terminator and scatters forward through thin regions tinted by
    // the subsurface scatter colour.
    if (TN_EXTENDED && surface.subsurface > 0.0 && surface.shading_model == SHADING_PBR) {
        let sss_radiance = light.color.rgb * light.color.w * attenuation * mix(0.2, 1.0, visibility);
        let wrap = clamp(surface.subsurface_radius, 0.05, 2.0);
        let wrap_ndl = clamp((n_dot_l + wrap) / (1.0 + wrap), 0.0, 1.0);
        let sss_wrap = max(wrap_ndl - max(n_dot_l, 0.0), 0.0);
        let sss_dir = normalize(to_light + surface.normal * 0.45);
        let sss_back = pow(clamp(dot(view, -sss_dir), 0.0, 1.0), 3.0) * exp(-max(surface.thickness, 0.0));
        let sss_term = (sss_wrap * 0.85 + sss_back * 0.5) * (1.0 - surface.metallic) / PI;
        total = total + surface.albedo * surface.subsurface_color * surface.subsurface * sss_term * sss_radiance;
    }

    return total;
}

/// What the opaque pass left at a point on screen. Only meaningful inside the
/// blended half of the scene pass, which is the only place transmission runs.
fn scene_color_at(uv: vec2<f32>) -> vec3<f32> {
    let size = vec2<f32>(textureDimensions(scene_color_texture, 0));
    let texel = vec2<i32>(clamp(uv, vec2<f32>(0.0), vec2<f32>(1.0)) * (size - vec2<f32>(1.0)));
    return textureLoad(scene_color_texture, texel, 0).rgb;
}

/// Parallax box projection for a local reflection probe.
fn box_project_reflection(world_pos: vec3<f32>, refl_dir: vec3<f32>) -> vec3<f32> {
    if (frame.probe_position.w < 0.5) {
        return refl_dir;
    }
    let safe_dir = select(refl_dir, vec3<f32>(1.0e-5), abs(refl_dir) < vec3<f32>(1.0e-5));
    let inv_dir = vec3<f32>(1.0) / safe_dir;
    let t_max = (frame.probe_box_max.xyz - world_pos) * inv_dir;
    let t_min = (frame.probe_box_min.xyz - world_pos) * inv_dir;
    let largest = max(t_max, t_min);
    let dist = min(min(largest.x, largest.y), largest.z);
    let hit = world_pos + refl_dir * max(dist, 0.0);
    return normalize(hit - frame.probe_position.xyz);
}

/// Smooth influence weight (0..1) of the active local reflection probe at `world_pos`.
fn reflection_probe_weight(world_pos: vec3<f32>) -> f32 {
    if (frame.probe_box_min.w < 0.5) {
        return 0.0;
    }
    let blend = max(frame.probe_extra.x, 0.001);
    let d_min = world_pos - frame.probe_box_min.xyz;
    let d_max = frame.probe_box_max.xyz - world_pos;
    let inside = min(min(min(d_min.x, d_max.x), min(d_min.y, d_max.y)), min(d_min.z, d_max.z));
    return clamp(inside / blend, 0.0, 1.0);
}

/// Full lighting of a surface: every light with its shadow, SSAO, ambient,
/// image based lighting and emission. Returns linear HDR radiance.
fn shade_surface(surface_in: Surface, world_position: vec3<f32>, view_depth: f32, pixel: vec2<f32>) -> vec3<f32> {
    var surface = surface_in;
    if (surface.shading_model == SHADING_BASIC) {
        return surface.albedo + surface.emissive;
    }

    // Two models that show a channel rather than light it, the way Three.js
    // depth and normal materials do: useful for debugging a single mesh when a
    // whole-frame debug view would be too blunt.
    if (surface.shading_model == SHADING_DEPTH) {
        let near = frame.misc.z;
        let far = max(frame.misc.w, near + 1e-4);
        let depth = clamp((view_depth - near) / (far - near), 0.0, 1.0);
        return vec3<f32>(1.0 - depth);
    }
    if (surface.shading_model == SHADING_NORMAL) {
        return surface.normal * 0.5 + vec3<f32>(0.5);
    }

    let view = normalize(frame.camera_position.xyz - world_position);
    var lit = vec3<f32>(0.0);
    var ambient_light = frame.ambient.rgb * frame.ambient.w;
    if (TN_PROBE && frame.light_probe[0].w > 0.5) {
        // Directional ambient: the side of a surface facing the window is lit
        // and the side facing away is not, which a scalar ambient cannot do.
        ambient_light = ambient_light + light_probe_irradiance(surface.normal);
    }

    // Forward draws carry their own light list (see `light_list`), so a
    // surface only pays for the lights whose range reaches its object.
    let listed = surface.light_count > 0u;
    let count = select(u32(frame.misc.x), surface.light_count - 1u, listed);
    for (var n: u32 = 0u; n < count; n = n + 1u) {
        var i = n;
        if (listed) {
            i = (surface.light_list[n >> 2u] >> ((n & 3u) * 8u)) & 0xffu;
        }
        let light = light_buffer.lights[i];
        if (light.position.w == LIGHT_AMBIENT) {
            ambient_light = ambient_light + light.color.rgb * light.color.w;
        } else if (light.position.w == LIGHT_HEMISPHERE) {
            // Sky overhead, ground underfoot, mixed by where the surface looks.
            // The axis arrives in direction, the ground colour in params.
            let up = clamp(dot(surface.normal, normalize(light.direction.xyz)), -1.0, 1.0);
            let sky = mix(light.params.rgb, light.color.rgb, up * 0.5 + 0.5);
            ambient_light = ambient_light + sky * light.color.w;
        } else {
            var visibility = 1.0;
            if (TN_SHADOWS) {
                visibility = shadow_visibility(light, world_position, surface.normal, view_depth, surface.receive_shadow);
            }
            lit = lit + evaluate_light(light, surface, view, world_position, visibility);
        }
    }

    // Screen space ambient occlusion from the SSAO pass (1.0 when disabled).
    var ao = 1.0;
    if (TN_SSAO && frame.screen.z > 0.5) {
        ao = textureSampleLevel(ao_texture, ao_sampler, pixel / frame.screen.xy, 0.0).r;
        surface.occlusion = surface.occlusion * ao;
    }

    var ambient = ambient_light * surface.albedo * surface.occlusion;
    // Baked lightmap irradiance: precomputed direct + bounce GI, cheap at runtime.
    ambient = ambient + surface.baked_light * surface.albedo * (1.0 - surface.metallic);

    // Glass: what is behind the surface, bent by the refraction and tinted by
    // how far the light travelled through it. This replaces the diffuse rather
    // than adding to it - light that passed through did not scatter back.
    if (TN_EXTENDED && surface.transmission > 0.0) {
        let view_direction = normalize(frame.camera_position.xyz - world_position);
        let bent = refract(-view_direction, surface.normal, 1.0 / max(surface.ior, 1.0001));
        // The offset is in screen space and scaled by thickness: a thick pane
        // displaces what is behind it further than a thin one.
        let offset = bent.xy * surface.thickness * 0.1;
        let behind = scene_color_at(surface.screen_uv + offset);
        // Beer-Lambert through the glass, tinted by the surface colour.
        let absorbed = behind * mix(vec3<f32>(1.0), surface.albedo, clamp(surface.thickness, 0.0, 1.0));
        lit = lit + absorbed * surface.transmission;
        ambient = ambient * (1.0 - surface.transmission);
    }

    // Image based lighting: from the equirectangular environment map when there
    // is one, from the local reflection probe inside its box, and otherwise from
    // the procedural sky, so a mirror standing under a generated sky or in a
    // probed room reflects its surroundings rather than nothing at all.
    let has_environment = frame.misc.y > 0.5;
    let has_procedural_sky = frame.sky_sun.w > 1.5;
    let has_reflection_probe = frame.probe_box_min.w > 0.5;
    let has_planar_reflection = frame.planar_params.x > 0.001;
    if (TN_IBL && (has_environment || has_procedural_sky || has_reflection_probe || has_planar_reflection) && surface.shading_model == SHADING_PBR) {
        let f0 = surface_f0(surface);
        let n_dot_v = max(dot(surface.normal, view), 1e-4);
        let reflected = reflect(-view, surface.normal);
        var irradiance = vec3<f32>(0.0);
        var prefiltered = vec3<f32>(0.0);
        if (has_environment) {
            irradiance = sample_environment(surface.normal, 6.0) * frame.fog_params.w;
            prefiltered = sample_environment(reflected, surface.roughness * 6.0) * frame.fog_params.w;
        } else if (has_procedural_sky) {
            irradiance = sky_radiance(surface.normal, 1.0);
            prefiltered = sky_radiance(reflected, surface.roughness);
        }
        if (has_reflection_probe) {
            let weight = reflection_probe_weight(world_position);
            if (weight > 0.001) {
                let probe_dir = box_project_reflection(world_position, reflected);
                let probe_spec = textureSampleLevel(
                    reflection_probe_cube,
                    environment_sampler,
                    probe_dir,
                    surface.roughness * 5.0,
                ).rgb * frame.probe_box_max.w;
                prefiltered = mix(prefiltered, probe_spec, weight);
                if (!has_environment && !has_procedural_sky) {
                    let probe_diff = textureSampleLevel(
                        reflection_probe_cube,
                        environment_sampler,
                        surface.normal,
                        5.0,
                    ).rgb * frame.probe_box_max.w;
                    irradiance = mix(irradiance, probe_diff, weight);
                }
            }
        }
        var planar_boost = vec3<f32>(0.0);
        if (has_planar_reflection) {
            let plane_dist = abs(dot(frame.planar_plane.xyz, world_position) + frame.planar_plane.w);
            let n_align = dot(surface.normal, frame.planar_plane.xyz);
            let eff_rough = mix(surface.roughness, min(surface.roughness, surface.clearcoat_roughness), surface.clearcoat);
            let tol = max(frame.planar_params.w, 0.01);
            let dist_w = 1.0 - smoothstep(tol * 0.5, tol, plane_dist);
            let align_w = smoothstep(0.2, 0.7, n_align);
            let max_r = max(frame.planar_params.z, 0.02);
            let rough_w = 1.0 - smoothstep(max_r * 0.5, max_r, eff_rough);
            let planar_w = dist_w * align_w * rough_w;
            if (planar_w > 0.001) {
                let p_clip = frame.planar_view_proj * vec4<f32>(world_position, 1.0);
                let p_ndc = p_clip.xy / max(p_clip.w, 1.0e-5);
                var p_uv = vec2<f32>(p_ndc.x * 0.5 + 0.5, 0.5 - p_ndc.y * 0.5);
                // Ripple distortion tangent to the reflector plane.
                let n_dev = surface.normal - frame.planar_plane.xyz * n_align;
                let distort = vec2<f32>(n_dev.x + n_dev.y * 0.5, n_dev.z) * frame.planar_params.y;
                p_uv = clamp(p_uv + distort, vec2<f32>(0.002), vec2<f32>(0.998));
                let planar_col = textureSampleLevel(planar_reflection_texture, ao_sampler, p_uv, 0.0).rgb * frame.planar_params.x;
                prefiltered = mix(prefiltered, planar_col, planar_w);
                // Clearcoat calm water / wet mirror surfaces get crisp dielectric Fresnel reflection.
                if (surface.clearcoat > 0.01) {
                    let coat_f = fresnel_schlick_roughness(n_dot_v, vec3<f32>(0.04), surface.clearcoat_roughness);
                    planar_boost = planar_col * coat_f * surface.clearcoat * planar_w;
                }
            }
        }
        var f = fresnel_schlick_roughness(n_dot_v, f0, surface.roughness);
        if (TN_EXTENDED && surface.iridescence > 0.0) {
            // The film colours what the surface takes from the environment as
            // well, which is most of what a bubble or an oil slick is made of.
            f = mix(
                f,
                eval_iridescence(
                    1.0,
                    max(surface.iridescence_ior, 1.0),
                    n_dot_v,
                    max(surface.iridescence_thickness, 0.0),
                    f0,
                ),
                clamp(surface.iridescence, 0.0, 1.0),
            );
        }
        let kd = (vec3<f32>(1.0) - f) * (1.0 - surface.metallic);
        ambient = ambient + (kd * irradiance * surface.albedo + prefiltered * f + planar_boost) * surface.occlusion;
    }

    return lit * mix(1.0, ao, frame.screen.w) + ambient + surface.emissive;
}

// -------------------------------------------------------------- debug views

const DEBUG_OFF: u32 = 0u;
const DEBUG_BASE_COLOR: u32 = 1u;
const DEBUG_WORLD_NORMAL: u32 = 2u;
const DEBUG_ROUGHNESS: u32 = 3u;
const DEBUG_METALLIC: u32 = 4u;
const DEBUG_OCCLUSION: u32 = 5u;
const DEBUG_EMISSIVE: u32 = 6u;
const DEBUG_DEPTH: u32 = 7u;
const DEBUG_LIGHTING: u32 = 8u;
const DEBUG_SHADOW: u32 = 9u;
const DEBUG_UV: u32 = 10u;
/// Channels a pass cannot answer are drawn magenta rather than black, so a
/// missing channel never looks like a black surface.
const DEBUG_UNAVAILABLE: u32 = 255u;

fn debug_view() -> u32 {
    if (!TN_DEBUG) {
        return DEBUG_OFF;
    }
    return u32(frame.debug.x);
}

/// Smallest shadow visibility over every shadow casting light at one point.
fn shadow_mask(surface: Surface, world_position: vec3<f32>, view_depth: f32) -> f32 {
    var mask = 1.0;
    let count = u32(frame.misc.x);
    for (var i: u32 = 0u; i < count; i = i + 1u) {
        let light = light_buffer.lights[i];
        if (light.shadow.x < 0.0 || light.position.w == LIGHT_AMBIENT || light.position.w == LIGHT_HEMISPHERE) {
            continue;
        }
        let visibility = shadow_visibility(
            light,
            world_position,
            surface.normal,
            view_depth,
            surface.receive_shadow,
        );
        mask = min(mask, visibility);
    }
    return mask;
}

/// Returns one channel of a shaded point instead of its lit colour. Tone
/// mapping, exposure, bloom and the camera effects are switched off while a
/// debug view is on, so what reaches the screen is the value itself.
fn debug_channel(
    mode: u32,
    surface_in: Surface,
    world_position: vec3<f32>,
    view_depth: f32,
    pixel: vec2<f32>,
    uv: vec2<f32>,
) -> vec4<f32> {
    var surface = surface_in;
    var color = vec3<f32>(1.0, 0.0, 1.0);
    switch (mode) {
        case 1u: {
            color = surface.albedo;
        }
        case 2u: {
            color = surface.normal * 0.5 + vec3<f32>(0.5);
        }
        case 3u: {
            color = vec3<f32>(surface.roughness);
        }
        case 4u: {
            color = vec3<f32>(surface.metallic);
        }
        case 5u: {
            var ao = surface.occlusion;
            if (frame.screen.z > 0.5) {
                ao = ao * textureSampleLevel(ao_texture, ao_sampler, pixel / frame.screen.xy, 0.0).r;
            }
            color = vec3<f32>(ao);
        }
        case 6u: {
            color = surface.emissive;
        }
        case 7u: {
            // Square root keeps the near range, where the detail is, readable.
            let far = max(frame.misc.w, frame.misc.z + 1e-3);
            color = vec3<f32>(sqrt(clamp(view_depth / far, 0.0, 1.0)));
        }
        case 8u: {
            // Lighting with the albedo taken out of the picture.
            surface.albedo = vec3<f32>(1.0);
            surface.metallic = 0.0;
            surface.emissive = vec3<f32>(0.0);
            color = shade_surface(surface, world_position, view_depth, pixel);
        }
        case 9u: {
            color = vec3<f32>(shadow_mask(surface, world_position, view_depth));
        }
        case 10u: {
            color = vec3<f32>(fract(uv), 0.0);
        }
        default: {
            color = vec3<f32>(1.0, 0.0, 1.0);
        }
    }
    return vec4<f32>(color, 1.0);
}

/// Exponential squared distance fog.
fn apply_fog(color: vec3<f32>, view_distance: f32) -> vec3<f32> {
    let density = frame.fog_color.w;
    if (density <= 0.0) {
        return color;
    }
    let d = max(view_distance - frame.fog_params.x, 0.0) * density;
    let fog_factor = 1.0 - exp(-d * d);
    return mix(color, frame.fog_color.rgb, clamp(fog_factor, 0.0, 1.0));
}

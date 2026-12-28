// GPU compute BVH ray tracer: supports ray-traced shadows, ray-traced
// reflections (including off-screen geometry), ray-traced multi-bounce global
// illumination, hybrid mode and full progressive Monte Carlo path tracing.

const PI: f32 = 3.141592653589793;
const RT_OFF: u32 = 0u;
const RT_SHADOWS: u32 = 1u;
const RT_REFLECTIONS: u32 = 2u;
const RT_GI: u32 = 3u;
const RT_HYBRID: u32 = 4u;
const RT_PATHTRACE: u32 = 5u;

struct BvhNode {
    min_b: vec3<f32>,
    left_or_first: u32,
    max_b: vec3<f32>,
    count: u32,
};

struct RtTriangle {
    // xyz = v0, w = material index
    v0: vec4<f32>,
    e1: vec4<f32>,
    e2: vec4<f32>,
    n0: vec4<f32>,
    n1: vec4<f32>,
    n2: vec4<f32>,
};

struct RtMaterial {
    // rgb = albedo, w = metallic
    albedo_metallic: vec4<f32>,
    // rgb = emissive, w = roughness
    emissive_roughness: vec4<f32>,
    // x = ior, y = transmission, z = translucency, w = alpha
    extra: vec4<f32>,
};

struct RtLight {
    // xyz = position, w = kind (0 dir, 1 point, 2 spot, 3 area, 4 ambient, 5 hemi)
    position: vec4<f32>,
    // xyz = direction, w = range
    direction: vec4<f32>,
    // xyz = colour, w = intensity
    color: vec4<f32>,
    // x = cos_inner, y = cos_outer, z = width, w = height
    params: vec4<f32>,
};

struct RtParams {
    camera_world: mat4x4<f32>,
    inverse_projection: mat4x4<f32>,
    // x = width, y = height, z = mode, w = frame_index
    dims_mode: vec4<u32>,
    // x = bounces, y = samples_per_pixel, z = light_count, w = node_count
    counts: vec4<u32>,
    // x = max_distance, y = reflection_strength, z = gi_strength, w = shadow_strength
    weights: vec4<f32>,
    // rgb = ambient * intensity, w = accum_weight (1 / accum_frames)
    ambient_accum: vec4<f32>,
    // rgb = background / sky colour, w = sky_enabled
    sky_color: vec4<f32>,
    // xyz = sun direction, w = reset_accum (1 = reset)
    sun_reset: vec4<f32>,
};

@group(0) @binding(0) var<uniform> rt: RtParams;
@group(0) @binding(1) var<storage, read> bvh_nodes: array<BvhNode>;
@group(0) @binding(2) var<storage, read> triangles: array<RtTriangle>;
@group(0) @binding(3) var<storage, read> materials: array<RtMaterial>;
@group(0) @binding(4) var<storage, read> lights: array<RtLight>;
@group(0) @binding(5) var hdr_in: texture_2d<f32>;
@group(0) @binding(6) var gbuffer_in: texture_2d<f32>;
@group(0) @binding(7) var<storage, read_write> accum_buf: array<vec4<f32>>;
@group(0) @binding(8) var hdr_out: texture_storage_2d<rgba16float, write>;

struct Hit {
    found: bool,
    t: f32,
    position: vec3<f32>,
    normal: vec3<f32>,
    material: u32,
};

fn pcg_next(state: ptr<function, u32>) -> u32 {
    let old = *state;
    *state = old * 747796405u + 2891336453u;
    let word = ((old >> ((old >> 28u) + 4u)) ^ old) * 277803737u;
    return (word >> 22u) ^ word;
}

fn rand_f32(state: ptr<function, u32>) -> f32 {
    return f32(pcg_next(state) >> 8u) * (1.0 / 16777216.0);
}

fn hit_aabb(origin: vec3<f32>, inv_dir: vec3<f32>, bmin: vec3<f32>, bmax: vec3<f32>, t_min: f32, t_max: f32) -> bool {
    let t0 = (bmin - origin) * inv_dir;
    let t1 = (bmax - origin) * inv_dir;
    let ts = min(t0, t1);
    let tb = max(t0, t1);
    let enter = max(max(ts.x, ts.y), max(ts.z, t_min));
    let exit = min(min(tb.x, tb.y), min(tb.z, t_max));
    return exit >= enter;
}

fn intersect_closest(origin: vec3<f32>, dir: vec3<f32>, t_min: f32, t_max_in: f32) -> Hit {
    var result: Hit;
    result.found = false;
    result.t = t_max_in;
    result.position = vec3<f32>(0.0);
    result.normal = vec3<f32>(0.0, 1.0, 0.0);
    result.material = 0u;

    if (rt.counts.w == 0u) {
        return result;
    }

    let safe_dir = select(dir, vec3<f32>(1.0e-8), abs(dir) < vec3<f32>(1.0e-8));
    let inv_dir = vec3<f32>(1.0) / safe_dir;

    var stack: array<u32, 32>;
    var sp: i32 = 1;
    stack[0] = 0u;

    var best_t = t_max_in;
    var best_u = 0.0;
    var best_v = 0.0;
    var best_tri = 0u;

    while (sp > 0) {
        sp = sp - 1;
        let node = bvh_nodes[stack[sp]];
        if (!hit_aabb(origin, inv_dir, node.min_b, node.max_b, t_min, best_t)) {
            continue;
        }
        if (node.count > 0u) {
            let start = node.left_or_first;
            let end = start + node.count;
            for (var i = start; i < end; i = i + 1u) {
                let tri = triangles[i];
                let e1 = tri.e1.xyz;
                let e2 = tri.e2.xyz;
                let p = cross(dir, e2);
                let det = dot(e1, p);
                if (abs(det) < 1.0e-8) {
                    continue;
                }
                let inv_det = 1.0 / det;
                let s = origin - tri.v0.xyz;
                let u = dot(s, p) * inv_det;
                if (u < 0.0 || u > 1.0) {
                    continue;
                }
                let q = cross(s, e1);
                let v = dot(dir, q) * inv_det;
                if (v < 0.0 || u + v > 1.0) {
                    continue;
                }
                let t = dot(e2, q) * inv_det;
                if (t > t_min && t < best_t) {
                    best_t = t;
                    best_u = u;
                    best_v = v;
                    best_tri = i;
                    result.found = true;
                }
            }
        } else if (sp + 2 <= 32) {
            stack[sp] = node.left_or_first;
            stack[sp + 1] = node.left_or_first + 1u;
            sp = sp + 2;
        }
    }

    if (result.found) {
        let tri = triangles[best_tri];
        let w = 1.0 - best_u - best_v;
        var n = normalize(tri.n0.xyz * w + tri.n1.xyz * best_u + tri.n2.xyz * best_v);
        if (dot(n, dir) > 0.0) {
            n = -n;
        }
        result.t = best_t;
        result.position = origin + dir * best_t;
        result.normal = n;
        result.material = u32(tri.v0.w);
    }
    return result;
}

fn intersect_any(origin: vec3<f32>, dir: vec3<f32>, t_min: f32, t_max: f32) -> bool {
    if (rt.counts.w == 0u) {
        return false;
    }
    let safe_dir = select(dir, vec3<f32>(1.0e-8), abs(dir) < vec3<f32>(1.0e-8));
    let inv_dir = vec3<f32>(1.0) / safe_dir;

    var stack: array<u32, 32>;
    var sp: i32 = 1;
    stack[0] = 0u;

    while (sp > 0) {
        sp = sp - 1;
        let node = bvh_nodes[stack[sp]];
        if (!hit_aabb(origin, inv_dir, node.min_b, node.max_b, t_min, t_max)) {
            continue;
        }
        if (node.count > 0u) {
            let start = node.left_or_first;
            let end = start + node.count;
            for (var i = start; i < end; i = i + 1u) {
                let tri = triangles[i];
                let e1 = tri.e1.xyz;
                let e2 = tri.e2.xyz;
                let p = cross(dir, e2);
                let det = dot(e1, p);
                if (abs(det) < 1.0e-8) {
                    continue;
                }
                let inv_det = 1.0 / det;
                let s = origin - tri.v0.xyz;
                let u = dot(s, p) * inv_det;
                if (u < 0.0 || u > 1.0) {
                    continue;
                }
                let q = cross(s, e1);
                let v = dot(dir, q) * inv_det;
                if (v < 0.0 || u + v > 1.0) {
                    continue;
                }
                let t = dot(e2, q) * inv_det;
                if (t > t_min && t < t_max) {
                    return true;
                }
            }
        } else if (sp + 2 <= 32) {
            stack[sp] = node.left_or_first;
            stack[sp + 1] = node.left_or_first + 1u;
            sp = sp + 2;
        }
    }
    return false;
}

fn cosine_hemisphere(u1: f32, u2: f32, normal: vec3<f32>) -> vec3<f32> {
    let r = sqrt(clamp(u1, 0.0, 1.0));
    let phi = 2.0 * PI * u2;
    let x = r * cos(phi);
    let y = r * sin(phi);
    let z = sqrt(max(0.0, 1.0 - u1));
    let up = select(vec3<f32>(0.0, 0.0, 1.0), vec3<f32>(1.0, 0.0, 0.0), abs(normal.z) > 0.99);
    let t = normalize(cross(up, normal));
    let b = cross(normal, t);
    return normalize(t * x + b * y + normal * z);
}

fn sample_sky(dir: vec3<f32>) -> vec3<f32> {
    if (rt.sky_color.w < 0.5) {
        return rt.sky_color.rgb;
    }
    let up = clamp(dir.y, 0.0, 1.0);
    let zenith = vec3<f32>(0.06, 0.16, 0.45);
    let horizon = vec3<f32>(0.45, 0.58, 0.80);
    var col = mix(horizon, zenith, pow(up, 0.55));
    let sun_dot = max(dot(dir, normalize(rt.sun_reset.xyz)), 0.0);
    col = col + vec3<f32>(1.0, 0.9, 0.72) * pow(sun_dot, 32.0) * 1.5;
    return col;
}

fn eval_direct_at(pos: vec3<f32>, normal: vec3<f32>, view: vec3<f32>, mat: RtMaterial) -> vec3<f32> {
    let albedo = mat.albedo_metallic.rgb;
    let metallic = mat.albedo_metallic.w;
    let roughness = clamp(mat.emissive_roughness.w, 0.04, 1.0);
    let f0 = mix(vec3<f32>(0.04), albedo, metallic);
    let origin = pos + normal * 2.0e-3;
    let count = rt.counts.z;
    var sum = vec3<f32>(0.0);

    for (var i: u32 = 0u; i < count; i = i + 1u) {
        let light = lights[i];
        let kind = light.position.w;
        if (kind == 4.0) {
            sum = sum + light.color.rgb * light.color.w * albedo * (1.0 - metallic);
            continue;
        }
        if (kind == 5.0) {
            let up = clamp(dot(normal, normalize(light.direction.xyz)), -1.0, 1.0);
            let hemi = mix(light.params.rgb, light.color.rgb, up * 0.5 + 0.5);
            sum = sum + hemi * light.color.w * albedo * (1.0 - metallic);
            continue;
        }

        var to_light = -normalize(light.direction.xyz);
        var max_t = rt.weights.x;
        var atten = 1.0;
        if (kind == 1.0 || kind == 2.0 || kind == 3.0) {
            let delta = light.position.xyz - pos;
            let dist = length(delta);
            if (dist < 1.0e-4) {
                continue;
            }
            to_light = delta / dist;
            max_t = max(dist - 3.0e-3, 1.0e-3);
            let inv_sq = 1.0 / max(dist * dist, 1.0e-4);
            if (light.direction.w > 0.0) {
                let r = dist / light.direction.w;
                let w = clamp(1.0 - r * r * r * r, 0.0, 1.0);
                atten = inv_sq * w * w;
            } else {
                atten = inv_sq;
            }
            if (kind == 2.0) {
                let cos_a = dot(normalize(light.direction.xyz), -to_light);
                let spot = clamp((cos_a - light.params.y) / max(light.params.x - light.params.y, 1.0e-4), 0.0, 1.0);
                atten = atten * spot * spot;
            }
        }

        let ndl = dot(normal, to_light);
        if (ndl <= 0.0 || atten <= 0.0) {
            continue;
        }
        if (intersect_any(origin, to_light, 1.0e-3, max_t)) {
            continue;
        }
        let rad = light.color.rgb * light.color.w * atten * ndl;
        let h = normalize(to_light + view);
        let ndh = max(dot(normal, h), 0.0);
        let ndv = max(dot(normal, view), 1.0e-4);
        let a = roughness * roughness;
        let a2 = a * a;
        let denom = ndh * ndh * (a2 - 1.0) + 1.0;
        let d = a2 / max(PI * denom * denom, 1.0e-6);
        let f = f0 + (vec3<f32>(1.0) - f0) * pow(1.0 - max(dot(view, h), 0.0), 5.0);
        let spec = (d * f) / max(4.0 * ndv * ndl + 0.1, 1.0e-3);
        let diff = (vec3<f32>(1.0) - f) * (1.0 - metallic) * albedo / PI;
        sum = sum + (diff + spec) * rad;
    }
    return sum;
}

/// Evaluates average ray-traced direct light visibility at `pos` (0 = full shadow, 1 = fully lit).
fn rt_shadow_factor(pos: vec3<f32>, normal: vec3<f32>) -> f32 {
    let origin = pos + normal * 3.0e-3;
    let count = rt.counts.z;
    var total_weight = 0.0;
    var lit_weight = 0.0;

    for (var i: u32 = 0u; i < count; i = i + 1u) {
        let light = lights[i];
        let kind = light.position.w;
        if (kind == 4.0 || kind == 5.0) {
            continue;
        }
        var to_light = -normalize(light.direction.xyz);
        var max_t = rt.weights.x;
        if (kind == 1.0 || kind == 2.0 || kind == 3.0) {
            let delta = light.position.xyz - pos;
            let dist = length(delta);
            if (dist < 1.0e-4) {
                continue;
            }
            to_light = delta / dist;
            max_t = max(dist - 4.0e-3, 1.0e-3);
        }
        let ndl = dot(normal, to_light);
        if (ndl <= 0.0) {
            continue;
        }
        let w = light.color.w * ndl;
        total_weight = total_weight + w;
        if (!intersect_any(origin, to_light, 1.0e-3, max_t)) {
            lit_weight = lit_weight + w;
        }
    }
    if (total_weight <= 1.0e-5) {
        return 1.0;
    }
    return lit_weight / total_weight;
}

fn trace_path(ray_origin: vec3<f32>, ray_dir: vec3<f32>, max_bounces: u32, rng: ptr<function, u32>) -> vec3<f32> {
    var origin = ray_origin;
    var dir = ray_dir;
    var throughput = vec3<f32>(1.0);
    var radiance = vec3<f32>(0.0);

    for (var bounce: u32 = 0u; bounce <= max_bounces; bounce = bounce + 1u) {
        let hit = intersect_closest(origin, dir, 1.0e-3, rt.weights.x);
        if (!hit.found) {
            radiance = radiance + throughput * sample_sky(dir);
            break;
        }
        let mat = materials[hit.material];
        let albedo = mat.albedo_metallic.rgb;
        let metallic = mat.albedo_metallic.w;
        let roughness = clamp(mat.emissive_roughness.w, 0.04, 1.0);
        let emissive = mat.emissive_roughness.rgb;

        radiance = radiance + throughput * emissive;
        radiance = radiance + throughput * eval_direct_at(hit.position, hit.normal, -dir, mat);
        if (bounce == 0u) {
            radiance = radiance + throughput * rt.ambient_accum.rgb * albedo * (1.0 - metallic);
        }

        if (bounce == max_bounces) {
            break;
        }

        // Split between specular reflection and cosine-weighted diffuse bounce.
        let f0 = mix(vec3<f32>(0.04), albedo, metallic);
        let ndv = clamp(dot(hit.normal, -dir), 0.0, 1.0);
        let fresnel = f0 + (vec3<f32>(1.0) - f0) * pow(1.0 - ndv, 5.0);
        let spec_prob = clamp(max(fresnel.r, max(fresnel.g, fresnel.b)), 0.05, 0.95);

        origin = hit.position + hit.normal * 2.0e-3;
        if (rand_f32(rng) < spec_prob) {
            let refl = reflect(dir, hit.normal);
            let jitter = cosine_hemisphere(rand_f32(rng), rand_f32(rng), hit.normal);
            dir = normalize(mix(refl, jitter, roughness * roughness));
            if (dot(dir, hit.normal) <= 0.0) {
                dir = refl;
            }
            throughput = throughput * (fresnel / spec_prob);
        } else {
            dir = cosine_hemisphere(rand_f32(rng), rand_f32(rng), hit.normal);
            throughput = throughput * (albedo * (1.0 - metallic) / (1.0 - spec_prob));
        }

        if (max(throughput.r, max(throughput.g, throughput.b)) < 0.01) {
            break;
        }
    }
    return radiance;
}

@compute @workgroup_size(8, 8)
fn cs_raytrace(@builtin(global_invocation_id) gid: vec3<u32>) {
    let width = rt.dims_mode.x;
    let height = rt.dims_mode.y;
    if (gid.x >= width || gid.y >= height) {
        return;
    }

    let pixel = vec2<i32>(i32(gid.x), i32(gid.y));
    let mode = rt.dims_mode.z;
    let idx = gid.y * width + gid.x;
    var rng = (gid.y * width + gid.x) * 747796405u + rt.dims_mode.w * 2891336453u + 1u;

    let uv = (vec2<f32>(f32(gid.x), f32(gid.y)) + vec2<f32>(0.5)) / vec2<f32>(f32(width), f32(height));

    // Full GPU Monte Carlo Path Tracer with progressive accumulation.
    if (mode == RT_PATHTRACE) {
        let spp = max(rt.counts.y, 1u);
        let bounces = clamp(rt.counts.x, 1u, 6u);
        let origin = rt.camera_world[3].xyz;
        var sum = vec3<f32>(0.0);
        for (var s: u32 = 0u; s < spp; s = s + 1u) {
            let jitter = vec2<f32>(rand_f32(&rng) - 0.5, rand_f32(&rng) - 0.5) / vec2<f32>(f32(width), f32(height));
            let suv = uv + jitter;
            let ndc = vec4<f32>(suv.x * 2.0 - 1.0, 1.0 - suv.y * 2.0, 1.0, 1.0);
            let unproj = rt.inverse_projection * ndc;
            let ray_view = normalize(unproj.xyz / unproj.w);
            let ray_world = normalize((rt.camera_world * vec4<f32>(ray_view, 0.0)).xyz);
            sum = sum + trace_path(origin, ray_world, bounces, &rng);
        }
        let sample_col = min(sum / f32(spp), vec3<f32>(20.0));
        var accumulated = sample_col;
        if (rt.sun_reset.w < 0.5) {
            let prev = accum_buf[idx].rgb;
            accumulated = mix(prev, sample_col, clamp(rt.ambient_accum.w, 0.01, 1.0));
        }
        accum_buf[idx] = vec4<f32>(accumulated, 1.0);
        textureStore(hdr_out, pixel, vec4<f32>(accumulated, 1.0));
        return;
    }

    // Hybrid ray tracing passes over the rasterised HDR buffer + G-buffer.
    let src = textureLoad(hdr_in, pixel, 0);
    let gb = textureLoad(gbuffer_in, pixel, 0);
    let depth = gb.w;
    if (depth <= 0.0) {
        textureStore(hdr_out, pixel, src);
        return;
    }

    let ndc = vec4<f32>(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 1.0, 1.0);
    let unproj = rt.inverse_projection * ndc;
    let ray_view = unproj.xyz / unproj.w;
    let view_pos = ray_view * (depth / max(-ray_view.z, 1.0e-6));
    let world_pos = (rt.camera_world * vec4<f32>(view_pos, 1.0)).xyz;
    let world_normal = normalize((rt.camera_world * vec4<f32>(normalize(gb.xyz), 0.0)).xyz);
    let view_dir = normalize(rt.camera_world[3].xyz - world_pos);

    var color = src.rgb;

    // Ray-traced exact shadows.
    if (mode == RT_SHADOWS || mode == RT_HYBRID) {
        let vis = rt_shadow_factor(world_pos, world_normal);
        let shadow_scale = mix(1.0, mix(0.15, 1.0, vis), clamp(rt.weights.w, 0.0, 1.0));
        color = color * shadow_scale;
    }

    // Ray-traced specular reflections (works even for off-screen objects).
    if (mode == RT_REFLECTIONS || mode == RT_HYBRID) {
        let refl_dir = reflect(-view_dir, world_normal);
        let hit = intersect_closest(world_pos + world_normal * 3.0e-3, refl_dir, 1.0e-3, rt.weights.x);
        var refl_rad = vec3<f32>(0.0);
        if (hit.found) {
            let mat = materials[hit.material];
            refl_rad = mat.emissive_roughness.rgb
                + eval_direct_at(hit.position, hit.normal, -refl_dir, mat)
                + rt.ambient_accum.rgb * mat.albedo_metallic.rgb;
        } else {
            refl_rad = sample_sky(refl_dir);
        }
        let ndv = clamp(dot(world_normal, view_dir), 0.0, 1.0);
        let fresnel = 0.04 + 0.96 * pow(1.0 - ndv, 5.0);
        color = color + refl_rad * fresnel * clamp(rt.weights.y, 0.0, 2.0);
    }

    // Ray-traced multi-bounce diffuse global illumination.
    if (mode == RT_GI || mode == RT_HYBRID) {
        let spp = clamp(rt.counts.y, 1u, 8u);
        let bounces = clamp(rt.counts.x, 1u, 3u);
        var gi = vec3<f32>(0.0);
        for (var s: u32 = 0u; s < spp; s = s + 1u) {
            let dir = cosine_hemisphere(rand_f32(&rng), rand_f32(&rng), world_normal);
            gi = gi + trace_path(world_pos + world_normal * 3.0e-3, dir, bounces - 1u, &rng);
        }
        gi = min(gi / f32(spp), vec3<f32>(4.0));
        color = color + gi * clamp(rt.weights.z, 0.0, 2.0) * 0.5;
    }

    textureStore(hdr_out, pixel, vec4<f32>(color, src.a));
}

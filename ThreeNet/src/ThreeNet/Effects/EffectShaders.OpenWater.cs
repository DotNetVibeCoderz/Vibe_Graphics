namespace ThreeNet.Effects;

public static partial class EffectShaders
{
    /// <summary>
    /// What every large body of water shares: reading a <see cref="WaterAtlas"/> and a
    /// <see cref="WaterDetail"/> texture, ripples, foam, the bottom, and the shading itself.
    /// </summary>
    /// <remarks>
    /// Reflection is left to the engine. A PBR surface already reflects the
    /// environment, so evaluating the sky again here would pay for it twice;
    /// the shader only has to give it water's own reflectance.
    /// </remarks>
    public const string WaterCommon = """
        // Rewritten to true by EffectShaders.Lean.
        const TN_LEAN: bool = false;

        fn tn_atlas(x: i32, y: i32) -> vec4<f32> {
            return textureLoad(custom_texture, vec2<i32>(x, y), 0);
        }

        fn tn_ow_hash(p: vec2<f32>) -> f32 {
            var q = fract(vec3<f32>(p.xyx) * 0.1031);
            q = q + dot(q, q.yzx + 33.33);
            return fract((q.x + q.y) * q.z);
        }

        /// Value noise and its slope, from one set of corner hashes.
        fn tn_noised(p: vec2<f32>) -> vec3<f32> {
            let i = floor(p);
            let f = p - i;
            let u = f * f * (3.0 - 2.0 * f);
            let du = 6.0 * f * (1.0 - f);
            let a = tn_ow_hash(i);
            let b = tn_ow_hash(i + vec2<f32>(1.0, 0.0));
            let c = tn_ow_hash(i + vec2<f32>(0.0, 1.0));
            let d = tn_ow_hash(i + vec2<f32>(1.0, 1.0));
            let k = a - b - c + d;
            return vec3<f32>(
                a + (b - a) * u.x + (c - a) * u.y + k * u.x * u.y,
                du.x * ((b - a) + k * u.y),
                du.y * ((c - a) + k * u.x),
            );
        }

        /// How much of a pattern survives at this pixel: 1 while its cells are
        /// larger than the pixel, 0 once they would only sparkle.
        fn tn_visible(footprint: f32, frequency: f32) -> f32 {
            return 1.0 - smoothstep(0.22, 0.65, footprint * frequency);
        }

        /// The wave trains: height, slope x, slope z. `reach` is how far the
        /// point is from the middle of the mesh; short trains fade before the
        /// cells out there are too big to carry them.
        fn tn_trains(p: vec2<f32>, reach: f32) -> vec3<f32> {
            let count = i32(tn_atlas(16, 0).x);
            var sum = vec3<f32>(0.0);
            for (var i: i32 = 0; i < count; i = i + 1) {
                let a = tn_atlas(i * 2, 0);
                let b = tn_atlas(i * 2 + 1, 0);
                let keep = 1.0 - smoothstep(b.z, b.z * 2.0, reach);
                if (keep > 0.0) {
                    let phase = dot(a.xy, p) + a.z;
                    let e = exp(b.x * (sin(phase) - 1.0));
                    let slope = a.w * b.x * cos(phase) * e;
                    sum = sum + vec3<f32>(a.w * (e - b.y), a.x * slope, a.y * slope) * keep;
                }
            }
            return sum;
        }

        /// The patch around the player: height, foam, slope x, slope z.
        fn tn_patch(p: vec2<f32>) -> vec4<f32> {
            let info = tn_atlas(17, 0);
            let q = (p - info.xy) / max(info.z, 0.001) - vec2<f32>(0.5);
            if (q.x < 0.0 || q.y < 0.0 || q.x > info.w - 2.0 || q.y > info.w - 2.0) {
                return vec4<f32>(0.0);
            }
            let i = vec2<i32>(floor(q));
            let f = fract(q);
            let top = mix(tn_atlas(i.x, i.y + 2), tn_atlas(i.x + 1, i.y + 2), f.x);
            let bottom = mix(tn_atlas(i.x, i.y + 3), tn_atlas(i.x + 1, i.y + 3), f.x);
            return mix(top, bottom, f.y);
        }

        /// How the water's own metres change from this pixel to the next. Worked
        /// out once, before any branch, so that textures can be read inside one.
        struct TnPixel {
            dx: vec2<f32>,
            dy: vec2<f32>,
            size: f32,
            /// Level of the detail texture that fits a pattern one metre long.
            level: f32,
        };

        fn tn_level(size: f32) -> f32 {
            return log2(max(size, 1.0e-6) * f32(textureDimensions(base_color_texture).x));
        }

        fn tn_pixel(p: vec2<f32>) -> TnPixel {
            var out: TnPixel;
            out.dx = dpdx(p);
            out.dy = dpdy(p);
            out.size = max(length(out.dx), length(out.dy));
            out.level = tn_level(out.size);
            return out;
        }

        fn tn_scaled(pixel: TnPixel, scale: vec2<f32>) -> TnPixel {
            var out: TnPixel;
            out.dx = pixel.dx * scale;
            out.dy = pixel.dy * scale;
            out.size = max(length(out.dx), length(out.dy));
            out.level = tn_level(out.size);
            return out;
        }

        /// The detail texture, see WaterDetail: slope, slope, caustic, foam.
        fn tn_detail(p: vec2<f32>, pixel: TnPixel, scale: vec2<f32>) -> vec4<f32> {
            if (TN_LEAN) {
                return textureSampleLevel(base_color_texture, material_sampler, p * scale, pixel.level + log2(max(scale.x, scale.y)));
            }
            return textureSampleGrad(base_color_texture, material_sampler, p * scale, pixel.dx * scale, pixel.dy * scale);
        }

        /// The same texture turned, so that two layers of it never line up.
        fn tn_detail_turned(p: vec2<f32>, pixel: TnPixel, scale: f32, turn: vec2<f32>, shift: vec2<f32>) -> vec4<f32> {
            let m = mat2x2<f32>(turn.x, -turn.y, turn.y, turn.x) * scale;
            if (TN_LEAN) {
                return textureSampleLevel(base_color_texture, material_sampler, m * p + shift, pixel.level + log2(scale));
            }
            return textureSampleGrad(base_color_texture, material_sampler, m * p + shift, m * pixel.dx, m * pixel.dy);
        }

        fn tn_unturn(slope: vec2<f32>, turn: vec2<f32>) -> vec2<f32> {
            return vec2<f32>(turn.x * slope.x - turn.y * slope.y, turn.y * slope.x + turn.x * slope.y);
        }

        /// Slope of the ripples: three sheets of different size, heading and
        /// pace. What is too small for a pixel has averaged itself away.
        fn tn_ripples(p: vec2<f32>, pixel: TnPixel, t: f32) -> vec2<f32> {
            let turn_b = vec2<f32>(-0.737, 0.676);
            let turn_c = vec2<f32>(0.454, 0.891);
            let a = tn_detail(p + vec2<f32>(t * 0.55, t * 0.34), pixel, vec2<f32>(1.0 / 27.0)).xy - vec2<f32>(0.5);
            var slope = a * 0.62;
            if (pixel.size < 0.9) {
                let b = tn_detail_turned(p, pixel, 1.0 / 8.3, turn_b, vec2<f32>(t * 0.071, -t * 0.043)).xy - vec2<f32>(0.5);
                slope = slope + tn_unturn(b, turn_b) * 0.55;
            }
            if (!TN_LEAN && pixel.size < 0.12) {
                let c = tn_detail_turned(p, pixel, 1.0 / 2.7, turn_c, vec2<f32>(-t * 0.13, t * 0.19)).xy - vec2<f32>(0.5);
                slope = slope + tn_unturn(c, turn_c) * 0.36;
            }
            return slope;
        }

        /// Foam as a net: it survives longest where the bubbles are thickest,
        /// so little of it leaves threads and a lot closes the holes.
        fn tn_foam(p: vec2<f32>, density: f32, pixel: TnPixel, t: f32) -> f32 {
            if (density < 0.02) {
                return 0.0;
            }
            if (TN_LEAN) {
                let net = tn_detail(p + vec2<f32>(t * 0.13, -t * 0.10), pixel, vec2<f32>(1.0 / 4.4)).w;
                let sparse = 1.0 - clamp(density, 0.0, 1.0);
                return smoothstep(sparse, sparse + 0.16, net) * clamp(density * 2.4, 0.0, 1.0);
            }
            let drift = (tn_detail(p + vec2<f32>(t * 0.21, -t * 0.16), pixel, vec2<f32>(1.0 / 21.0)).xy - vec2<f32>(0.5)) * 1.5;
            let broad = tn_detail(p + drift, pixel, vec2<f32>(1.0 / 7.4)).w;
            let fine = tn_detail_turned(p + drift * 0.6, pixel, 1.0 / 2.9, vec2<f32>(0.454, 0.891), vec2<f32>(0.37, 0.11)).w;
            let lasts = broad * 0.74 + fine * 0.26;
            let edge = 1.0 - clamp(density, 0.0, 1.0);
            let soft = 0.10 + 0.5 * smoothstep(0.03, 0.35, pixel.size);
            return smoothstep(edge, edge + soft, lasts) * clamp(density * 2.4, 0.0, 1.0);
        }

        /// The bottom as seen through moving water: sand, dark patches of reef
        /// or stone, and the light the waves throw on it. w is how much of it
        /// comes through at all.
        fn tn_floor(p: vec2<f32>, view: vec3<f32>, slope: vec2<f32>, depth: f32, pixel: TnPixel, t: f32) -> vec4<f32> {
            let amount = tn_atlas(20, 0).w;
            if (amount <= 0.0) {
                return vec4<f32>(0.0);
            }
            // Refraction: the eye looks further down than it seems, and every
            // ripple shifts what is under it.
            let q = p - view.xz / max(view.y, 0.28) * depth * 0.62 + slope * depth * 0.45;
            if (TN_LEAN) {
                let ground = tn_detail(q, pixel, vec2<f32>(1.0 / 23.0));
                let dark = smoothstep(0.40, 0.62, ground.w);
                let glint = tn_detail(q + vec2<f32>(t * 0.32, t * 0.21), pixel, vec2<f32>(1.0 / 6.1)).z;
                let bed = mix(tn_atlas(22, 0).xyz, tn_atlas(23, 0).xyz * (0.45 + 1.1 * ground.w), dark);
                return vec4<f32>(bed * (0.72 + 1.5 * glint * exp(-depth * 0.16)), amount);
            }
            let shape = tn_noised(q * 0.085).x * 0.55 + tn_noised(q * 0.27).x * 0.30;
            let stones = tn_detail(q, pixel, vec2<f32>(1.0 / 8.9));
            let patches = smoothstep(0.43, 0.56, shape + stones.w * 0.16);
            let rock = tn_atlas(23, 0).xyz * (0.45 + 1.1 * stones.w);
            let sand = tn_atlas(22, 0).xyz * (0.92 + 0.10 * (stones.x + stones.y));
            let one = tn_detail(q + vec2<f32>(t * 0.32, t * 0.21), pixel, vec2<f32>(1.0 / 6.1)).z;
            let two = tn_detail_turned(q, pixel, 1.0 / 4.7, vec2<f32>(-0.737, 0.676), vec2<f32>(t * 0.06, -t * 0.05)).z;
            let light = 0.72 + 3.4 * min(one, two) * exp(-depth * 0.16);
            return vec4<f32>(mix(sand, rock, patches) * light, amount);
        }

        /// Depth of the water at a place: a floor that slopes, or the same everywhere.
        fn tn_depth(p: vec2<f32>, bottom: f32) -> f32 {
            let plane = tn_atlas(20, 0);
            if (plane.w <= 0.0) {
                return bottom;
            }
            let range = tn_atlas(21, 0).xy;
            return clamp(dot(plane.xy, p) + plane.z, range.x, range.y);
        }

        /// Turns a slope, some foam and two colours into a surface.
        /// `lift` is 0 in a trough and 1 on a crest, `clarity` 0 for mud.
        fn tn_shade_water(
            context: SurfaceContext,
            surface: Surface,
            slope: vec2<f32>,
            foam: f32,
            lift: f32,
            depth: f32,
            bed: vec4<f32>,
            deep: vec3<f32>,
            shallow: vec3<f32>,
            clarity: f32,
        ) -> Surface {
            var out = surface;
            let view = normalize(context.view_direction);
            let distance = length(frame.camera_position.xyz - context.world_position);
            // Far away a pixel covers many ripples: flatten them and call the
            // difference roughness, or the horizon boils.
            let calm = clamp(distance / 260.0, 0.0, 0.82);
            var normal = normalize(vec3<f32>(-slope.x * (1.0 - calm), 1.0, -slope.y * (1.0 - calm)));
            // A ripple facing away from the eye would mirror the seabed.
            let grazing = dot(normal, view);
            // Far off, the ripples that are averaged away still lean towards it.
            let least = 0.06 + calm * 0.16;
            if (grazing < least) {
                normal = normalize(normal + view * (least - grazing));
            }

            // Nor may it mirror what is under the horizon: there is more water there, not sky.
            let mirrored = reflect(-view, normal);
            if (mirrored.y < 0.05) {
                normal = normalize(normalize(vec3<f32>(mirrored.x, 0.05, mirrored.z)) + view);
            }

            let sun = normalize(frame.sky_sun.xyz);
            let facing = clamp(dot(normal, view), 0.0, 1.0);
            // What comes back out of the water: more from crests, which are
            // thin, and more when the sun is behind them.
            let behind = pow(clamp(dot(view, -sun) * 0.5 + 0.5, 0.0, 1.0), 3.0);
            let thin = clamp(lift, 0.0, 1.0);
            let murk = exp(-max(depth, 0.0) * mix(3.2, 0.42, clarity));
            var body = mix(deep, shallow, clamp(thin * thin * 0.42 + murk * 0.75 + facing * 0.08, 0.0, 1.0));
            if (bed.w > 0.0) {
                // Red is lost first on the way down and back up.
                let path = max(depth, 0.0) * (1.0 + 0.45 / max(view.y, 0.3));
                let clear = exp(-path * mix(vec3<f32>(3.0, 2.4, 2.6), vec3<f32>(0.34, 0.060, 0.072), clarity)) * bed.w;
                let scatter = mix(shallow * 0.36, deep, clamp(1.0 - exp(-depth * 0.22) - thin * thin * 0.30, 0.0, 1.0));
                body = scatter * (vec3<f32>(1.0) - clear) + bed.xyz * clear;
            }
            let day = clamp(sun.y * 2.2 + 0.12, 0.03, 1.0);
            let glow = shallow * vec3<f32>(0.55, 1.0, 0.72) * thin * thin * behind * day * 0.85;

            let white = clamp(foam, 0.0, 1.0);
            out.alpha = 1.0;
            // Thin foam lets the water through, thick foam does not.
            out.albedo = mix(body, mix(vec3<f32>(0.52, 0.67, 0.71), vec3<f32>(0.92, 0.95, 0.96), white * white), white);
            out.emissive = glow * (1.0 - white);
            out.normal = normalize(mix(normal, vec3<f32>(0.0, 1.0, 0.0), white * 0.25));
            out.roughness = mix(0.06 + calm * 0.24, 0.74, white);
            out.metallic = 0.0;
            // 0.16 * 0.36^2 is the two percent water reflects head on.
            out.reflectance = 0.36;
            out.occlusion = 1.0;
            return out;
        }

        /// The open sea at a point. The ocean draws itself with this, and a
        /// breaking wave the water around its feet, so no edge shows between them.
        fn tn_sea(
            context: SurfaceContext,
            surface: Surface,
            p: vec2<f32>,
            pixel: TnPixel,
            wave: vec3<f32>,
            wake: vec4<f32>,
            style: vec2<f32>,
            churned: f32,
            bottom: f32,
        ) -> Surface {
            let t = context.time;
            let ripples = tn_ripples(p, pixel, t);
            let slope = wave.yz + wake.zw + ripples * style.y;
            let lift = clamp(wave.x * 0.55 + 0.35, 0.0, 1.0);
            let whitecap = smoothstep(0.22, 0.62, length(wave.yz) + ripples.x * 0.4) * lift * style.x;
            let density = clamp(whitecap * 0.8 + wake.y + churned, 0.0, 1.0);
            let foam = mix(density * density * 0.8, tn_foam(p, density, pixel, t), tn_visible(pixel.size, 0.55));
            let depth = tn_depth(p, bottom) + wave.x;
            var bed = vec4<f32>(0.0);
            if (depth < 26.0 && foam < 0.98) {
                bed = tn_floor(p, normalize(context.view_direction), slope, depth, pixel, t);
            }
            return tn_shade_water(
                context, surface, slope, foam, lift, depth, bed,
                context.custom1.xyz, context.custom2.xyz, context.custom1.w);
        }
        """;

    /// <summary>
    /// The same water for a graphics chip that counts its texture reads: fewer layers of ripples and foam, and
    /// each read without anisotropy. The shape of the waves stays as it is.
    /// </summary>
    public static string Lean(string water)
    {
        ArgumentNullException.ThrowIfNull(water);
        return water.Replace("const TN_LEAN: bool = false;", "const TN_LEAN: bool = true;", StringComparison.Ordinal);
    }

    /// <summary>Open sea on a grid that follows the camera. Used by <see cref="OceanSurface"/>.</summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><c>custom0</c> = grid centre xz, foam, ripple strength</item>
    /// <item><c>custom1</c> = deep colour, clarity</item>
    /// <item><c>custom2</c> = shallow colour, depth of the bottom</item>
    /// <item><c>custom3</c> = rectangle left open for a breaking wave: min xz, max xz</item>
    /// </list>
    /// </remarks>
    public const string Ocean = WaterCommon + """

        fn user_vertex(context: VertexContext) -> vec3<f32> {
            let p = context.position.xz + context.custom0.xy;
            let reach = length(context.position.xz);
            let wave = tn_trains(p, reach);
            let wake = tn_patch(p);
            return context.position + vec3<f32>(0.0, wave.x + wake.x, 0.0);
        }

        fn user_surface(context: SurfaceContext, surface: Surface) -> Surface {
            let p = context.world_position.xz;
            let pixel = tn_pixel(p);
            let hole = context.custom3;
            // The two overlap by a hand's breadth, or the sky shows through the join.
            if (p.x > hole.x + 0.2 && p.y > hole.y + 0.2 && p.x < hole.z - 0.2 && p.y < hole.w - 0.2) {
                discard;
            }

            let wave = tn_trains(p, length(p - context.custom0.xy));
            return tn_sea(context, surface, p, pixel, wave, tn_patch(p), context.custom0.zw, 0.0, context.custom2.w);
        }
        """;

    /// <summary>The breaking wave. Its shape arrives as geometry, see <see cref="BreakingWaveSurface"/>.</summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><c>custom0</c> = break point x, peel direction, phase length, wave height</item>
    /// <item><c>custom1</c> = deep colour, clarity</item>
    /// <item><c>custom2</c> = shallow colour, foam</item>
    /// <item><c>custom3</c> = speed of the water up the face, ripple strength, rest level, depth of the bottom</item>
    /// </list>
    /// uv.x is the position along the crest, uv.y runs 0..1 from the back of
    /// the wave over the lip and down the face.
    /// </remarks>
    public const string BreakingWave = WaterCommon + """

        /// How far the slice of the crest has collapsed, and where on it the
        /// pile of white water lies.
        fn tn_collapsed(phase: f32) -> f32 {
            return smoothstep(0.70, 1.10, phase);
        }

        fn user_vertex(context: VertexContext) -> vec3<f32> {
            // White water is lumpy. The rest of the wave stays exactly what
            // BreakingWave says, because somebody may be standing on it.
            let phase = (context.custom0.x - context.uv.x) * context.custom0.y / max(context.custom0.z, 0.1);
            let boil = tn_collapsed(phase) * smoothstep(0.12, 0.26, context.uv.y) * (1.0 - smoothstep(0.78, 0.90, context.uv.y));
            if (boil < 0.01) {
                return context.position;
            }
            let at = vec2<f32>(context.uv.x * 0.62, context.uv.y * 11.0 - context.time * 1.5);
            let lumps = tn_noised(at).x + tn_noised(at * 2.3 + vec2<f32>(7.1, 3.3)).x * 0.5 - 0.62;
            return context.position + context.normal * lumps * boil * context.custom0.w * 0.34 * exp(-max(phase - 1.0, 0.0) * 0.35);
        }

        fn user_surface(context: SurfaceContext, surface: Surface) -> Surface {
            let t = context.time;
            let along = context.uv.x;
            let s = context.uv.y;
            let p = context.world_position.xz;
            let info = context.custom0;
            let phase = (info.x - along) * info.y / max(info.z, 0.1);
            let height = max(info.w, 0.1);
            // Metres along the profile, near enough, and the lines water is
            // drawn up in: they lean towards the part that is breaking.
            let arc = s * height * 5.0;
            let drawn = vec2<f32>(along - info.y * arc * 0.30, arc);
            let pixel = tn_pixel(p);
            let sheet_pixel = tn_pixel(drawn);

            let away_flat = length(frame.camera_position.xz - p);
            // How much of the swell the mesh carries here, as BreakingWave.Place has it.
            let rim = min(s, 1.0 - s) * 15.0;
            let share = 1.0 - 0.75 * smoothstep(0.0, 2.2, rim);
            let swell = tn_trains(p, away_flat) * share;
            // Height over the swell, not over the rest level: a crest of the
            // sea passing through the edge of the mesh is not the wave.
            let level = clamp((context.world_position.y - context.custom3.z - swell.x) / height, 0.0, 1.2);
            let ripple = context.custom3.y;
            let away = length(frame.camera_position.xyz - context.world_position);
            let near = 1.0 - smoothstep(25.0, 130.0, away);

            let broad = tn_noised(p * 0.62 + vec2<f32>(t * 0.42, t * 0.31)).x;
            let collapsed = smoothstep(0.70, 1.10, phase + (broad - 0.5) * 0.30);
            // Where the pile of white water is; ahead of it and behind it lies
            // ordinary sea with a net of foam on it.
            let ragged = (broad - 0.5) * 0.10;
            let pile = smoothstep(0.10, 0.24, s + ragged) * (1.0 - smoothstep(0.84, 0.93, s + ragged * 0.6));
            let landing = smoothstep(0.42, 0.72, phase) * smoothstep(0.80, 0.88, s + ragged) * (1.0 - smoothstep(0.89, 0.96, s));
            let wash = (1.0 - smoothstep(0.02, 0.26, s)) * 0.62 + smoothstep(0.80, 0.90, s) * (1.0 - smoothstep(0.90, 0.99, s)) * 0.6;
            let churned = clamp(collapsed * wash + landing * 0.55, 0.0, 1.0) * smoothstep(0.1, 0.9, rim);

            // Standing up, or still part of the sea?
            let throwing = smoothstep(-0.25, 0.35, phase);
            let folded = smoothstep(0.34, 0.46, s) * (1.0 - smoothstep(0.86, 0.95, s)) * smoothstep(-0.5, 0.2, phase);
            let stand = clamp(max(smoothstep(0.03, 0.22, level), folded), 0.0, 1.0) * smoothstep(0.15, 1.0, rim);
            let wake = tn_patch(p);

            var flat_water = surface;
            if (stand < 0.999) {
                flat_water = tn_sea(context, surface, p, pixel, swell, wake, vec2<f32>(context.custom2.w, ripple), churned, context.custom3.w);
                if (stand < 0.001) {
                    return flat_water;
                }
            }

            let fall = vec2<f32>(along, arc - t * 3.4);
            var strands = tn_detail(fall, sheet_pixel, vec2<f32>(1.0 / 4.6, 1.0 / 9.5)).w;
            if (!TN_LEAN) {
                strands = strands * 0.66 + tn_detail(fall * vec2<f32>(1.0, 1.25), sheet_pixel, vec2<f32>(1.0 / 1.7, 1.0 / 3.6)).w * 0.34;
            }
            // The tip of the lip is torn: what falls is no longer a sheet.
            let tip = 1.0 - smoothstep(0.0, 0.075, abs(s - 0.533));
            let tearing = tip * throwing * (1.0 - collapsed);
            if (stand > 0.5 && strands < tearing * 0.62 - 0.05) {
                discard;
            }

            // The face runs from s 0.6 to 1. Water is drawn up it as the wave
            // moves underneath, so every pattern on it climbs.
            let face = smoothstep(0.50, 0.62, s);
            let climb = drawn + vec2<f32>(0.0, t * context.custom3.x * 0.55);
            let ribs = tn_detail(climb, sheet_pixel, vec2<f32>(1.0 / 6.5, 1.0 / 46.0));
            let threads = tn_detail(climb, sheet_pixel, vec2<f32>(1.0 / 1.9, 1.0 / 14.0));
            let rib = ribs.x + threads.x * 0.7 - 0.85;
            var patches = ribs.w;
            if (!TN_LEAN) {
                patches = tn_noised(climb * vec2<f32>(0.21, 0.09)).x;
            }

            // Foam: the lip as it throws, everything once it has collapsed, and
            // the net the last wave left behind, drawn up the face in lines.
            let outer = smoothstep(0.37, 0.533, s) * (1.0 - smoothstep(0.55, 0.62, s));
            let pouring = outer * outer * throwing * (0.55 + 0.45 * smoothstep(0.1, 0.7, phase));
            let lip = smoothstep(1.0 - pouring, 1.18 - pouring * 0.72, strands) * clamp(pouring * 1.6, 0.0, 1.0);
            let crest = smoothstep(0.88, 1.02, level) * smoothstep(-0.9, -0.1, phase) * smoothstep(0.28, 0.36, s) * 0.30;
            let old = clamp((patches - 0.34) * 0.62, 0.0, 0.25) * face * context.custom2.w;
            let veins = tn_foam(climb * vec2<f32>(1.0, 0.30), clamp(old + crest + wake.y + landing * 0.52 + collapsed * 0.45, 0.0, 1.0), tn_scaled(sheet_pixel, vec2<f32>(1.0, 0.30)), 0.0) * near;
            let boil = collapsed * pile;
            let tumbling = vec2<f32>(along, arc - t * 2.6);
            var clump = vec4<f32>(0.5);
            var bubbles = vec4<f32>(0.5);
            if (!TN_LEAN || max(boil, lip) > 0.01) {
                clump = tn_detail(tumbling, sheet_pixel, vec2<f32>(1.0 / 5.2));
                bubbles = tn_detail(tumbling * vec2<f32>(1.0, 1.2), sheet_pixel, vec2<f32>(1.0 / 1.6));
            }
            let foam = clamp(max(max(veins, lip), boil * (0.80 + 0.40 * clump.w)), 0.0, 1.0);

            // Along the crest, and along the profile: the two ways this surface runs.
            let base = normalize(context.world_normal);
            let side = normalize(vec3<f32>(1.0, 0.0, 0.0) - base * base.x);
            let down = cross(side, base);
            let calm = (0.25 + 0.75 * near) * ripple * (1.0 - tip * 0.5);
            var chop = vec2<f32>(0.0);
            if (!TN_LEAN) {
                chop = tn_ripples(p, pixel, t) * 0.35;
            }
            var tilt = vec2<f32>(
                (ribs.x - 0.5) * 0.60 + (threads.x - 0.5) * 0.40 + chop.x,
                (ribs.y - 0.5) * 0.16 + (threads.y - 0.5) * 0.18 + chop.y) * calm;
            tilt = mix(tilt, (clump.xy - vec2<f32>(0.5)) * 3.4 + (bubbles.xy - vec2<f32>(0.5)) * 1.8, max(boil, lip * 0.45));
            var normal = normalize(base - side * tilt.x - down * tilt.y - vec3<f32>(wake.z, 0.0, wake.w) * 0.6);
            let view = normalize(context.view_direction);
            // Seen along the face, the ripples too small to draw still turn towards the
            // eye. Without them the wall would mirror the pale horizon like glass.
            let turned = dot(normal, view);
            let least = mix(0.30, 0.08, foam);
            if (turned < least) {
                normal = normalize(normal + view * (least - turned));
            }

            // Only the top of a standing face, and the lip it throws, are thin
            // enough for the light behind them. That is the green people paddle
            // out for, and it needs a dark face below to be seen at all.
            let sun = normalize(frame.sky_sun.xyz);
            let day = clamp(sun.y * 2.2 + 0.12, 0.03, 1.0);
            let roof = smoothstep(0.42, 0.54, s) * (1.0 - smoothstep(0.64, 0.80, s)) * throwing;
            let thin = max(smoothstep(0.46, 1.04, level), roof * 0.80) * (1.0 - collapsed);
            let through = 0.42 + 0.95 * pow(clamp(dot(view, -sun) * 0.5 + 0.5, 0.0, 1.0), 3.0);
            let deep = context.custom1.xyz;
            let shallow = context.custom2.xyz;
            let light = clamp(0.62 + rib * 1.7, 0.12, 1.7);
            let wall = mix(deep * 0.8 + shallow * vec3<f32>(0.16, 0.24, 0.20), shallow * vec3<f32>(0.62, 0.66, 0.56), clamp(thin * thin * 0.62, 0.0, 1.0));
            let body = wall * (0.55 + 0.72 * light);
            let shade = clamp(max(boil, lip * 0.7) + 0.45, 0.0, 1.0);
            let puff = smoothstep(0.06, 0.62, clump.w * 0.62 + bubbles.w * 0.38);
            let white = mix(vec3<f32>(0.86, 0.90, 0.92), mix(vec3<f32>(0.50, 0.64, 0.69), vec3<f32>(0.95, 0.97, 0.98), puff), shade);

            // Inside the barrel the sun draws lines on the wall.
            let inside = smoothstep(0.535, 0.60, s) * smoothstep(0.10, 0.45, phase) * (1.0 - smoothstep(0.80, 0.90, s)) * (1.0 - collapsed);
            var lines = 0.0;
            if (!TN_LEAN || inside > 0.01) {
                lines = tn_detail(climb, sheet_pixel, vec2<f32>(1.0 / 5.0, 1.0 / 17.0)).z;
            }

            var out = surface;
            out.alpha = 1.0;
            out.albedo = mix(body, white, foam);
            out.emissive = shallow * vec3<f32>(0.42, 1.0, 0.68)
                * (thin * thin * through * light * 0.50 + inside * (0.05 + lines * 0.42) * (0.35 + 0.65 * level))
                * day * (1.0 - foam);
            out.normal = normal;
            out.roughness = mix(mix(0.07, 0.42, inside), 0.80, foam);
            out.metallic = 0.0;
            // Under the lip there is water to mirror, not sky.
            out.reflectance = mix(0.36, 0.04, inside);
            // A standing wall sees half the sky, and its foot sees mostly the wall.
            let shut = face * (1.0 - collapsed) * mix(0.42, 0.12, clamp(level, 0.0, 1.0));
            out.occlusion = mix(1.0 - shut, 0.55, inside * (1.0 - level * 0.4));

            out.albedo = mix(flat_water.albedo, out.albedo, stand);
            out.emissive = mix(flat_water.emissive, out.emissive, stand);
            out.normal = normalize(mix(flat_water.normal, out.normal, stand));
            out.roughness = mix(flat_water.roughness, out.roughness, stand);
            out.reflectance = mix(flat_water.reflectance, out.reflectance, stand);
            out.occlusion = mix(flat_water.occlusion, out.occlusion, stand);
            return out;
        }
        """;

    /// <summary>
    /// The river's wave function, shared by the vertex and the surface hook and
    /// matched term by term by <see cref="FlowSurface.Ripple"/>.
    /// </summary>
    public const string FlowWaves = """

        /// Height and slope (across, along) of river waves of unit amplitude.
        fn tn_river(l: f32, d: f32, t: f32) -> vec3<f32> {
            // Standing waves hold their place while the water runs through.
            let a = d * 1.18 + 0.8 * sin(l * 0.37) - t * 0.5;
            let b = d * 0.71 - l * 0.46 + t * 1.9;
            let c = l * 0.93 + d * 0.33 - t * 2.6;
            let e = d * 2.35 + l * 0.6 - t * 3.7;
            let h = 0.50 * sin(a) + 0.27 * sin(b) + 0.21 * sin(c) + 0.12 * sin(e);
            let dl = 0.50 * cos(a) * 0.296 * cos(l * 0.37) - 0.27 * 0.46 * cos(b) + 0.21 * 0.93 * cos(c)
                + 0.12 * 0.6 * cos(e);
            let dd = 0.50 * 1.18 * cos(a) + 0.27 * 0.71 * cos(b) + 0.21 * 0.33 * cos(c) + 0.12 * 2.35 * cos(e);
            return vec3<f32>(h, dl, dd);
        }

        struct FlowSample {
            foam: f32,
            speed: f32,
            waves: f32,
            depth: f32,
            half_width: f32,
            /// Speed of the pattern on the surface: the current without its shear.
            drift: f32,
            tangent: vec2<f32>,
        };

        /// uv.x is -1..1 across the river, uv.y the distance along it in metres.
        fn tn_flow(uv: vec2<f32>, spacing: f32) -> FlowSample {
            let plan = tn_atlas(18, 0);
            let first = i32(plan.x);
            let rows = i32(plan.y);
            let v = clamp(uv.y / max(spacing, 0.01), 0.0, f32(rows) - 1.001);
            let u = clamp(uv.x * 0.5 + 0.5, 0.0, 1.0) * 22.999;
            let y0 = first + i32(floor(v));
            let x0 = i32(floor(u));
            let f = vec2<f32>(fract(u), fract(v));
            let y1 = min(y0 + 1, first + rows - 1);
            let m = mix(
                mix(tn_atlas(x0, y0), tn_atlas(x0 + 1, y0), f.x),
                mix(tn_atlas(x0, y1), tn_atlas(x0 + 1, y1), f.x),
                f.y);
            let side = mix(tn_atlas(24, y0), tn_atlas(24, y1), f.y);
            var out: FlowSample;
            out.foam = m.x;
            out.speed = m.y;
            out.waves = m.z;
            out.depth = m.w;
            out.half_width = side.x;
            out.drift = side.y * (1.0 - 0.3 * uv.x * uv.x);
            out.tangent = side.zw;
            return out;
        }
        """;

    /// <summary>Running water along a channel. Used by <see cref="FlowSurface"/>.</summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><c>custom0</c> = row spacing of the flow map, foam, ripple strength, edge softness</item>
    /// <item><c>custom1</c> = deep colour, clarity</item>
    /// <item><c>custom2</c> = shallow colour, opacity of deep water</item>
    /// <item><c>custom3</c> = floating film: colour, amount (oil and scum on a city canal)</item>
    /// </list>
    /// </remarks>
    public const string Flow = WaterCommon + FlowWaves + """

        fn user_vertex(context: VertexContext) -> vec3<f32> {
            let flow = tn_flow(context.uv, context.custom0.x);
            let time = tn_atlas(19, 0).x;
            let wave = tn_river(context.uv.x * flow.half_width, context.uv.y, time);
            let wake = tn_patch(context.position.xz);
            // Seen from afar the crests would hide one another cell by cell and
            // the river would turn into dots, so it lies down with distance.
            let far = smoothstep(28.0, 80.0, length(frame.camera_position.xyz - context.position));
            return context.position + vec3<f32>(0.0, wave.x * flow.waves * (1.0 - far) + wake.x, 0.0);
        }

        fn user_surface(context: SurfaceContext, surface: Surface) -> Surface {
            let flow = tn_flow(context.uv, context.custom0.x);
            let time = tn_atlas(19, 0).x;
            let l = context.uv.x * flow.half_width;
            let d = context.uv.y;
            let wave = tn_river(l, d, time) * flow.waves;
            let wake = tn_patch(context.world_position.xz);

            // Two copies of the pattern half a cycle apart, each reset while it
            // is invisible: the water runs without the texture ever stretching.
            let cycle = 1.7;
            let p0 = fract(time / cycle);
            let p1 = fract(time / cycle + 0.5);
            let blend = abs(p0 * 2.0 - 1.0);
            let q0 = vec2<f32>(l, d - flow.drift * (p0 - 0.5) * cycle);
            let q1 = vec2<f32>(l + 13.7, d - flow.drift * (p1 - 0.5) * cycle + 5.3);
            // Drawn out along the current. The same everywhere: scaled by anything that
            // varies, coordinates hundreds of metres downstream would tear apart.
            let ground = tn_pixel(context.world_position.xz);
            let pixel_a = tn_pixel(q0);
            let pixel_b = tn_pixel(q1);
            let footprint = max(pixel_a.size, pixel_b.size);
            let wide = vec2<f32>(1.0 / 9.0, 1.0 / 15.0);
            let narrow = vec2<f32>(1.0 / 2.6, 1.0 / 4.3);
            var detail = mix(tn_detail(q0, pixel_a, wide), tn_detail(q1, pixel_b, wide), blend).xy - vec2<f32>(0.5);
            detail = detail * vec2<f32>(0.72, 0.62);
            if (!TN_LEAN && footprint < 0.16) {
                let close = mix(tn_detail(q0, pixel_a, narrow), tn_detail(q1, pixel_b, narrow), blend).xy - vec2<f32>(0.5);
                detail = detail + close * vec2<f32>(0.44, 0.38);
            }
            // Beyond arm's reach of a pixel the fine pattern would only sparkle.
            let distance = length(frame.camera_position.xyz - context.world_position);
            let near = tn_visible(footprint, 0.7);
            let strength = context.custom0.z * (0.35 + clamp(flow.speed * 0.22, 0.0, 1.2));

            // The river's own axes, turned into the world's.
            let river = vec2<f32>(wave.y, wave.z) + detail * strength;
            let tangent = flow.tangent;
            let across = vec2<f32>(-tangent.y, tangent.x);
            let bed = normalize(context.world_normal);
            let settle = 1.0 - 0.85 * smoothstep(22.0, 90.0, distance);
            let slope = (across * river.x + tangent * river.y) * settle + wake.zw - bed.xz / max(bed.y, 0.2);

            let edge = smoothstep(0.86, 1.0, abs(context.uv.x)) * 0.35;
            let crest = clamp(wave.x * 0.9, 0.0, 0.5);
            // Fast water carries strings of foam from one rapid to the next.
            var strings = 0.0;
            if (TN_LEAN) {
                strings = 0.18 + tn_detail(vec2<f32>(l, d - time * 0.6), pixel_a, vec2<f32>(1.0 / 9.0, 1.0 / 60.0)).w * 0.68;
            } else {
                strings = tn_noised(vec2<f32>(l * 0.55, d * 0.085) + vec2<f32>(0.0, -time * 0.05)).x;
            }
            let carried = smoothstep(0.52, 0.86, strings) * clamp(flow.speed * 0.13, 0.0, 0.42);
            let density = clamp((flow.foam + carried + edge * flow.speed * 0.3 + crest * flow.foam * 1.6) * context.custom0.y + wake.y, 0.0, 1.0);
            let foam = mix(density * density * 0.8, mix(
                tn_foam(q0 * vec2<f32>(1.25, 0.55), density, tn_scaled(pixel_a, vec2<f32>(1.25, 0.55)), 0.0),
                tn_foam(q1 * vec2<f32>(1.25, 0.55), density, tn_scaled(pixel_b, vec2<f32>(1.25, 0.55)), 0.0),
                blend), near);

            let clarity = context.custom1.w;
            let lift = clamp(0.32 + wave.x * 0.6, 0.0, 1.0);
            var stones = vec4<f32>(0.0);
            if (flow.depth < 5.0 && foam < 0.98) {
                stones = tn_floor(context.world_position.xz, normalize(context.view_direction), slope, flow.depth, ground, time);
            }
            var out = tn_shade_water(
                context, surface, slope, foam, lift, flow.depth, stones,
                context.custom1.xyz, context.custom2.xyz, clarity);

            // White water is heaps and hollows, not a sheet.
            if (foam > 0.05) {
                let heap = vec2<f32>(1.0 / 4.3, 1.0 / 6.1);
                let thick = mix(tn_detail(q0, pixel_a, heap).w, tn_detail(q1, pixel_b, heap).w, blend);
                out.albedo = out.albedo * mix(vec3<f32>(1.0), mix(vec3<f32>(0.50, 0.62, 0.64), vec3<f32>(1.04), smoothstep(0.10, 0.75, thick)), foam);
            }

            // The canopy on the banks takes its share of the sky.
            out.occlusion = mix(1.0, 0.55, smoothstep(0.30, 1.0, abs(context.uv.x)));

            // Scum gathers where the water is slow.
            let film = context.custom3;
            if (film.w > 0.0) {
                let patches = tn_noised(vec2<f32>(l * 0.35, d * 0.22)).x * 0.72 + tn_noised(q0 * 1.9).x * 0.2 + tn_noised(q0 * 5.3).x * 0.08;
                let mask = smoothstep(0.55, 0.70, patches) * film.w * (1.0 - foam);
                out.albedo = mix(out.albedo, film.xyz, mask);
                out.roughness = mix(out.roughness, 0.30, mask);
            }

            let see = exp(-max(flow.depth, 0.0) * mix(6.0, 0.8, clarity));
            let shore = smoothstep(0.0, max(context.custom0.w, 0.001), flow.depth);
            out.alpha = clamp(mix(context.custom2.w, 0.25, see) + foam, 0.0, 1.0) * mix(0.15, 1.0, shore);
            return out;
        }
        """;
}

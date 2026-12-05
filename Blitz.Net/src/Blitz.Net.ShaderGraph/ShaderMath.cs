using System.Numerics;

namespace Blitz.Net.ShaderGraph;

/// <summary>
/// WGSL helper functions emitted (once each, only when used) in front of the generated <c>fn material</c>.
/// Every helper has a CPU twin in <see cref="ShaderMath"/> with the same arithmetic; the hashes use integer PCG
/// so noise matches bit for bit before the final float math.
/// </summary>
public static class WgslLibrary
{
    /// <summary>Helper name → (code, helpers it calls).</summary>
    public static readonly IReadOnlyDictionary<string, (string Code, string[] Deps)> Helpers = new Dictionary<string, (string, string[])>
    {
        ["sg_unpremul"] = ("""
            fn sg_unpremul(c: vec4<f32>) -> vec4<f32> {
                if c.a <= 0.0 {
                    return vec4<f32>(0.0);
                }
                return vec4<f32>(c.rgb / c.a, c.a);
            }
            """, []),
        ["sg_smoothstep"] = ("""
            // smoothstep that also accepts edge0 > edge1 (WGSL leaves that case undefined).
            fn sg_smoothstep(e0: f32, e1: f32, x: f32) -> f32 {
                let t = clamp((x - e0) / (e1 - e0), 0.0, 1.0);
                return t * t * (3.0 - 2.0 * t);
            }
            """, []),
        ["sg_pcg"] = ("""
            fn sg_pcg(v: u32) -> u32 {
                let s = v * 747796405u + 2891336453u;
                let w = ((s >> ((s >> 28u) + 4u)) ^ s) * 277803737u;
                return (w >> 22u) ^ w;
            }
            """, []),
        ["sg_hash21"] = ("""
            fn sg_hash21(p: vec2<f32>) -> f32 {
                let q = vec2<u32>(vec2<i32>(floor(p)));
                return f32(sg_pcg(q.x + sg_pcg(q.y)) >> 8u) / 16777215.0;
            }
            """, ["sg_pcg"]),
        ["sg_hash22"] = ("""
            fn sg_hash22(p: vec2<f32>) -> vec2<f32> {
                let q = vec2<u32>(vec2<i32>(floor(p)));
                let h = sg_pcg(q.x + sg_pcg(q.y));
                return vec2<f32>(f32(h >> 8u), f32(sg_pcg(h) >> 8u)) / 16777215.0;
            }
            """, ["sg_pcg"]),
        ["sg_value_noise"] = ("""
            fn sg_value_noise(p: vec2<f32>) -> f32 {
                let i = floor(p);
                let f = p - i;
                let u = f * f * (3.0 - 2.0 * f);
                let a = sg_hash21(i);
                let b = sg_hash21(i + vec2<f32>(1.0, 0.0));
                let c = sg_hash21(i + vec2<f32>(0.0, 1.0));
                let d = sg_hash21(i + vec2<f32>(1.0, 1.0));
                return mix(mix(a, b, u.x), mix(c, d, u.x), u.y);
            }
            """, ["sg_hash21"]),
        ["sg_grad"] = ("""
            fn sg_grad(i: vec2<f32>, f: vec2<f32>) -> f32 {
                let q = vec2<u32>(vec2<i32>(i));
                let h = sg_pcg(q.x + sg_pcg(q.y)) & 7u;
                var dirs = array<vec2<f32>, 8>(
                    vec2<f32>(1.0, 0.0), vec2<f32>(-1.0, 0.0), vec2<f32>(0.0, 1.0), vec2<f32>(0.0, -1.0),
                    vec2<f32>(0.70710678, 0.70710678), vec2<f32>(-0.70710678, 0.70710678),
                    vec2<f32>(0.70710678, -0.70710678), vec2<f32>(-0.70710678, -0.70710678));
                return dot(dirs[h], f);
            }
            """, ["sg_pcg"]),
        ["sg_gradient_noise"] = ("""
            // Perlin-style gradient noise remapped to roughly 0..1.
            fn sg_gradient_noise(p: vec2<f32>) -> f32 {
                let i = floor(p);
                let f = p - i;
                let u = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
                let a = sg_grad(i, f);
                let b = sg_grad(i + vec2<f32>(1.0, 0.0), f - vec2<f32>(1.0, 0.0));
                let c = sg_grad(i + vec2<f32>(0.0, 1.0), f - vec2<f32>(0.0, 1.0));
                let d = sg_grad(i + vec2<f32>(1.0, 1.0), f - vec2<f32>(1.0, 1.0));
                return mix(mix(a, b, u.x), mix(c, d, u.x), u.y) * 0.70710678 + 0.5;
            }
            """, ["sg_grad"]),
        ["sg_voronoi"] = ("""
            // Returns (distance to the nearest feature point, random value of its cell).
            fn sg_voronoi(p: vec2<f32>, jitter: f32) -> vec2<f32> {
                let i = floor(p);
                let f = p - i;
                var best = 8.0;
                var cell = 0.0;
                for (var y = -1; y <= 1; y = y + 1) {
                    for (var x = -1; x <= 1; x = x + 1) {
                        let o = vec2<f32>(f32(x), f32(y));
                        let h = sg_hash22(i + o);
                        let r = o + h * jitter - f;
                        let d = dot(r, r);
                        if d < best {
                            best = d;
                            cell = h.x;
                        }
                    }
                }
                return vec2<f32>(sqrt(best), cell);
            }
            """, ["sg_hash22"]),
        ["sg_rgb2hsv"] = ("""
            fn sg_rgb2hsv(c: vec3<f32>) -> vec3<f32> {
                let mx = max(c.r, max(c.g, c.b));
                let mn = min(c.r, min(c.g, c.b));
                let d = mx - mn;
                var h = 0.0;
                if d > 0.0 {
                    if mx == c.r {
                        h = (c.g - c.b) / d;
                    } else if mx == c.g {
                        h = (c.b - c.r) / d + 2.0;
                    } else {
                        h = (c.r - c.g) / d + 4.0;
                    }
                    h = fract(h / 6.0);
                }
                var s = 0.0;
                if mx > 0.0 {
                    s = d / mx;
                }
                return vec3<f32>(h, s, mx);
            }
            """, []),
        ["sg_hsv2rgb"] = ("""
            fn sg_hsv2rgb(c: vec3<f32>) -> vec3<f32> {
                let p = abs(fract(vec3<f32>(c.x) + vec3<f32>(1.0, 0.66666667, 0.33333333)) * 6.0 - vec3<f32>(3.0));
                return c.z * mix(vec3<f32>(1.0), clamp(p - vec3<f32>(1.0), vec3<f32>(0.0), vec3<f32>(1.0)), c.y);
            }
            """, []),
        ["sg_hsv_shift"] = ("""
            fn sg_hsv_shift(c: vec3<f32>, hue: f32, sat: f32, val: f32) -> vec3<f32> {
                let h = sg_rgb2hsv(c);
                return sg_hsv2rgb(vec3<f32>(fract(h.x + hue), clamp(h.y * sat, 0.0, 1.0), h.z * val));
            }
            """, ["sg_rgb2hsv", "sg_hsv2rgb"]),
        ["sg_rotate"] = ("""
            fn sg_rotate(uv: vec2<f32>, center: vec2<f32>, angle: f32) -> vec2<f32> {
                let d = uv - center;
                let c = cos(angle);
                let s = sin(angle);
                return vec2<f32>(d.x * c - d.y * s, d.x * s + d.y * c) + center;
            }
            """, []),
        ["sg_polar"] = ("""
            // (radius * 2, angle in turns 0..1) around center.
            fn sg_polar(uv: vec2<f32>, center: vec2<f32>) -> vec2<f32> {
                let d = uv - center;
                return vec2<f32>(length(d) * 2.0, atan2(d.y, d.x) * 0.15915494 + 0.5);
            }
            """, []),
        ["sg_twirl"] = ("""
            fn sg_twirl(uv: vec2<f32>, center: vec2<f32>, strength: f32) -> vec2<f32> {
                let d = uv - center;
                let a = strength * length(d);
                let c = cos(a);
                let s = sin(a);
                return vec2<f32>(d.x * c - d.y * s, d.x * s + d.y * c) + center;
            }
            """, []),
        ["sg_flipbook"] = ("""
            fn sg_flipbook(uv: vec2<f32>, cols: f32, rows: f32, frame: f32) -> vec2<f32> {
                let total = max(cols * rows, 1.0);
                let f0 = floor(frame);
                let f = f0 - total * floor(f0 / total);
                let row = floor(f / cols);
                let col = f - cols * row;
                return (vec2<f32>(col, row) + fract(uv)) / vec2<f32>(cols, rows);
            }
            """, []),
        ["sg_outline_mask"] = ("""
            // 1 where a neighbour within `px` texels is opaque and this texel is not.
            fn sg_outline_mask(input: MaterialInput, uv: vec2<f32>, px: f32) -> f32 {
                let o = vec2<f32>(px) / input.size;
                var a = 0.0;
                a = max(a, sample_base(input, uv + vec2<f32>(o.x, 0.0)).a);
                a = max(a, sample_base(input, uv - vec2<f32>(o.x, 0.0)).a);
                a = max(a, sample_base(input, uv + vec2<f32>(0.0, o.y)).a);
                a = max(a, sample_base(input, uv - vec2<f32>(0.0, o.y)).a);
                a = max(a, sample_base(input, uv + o).a);
                a = max(a, sample_base(input, uv - o).a);
                a = max(a, sample_base(input, uv + vec2<f32>(o.x, -o.y)).a);
                a = max(a, sample_base(input, uv + vec2<f32>(-o.x, o.y)).a);
                return a * (1.0 - sample_base(input, uv).a);
            }
            """, []),
    };

    /// <summary>Emits <paramref name="names"/> plus their dependencies, dependencies first.</summary>
    public static string Emit(IEnumerable<string> names)
    {
        var done = new HashSet<string>();
        var sb = new System.Text.StringBuilder();
        void Visit(string n)
        {
            if (!done.Add(n)) return;
            var (code, deps) = Helpers[n];
            foreach (var d in deps) Visit(d);
            sb.Append(code).Append("\n\n");
        }
        foreach (var n in names.Order(StringComparer.Ordinal)) Visit(n);
        return sb.ToString();
    }
}

/// <summary>CPU twins of the <see cref="WgslLibrary"/> helpers and WGSL builtins, with the same arithmetic.</summary>
public static class ShaderMath
{
    public static float Fract(float x) => x - MathF.Floor(x);
    public static Vector4 Fract(Vector4 v) => new(Fract(v.X), Fract(v.Y), Fract(v.Z), Fract(v.W));
    public static Vector4 Floor(Vector4 v) => new(MathF.Floor(v.X), MathF.Floor(v.Y), MathF.Floor(v.Z), MathF.Floor(v.W));
    public static float Mix(float a, float b, float t) => a * (1 - t) + b * t;
    public static Vector4 Mix(Vector4 a, Vector4 b, Vector4 t) => a * (Vector4.One - t) + b * t;
    public static float Clamp(float x, float lo, float hi) => MathF.Min(MathF.Max(x, lo), hi);
    public static float Saturate(float x) => Clamp(x, 0, 1);

    public static float Smoothstep(float e0, float e1, float x)
    {
        float t = Saturate((x - e0) / (e1 - e0));
        return t * t * (3 - 2 * t);
    }

    public static float Step(float edge, float x) => x >= edge ? 1f : 0f;

    /// <summary>WGSL pow: NaN for negative bases.</summary>
    public static float Pow(float x, float y) => x < 0 ? float.NaN : MathF.Pow(x, y);

    public static Vector4 Map(Vector4 v, Func<float, float> f) => new(f(v.X), f(v.Y), f(v.Z), f(v.W));
    public static Vector4 Map(Vector4 a, Vector4 b, Func<float, float, float> f) => new(f(a.X, b.X), f(a.Y, b.Y), f(a.Z, b.Z), f(a.W, b.W));

    public static Vector4 Unpremul(Vector4 c) => c.W <= 0 ? Vector4.Zero : new Vector4(c.X / c.W, c.Y / c.W, c.Z / c.W, c.W);

    public static uint Pcg(uint v)
    {
        unchecked
        {
            uint s = v * 747796405u + 2891336453u;
            uint w = ((s >> (int)((s >> 28) + 4)) ^ s) * 277803737u;
            return (w >> 22) ^ w;
        }
    }

    private static uint Cell(float f) => unchecked((uint)(int)MathF.Floor(f));

    public static float Hash21(Vector2 p) => (Pcg(unchecked(Cell(p.X) + Pcg(Cell(p.Y)))) >> 8) / 16777215f;

    public static Vector2 Hash22(Vector2 p)
    {
        uint h = Pcg(unchecked(Cell(p.X) + Pcg(Cell(p.Y))));
        return new Vector2(h >> 8, Pcg(h) >> 8) / 16777215f;
    }

    public static float ValueNoise(Vector2 p)
    {
        var i = new Vector2(MathF.Floor(p.X), MathF.Floor(p.Y));
        var f = p - i;
        var u = f * f * (new Vector2(3) - 2 * f);
        float a = Hash21(i), b = Hash21(i + new Vector2(1, 0)), c = Hash21(i + new Vector2(0, 1)), d = Hash21(i + new Vector2(1, 1));
        return Mix(Mix(a, b, u.X), Mix(c, d, u.X), u.Y);
    }

    private static readonly Vector2[] Dirs =
    [
        new(1, 0), new(-1, 0), new(0, 1), new(0, -1),
        new(0.70710678f, 0.70710678f), new(-0.70710678f, 0.70710678f), new(0.70710678f, -0.70710678f), new(-0.70710678f, -0.70710678f),
    ];

    private static float Grad(Vector2 i, Vector2 f)
    {
        uint h = Pcg(unchecked(Cell(i.X) + Pcg(Cell(i.Y)))) & 7u;
        return Vector2.Dot(Dirs[h], f);
    }

    public static float GradientNoise(Vector2 p)
    {
        var i = new Vector2(MathF.Floor(p.X), MathF.Floor(p.Y));
        var f = p - i;
        var u = f * f * f * (f * (f * 6 - new Vector2(15)) + new Vector2(10));
        float a = Grad(i, f);
        float b = Grad(i + new Vector2(1, 0), f - new Vector2(1, 0));
        float c = Grad(i + new Vector2(0, 1), f - new Vector2(0, 1));
        float d = Grad(i + new Vector2(1, 1), f - new Vector2(1, 1));
        return Mix(Mix(a, b, u.X), Mix(c, d, u.X), u.Y) * 0.70710678f + 0.5f;
    }

    public static Vector2 Voronoi(Vector2 p, float jitter)
    {
        var i = new Vector2(MathF.Floor(p.X), MathF.Floor(p.Y));
        var f = p - i;
        float best = 8f, cell = 0f;
        for (int y = -1; y <= 1; y++)
        for (int x = -1; x <= 1; x++)
        {
            var o = new Vector2(x, y);
            var h = Hash22(i + o);
            var r = o + h * jitter - f;
            float d = Vector2.Dot(r, r);
            if (d < best) { best = d; cell = h.X; }
        }
        return new Vector2(MathF.Sqrt(best), cell);
    }

    public static Vector3 RgbToHsv(Vector3 c)
    {
        float mx = MathF.Max(c.X, MathF.Max(c.Y, c.Z)), mn = MathF.Min(c.X, MathF.Min(c.Y, c.Z)), d = mx - mn;
        float h = 0;
        if (d > 0)
        {
            if (mx == c.X) h = (c.Y - c.Z) / d;
            else if (mx == c.Y) h = (c.Z - c.X) / d + 2;
            else h = (c.X - c.Y) / d + 4;
            h = Fract(h / 6);
        }
        float s = mx > 0 ? d / mx : 0;
        return new Vector3(h, s, mx);
    }

    public static Vector3 HsvToRgb(Vector3 c)
    {
        static float Ch(float h, float k) => Saturate(MathF.Abs(Fract(h + k) * 6 - 3) - 1);
        var p = new Vector3(Ch(c.X, 1f), Ch(c.X, 0.66666667f), Ch(c.X, 0.33333333f));
        return c.Z * (Vector3.One * (1 - c.Y) + p * c.Y);
    }

    public static Vector3 HsvShift(Vector3 c, float hue, float sat, float val)
    {
        var h = RgbToHsv(c);
        return HsvToRgb(new Vector3(Fract(h.X + hue), Saturate(h.Y * sat), h.Z * val));
    }

    public static Vector2 Rotate(Vector2 uv, Vector2 center, float angle)
    {
        var d = uv - center;
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        return new Vector2(d.X * c - d.Y * s, d.X * s + d.Y * c) + center;
    }

    public static Vector2 Polar(Vector2 uv, Vector2 center)
    {
        var d = uv - center;
        return new Vector2(d.Length() * 2, MathF.Atan2(d.Y, d.X) * 0.15915494f + 0.5f);
    }

    public static Vector2 Twirl(Vector2 uv, Vector2 center, float strength) => Rotate(uv, center, strength * (uv - center).Length());

    public static Vector2 Flipbook(Vector2 uv, float cols, float rows, float frame)
    {
        float total = MathF.Max(cols * rows, 1);
        float f0 = MathF.Floor(frame);
        float f = f0 - total * MathF.Floor(f0 / total);
        float row = MathF.Floor(f / cols);
        float col = f - cols * row;
        return (new Vector2(col, row) + new Vector2(Fract(uv.X), Fract(uv.Y))) / new Vector2(cols, rows);
    }
}

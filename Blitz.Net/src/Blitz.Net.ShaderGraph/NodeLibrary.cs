using System.Numerics;
using static Blitz.Net.ShaderGraph.ShaderMath;

namespace Blitz.Net.ShaderGraph;

/// <summary>
/// The built-in node kinds. Each entry carries its WGSL generator and its CPU evaluator. Add your own with
/// <see cref="Register"/> before compiling.
/// </summary>
public static class NodeLibrary
{
    private static readonly Dictionary<string, NodeDefinition> Map = new(StringComparer.Ordinal);
    private static readonly List<NodeDefinition> Ordered = [];

    /// <summary>All definitions in registration (palette) order.</summary>
    public static IReadOnlyList<NodeDefinition> All => Ordered;

    public static NodeDefinition? Find(string kind) => Map.GetValueOrDefault(kind);

    public static NodeDefinition Get(string kind) => Find(kind) ?? throw new KeyNotFoundException($"Unknown shader node kind '{kind}'.");

    /// <summary>Adds or replaces a node kind.</summary>
    public static void Register(NodeDefinition def)
    {
        if (Map.TryGetValue(def.Kind, out var old)) Ordered.Remove(old);
        Map[def.Kind] = def;
        Ordered.Add(def);
    }

    // ------------------------------------------------------------------ port helpers

    private static PortDef In(string name, PortType t, float d = 0, bool required = false) =>
        new(name, t) { Default = t == PortType.Float ? new Vector4(d, 0, 0, 0) : new Vector4(d), DefaultType = t, Required = required };
    private static PortDef InV(string name, PortType t, Vector4 d) => new(name, t) { Default = d, DefaultType = t };
    private static PortDef Dyn(string name, float d = 0) => new(name, PortType.Dynamic) { Default = new Vector4(d) };
    private static PortDef UvIn(string name = "UV") => new(name, PortType.Vec2) { Source = DefaultSource.Uv };
    private static PortDef Out(string name, PortType t) => new(name, t);
    private static PropertyDef Prop(string name, PropertyKind k, string d, params string[] options) => new(name, k, d) { Options = options.Length > 0 ? options : null };

    private static Vector2 XY(Vector4 v) => new(v.X, v.Y);
    private static Vector3 XYZ(Vector4 v) => new(v.X, v.Y, v.Z);
    private static Vector4 V(Vector2 v) => new(v.X, v.Y, 0, 0);
    private static Vector4 V(Vector3 v, float w = 0) => new(v, w);

    static NodeLibrary()
    {
        RegisterInputs();
        RegisterMath();
        RegisterNoise();
        RegisterColor();
        RegisterUv();
        RegisterEffects();
        RegisterOutput();
    }

    // ------------------------------------------------------------------ inputs

    private static void RegisterInputs()
    {
        Register(new NodeDefinition
        {
            Kind = "input.uv", Title = "UV", Category = "Input", VarName = "uv",
            Description = "0..1 across the sprite region.",
            Outputs = [Out("UV", PortType.Vec2)],
            Emit = _ => ["input.uv"],
            Eval = f => f.Out(0, V(f.Pixel.Uv)),
        });
        Register(new NodeDefinition
        {
            Kind = "input.time", Title = "Time", Category = "Input", VarName = "time",
            Description = "Seconds (GpuRenderBackend.Time).",
            Outputs = [Out("Time", PortType.Float)],
            Emit = _ => ["input.time"],
            Eval = f => f.Out(0, f.Pixel.Time),
        });
        Register(new NodeDefinition
        {
            Kind = "input.vertexColor", Title = "Vertex Color", Category = "Input", VarName = "tint",
            Description = "The SpriteBatch tint, straight (un-premultiplied).",
            Outputs = [Out("Color", PortType.Vec4), Out("RGB", PortType.Vec3), Out("Alpha", PortType.Float)],
            Emit = c => { c.Use("sg_unpremul"); return ["sg_unpremul(input.color)", "sg_unpremul(input.color).rgb", "input.color.a"]; },
            Eval = f => { var t = Unpremul(f.Pixel.Color); f.Out(0, t); f.Out(1, t); f.Out(2, t.W); },
        });
        Register(new NodeDefinition
        {
            Kind = "input.screen", Title = "Screen Position", Category = "Input", VarName = "screen",
            Description = "Target pixel coordinate, and the same normalised to 0..1.",
            Outputs = [Out("Pixels", PortType.Vec2), Out("Normalized", PortType.Vec2)],
            Emit = _ => ["input.screen", "(input.screen * globals.inv_size)"],
            Eval = f => { f.Out(0, V(f.Pixel.Screen)); f.Out(1, V(f.Pixel.Screen / f.TargetSize)); },
        });
        Register(new NodeDefinition
        {
            Kind = "texture.base", Title = "Sprite Texture", Category = "Input", VarName = "tex",
            Description = "Samples the sprite's own region (nearest, wrapping) at UV, straight color. Unconnected UV = the pixel's UV.",
            Inputs = [UvIn()],
            Outputs = [Out("RGBA", PortType.Vec4), Out("RGB", PortType.Vec3), Out("Alpha", PortType.Float)],
            Emit = c => { c.Use("sg_unpremul"); string s = $"sg_unpremul(sample_base(input, {c.In(0)}))"; return [s, s + ".rgb", s + ".a"]; },
            Eval = f => { var t = Unpremul(f.SampleBase(XY(f.In(0)))); f.Out(0, t); f.Out(1, t); f.Out(2, t.W); },
        });
        Register(new NodeDefinition
        {
            Kind = "input.texture", Title = "Texture Slot", Category = "Input", VarName = "slot",
            Description = "One of the material's extra textures (Material.SetTexture(slot, ...)).",
            Properties = [Prop("Slot", PropertyKind.Enum, "0", "0", "1", "2", "3")],
            Outputs = [Out("Texture", PortType.Texture)],
            Emit = c => [$"material_tex{Math.Clamp((int)Values.ParseFloat(c.Prop("Slot")), 0, 3)}"],
            Eval = f => f.Out(0, new Vector4(f.Props[0].X, 0, 0, 0)),
        });
        Register(new NodeDefinition
        {
            Kind = "input.sampler", Title = "Sampler", Category = "Input", VarName = "smp",
            Description = "The material sampler: linear filtering, repeat addressing.",
            Outputs = [Out("Sampler", PortType.Sampler)],
            Emit = _ => ["material_sampler"],
            Eval = f => f.Out(0, 0f),
        });
        Register(new NodeDefinition
        {
            Kind = "texture.sample", Title = "Sample Texture", Category = "Input", VarName = "sample",
            Description = "Samples an extra texture (bilinear, repeat), straight color.",
            Inputs = [new PortDef("Texture", PortType.Texture) { Required = true }, new PortDef("Sampler", PortType.Sampler), UvIn()],
            Outputs = [Out("RGBA", PortType.Vec4), Out("RGB", PortType.Vec3), Out("Alpha", PortType.Float)],
            Emit = c =>
            {
                c.Use("sg_unpremul");
                string smp = c.In(1).Length == 0 ? "material_sampler" : c.In(1);
                string s = $"sg_unpremul(textureSampleLevel({c.In(0)}, {smp}, {c.In(2)}, 0.0))";
                return [s, s + ".rgb", s + ".a"];
            },
            Eval = f => { var t = Unpremul(f.SampleTexture((int)f.In(0).X, XY(f.In(2)))); f.Out(0, t); f.Out(1, t); f.Out(2, t.W); },
        });

        // Parameters: material uniforms, settable at run time (Material.SetFloat/SetColor/SetVector2).
        RegisterParameter("param.float", "Float Parameter", PortType.Float, PropertyKind.Float, "1");
        RegisterParameter("param.color", "Color Parameter", PortType.Vec4, PropertyKind.Color, "#FFFFFFFF");
        RegisterParameter("param.vec2", "Vector2 Parameter", PortType.Vec2, PropertyKind.Vector2, "1, 1");

        RegisterConstant("const.float", "Float", PortType.Float, PropertyKind.Float, "1");
        RegisterConstant("const.vec2", "Vector2", PortType.Vec2, PropertyKind.Vector2, "0, 0");
        RegisterConstant("const.vec3", "Vector3", PortType.Vec3, PropertyKind.Vector3, "0, 0, 0");
        RegisterConstant("const.color", "Color", PortType.Vec4, PropertyKind.Color, "#FFFFFFFF");
    }

    private static void RegisterParameter(string kind, string title, PortType type, PropertyKind pk, string def)
    {
        Register(new NodeDefinition
        {
            Kind = kind, Title = title, Category = "Input", VarName = "param",
            Description = "A material uniform: params.<Name>. Set it at run time with Material.SetFloat / SetColor / SetVector2.",
            Properties = [Prop("Name", PropertyKind.String, "value"), Prop("Default", pk, def)],
            Outputs = [Out("Value", type)],
            Parameter = n => new GraphParameter(n.GetProperty("Name"), type, Values.ParseProperty(new PropertyDef("Default", pk, def), n.GetProperty("Default")), n.Id),
            Prepare = n => n.GetProperty("Name"),
            Emit = c => [$"params.{c.Prop("Name")}"],
            Eval = f => f.Out(0, f.Parameter((string)f.Data!, f.Props[1])),
        });
    }

    private static void RegisterConstant(string kind, string title, PortType type, PropertyKind pk, string def)
    {
        Register(new NodeDefinition
        {
            Kind = kind, Title = title, Category = "Input", VarName = "k",
            Properties = [Prop("Value", pk, def)],
            Outputs = [Out("Out", type)],
            Emit = c => [PortTypes.Literal(Values.ParseProperty(new PropertyDef("Value", pk, def), c.Prop("Value")), type)],
            Eval = f => f.Out(0, f.Props[0]),
        });
    }

    // ------------------------------------------------------------------ math

    private static void Binary(string kind, string title, string op, Func<Vector4, Vector4, Vector4> cpu, float defA = 0, float defB = 0, bool isFunc = false)
    {
        Register(new NodeDefinition
        {
            Kind = kind, Title = title, Category = "Math", VarName = kind[(kind.IndexOf('.') + 1)..],
            Inputs = [Dyn("A", defA), Dyn("B", defB)],
            Outputs = [Out("Out", PortType.Dynamic)],
            Emit = c => [isFunc ? $"{op}({c.In(0)}, {c.In(1)})" : $"({c.In(0)} {op} {c.In(1)})"],
            Eval = f => f.Out(0, cpu(f.In(0), f.In(1))),
        });
    }

    private static void Unary(string kind, string title, Func<string, EmitContext, string> wgsl, Func<float, float> cpu, string? description = null)
    {
        Register(new NodeDefinition
        {
            Kind = kind, Title = title, Category = "Math", VarName = kind[(kind.IndexOf('.') + 1)..], Description = description ?? "",
            Inputs = [Dyn("In")],
            Outputs = [Out("Out", PortType.Dynamic)],
            Emit = c => [wgsl(c.In(0), c)],
            Eval = f => f.Out(0, Map(f.In(0), cpu)),
        });
    }

    private static void RegisterMath()
    {
        Binary("math.add", "Add", "+", (a, b) => a + b);
        Binary("math.subtract", "Subtract", "-", (a, b) => a - b);
        Binary("math.multiply", "Multiply", "*", (a, b) => a * b, 1, 1);
        Binary("math.divide", "Divide", "/", (a, b) => a / b, 1, 1);
        Binary("math.min", "Minimum", "min", (a, b) => Vector4.Min(a, b), 0, 0, true);
        Binary("math.max", "Maximum", "max", (a, b) => Vector4.Max(a, b), 0, 0, true);
        Binary("math.pow", "Power", "pow", (a, b) => Map(a, b, Pow), 1, 2, true);

        Register(new NodeDefinition
        {
            Kind = "math.lerp", Title = "Lerp", Category = "Math", VarName = "lerp",
            Inputs = [Dyn("A"), Dyn("B", 1), Dyn("T", 0.5f)],
            Outputs = [Out("Out", PortType.Dynamic)],
            Emit = c => [$"mix({c.In(0)}, {c.In(1)}, {c.In(2)})"],
            Eval = f => f.Out(0, Mix(f.In(0), f.In(1), f.In(2))),
        });
        Register(new NodeDefinition
        {
            Kind = "math.smoothstep", Title = "Smoothstep", Category = "Math", VarName = "smooth",
            Description = "Hermite 0..1 ramp between Edge0 and Edge1 (reversed edges allowed).",
            Inputs = [Dyn("Edge0"), Dyn("Edge1", 1), Dyn("X")],
            Outputs = [Out("Out", PortType.Dynamic)],
            Emit = c =>
            {
                c.Use("sg_smoothstep");
                if (c.T == PortType.Float) return [$"sg_smoothstep({c.In(0)}, {c.In(1)}, {c.In(2)})"];
                string[] comp = ["x", "y", "z", "w"];
                var parts = Enumerable.Range(0, PortTypes.Width(c.T)).Select(i => $"sg_smoothstep(({c.In(0)}).{comp[i]}, ({c.In(1)}).{comp[i]}, ({c.In(2)}).{comp[i]})");
                return [$"{c.TName}({string.Join(", ", parts)})"];
            },
            Eval = f => { var e0 = f.In(0); var e1 = f.In(1); var x = f.In(2); f.Out(0, new Vector4(Smoothstep(e0.X, e1.X, x.X), Smoothstep(e0.Y, e1.Y, x.Y), Smoothstep(e0.Z, e1.Z, x.Z), Smoothstep(e0.W, e1.W, x.W))); },
        });
        Register(new NodeDefinition
        {
            Kind = "math.step", Title = "Step", Category = "Math", VarName = "step",
            Description = "1 where X >= Edge, else 0.",
            Inputs = [Dyn("Edge", 0.5f), Dyn("X")],
            Outputs = [Out("Out", PortType.Dynamic)],
            Emit = c => [$"step({c.In(0)}, {c.In(1)})"],
            Eval = f => f.Out(0, Map(f.In(0), f.In(1), Step)),
        });
        Register(new NodeDefinition
        {
            Kind = "math.clamp", Title = "Clamp", Category = "Math", VarName = "clamp",
            Inputs = [Dyn("In"), Dyn("Min"), Dyn("Max", 1)],
            Outputs = [Out("Out", PortType.Dynamic)],
            Emit = c => [$"clamp({c.In(0)}, {c.In(1)}, {c.In(2)})"],
            Eval = f => f.Out(0, Vector4.Min(Vector4.Max(f.In(0), f.In(1)), f.In(2))),
        });
        Unary("math.saturate", "Saturate", (x, c) => $"clamp({x}, {c.Splat(0)}, {c.Splat(1)})", Saturate, "Clamps to 0..1.");
        Unary("math.sin", "Sine", (x, _) => $"sin({x})", MathF.Sin);
        Unary("math.cos", "Cosine", (x, _) => $"cos({x})", MathF.Cos);
        Unary("math.fract", "Fraction", (x, _) => $"fract({x})", Fract, "x - floor(x).");
        Unary("math.floor", "Floor", (x, _) => $"floor({x})", MathF.Floor);
        Unary("math.abs", "Absolute", (x, _) => $"abs({x})", MathF.Abs);
        Unary("math.oneMinus", "One Minus", (x, c) => $"({c.Splat(1)} - {x})", x => 1 - x);
        Unary("math.negate", "Negate", (x, _) => $"(-{x})", x => -x);

        Register(new NodeDefinition
        {
            Kind = "math.dot", Title = "Dot Product", Category = "Math", VarName = "dot",
            Inputs = [Dyn("A"), Dyn("B")],
            Outputs = [Out("Out", PortType.Float)],
            Emit = c => [c.T == PortType.Float ? $"({c.In(0)} * {c.In(1)})" : $"dot({c.In(0)}, {c.In(1)})"],
            Eval = f => f.Out(0, Vector4.Dot(f.In(0), f.In(1))),
        });
        Register(new NodeDefinition
        {
            Kind = "math.length", Title = "Length", Category = "Math", VarName = "len",
            Inputs = [Dyn("In")],
            Outputs = [Out("Out", PortType.Float)],
            Emit = c => [c.T == PortType.Float ? $"abs({c.In(0)})" : $"length({c.In(0)})"],
            Eval = f => f.Out(0, f.In(0).Length()),
        });
        Register(new NodeDefinition
        {
            Kind = "math.normalize", Title = "Normalize", Category = "Math", VarName = "norm",
            Inputs = [Dyn("In")],
            Outputs = [Out("Out", PortType.Dynamic)],
            Emit = c => [c.T == PortType.Float ? $"sign({c.In(0)})" : $"normalize({c.In(0)})"],
            Eval = f => { var v = f.In(0); f.Out(0, f.T == PortType.Float ? new Vector4(MathF.Sign(v.X)) : v / v.Length()); },
        });
        Register(new NodeDefinition
        {
            Kind = "math.remap", Title = "Remap", Category = "Math", VarName = "remap",
            Description = "Maps In from [InMin, InMax] to [OutMin, OutMax] (no clamping).",
            Inputs = [Dyn("In"), Dyn("InMin"), Dyn("InMax", 1), Dyn("OutMin"), Dyn("OutMax", 1)],
            Outputs = [Out("Out", PortType.Dynamic)],
            Emit = c => [$"({c.In(3)} + ({c.In(0)} - {c.In(1)}) * ({c.In(4)} - {c.In(3)}) / ({c.In(2)} - {c.In(1)}))"],
            Eval = f => f.Out(0, f.In(3) + (f.In(0) - f.In(1)) * (f.In(4) - f.In(3)) / (f.In(2) - f.In(1))),
        });
        Register(new NodeDefinition
        {
            Kind = "vector.split", Title = "Split", Category = "Math", VarName = "split",
            Inputs = [InV("In", PortType.Vec4, Vector4.Zero)],
            Outputs = [Out("X", PortType.Float), Out("Y", PortType.Float), Out("Z", PortType.Float), Out("W", PortType.Float)],
            Emit = c => { string v = c.In(0); string p = v.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.') ? v : $"({v})"; return [p + ".x", p + ".y", p + ".z", p + ".w"]; },
            Eval = f => { var v = f.In(0); f.Out(0, v.X); f.Out(1, v.Y); f.Out(2, v.Z); f.Out(3, v.W); },
        });
        Register(new NodeDefinition
        {
            Kind = "vector.combine", Title = "Combine", Category = "Math", VarName = "combine",
            Inputs = [In("X", PortType.Float), In("Y", PortType.Float), In("Z", PortType.Float), In("W", PortType.Float, 1)],
            Outputs = [Out("RGBA", PortType.Vec4), Out("RGB", PortType.Vec3), Out("RG", PortType.Vec2)],
            Emit = c => [$"vec4<f32>({c.In(0)}, {c.In(1)}, {c.In(2)}, {c.In(3)})", $"vec3<f32>({c.In(0)}, {c.In(1)}, {c.In(2)})", $"vec2<f32>({c.In(0)}, {c.In(1)})"],
            Eval = f => { var v = new Vector4(f.InF(0), f.InF(1), f.InF(2), f.InF(3)); f.Out(0, v); f.Out(1, v); f.Out(2, v); },
        });
        Register(new NodeDefinition
        {
            Kind = "logic.compare", Title = "Compare", Category = "Math", VarName = "cmp",
            Inputs = [In("A", PortType.Float), In("B", PortType.Float, 0.5f)],
            Properties = [Prop("Operator", PropertyKind.Enum, ">", ">", ">=", "<", "<=", "==", "!=")],
            Outputs = [Out("Out", PortType.Bool)],
            Emit = c => [$"({c.In(0)} {c.Prop("Operator")} {c.In(1)})"],
            Eval = f =>
            {
                float a = f.InF(0), b = f.InF(1);
                bool r = (int)f.Props[0].X switch { 0 => a > b, 1 => a >= b, 2 => a < b, 3 => a <= b, 4 => a == b, _ => a != b };
                f.Out(0, r ? 1f : 0f);
            },
        });
        Register(new NodeDefinition
        {
            Kind = "logic.branch", Title = "Branch", Category = "Math", VarName = "branch",
            Description = "True when Condition holds, else False (WGSL select, no divergence).",
            Inputs = [new PortDef("Condition", PortType.Bool) { Required = true }, Dyn("True", 1), Dyn("False")],
            Outputs = [Out("Out", PortType.Dynamic)],
            Emit = c => [$"select({c.In(2)}, {c.In(1)}, {c.In(0)})"],
            Eval = f => f.Out(0, f.In(0).X > 0.5f ? f.In(1) : f.In(2)),
        });
    }

    // ------------------------------------------------------------------ noise

    private static void RegisterNoise()
    {
        Register(new NodeDefinition
        {
            Kind = "noise.value", Title = "Value Noise", Category = "Noise", VarName = "noise",
            Description = "Smooth value noise, 0..1. Integer (PCG) hash: identical on CPU and GPU.",
            Inputs = [UvIn(), In("Scale", PortType.Float, 8)],
            Outputs = [Out("Out", PortType.Float)],
            Emit = c => [$"{c.Use("sg_value_noise")}({c.In(0)} * {c.In(1)})"],
            Eval = f => f.Out(0, ValueNoise(XY(f.In(0)) * f.InF(1))),
        });
        Register(new NodeDefinition
        {
            Kind = "noise.gradient", Title = "Gradient Noise", Category = "Noise", VarName = "perlin",
            Description = "Perlin-style gradient noise, about 0..1.",
            Inputs = [UvIn(), In("Scale", PortType.Float, 8)],
            Outputs = [Out("Out", PortType.Float)],
            Emit = c => [$"{c.Use("sg_gradient_noise")}({c.In(0)} * {c.In(1)})"],
            Eval = f => f.Out(0, GradientNoise(XY(f.In(0)) * f.InF(1))),
        });
        Register(new NodeDefinition
        {
            Kind = "noise.voronoi", Title = "Voronoi", Category = "Noise", VarName = "voronoi",
            Description = "Cellular noise: distance to the nearest feature point, and a random value per cell.",
            Inputs = [UvIn(), In("Scale", PortType.Float, 6), In("Jitter", PortType.Float, 1)],
            Outputs = [Out("Distance", PortType.Float), Out("Cells", PortType.Float)],
            Emit = c => { string v = $"{c.Use("sg_voronoi")}({c.In(0)} * {c.In(1)}, {c.In(2)})"; return [v + ".x", v + ".y"]; },
            Eval = f => { var v = Voronoi(XY(f.In(0)) * f.InF(1), f.InF(2)); f.Out(0, v.X); f.Out(1, v.Y); },
        });
    }

    // ------------------------------------------------------------------ color

    private static void RegisterColor()
    {
        Register(new NodeDefinition
        {
            Kind = "color.hsv", Title = "HSV Shift", Category = "Color", VarName = "hsv",
            Description = "Rotates hue (in turns), scales saturation and value.",
            Inputs = [InV("Color", PortType.Vec3, Vector4.One), In("Hue", PortType.Float), In("Saturation", PortType.Float, 1), In("Value", PortType.Float, 1)],
            Outputs = [Out("Out", PortType.Vec3)],
            Emit = c => [$"{c.Use("sg_hsv_shift")}({c.In(0)}, {c.In(1)}, {c.In(2)}, {c.In(3)})"],
            Eval = f => f.Out(0, V(HsvShift(XYZ(f.In(0)), f.InF(1), f.InF(2), f.InF(3)))),
        });
        Register(new NodeDefinition
        {
            Kind = "color.saturation", Title = "Saturation", Category = "Color", VarName = "sat",
            Inputs = [InV("Color", PortType.Vec3, Vector4.One), In("Amount", PortType.Float, 1)],
            Outputs = [Out("Out", PortType.Vec3)],
            Emit = c => [$"mix(vec3<f32>(dot({c.In(0)}, vec3<f32>(0.2126, 0.7152, 0.0722))), {c.In(0)}, {c.In(1)})"],
            Eval = f =>
            {
                var col = XYZ(f.In(0)); float a = f.InF(1);
                float l = Vector3.Dot(col, new Vector3(0.2126f, 0.7152f, 0.0722f));
                f.Out(0, V(new Vector3(l) * (1 - a) + col * a));
            },
        });
        Register(new NodeDefinition
        {
            Kind = "color.contrast", Title = "Contrast", Category = "Color", VarName = "contrast",
            Inputs = [InV("Color", PortType.Vec3, Vector4.One), In("Amount", PortType.Float, 1)],
            Outputs = [Out("Out", PortType.Vec3)],
            Emit = c => [$"(({c.In(0)} - vec3<f32>(0.5)) * {c.In(1)} + vec3<f32>(0.5))"],
            Eval = f => f.Out(0, V((XYZ(f.In(0)) - new Vector3(0.5f)) * f.InF(1) + new Vector3(0.5f))),
        });
        Register(new NodeDefinition
        {
            Kind = "color.posterize", Title = "Posterize", Category = "Color", VarName = "poster",
            Inputs = [Dyn("In"), In("Steps", PortType.Float, 4)],
            Outputs = [Out("Out", PortType.Dynamic)],
            Emit = c => [$"(floor({c.In(0)} * {c.In(1)}) / {c.In(1)})"],
            Eval = f => { float s = f.InF(1); f.Out(0, Floor(f.In(0) * s) / s); },
        });
        Register(new NodeDefinition
        {
            Kind = "color.ramp", Title = "Gradient Ramp", Category = "Color", VarName = "ramp",
            Description = "Maps T (0..1) through a gradient of up to 8 stops, \"t:#RRGGBB, ...\".",
            Inputs = [In("T", PortType.Float)],
            Properties = [Prop("Gradient", PropertyKind.Gradient, "0:#000000FF, 1:#FFFFFFFF")],
            Outputs = [Out("Color", PortType.Vec4), Out("RGB", PortType.Vec3)],
            Prepare = n => Values.ParseGradient(n.GetProperty("Gradient")),
            Emit = c =>
            {
                var stops = Values.ParseGradient(c.Prop("Gradient"));
                string t = c.In(0);
                string expr = PortTypes.Literal(stops[0].Color, PortType.Vec4);
                for (int i = 1; i < Math.Min(8, stops.Length); i++)
                {
                    float t0 = stops[i - 1].T, span = MathF.Max(1e-5f, stops[i].T - t0);
                    expr = $"mix({expr}, {PortTypes.Literal(stops[i].Color, PortType.Vec4)}, clamp(({t} - {PortTypes.F(t0)}) / {PortTypes.F(span)}, 0.0, 1.0))";
                }
                return [expr, $"({expr}).rgb"];
            },
            Eval = f =>
            {
                var stops = ((float T, Vector4 Color)[])f.Data!;
                float t = f.InF(0);
                var col = stops[0].Color;
                for (int i = 1; i < Math.Min(8, stops.Length); i++)
                {
                    float t0 = stops[i - 1].T, span = MathF.Max(1e-5f, stops[i].T - t0);
                    float k = Saturate((t - t0) / span);
                    col = col * (1 - k) + stops[i].Color * k;
                }
                f.Out(0, col); f.Out(1, col);
            },
        });
    }

    // ------------------------------------------------------------------ uv

    private static void RegisterUv()
    {
        Register(new NodeDefinition
        {
            Kind = "uv.tilingOffset", Title = "Tiling And Offset", Category = "UV", VarName = "tiled",
            Inputs = [UvIn(), InV("Tiling", PortType.Vec2, new Vector4(1, 1, 0, 0)), InV("Offset", PortType.Vec2, Vector4.Zero)],
            Outputs = [Out("UV", PortType.Vec2)],
            Emit = c => [$"({c.In(0)} * {c.In(1)} + {c.In(2)})"],
            Eval = f => f.Out(0, f.In(0) * f.In(1) + f.In(2)),
        });
        Register(new NodeDefinition
        {
            Kind = "uv.rotate", Title = "Rotate", Category = "UV", VarName = "rotated",
            Inputs = [UvIn(), InV("Center", PortType.Vec2, new Vector4(0.5f, 0.5f, 0, 0)), In("Angle", PortType.Float)],
            Outputs = [Out("UV", PortType.Vec2)],
            Emit = c => [$"{c.Use("sg_rotate")}({c.In(0)}, {c.In(1)}, {c.In(2)})"],
            Eval = f => f.Out(0, V(Rotate(XY(f.In(0)), XY(f.In(1)), f.InF(2)))),
        });
        Register(new NodeDefinition
        {
            Kind = "uv.polar", Title = "Polar Coordinates", Category = "UV", VarName = "polar",
            Description = "(radius × 2, angle in turns 0..1) around Center.",
            Inputs = [UvIn(), InV("Center", PortType.Vec2, new Vector4(0.5f, 0.5f, 0, 0))],
            Outputs = [Out("UV", PortType.Vec2)],
            Emit = c => [$"{c.Use("sg_polar")}({c.In(0)}, {c.In(1)})"],
            Eval = f => f.Out(0, V(Polar(XY(f.In(0)), XY(f.In(1))))),
        });
        Register(new NodeDefinition
        {
            Kind = "uv.twirl", Title = "Twirl", Category = "UV", VarName = "twirl",
            Inputs = [UvIn(), InV("Center", PortType.Vec2, new Vector4(0.5f, 0.5f, 0, 0)), In("Strength", PortType.Float, 6)],
            Outputs = [Out("UV", PortType.Vec2)],
            Emit = c => [$"{c.Use("sg_twirl")}({c.In(0)}, {c.In(1)}, {c.In(2)})"],
            Eval = f => f.Out(0, V(Twirl(XY(f.In(0)), XY(f.In(1)), f.InF(2)))),
        });
        Register(new NodeDefinition
        {
            Kind = "uv.flipbook", Title = "Flipbook", Category = "UV", VarName = "flip",
            Description = "Sub-UV of frame Frame in a Columns × Rows sheet (row-major, top to bottom).",
            Inputs = [UvIn(), In("Columns", PortType.Float, 4), In("Rows", PortType.Float, 4), In("Frame", PortType.Float)],
            Outputs = [Out("UV", PortType.Vec2)],
            Emit = c => [$"{c.Use("sg_flipbook")}({c.In(0)}, {c.In(1)}, {c.In(2)}, {c.In(3)})"],
            Eval = f => f.Out(0, V(Flipbook(XY(f.In(0)), f.InF(1), f.InF(2), f.InF(3)))),
        });
    }

    // ------------------------------------------------------------------ effects

    private static void RegisterEffects()
    {
        Register(new NodeDefinition
        {
            Kind = "effect.dissolve", Title = "Dissolve", Category = "Effect", VarName = "dissolve",
            Description = "Cuts the color where Noise < Threshold and adds a glowing HDR edge (feed Emission).",
            Inputs =
            [
                new PortDef("Color", PortType.Vec4) { Source = DefaultSource.BaseRgba },
                new PortDef("Noise", PortType.Float) { Required = true },
                In("Threshold", PortType.Float, 0.5f), In("EdgeWidth", PortType.Float, 0.06f),
                InV("EdgeColor", PortType.Vec3, new Vector4(1f, 0.45f, 0.1f, 0)), In("EdgeIntensity", PortType.Float, 4),
            ],
            Outputs = [Out("Color", PortType.Vec4), Out("Emission", PortType.Vec3), Out("Alpha", PortType.Float)],
            Emit = c =>
            {
                c.Use("sg_smoothstep");
                string keep = $"step({c.In(2)}, {c.In(1)})";
                string edge = $"((1.0 - sg_smoothstep(0.0, {c.In(3)}, {c.In(1)} - {c.In(2)})) * {keep})";
                return [$"vec4<f32>(({c.In(0)}).rgb, ({c.In(0)}).a * {keep})", $"({c.In(4)} * ({edge} * {c.In(5)} * ({c.In(0)}).a))", $"(({c.In(0)}).a * {keep})"];
            },
            Eval = f =>
            {
                var col = f.In(0); float n = f.InF(1), th = f.InF(2);
                float keep = Step(th, n);
                float edge = (1 - Smoothstep(0, f.InF(3), n - th)) * keep;
                f.Out(0, new Vector4(col.X, col.Y, col.Z, col.W * keep));
                f.Out(1, f.In(4) * (edge * f.InF(5) * col.W));
                f.Out(2, col.W * keep);
            },
        });
        Register(new NodeDefinition
        {
            Kind = "effect.outline", Title = "Outline", Category = "Effect", VarName = "outline",
            Description = "Outline from the sprite alpha, Thickness texels wide. Needs transparent padding around the sprite.",
            Inputs = [UvIn(), In("Thickness", PortType.Float, 1), InV("OutlineColor", PortType.Vec4, new Vector4(0, 0, 0, 1))],
            Outputs = [Out("Color", PortType.Vec4), Out("Mask", PortType.Float)],
            Emit = c =>
            {
                c.Use("sg_unpremul");
                string mask = $"{c.Use("sg_outline_mask")}(input, {c.In(0)}, {c.In(1)})";
                string b = $"sg_unpremul(sample_base(input, {c.In(0)}))";
                return [$"vec4<f32>(mix(({c.In(2)}).rgb, {b}.rgb, {b}.a), max({b}.a, {mask} * ({c.In(2)}).a))", mask];
            },
            Eval = f =>
            {
                var uv = XY(f.In(0)); float px = f.InF(1); var oc = f.In(2);
                var o = new Vector2(px) / f.Pixel.Size;
                float a = 0;
                foreach (var d in OutlineDirs) a = MathF.Max(a, f.SampleBase(uv + o * d).W);
                float mask = a * (1 - f.SampleBase(uv).W);
                var b = Unpremul(f.SampleBase(uv));
                var rgb = new Vector3(oc.X, oc.Y, oc.Z) * (1 - b.W) + new Vector3(b.X, b.Y, b.Z) * b.W;
                f.Out(0, new Vector4(rgb, MathF.Max(b.W, mask * oc.W)));
                f.Out(1, mask);
            },
        });
        Register(new NodeDefinition
        {
            Kind = "effect.distortion", Title = "Distortion", Category = "Effect", VarName = "distort",
            Description = "Offsets UV by (Offset * 2 - 1) * Strength; feed noise into Offset, then sample the texture with the result.",
            Inputs = [UvIn(), InV("Offset", PortType.Vec2, new Vector4(0.5f, 0.5f, 0, 0)), In("Strength", PortType.Float, 0.03f)],
            Outputs = [Out("UV", PortType.Vec2)],
            Emit = c => [$"({c.In(0)} + ({c.In(1)} * 2.0 - vec2<f32>(1.0)) * {c.In(2)})"],
            Eval = f => f.Out(0, f.In(0) + (f.In(1) * 2 - new Vector4(1, 1, 0, 0)) * f.InF(2)),
        });
    }

    private static readonly Vector2[] OutlineDirs = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1), new(1, 1), new(-1, -1), new(1, -1), new(-1, 1)];

    // ------------------------------------------------------------------ output

    private static void RegisterOutput()
    {
        Register(new NodeDefinition
        {
            Kind = "output", Title = "Material Output", Category = "Output", VarName = "out",
            Description = "Color and Alpha are straight; Emission (HDR, may exceed 1) is added after premultiplying. Unconnected Color/Alpha = the tinted sprite.",
            Inputs =
            [
                new PortDef("Color", PortType.Vec3) { Source = DefaultSource.BaseRgb },
                new PortDef("Alpha", PortType.Float) { Source = DefaultSource.BaseAlpha },
                InV("Emission", PortType.Vec3, Vector4.Zero),
            ],
            Emit = c => [$"vec4<f32>({c.In(0)} * {c.In(1)} + {c.In(2)}, {c.In(1)})"],
            Eval = f => { var col = f.In(0); float a = f.InF(1); var e = f.In(2); f.Out(0, new Vector4(col.X * a + e.X, col.Y * a + e.Y, col.Z * a + e.Z, a)); },
            Outputs = [Out("Result", PortType.Vec4)],
        });
    }
}

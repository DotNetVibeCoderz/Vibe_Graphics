using System.Globalization;
using System.Numerics;

namespace Blitz.Net.ShaderGraph;

/// <summary>Value type carried by a port.</summary>
public enum PortType
{
    Float,
    Vec2,
    Vec3,
    Vec4,
    Bool,
    /// <summary>One of the material's extra textures (<c>material_tex0..3</c>). Never stored in a variable.</summary>
    Texture,
    /// <summary>A sampler (<c>material_sampler</c>). Never stored in a variable.</summary>
    Sampler,
    /// <summary>
    /// Generic numeric port (math nodes): resolves to the widest numeric type among the node's dynamic inputs,
    /// so <c>Add(vec3, float)</c> becomes a vec3 add with the float splatted.
    /// </summary>
    Dynamic,
}

/// <summary>
/// Implicit conversion rules between port types. They are the same in WGSL and in the CPU evaluator:
/// <list type="bullet">
/// <item>float → vecN splats (<c>vec3(x)</c>); vecN → float takes <c>.x</c>.</item>
/// <item>widening pads with 0 and alpha 1: vec2 → vec3 <c>(x, y, 0)</c>, vec2 → vec4 <c>(x, y, 0, 1)</c>, vec3 → vec4 <c>(x, y, z, 1)</c>.</item>
/// <item>narrowing truncates: vec4 → vec3 <c>.xyz</c>, vec3/vec4 → vec2 <c>.xy</c>.</item>
/// <item>bool → numeric is 0 or 1; numeric → bool is <c>x &gt; 0.5</c>.</item>
/// <item>texture and sampler connect only to the same type.</item>
/// </list>
/// </summary>
public static class PortTypes
{
    /// <summary>Component count (bool counts as 1; texture/sampler 0).</summary>
    public static int Width(PortType t) => t switch
    {
        PortType.Float or PortType.Bool => 1,
        PortType.Vec2 => 2,
        PortType.Vec3 => 3,
        PortType.Vec4 => 4,
        _ => 0,
    };

    public static bool IsNumeric(PortType t) => t is PortType.Float or PortType.Vec2 or PortType.Vec3 or PortType.Vec4;

    public static PortType FromWidth(int w) => w switch { <= 1 => PortType.Float, 2 => PortType.Vec2, 3 => PortType.Vec3, _ => PortType.Vec4 };

    /// <summary>WGSL type name.</summary>
    public static string Wgsl(PortType t) => t switch
    {
        PortType.Float => "f32",
        PortType.Vec2 => "vec2<f32>",
        PortType.Vec3 => "vec3<f32>",
        PortType.Vec4 => "vec4<f32>",
        PortType.Bool => "bool",
        PortType.Texture => "texture_2d<f32>",
        PortType.Sampler => "sampler",
        _ => "?",
    };

    /// <summary>Short display name for the editor.</summary>
    public static string Display(PortType t) => t switch
    {
        PortType.Float => "float",
        PortType.Vec2 => "vec2",
        PortType.Vec3 => "vec3",
        PortType.Vec4 => "vec4",
        PortType.Bool => "bool",
        PortType.Texture => "texture",
        PortType.Sampler => "sampler",
        _ => "any",
    };

    /// <summary>True when a value of <paramref name="from"/> may feed a port of <paramref name="to"/>.</summary>
    public static bool CanConvert(PortType from, PortType to)
    {
        if (from == to) return true;
        if (from is PortType.Texture or PortType.Sampler || to is PortType.Texture or PortType.Sampler) return false;
        if (from == PortType.Dynamic) return true;
        return true; // every numeric/bool pair converts
    }

    /// <summary>The WGSL expression converting <paramref name="expr"/> from one type to another.</summary>
    public static string Convert(string expr, PortType from, PortType to)
    {
        if (from == to) return expr;
        if (from == PortType.Bool) return Convert($"select(0.0, 1.0, {expr})", PortType.Float, to);
        if (to == PortType.Bool) return from == PortType.Float ? $"({expr} > 0.5)" : $"({Paren(expr)}.x > 0.5)";
        int fw = Width(from), tw = Width(to);
        if (fw == 1) return $"{Wgsl(to)}({expr})";
        if (tw == 1) return $"{Paren(expr)}.x";
        if (tw < fw) return tw == 2 ? $"{Paren(expr)}.xy" : $"{Paren(expr)}.xyz";
        return (fw, tw) switch
        {
            (2, 3) => $"vec3<f32>({expr}, 0.0)",
            (2, 4) => $"vec4<f32>({expr}, 0.0, 1.0)",
            _ => $"vec4<f32>({expr}, 1.0)",
        };
    }

    /// <summary>CPU mirror of <see cref="Convert(string, PortType, PortType)"/>. Unused components are zero.</summary>
    public static Vector4 Convert(Vector4 v, PortType from, PortType to)
    {
        if (from == to) return v;
        if (from == PortType.Bool) { from = PortType.Float; if (from == to) return v; }
        if (to == PortType.Bool) return new Vector4(v.X > 0.5f ? 1f : 0f, 0, 0, 0);
        int fw = Width(from), tw = Width(to);
        if (fw == 1) return Mask(new Vector4(v.X), tw);
        if (tw < fw) return Mask(v, tw);
        return (fw, tw) switch
        {
            (2, 3) => new Vector4(v.X, v.Y, 0, 0),
            (2, 4) => new Vector4(v.X, v.Y, 0, 1),
            _ => new Vector4(v.X, v.Y, v.Z, 1),
        };
    }

    /// <summary>Zeroes the components past <paramref name="width"/>.</summary>
    public static Vector4 Mask(Vector4 v, int width) => width switch
    {
        1 => new Vector4(v.X, 0, 0, 0),
        2 => new Vector4(v.X, v.Y, 0, 0),
        3 => new Vector4(v.X, v.Y, v.Z, 0),
        _ => v,
    };

    /// <summary>A WGSL literal of type <paramref name="t"/> from the first components of <paramref name="v"/>.</summary>
    public static string Literal(Vector4 v, PortType t) => t switch
    {
        // Scalars carry the f suffix: abstract-float-only calls such as mix(0.0, 1.0, 0.5) fail naga's const evaluation.
        PortType.Float => F(v.X) + "f",
        PortType.Vec2 => $"vec2<f32>({F(v.X)}, {F(v.Y)})",
        PortType.Vec3 => $"vec3<f32>({F(v.X)}, {F(v.Y)}, {F(v.Z)})",
        PortType.Vec4 => $"vec4<f32>({F(v.X)}, {F(v.Y)}, {F(v.Z)}, {F(v.W)})",
        PortType.Bool => v.X > 0.5f ? "true" : "false",
        _ => throw new ArgumentOutOfRangeException(nameof(t)),
    };

    /// <summary>A WGSL float literal (always with a decimal point; non-finite values become 0).</summary>
    public static string F(float f)
    {
        if (!float.IsFinite(f)) f = 0;
        string s = f.ToString("0.0#######", CultureInfo.InvariantCulture);
        return s == "-0.0" ? "0.0" : s;
    }

    private static string Paren(string e)
    {
        foreach (char c in e)
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '.')) return "(" + e + ")";
        return e;
    }
}

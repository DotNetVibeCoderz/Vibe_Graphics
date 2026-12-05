using System.Globalization;
using System.Numerics;
using System.Text;

namespace Blitz.Net.ShaderGraph;

/// <summary>Where an unconnected input gets its value from when it has no inline value.</summary>
public enum DefaultSource
{
    /// <summary><see cref="PortDef.Default"/>.</summary>
    Value,
    /// <summary>The sprite UV (<c>input.uv</c>).</summary>
    Uv,
    /// <summary>The tinted sprite texel, straight RGB.</summary>
    BaseRgb,
    /// <summary>The tinted sprite texel alpha.</summary>
    BaseAlpha,
    /// <summary>The tinted sprite texel, straight RGBA.</summary>
    BaseRgba,
}

/// <summary>An input or output port of a <see cref="NodeDefinition"/>.</summary>
public sealed record PortDef(string Name, PortType Type)
{
    /// <summary>Value of an unconnected input without an inline value.</summary>
    public Vector4 Default { get; init; }

    /// <summary>For <see cref="PortType.Dynamic"/> inputs: the type of <see cref="Default"/> (float by default).</summary>
    public PortType DefaultType { get; init; } = PortType.Float;

    /// <summary>Validation reports an error when this input is unconnected.</summary>
    public bool Required { get; init; }

    public DefaultSource Source { get; init; }

    /// <summary>Shown as a tooltip in the editor.</summary>
    public string? Description { get; init; }
}

/// <summary>Editor widget and parse rule of a node property.</summary>
public enum PropertyKind { Float, Int, Bool, Enum, String, Color, Vector2, Vector3, Gradient }

/// <summary>A node property: a compile-time constant (not a port), such as a parameter name or a gradient.</summary>
public sealed record PropertyDef(string Name, PropertyKind Kind, string Default)
{
    /// <summary>Choices for <see cref="PropertyKind.Enum"/>.</summary>
    public string[]? Options { get; init; }
    public string? Description { get; init; }
}

/// <summary>Generates a node's WGSL: returns one expression per output port.</summary>
public delegate string[] EmitFn(EmitContext context);

/// <summary>Evaluates a node on the CPU for one pixel: reads <c>EvalFrame.In</c>, writes <c>EvalFrame.Out</c>.</summary>
public delegate void EvalFn(EvalFrame frame);

/// <summary>
/// The definition of a node kind: ports, properties, WGSL generator and CPU evaluator. Both implementations live
/// side by side so they stay in sync; WGSL helpers come from <see cref="WgslLibrary"/> and their CPU twins from
/// <see cref="ShaderMath"/>.
/// </summary>
public sealed class NodeDefinition
{
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public required string Category { get; init; }
    public string Description { get; init; } = "";
    public IReadOnlyList<PortDef> Inputs { get; init; } = [];
    public IReadOnlyList<PortDef> Outputs { get; init; } = [];
    public IReadOnlyList<PropertyDef> Properties { get; init; } = [];
    public required EmitFn Emit { get; init; }
    public required EvalFn Eval { get; init; }

    /// <summary>Parses properties once per compile into <see cref="EvalFrame.Data"/> (gradients, parameter values).</summary>
    public Func<GraphNode, object?>? Prepare { get; init; }

    /// <summary>Variable name prefix in the generated WGSL (<c>noise_3</c>).</summary>
    public string VarName { get; init; } = "v";

    /// <summary>Material uniform this node declares (parameter nodes), or null.</summary>
    public Func<GraphNode, GraphParameter?>? Parameter { get; init; }

    public int InputIndex(string name)
    {
        for (int i = 0; i < Inputs.Count; i++) if (Inputs[i].Name == name) return i;
        return -1;
    }

    public int OutputIndex(string name)
    {
        for (int i = 0; i < Outputs.Count; i++) if (Outputs[i].Name == name) return i;
        return -1;
    }

    public override string ToString() => $"{Kind} ({Title})";
}

/// <summary>A material uniform declared by a parameter node.</summary>
public sealed record GraphParameter(string Name, PortType Type, Vector4 Default, int NodeId);

/// <summary>What a node's <see cref="EmitFn"/> sees: its input expressions (already converted to each port's type).</summary>
public sealed class EmitContext
{
    private readonly WgslCompiler.State _state;
    internal string[] Inputs = [];

    internal EmitContext(WgslCompiler.State state) { _state = state; }

    public GraphNode Node { get; internal set; } = null!;

    /// <summary>The resolved type of the node's <see cref="PortType.Dynamic"/> ports.</summary>
    public PortType T { get; internal set; }

    /// <summary>WGSL name of <see cref="T"/>.</summary>
    public string TName => PortTypes.Wgsl(T);

    /// <summary>Input expression by index.</summary>
    public string In(int index) => Inputs[index];

    /// <summary>Raw property value.</summary>
    public string Prop(string name) => Node.GetProperty(name);

    /// <summary>Property as a WGSL float literal.</summary>
    public string PropLiteral(string name) => PortTypes.F(Values.ParseFloat(Prop(name)));

    /// <summary>Requests a helper from <see cref="WgslLibrary"/> and returns its name.</summary>
    public string Use(string helper) { _state.UseHelper(helper); return helper; }

    /// <summary>A literal of type <see cref="T"/> with every component set to <paramref name="v"/>.</summary>
    public string Splat(float v) => T == PortType.Float ? PortTypes.F(v) : $"{TName}({PortTypes.F(v)})";
}

/// <summary>Everything a pixel can read, mirroring the WGSL <c>MaterialInput</c> plus the bound resources.</summary>
public struct PixelInput
{
    /// <summary>0..1 across the sprite region.</summary>
    public Vector2 Uv;
    /// <summary>Position inside the region, in texture pixels.</summary>
    public Vector2 Local;
    public Vector2 Size;
    public Vector2 Origin;
    /// <summary>Target pixel (centres at .5).</summary>
    public Vector2 Screen;
    /// <summary>Premultiplied tint (0..1).</summary>
    public Vector4 Color;
    /// <summary>Premultiplied sprite texel under the pixel (0..1).</summary>
    public Vector4 Texel;
    public float Time;
}

/// <summary>The CPU evaluator's per-node view, reused for every node and pixel (no allocation per pixel).</summary>
public sealed class EvalFrame
{
    internal Vector4[] Values = [];
    internal int[] InSlot = [];
    internal PortType[] InFrom = [];
    internal PortType[] InTo = [];
    internal Vector4[] InConst = [];
    internal int OutBase;
    internal PortType[] OutTypes = [];
    internal ShaderGraphEvaluator Owner = null!;

    /// <summary>Resolved type of the node's dynamic ports.</summary>
    public PortType T { get; internal set; }

    /// <summary>Data from <see cref="NodeDefinition.Prepare"/>.</summary>
    public object? Data { get; internal set; }

    /// <summary>Parsed numeric properties, in definition order (colors and vectors use several components).</summary>
    public Vector4[] Props { get; internal set; } = [];

    /// <summary>The current pixel.</summary>
    public ref PixelInput Pixel => ref Owner.Pixel;

    /// <summary>Input <paramref name="i"/>, converted to its port type, unused components zero.</summary>
    public Vector4 In(int i)
    {
        int s = InSlot[i];
        var v = s >= 0 ? Values[s] : InConst[i];
        return PortTypes.Convert(v, InFrom[i], InTo[i]);
    }

    /// <summary>Input <paramref name="i"/> as a scalar.</summary>
    public float InF(int i) => In(i).X;

    /// <summary>Writes output <paramref name="i"/> (components past its width are zeroed).</summary>
    public void Out(int i, Vector4 v) => Values[OutBase + i] = PortTypes.Mask(v, Math.Max(1, PortTypes.Width(OutTypes[i])));

    public void Out(int i, float v) => Values[OutBase + i] = new Vector4(v, 0, 0, 0);

    /// <summary>Samples the sprite's own region (nearest, wrapping), premultiplied: <c>sample_base</c>.</summary>
    public Vector4 SampleBase(Vector2 uv) => Owner.SampleBase(uv);

    /// <summary>Samples an extra texture (bilinear, repeat), premultiplied: <c>textureSampleLevel</c>.</summary>
    public Vector4 SampleTexture(int slot, Vector2 uv) => Owner.SampleTexture(slot, uv);

    /// <summary>Value of a material parameter (override or default).</summary>
    public Vector4 Parameter(string name, Vector4 fallback) => Owner.ParameterValue(name, fallback);

    /// <summary>Target size in pixels (for normalised screen position).</summary>
    public Vector2 TargetSize => Owner.TargetSize;
}

/// <summary>Invariant parsing of property strings.</summary>
public static class Values
{
    public static float ParseFloat(string s) =>
        float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) && float.IsFinite(f) ? f : 0f;

    /// <summary>Parses "x, y[, z[, w]]" (missing components 0).</summary>
    public static Vector4 ParseVector(string s)
    {
        var parts = s.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);
        var v = Vector4.Zero;
        for (int i = 0; i < Math.Min(4, parts.Length); i++) v[i] = ParseFloat(parts[i]);
        return v;
    }

    /// <summary>Parses "#RRGGBB" or "#RRGGBBAA" into straight 0..1 RGBA (alpha 1 when omitted).</summary>
    public static Vector4 ParseColor(string s)
    {
        s = s.Trim().TrimStart('#');
        if (s.Length is not (6 or 8) || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v))
            return ParseVector(s) is var p && p != Vector4.Zero ? p : new Vector4(1);
        if (s.Length == 6) v = v << 8 | 0xFF;
        return new Vector4((v >> 24) & 0xFF, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF) / 255f;
    }

    public static string FormatColor(Vector4 c)
    {
        static int B(float f) => (int)MathF.Round(Math.Clamp(f, 0, 1) * 255);
        return $"#{B(c.X):X2}{B(c.Y):X2}{B(c.Z):X2}{B(c.W):X2}";
    }

    public static string FormatVector(Vector4 v, int n)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(v[i].ToString("0.###", CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>Parses a gradient "t:#RRGGBB, t:#RRGGBB, ..." (sorted by t; at least one stop).</summary>
    public static (float T, Vector4 Color)[] ParseGradient(string s)
    {
        var stops = new List<(float, Vector4)>();
        foreach (var part in s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int c = part.IndexOf(':');
            if (c <= 0) continue;
            stops.Add((ParseFloat(part[..c]), ParseColor(part[(c + 1)..])));
        }
        if (stops.Count == 0) stops.Add((0, new Vector4(0, 0, 0, 1)));
        stops.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return stops.ToArray();
    }

    /// <summary>Parses a property according to its kind into a vector (scalars in X).</summary>
    public static Vector4 ParseProperty(PropertyDef def, string raw) => def.Kind switch
    {
        PropertyKind.Float or PropertyKind.Int => new Vector4(ParseFloat(raw), 0, 0, 0),
        PropertyKind.Bool => new Vector4(raw is "true" or "True" or "1" ? 1 : 0, 0, 0, 0),
        PropertyKind.Color => ParseColor(raw),
        PropertyKind.Vector2 or PropertyKind.Vector3 => ParseVector(raw),
        PropertyKind.Enum => new Vector4(Math.Max(0, Array.IndexOf(def.Options ?? [], raw)), 0, 0, 0),
        _ => Vector4.Zero,
    };
}

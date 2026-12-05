using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.ShaderGraph;

/// <summary>
/// Interprets a shader graph per pixel on the CPU with the same math as the generated WGSL, so thumbnails, editor
/// previews and tests work without a GPU.
/// <code>
/// var eval = ShaderGraphEvaluator.Create(graph);
/// eval.BaseTexture = sprite;                       // what sample_base / input.texel read
/// var preview = new Texture2D(128, 128);
/// eval.Render(preview, preview.Bounds, time: 1.5f);
/// </code>
/// Allocation-free per pixel; not thread-safe (create one per thread).
/// </summary>
public sealed class ShaderGraphEvaluator
{
    private struct Instr
    {
        public NodeDefinition Def;
        public int[] InSlot;
        public PortType[] InFrom, InTo;
        public Vector4[] InConst;
        public int OutBase;
        public PortType[] OutTypes;
        public PortType T;
        public Vector4[] Props;
        public object? Data;
    }

    // Reserved value slots refreshed per pixel for default sources.
    private const int SlotUv = 0, SlotBase = 1, SlotAlpha = 2, Reserved = 3;

    private readonly Instr[] _program;
    private readonly Vector4[] _values;
    private readonly EvalFrame _frame = new();
    private readonly int _resultSlot;
    private readonly PortType _resultType;
    private readonly bool _isOutput;
    internal PixelInput Pixel;

    private ShaderGraphEvaluator(Instr[] program, int valueCount, int resultSlot, PortType resultType, bool isOutput, IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<GraphParameter> parameters)
    {
        _program = program;
        _values = new Vector4[valueCount];
        _resultSlot = resultSlot;
        _resultType = resultType;
        _isOutput = isOutput;
        Diagnostics = diagnostics;
        GraphParameters = parameters;
        _frame.Owner = this;
        _frame.Values = _values;
    }

    /// <summary>Validation messages; when it has errors, <see cref="IsValid"/> is false and every pixel evaluates to magenta.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public bool IsValid => !Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    /// <summary>Parameters declared by the graph (defaults live here; override with <see cref="Parameters"/>).</summary>
    public IReadOnlyList<GraphParameter> GraphParameters { get; }

    /// <summary>Parameter overrides by name (straight colors as 0..1).</summary>
    public Dictionary<string, Vector4> Parameters { get; } = new(StringComparer.Ordinal);

    /// <summary>The sprite texture (premultiplied) read by <c>input.texel</c> and <c>sample_base</c>.</summary>
    public Texture2D? BaseTexture { get; set; }

    /// <summary>The sprite's region in <see cref="BaseTexture"/>; null = the whole texture.</summary>
    public RectI? BaseRegion { get; set; }

    /// <summary>Extra textures bound to <c>material_tex0..3</c>.</summary>
    public Texture2D?[] Textures { get; } = new Texture2D?[4];

    /// <summary>Target size for the normalised screen position (defaults to the render target's size).</summary>
    public Vector2 TargetSize { get; set; }

    /// <summary>Builds an evaluator for the graph output, or for <paramref name="previewNode"/>'s first output.</summary>
    public static ShaderGraphEvaluator Create(ShaderGraph graph, int? previewNode = null)
    {
        var a = GraphAnalysis.Run(graph, previewNode);
        if (a.HasErrors || a.Root == null)
            return new ShaderGraphEvaluator([], Reserved, -1, PortType.Vec4, true, a.Diagnostics, a.Parameters);

        var outBase = new Dictionary<int, int>();
        int slots = Reserved;
        foreach (var n in a.Order) { outBase[n.Id] = slots; slots += a.Info[n.Id].Def.Outputs.Count; }
        var program = new Instr[a.Order.Count];
        for (int k = 0; k < a.Order.Count; k++)
        {
            var info = a.Info[a.Order[k].Id];
            var def = info.Def;
            int ni = def.Inputs.Count;
            var ins = new Instr
            {
                Def = def, InSlot = new int[ni], InFrom = new PortType[ni], InTo = new PortType[ni], InConst = new Vector4[ni],
                OutBase = outBase[info.Node.Id], OutTypes = info.OutTypes, T = info.T,
                Props = def.Properties.Select(p => Values.ParseProperty(p, info.Node.GetProperty(p.Name))).ToArray(),
                Data = def.Prepare?.Invoke(info.Node),
            };
            for (int i = 0; i < ni; i++)
            {
                var ii = info.Inputs[i];
                ins.InFrom[i] = ii.FromType; ins.InTo[i] = ii.ToType; ins.InConst[i] = ii.Const;
                ins.InSlot[i] = ii.From != null ? outBase[ii.From.Id] + ii.FromPort : ii.Source switch
                {
                    DefaultSource.Uv => SlotUv,
                    DefaultSource.BaseRgb or DefaultSource.BaseRgba => SlotBase,
                    DefaultSource.BaseAlpha => SlotAlpha,
                    _ => -1,
                };
                // The base slot holds straight RGBA; reading it as RGBA lets the conversion drop alpha for RGB.
                if (ii.From == null && ii.Source == DefaultSource.BaseRgb) ins.InFrom[i] = PortType.Vec4;
            }
            program[k] = ins;
        }
        var root = a.Info[a.Root.Id];
        return new ShaderGraphEvaluator(program, slots, outBase[root.Node.Id], root.OutTypes.Length > 0 ? root.OutTypes[0] : PortType.Vec4,
            root.Node.Kind == "output", a.Diagnostics, a.Parameters);
    }

    /// <summary>Evaluates one pixel; returns the premultiplied color (may exceed 1 with emission).</summary>
    public Vector4 Evaluate(in PixelInput pixel)
    {
        if (_resultSlot < 0) return new Vector4(1, 0, 1, 1);
        Pixel = pixel;
        _values[SlotUv] = new Vector4(pixel.Uv, 0, 0);
        var b = ShaderMath.Unpremul(pixel.Texel * pixel.Color);
        _values[SlotBase] = b;
        _values[SlotAlpha] = new Vector4(b.W, 0, 0, 0);
        var f = _frame;
        for (int k = 0; k < _program.Length; k++)
        {
            ref var ins = ref _program[k];
            f.InSlot = ins.InSlot; f.InFrom = ins.InFrom; f.InTo = ins.InTo; f.InConst = ins.InConst;
            f.OutBase = ins.OutBase; f.OutTypes = ins.OutTypes; f.T = ins.T; f.Props = ins.Props; f.Data = ins.Data;
            ins.Def.Eval(f);
        }
        var v = _values[_resultSlot];
        if (_isOutput) return v;
        return _resultType switch
        {
            PortType.Float or PortType.Bool => new Vector4(v.X, v.X, v.X, 1),
            PortType.Vec2 => new Vector4(v.X, v.Y, 0, 1),
            PortType.Vec3 => new Vector4(v.X, v.Y, v.Z, 1),
            PortType.Vec4 => new Vector4(v.X * v.W, v.Y * v.W, v.Z * v.W, v.W),
            _ => new Vector4(1, 0, 1, 1),
        };
    }

    /// <summary>
    /// Shades <paramref name="dest"/> of <paramref name="target"/> as a sprite showing <see cref="BaseRegion"/> stretched over
    /// it (1:1 when the sizes match, exactly like the GPU), blended premultiplied-over the existing pixels.
    /// </summary>
    public void Render(Texture2D target, RectI dest, float time, Color? tint = null)
    {
        var region = BaseRegion ?? (BaseTexture != null ? BaseTexture.Bounds : new RectI(0, 0, dest.Width, dest.Height));
        var size = new Vector2(Math.Max(1, region.Width), Math.Max(1, region.Height));
        var c = tint ?? Color.White;
        var color = new Vector4(c.R, c.G, c.B, c.A) / 255f;
        color = new Vector4(color.X * color.W, color.Y * color.W, color.Z * color.W, color.W);
        if (TargetSize == default) TargetSize = new Vector2(target.Width, target.Height);
        var px = new PixelInput { Size = size, Origin = new Vector2(region.X, region.Y), Color = color, Time = time };
        for (int y = Math.Max(0, dest.Y); y < Math.Min(target.Height, dest.Y + dest.Height); y++)
        for (int x = Math.Max(0, dest.X); x < Math.Min(target.Width, dest.X + dest.Width); x++)
        {
            px.Local = new Vector2((x - dest.X + 0.5f) / dest.Width * size.X, (y - dest.Y + 0.5f) / dest.Height * size.Y);
            px.Uv = px.Local / size;
            px.Screen = new Vector2(x + 0.5f, y + 0.5f);
            px.Texel = BaseTexture != null ? LoadTexel(px.Local) : Vector4.One;
            var v = Evaluate(px);
            uint dst = target.Pixels[y * target.Width + x];
            target.Pixels[y * target.Width + x] = BlendOver(v, dst);
        }
        target.MarkDirty();
    }

    /// <summary>Premultiplied src-over in 0..1, rounded like an Rgba8Unorm render target.</summary>
    public static uint BlendOver(Vector4 src, uint dst)
    {
        float a = Clamp01(src.W);
        float inv = 1 - a;
        static float Ch(uint p, int s) => ((p >> s) & 0xFF) / 255f;
        float r = Clamp01(src.X) + Ch(dst, 0) * inv, g = Clamp01(src.Y) + Ch(dst, 8) * inv, b = Clamp01(src.Z) + Ch(dst, 16) * inv, al = a + Ch(dst, 24) * inv;
        return ToByte(r) | ToByte(g) << 8 | ToByte(b) << 16 | ToByte(al) << 24;
    }

    private static float Clamp01(float f) => float.IsNaN(f) ? 0 : Math.Clamp(f, 0, 1);
    private static uint ToByte(float f) => (uint)MathF.Round(Clamp01(f) * 255f);

    private static Vector4 Unpack(uint p) => new Vector4(p & 0xFF, (p >> 8) & 0xFF, (p >> 16) & 0xFF, p >> 24) / 255f;

    private Vector4 LoadTexel(Vector2 local)
    {
        var region = BaseRegion ?? BaseTexture!.Bounds;
        int tx = (int)Math.Clamp(MathF.Floor(local.X), 0, region.Width - 1) + region.X;
        int ty = (int)Math.Clamp(MathF.Floor(local.Y), 0, region.Height - 1) + region.Y;
        return Unpack(BaseTexture!.GetPixel(tx, ty));
    }

    internal Vector4 SampleBase(Vector2 uv)
    {
        if (BaseTexture == null) return Vector4.One;
        var p = new Vector2(ShaderMath.Fract(uv.X), ShaderMath.Fract(uv.Y)) * Pixel.Size;
        int tx = (int)Math.Clamp(MathF.Floor(p.X), 0, Pixel.Size.X - 1) + (int)Pixel.Origin.X;
        int ty = (int)Math.Clamp(MathF.Floor(p.Y), 0, Pixel.Size.Y - 1) + (int)Pixel.Origin.Y;
        return Unpack(BaseTexture.GetPixel(tx, ty));
    }

    internal Vector4 SampleTexture(int slot, Vector2 uv)
    {
        var t = (uint)slot < 4 ? Textures[slot] : null;
        if (t == null) return Vector4.One; // the GPU binds a 1x1 white texture to empty slots
        float fx = uv.X * t.Width - 0.5f, fy = uv.Y * t.Height - 0.5f;
        int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
        float tx = fx - x0, ty = fy - y0;
        Vector4 At(int x, int y) => Unpack(t.GetPixel(((x % t.Width) + t.Width) % t.Width, ((y % t.Height) + t.Height) % t.Height));
        var top = At(x0, y0) * (1 - tx) + At(x0 + 1, y0) * tx;
        var bottom = At(x0, y0 + 1) * (1 - tx) + At(x0 + 1, y0 + 1) * tx;
        return top * (1 - ty) + bottom * ty;
    }

    internal Vector4 ParameterValue(string name, Vector4 fallback) => Parameters.TryGetValue(name, out var v) ? v : fallback;
}

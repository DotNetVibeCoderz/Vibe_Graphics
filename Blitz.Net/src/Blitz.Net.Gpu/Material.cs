using System.Numerics;
using System.Text;
using Blitz.Net.Gpu.Interop;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Gpu;

/// <summary>Type of a material uniform. Every uniform occupies one 16-byte slot.</summary>
public enum MaterialUniformType
{
    Float,
    Vec2,
    Vec3,
    Vec4,
}

/// <summary>A named uniform of a <see cref="MaterialDescriptor"/>, readable in WGSL as <c>params.&lt;Name&gt;</c>.</summary>
public readonly record struct MaterialUniform(string Name, MaterialUniformType Type);

/// <summary>
/// Describes a custom sprite material: a WGSL function
/// <code>
/// fn material(input: MaterialInput) -> vec4&lt;f32&gt;   // returns a PREMULTIPLIED color
/// </code>
/// plus uniforms and up to four extra textures. This is the contract a shader graph compiles to.
/// <para>
/// Available in WGSL: <c>input.uv</c> (0..1 over the sprite region), <c>input.local</c> / <c>input.size</c> /
/// <c>input.origin</c> (texture pixels), <c>input.screen</c> (target pixel), <c>input.color</c> (premultiplied tint),
/// <c>input.texel</c> (the sprite texel, premultiplied), <c>input.time</c> (seconds); <c>params.&lt;uniform&gt;</c>;
/// <c>material_tex0..3</c> with <c>material_sampler</c> (linear, repeat); <c>sample_base(input, uv)</c> (nearest,
/// wrapping, inside the sprite's region).
/// </para>
/// </summary>
public sealed record MaterialDescriptor(string Name, string Source)
{
    /// <summary>Uniforms in slot order (slot = index).</summary>
    public IReadOnlyList<MaterialUniform> Uniforms { get; init; } = [];

    /// <summary>
    /// The WGSL uniform block generated for <see cref="Uniforms"/> (each field 16-byte aligned, so slot <c>i</c>
    /// starts at byte <c>16 * i</c>). Exposed for tooling; the backend adds it automatically.
    /// </summary>
    public string GenerateUniformBlock()
    {
        var sb = new StringBuilder("struct MaterialParams {\n");
        if (Uniforms.Count == 0) sb.Append("    @align(16) _unused: vec4<f32>,\n");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in Uniforms)
        {
            if (!IsIdentifier(u.Name)) throw new ArgumentException($"Material '{Name}': uniform name '{u.Name}' is not a valid WGSL identifier.");
            if (!seen.Add(u.Name)) throw new ArgumentException($"Material '{Name}': uniform '{u.Name}' is declared twice.");
            string t = u.Type switch
            {
                MaterialUniformType.Float => "f32",
                MaterialUniformType.Vec2 => "vec2<f32>",
                MaterialUniformType.Vec3 => "vec3<f32>",
                _ => "vec4<f32>",
            };
            sb.Append("    @align(16) ").Append(u.Name).Append(": ").Append(t).Append(",\n");
        }
        sb.Append("};\n@group(2) @binding(0) var<uniform> params: MaterialParams;\n");
        return sb.ToString();
    }

    private static bool IsIdentifier(string s)
    {
        if (string.IsNullOrEmpty(s) || !(char.IsAsciiLetter(s[0]) || s[0] == '_') || s.StartsWith("__", StringComparison.Ordinal)) return false;
        foreach (char c in s) if (!(char.IsAsciiLetterOrDigit(c) || c == '_')) return false;
        return true;
    }

    /// <summary>
    /// Validates the material with naga (no GPU needed, only the native library). Returns null when it is valid,
    /// otherwise a message naming the material and the line in <see cref="Source"/>.
    /// </summary>
    public unsafe string? Validate()
    {
        if (!GpuRuntime.IsAvailable) return $"cannot validate: {GpuRuntime.UnavailableReason}";
        string block;
        try { block = GenerateUniformBlock(); }
        catch (ArgumentException e) { return e.Message; }
        byte[] n = Encoding.UTF8.GetBytes(Name), p = Encoding.UTF8.GetBytes(block), s = Encoding.UTF8.GetBytes(Source);
        fixed (byte* np = n) fixed (byte* pp = p) fixed (byte* sp = s)
            return GpuNative.bg_material_validate(np, (uint)n.Length, pp, (uint)p.Length, sp, (uint)s.Length) == 0 ? null : GpuNative.LastError();
    }
}

/// <summary>Thrown when a material's WGSL does not compile; the message points at the offending line.</summary>
public sealed class MaterialCompileException(string message) : Exception(message);

/// <summary>
/// A compiled custom material living on a <see cref="GpuRenderBackend"/>. Draw with it through
/// <see cref="GpuBatchExtensions.Draw(SpriteBatch, TextureRegion, Vector2, Color, Material)"/>; the CPU rasterizer
/// draws those sprites plainly.
/// </summary>
public sealed class Material : IDisposable
{
    private readonly GpuRenderBackend _backend;
    private readonly Dictionary<string, int> _slots = new(StringComparer.Ordinal);
    private readonly float[] _values;
    private readonly Texture2D?[] _textures = new Texture2D?[4];
    private readonly uint[] _boundIds = new uint[4];
    internal bool ParamsDirty = true;

    internal Material(GpuRenderBackend backend, MaterialDescriptor descriptor, ushort id)
    {
        _backend = backend; Descriptor = descriptor; Id = id;
        for (int i = 0; i < descriptor.Uniforms.Count; i++) _slots[descriptor.Uniforms[i].Name] = i;
        _values = new float[Math.Max(1, descriptor.Uniforms.Count) * 4];
    }

    public MaterialDescriptor Descriptor { get; }
    public string Name => Descriptor.Name;

    /// <summary>The id recorded into <see cref="DrawCommand.MaterialId"/>.</summary>
    public ushort Id { get; }

    public bool IsDisposed { get; private set; }

    private int Slot(string name) =>
        _slots.TryGetValue(name, out int s) ? s * 4 : throw new ArgumentException($"Material '{Name}' has no uniform '{name}'.");

    public void SetFloat(string name, float value) { int o = Slot(name); _values[o] = value; ParamsDirty = true; }
    public void SetVector2(string name, Vector2 value) { int o = Slot(name); _values[o] = value.X; _values[o + 1] = value.Y; ParamsDirty = true; }
    public void SetVector3(string name, Vector3 value) { int o = Slot(name); _values[o] = value.X; _values[o + 1] = value.Y; _values[o + 2] = value.Z; ParamsDirty = true; }
    public void SetVector4(string name, Vector4 value) { int o = Slot(name); value.CopyTo(_values.AsSpan(o)); ParamsDirty = true; }
    /// <summary>Sets a vec4 (or vec3) uniform from a color as straight 0..1 RGBA.</summary>
    public void SetColor(string name, Color value) => SetVector4(name, new Vector4(value.R, value.G, value.B, value.A) / 255f);

    /// <summary>Binds an extra texture to <c>material_tex0..3</c>.</summary>
    public void SetTexture(int slot, Texture2D? texture)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, 3);
        _textures[slot] = texture;
    }

    /// <summary>Uploads changed uniforms and textures before a render.</summary>
    internal unsafe bool Sync(nint gpu)
    {
        if (ParamsDirty)
        {
            fixed (float* p = _values)
                if (GpuNative.bg_material_set_params(gpu, Id, p, (uint)_values.Length) != 0) return false;
            ParamsDirty = false;
        }
        for (int i = 0; i < 4; i++)
        {
            uint tid = 0;
            if (_textures[i] is { } t && !_backend.EnsureTexture(t, out tid)) return false;
            if (tid != _boundIds[i])
            {
                if (GpuNative.bg_material_set_texture(gpu, Id, (uint)i, tid) != 0) return false;
                _boundIds[i] = tid;
            }
        }
        return true;
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        _backend.ReleaseMaterial(this);
    }
}

public sealed unsafe partial class GpuRenderBackend
{
    private readonly Dictionary<ushort, Material> _materials = [];

    /// <summary>
    /// Compiles <paramref name="descriptor"/> into a material. Throws <see cref="MaterialCompileException"/> with a
    /// readable message (material name, line in your source, naga's diagnostic) when the WGSL is invalid.
    /// </summary>
    public Material CreateMaterial(MaterialDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ObjectDisposedException.ThrowIf(_gpu == 0, this);
        string block;
        try { block = descriptor.GenerateUniformBlock(); }
        catch (ArgumentException e) { throw new MaterialCompileException(e.Message); }
        byte[] n = System.Text.Encoding.UTF8.GetBytes(descriptor.Name), p = System.Text.Encoding.UTF8.GetBytes(block),
            s = System.Text.Encoding.UTF8.GetBytes(descriptor.Source);
        uint id = 0;
        int rc;
        fixed (byte* np = n) fixed (byte* pp = p) fixed (byte* sp = s)
            rc = GpuNative.bg_material_create(_gpu, np, (uint)n.Length, pp, (uint)p.Length, sp, (uint)s.Length,
                (uint)Math.Max(1, descriptor.Uniforms.Count), &id);
        if (rc != 0) throw new MaterialCompileException(GpuNative.LastError());
        if (id > ushort.MaxValue) throw new MaterialCompileException("too many materials");
        var m = new Material(this, descriptor, (ushort)id);
        _materials[m.Id] = m;
        return m;
    }

    internal void ReleaseMaterial(Material m)
    {
        if (_materials.Remove(m.Id) && _gpu != 0) GpuNative.bg_material_release(_gpu, m.Id);
    }

    private bool SyncMaterials()
    {
        foreach (var m in _materials.Values)
            if (!m.Sync(_gpu)) return Fail($"material '{m.Name}'");
        return true;
    }
}

/// <summary>Draws sprites with a GPU <see cref="Material"/> without changing <see cref="SpriteBatch"/>'s API.</summary>
public static class GpuBatchExtensions
{
    /// <summary>Draws <paramref name="region"/> at <paramref name="position"/> shaded by <paramref name="material"/>.</summary>
    public static void Draw(this SpriteBatch batch, TextureRegion region, Vector2 position, Color color, Material material) =>
        Draw(batch, region, position, color, 0f, Vector2.Zero, Vector2.One, material);

    /// <summary>Full-transform overload; see <see cref="SpriteBatch.Draw(TextureRegion, Vector2, Color, float, Vector2, Vector2, SpriteEffects, float)"/>.</summary>
    public static void Draw(this SpriteBatch batch, TextureRegion region, Vector2 position, Color color, float rotation, Vector2 origin,
        Vector2 scale, Material material, SpriteEffects effects = SpriteEffects.None, float depth = 0f)
    {
        ushort prev = batch.MaterialId;
        batch.MaterialId = material.IsDisposed ? (ushort)0 : material.Id;
        batch.Draw(region, position, color, rotation, origin, scale, effects, depth);
        batch.MaterialId = prev;
    }

    /// <summary>Stretches <paramref name="region"/> over <paramref name="destination"/> shaded by <paramref name="material"/>.</summary>
    public static void Draw(this SpriteBatch batch, TextureRegion region, Rect destination, Color color, Material material, float depth = 0f)
    {
        ushort prev = batch.MaterialId;
        batch.MaterialId = material.IsDisposed ? (ushort)0 : material.Id;
        batch.Draw(region, destination, color, depth);
        batch.MaterialId = prev;
    }
}

using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics;

/// <summary>The shape of a recorded <see cref="DrawCommand"/>.</summary>
public enum DrawKind : byte
{
    /// <summary>A textured quad: <see cref="DrawCommand.Texture"/>, <see cref="DrawCommand.Source"/>, <see cref="DrawCommand.Transform"/>.</summary>
    Sprite,
    /// <summary>A filled convex polygon of <see cref="DrawCommand.PointCount"/> (3 or 4) points <c>P0..P3</c>, already in target space.</summary>
    Convex,
    /// <summary>An anti-aliased disc or ring: centre <c>P0</c>, <see cref="DrawCommand.Radius"/>, <see cref="DrawCommand.InnerRadius"/> (0 = filled).</summary>
    Circle,
}

/// <summary>
/// One draw recorded by <see cref="SpriteBatch"/>. Geometry is already transformed into target pixel space
/// (the batch transform is applied when recording), so a backend only has to rasterize it.
/// </summary>
public struct DrawCommand
{
    public DrawKind Kind;
    public BlendMode Blend;
    /// <summary>Source texture for sprites (null for shapes). Use <see cref="Texture2D.Version"/> to cache uploads.</summary>
    public Texture2D? Texture;
    /// <summary>Source rectangle in texture pixels.</summary>
    public RectI Source;
    /// <summary>Maps source-local pixel coordinates (0..Source.Width, 0..Source.Height) to target pixels.</summary>
    public Matrix3x2 Transform;
    /// <summary>Premultiplied RGBA tint, packed like <see cref="Color"/>.</summary>
    public uint Color;
    /// <summary>Sort key (only meaningful for sorted batches; commands arrive already sorted).</summary>
    public float Depth;
    /// <summary>Submission index within the batch.</summary>
    public int Order;
    public Vector2 P0, P1, P2, P3;
    public byte PointCount;
    /// <summary>
    /// Custom material for GPU backends (0 = none), copied from <see cref="SpriteBatch.MaterialId"/>. The CPU
    /// rasterizer ignores it and draws the command plainly.
    /// </summary>
    public ushort MaterialId;
    public float Radius, InnerRadius;
    /// <summary>Vertical extent in target pixels, used for band culling.</summary>
    public int MinY, MaxY;
}

/// <summary>
/// A renderer that can draw a <see cref="SpriteBatch"/>'s commands instead of the CPU rasterizer.
/// Assign it to <see cref="SpriteBatch.Backend"/>.
/// </summary>
public interface IRenderBackend
{
    /// <summary>Short name for HUDs and logs (e.g. "CPU", "wgpu (Vulkan)").</summary>
    string Name { get; }

    /// <summary>
    /// Draws <paramref name="commands"/> (in order) into <paramref name="target"/>, clipped to
    /// <paramref name="scissor"/>, blending over its current contents. Return false to let the CPU rasterizer
    /// draw this batch instead (unsupported target, device lost, ...).
    /// </summary>
    bool Render(Texture2D target, RectI scissor, ReadOnlySpan<DrawCommand> commands);
}

/// <summary>Observes batches for diagnostics; see <see cref="SpriteBatch.Observer"/>.</summary>
public interface IBatchObserver
{
    void OnBatch(Texture2D target, RectI scissor, ReadOnlySpan<DrawCommand> commands);
}

using System.Runtime.CompilerServices;

namespace Blitz.Net.Graphics;

/// <summary>How a source pixel combines with the destination.</summary>
public enum BlendMode : byte
{
    /// <summary>Premultiplied alpha "over": <c>dst = src + dst * (1 - srcA)</c>.</summary>
    Alpha,
    /// <summary>Saturating add; glows, fire, sparks, lights.</summary>
    Additive,
    /// <summary><c>dst = dst * src</c>; transparent source leaves the destination untouched. Used for light maps.</summary>
    Multiply,
    /// <summary>Writes the source as fully opaque, ignoring alpha. The fastest path.</summary>
    Opaque,
}

/// <summary>
/// Per-pixel blend operation, specialised by the JIT through generic struct dispatch so the inner loops of
/// the rasterizer contain no branches on the blend mode.
/// </summary>
internal interface IBlender
{
    static abstract uint Blend(uint dst, uint src);
}

internal static class Px
{
    /// <summary>Exact rounding of <c>a * b / 255</c> for bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Mul8(uint a, uint b) { uint t = a * b + 128; return (t + (t >> 8)) >> 8; }

    /// <summary>Multiplies every channel of a premultiplied pixel by the matching channel of a premultiplied tint.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Modulate(uint p, uint tint)
    {
        if (tint == 0xFFFFFFFFu) return p;
        return Mul8(p & 0xFF, tint & 0xFF)
             | Mul8((p >> 8) & 0xFF, (tint >> 8) & 0xFF) << 8
             | Mul8((p >> 16) & 0xFF, (tint >> 16) & 0xFF) << 16
             | Mul8(p >> 24, tint >> 24) << 24;
    }

    /// <summary>Scales all four channels of a premultiplied pixel by <paramref name="s"/> (0..255).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Scale(uint p, uint s)
    {
        uint rb = (p & 0x00FF00FFu) * s + 0x00800080u;
        rb = ((rb + ((rb >> 8) & 0x00FF00FFu)) >> 8) & 0x00FF00FFu;
        uint ag = ((p >> 8) & 0x00FF00FFu) * s + 0x00800080u;
        ag = (ag + ((ag >> 8) & 0x00FF00FFu)) & 0xFF00FF00u;
        return rb | ag;
    }
}

internal struct AlphaBlender : IBlender
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Blend(uint dst, uint src)
    {
        uint sa = src >> 24;
        if (sa == 255) return src;
        if (sa == 0) return dst;
        return src + Px.Scale(dst, 255 - sa);
    }
}

internal struct AdditiveBlender : IBlender
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Blend(uint dst, uint src)
    {
        if ((src & 0x00FFFFFFu) == 0) return dst;
        uint r = Math.Min(255u, (dst & 0xFF) + (src & 0xFF));
        uint g = Math.Min(255u, ((dst >> 8) & 0xFF) + ((src >> 8) & 0xFF));
        uint b = Math.Min(255u, ((dst >> 16) & 0xFF) + ((src >> 16) & 0xFF));
        uint a = Math.Min(255u, (dst >> 24) + (src >> 24));
        return r | g << 8 | b << 16 | a << 24;
    }
}

internal struct MultiplyBlender : IBlender
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Blend(uint dst, uint src)
    {
        uint inv = 255 - (src >> 24);
        return Px.Mul8(dst & 0xFF, (src & 0xFF) + inv)
             | Px.Mul8((dst >> 8) & 0xFF, ((src >> 8) & 0xFF) + inv) << 8
             | Px.Mul8((dst >> 16) & 0xFF, ((src >> 16) & 0xFF) + inv) << 16
             | (dst & 0xFF000000u);
    }
}

internal struct OpaqueBlender : IBlender
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Blend(uint dst, uint src) => src | 0xFF000000u;
}

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics;

/// <summary>
/// The software rasterizer. Every method draws into a <see cref="Texture2D"/> restricted to a clip
/// rectangle, which is what lets <see cref="SpriteBatch"/> split the framebuffer into horizontal bands and
/// rasterize them on separate threads with identical, deterministic results.
/// Sampling is nearest-neighbour (pixel-art friendly); all colors are premultiplied.
/// </summary>
public static class Rasterizer
{
    /// <summary>Draws the texture region mapped to the screen by <paramref name="localToScreen"/>,
    /// whose local space is the region's pixel space (0..w, 0..h).</summary>
    public static void DrawSprite(Texture2D dst, RectI clip, Texture2D tex, RectI src, in Matrix3x2 localToScreen,
        uint tint, BlendMode blend)
    {
        switch (blend)
        {
            case BlendMode.Alpha: DrawSprite<AlphaBlender>(dst, clip, tex, src, localToScreen, tint); break;
            case BlendMode.Additive: DrawSprite<AdditiveBlender>(dst, clip, tex, src, localToScreen, tint); break;
            case BlendMode.Multiply: DrawSprite<MultiplyBlender>(dst, clip, tex, src, localToScreen, tint); break;
            default: DrawSprite<OpaqueBlender>(dst, clip, tex, src, localToScreen, tint); break;
        }
    }

    private static void DrawSprite<TB>(Texture2D dst, RectI clip, Texture2D tex, RectI src, in Matrix3x2 m, uint tint)
        where TB : struct, IBlender
    {
        if (src.IsEmpty || tint == 0) return;
        clip = RectI.Intersect(clip, dst.Bounds);
        if (clip.IsEmpty) return;

        // Pure translation: the commonest case (tiles, unscaled sprites, text) gets a row-copy loop.
        if (m.M11 == 1f && m.M22 == 1f && m.M12 == 0f && m.M21 == 0f)
        {
            int ox = (int)MathF.Floor(m.M31 + 0.5f), oy = (int)MathF.Floor(m.M32 + 0.5f);
            var r = RectI.Intersect(new RectI(ox, oy, src.Width, src.Height), clip);
            if (r.IsEmpty) return;
            uint[] sp = tex.Pixels, dp = dst.Pixels;
            for (int y = r.Y; y < r.Bottom; y++)
            {
                int si = (src.Y + y - oy) * tex.Width + src.X + (r.X - ox);
                int di = y * dst.Width + r.X;
                ref uint s = ref MemoryMarshal.GetArrayDataReference(sp);
                ref uint d = ref MemoryMarshal.GetArrayDataReference(dp);
                for (int x = 0; x < r.Width; x++)
                {
                    ref uint dpx = ref Unsafe.Add(ref d, di + x);
                    dpx = TB.Blend(dpx, Px.Modulate(Unsafe.Add(ref s, si + x), tint));
                }
            }
            return;
        }

        // General affine path: walk each scanline in texture space with incremental (u, v).
        Vector2 c0 = Vector2.Transform(Vector2.Zero, m);
        Vector2 c1 = Vector2.Transform(new Vector2(src.Width, 0), m);
        Vector2 c2 = Vector2.Transform(new Vector2(0, src.Height), m);
        Vector2 c3 = Vector2.Transform(new Vector2(src.Width, src.Height), m);
        float minX = MathF.Min(MathF.Min(c0.X, c1.X), MathF.Min(c2.X, c3.X));
        float maxX = MathF.Max(MathF.Max(c0.X, c1.X), MathF.Max(c2.X, c3.X));
        float minY = MathF.Min(MathF.Min(c0.Y, c1.Y), MathF.Min(c2.Y, c3.Y));
        float maxY = MathF.Max(MathF.Max(c0.Y, c1.Y), MathF.Max(c2.Y, c3.Y));
        int x0 = Math.Max(clip.X, (int)MathF.Floor(minX)), x1 = Math.Min(clip.Right, (int)MathF.Ceiling(maxX));
        int y0 = Math.Max(clip.Y, (int)MathF.Floor(minY)), y1 = Math.Min(clip.Bottom, (int)MathF.Ceiling(maxY));
        if (x0 >= x1 || y0 >= y1) return;
        if (!Matrix3x2.Invert(m, out var inv)) return;

        float w = src.Width, h = src.Height;
        float dudx = inv.M11, dvdx = inv.M12;
        int texW = tex.Width, maxU = src.Width - 1, maxV = src.Height - 1;
        uint[] tp = tex.Pixels, op = dst.Pixels;

        for (int y = y0; y < y1; y++)
        {
            float px = x0 + 0.5f, py = y + 0.5f;
            float u = px * inv.M11 + py * inv.M21 + inv.M31;
            float v = px * inv.M12 + py * inv.M22 + inv.M32;
            float tmin = 0, tmax = x1 - x0;
            if (!Clip1D(u, dudx, w, ref tmin, ref tmax) || !Clip1D(v, dvdx, h, ref tmin, ref tmax)) continue;
            int start = (int)MathF.Ceiling(tmin - 1e-4f), end = (int)MathF.Ceiling(tmax - 1e-4f);
            if (start >= end) continue;
            u += dudx * start; v += dvdx * start;
            int row = y * dst.Width + x0;
            for (int i = start; i < end; i++)
            {
                int iu = Math.Clamp((int)u, 0, maxU), iv = Math.Clamp((int)v, 0, maxV);
                uint texel = tp[(src.Y + iv) * texW + src.X + iu];
                ref uint d = ref op[row + i];
                d = TB.Blend(d, Px.Modulate(texel, tint));
                u += dudx; v += dvdx;
            }
        }
    }

    /// <summary>Narrows [tmin, tmax) to the parameter range where <c>0 &lt;= a + da*t &lt; len</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Clip1D(float a, float da, float len, ref float tmin, ref float tmax)
    {
        if (MathF.Abs(da) < 1e-12f) return a >= 0 && a < len;
        float t1 = -a / da, t2 = (len - a) / da;
        if (da < 0) (t1, t2) = (t2, t1);
        if (t1 > tmin) tmin = t1;
        if (t2 < tmax) tmax = t2;
        return tmin < tmax;
    }

    /// <summary>Fills an axis-aligned rectangle with a premultiplied color.</summary>
    public static void FillRect(Texture2D dst, RectI clip, Rect rect, uint color, BlendMode blend)
    {
        var r = RectI.Intersect(RectI.Intersect(clip, dst.Bounds), new RectI(
            (int)MathF.Floor(rect.X + 0.5f), (int)MathF.Floor(rect.Y + 0.5f),
            (int)MathF.Floor(rect.Right + 0.5f) - (int)MathF.Floor(rect.X + 0.5f),
            (int)MathF.Floor(rect.Bottom + 0.5f) - (int)MathF.Floor(rect.Y + 0.5f)));
        if (r.IsEmpty) return;
        if (blend == BlendMode.Opaque || blend == BlendMode.Alpha && (color >> 24) == 255)
        {
            uint c = color | 0xFF000000u;
            for (int y = r.Y; y < r.Bottom; y++) dst.Pixels.AsSpan(y * dst.Width + r.X, r.Width).Fill(c);
            return;
        }
        for (int y = r.Y; y < r.Bottom; y++) BlendSpan(dst.Pixels.AsSpan(y * dst.Width + r.X, r.Width), color, blend);
    }

    private static void BlendSpan(Span<uint> span, uint color, BlendMode blend)
    {
        switch (blend)
        {
            case BlendMode.Alpha: for (int i = 0; i < span.Length; i++) span[i] = AlphaBlender.Blend(span[i], color); break;
            case BlendMode.Additive: for (int i = 0; i < span.Length; i++) span[i] = AdditiveBlender.Blend(span[i], color); break;
            case BlendMode.Multiply: for (int i = 0; i < span.Length; i++) span[i] = MultiplyBlender.Blend(span[i], color); break;
            default: span.Fill(color | 0xFF000000u); break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint BlendOne(uint dst, uint src, BlendMode blend) => blend switch
    {
        BlendMode.Alpha => AlphaBlender.Blend(dst, src),
        BlendMode.Additive => AdditiveBlender.Blend(dst, src),
        BlendMode.Multiply => MultiplyBlender.Blend(dst, src),
        _ => src | 0xFF000000u,
    };

    /// <summary>Fills a convex polygon (3 or 4 points, any winding). Used for lines, triangles and rotated rectangles.</summary>
    public static void FillConvex(Texture2D dst, RectI clip, ReadOnlySpan<Vector2> pts, uint color, BlendMode blend)
    {
        clip = RectI.Intersect(clip, dst.Bounds);
        float minY = float.MaxValue, maxY = float.MinValue;
        foreach (var p in pts) { minY = MathF.Min(minY, p.Y); maxY = MathF.Max(maxY, p.Y); }
        int y0 = Math.Max(clip.Y, (int)MathF.Floor(minY)), y1 = Math.Min(clip.Bottom, (int)MathF.Ceiling(maxY));
        for (int y = y0; y < y1; y++)
        {
            float py = y + 0.5f, xl = float.MaxValue, xr = float.MinValue;
            for (int i = 0; i < pts.Length; i++)
            {
                Vector2 a = pts[i], b = pts[(i + 1) % pts.Length];
                if ((a.Y <= py && b.Y > py) || (b.Y <= py && a.Y > py))
                {
                    float x = a.X + (py - a.Y) / (b.Y - a.Y) * (b.X - a.X);
                    xl = MathF.Min(xl, x); xr = MathF.Max(xr, x);
                }
            }
            if (xl > xr) continue;
            int xs = Math.Max(clip.X, (int)MathF.Ceiling(xl - 0.5f)), xe = Math.Min(clip.Right, (int)MathF.Floor(xr - 0.5f) + 1);
            if (xs < xe) BlendSpan(dst.Pixels.AsSpan(y * dst.Width + xs, xe - xs), color, blend);
        }
    }

    /// <summary>Anti-aliased disc, or ring when <paramref name="innerRadius"/> &gt; 0.</summary>
    public static void FillCircle(Texture2D dst, RectI clip, Vector2 center, float radius, float innerRadius, uint color, BlendMode blend)
    {
        if (radius <= 0) return;
        clip = RectI.Intersect(clip, dst.Bounds);
        int y0 = Math.Max(clip.Y, (int)MathF.Floor(center.Y - radius - 1)), y1 = Math.Min(clip.Bottom, (int)MathF.Ceiling(center.Y + radius + 1));
        float rOut = radius + 0.5f;
        for (int y = y0; y < y1; y++)
        {
            float dy = y + 0.5f - center.Y;
            float span = rOut * rOut - dy * dy;
            if (span <= 0) continue;
            float half = MathF.Sqrt(span);
            int xs = Math.Max(clip.X, (int)MathF.Floor(center.X - half)), xe = Math.Min(clip.Right, (int)MathF.Ceiling(center.X + half));
            int row = y * dst.Width;
            for (int x = xs; x < xe; x++)
            {
                float dx = x + 0.5f - center.X;
                float d = MathF.Sqrt(dx * dx + dy * dy);
                float cov = Math.Clamp(radius - d + 0.5f, 0f, 1f);
                if (innerRadius > 0) cov = MathF.Min(cov, Math.Clamp(d - innerRadius + 0.5f, 0f, 1f));
                if (cov <= 0f) continue;
                uint c = cov >= 1f ? color : Px.Scale(color, (uint)(cov * 255f));
                ref uint p = ref dst.Pixels[row + x];
                p = BlendOne(p, c, blend);
            }
        }
    }
}

using System.Numerics;
using System.Runtime.CompilerServices;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Content;

/// <summary>
/// A tiny anti-aliased vector painter used by <see cref="ProceduralImageGenerator"/>. Shapes are signed distance
/// fields evaluated in a 64×64 "design" space and mapped to the canvas through <see cref="Transform"/>, so the
/// same figure renders at any size and can be squashed, bobbed or rotated per animation frame. Each shape gets a
/// top-left light ramp and a dark outline band, which is roughly what an illustration-style image model returns.
/// </summary>
internal sealed class Painter
{
    private readonly float[] _r, _g, _b, _a; // premultiplied
    private Matrix3x2 _m = Matrix3x2.Identity, _inv = Matrix3x2.Identity;
    private float _scale = 1f;

    public Painter(int width, int height)
    {
        Width = width; Height = height;
        int n = width * height;
        _r = new float[n]; _g = new float[n]; _b = new float[n]; _a = new float[n];
    }

    public int Width { get; }
    public int Height { get; }
    /// <summary>Outline thickness in design units (0 = none).</summary>
    public float Outline { get; set; } = 1.4f;
    /// <summary>Strength of the top-left light ramp.</summary>
    public float Shading { get; set; } = 0.28f;
    /// <summary>Clip rectangle in canvas pixels (sheet cells draw only inside their cell).</summary>
    public RectI Clip { get; set; }

    /// <summary>Design space → canvas pixels.</summary>
    public Matrix3x2 Transform
    {
        get => _m;
        set
        {
            _m = value;
            Matrix3x2.Invert(value, out _inv);
            _scale = MathF.Sqrt(MathF.Abs(value.GetDeterminant()));
        }
    }

    /// <summary>Maps a 64-unit design box to a canvas rectangle, with optional bob/squash/rotation around the feet.</summary>
    public void SetFrame(float x, float y, float size, float offsetX = 0, float offsetY = 0, float squashX = 1, float squashY = 1, float rotation = 0, Vector2? pivot = null)
    {
        float k = size / 64f;
        var p = pivot ?? new Vector2(32, 58);
        Transform = Matrix3x2.CreateTranslation(-p) * Matrix3x2.CreateScale(squashX, squashY) * Matrix3x2.CreateRotation(rotation)
                    * Matrix3x2.CreateTranslation(p + new Vector2(offsetX, offsetY)) * Matrix3x2.CreateScale(k) * Matrix3x2.CreateTranslation(x, y);
    }

    // ------------------------------------------------------------------ backdrops

    public void Fill(Color c)
    {
        float a = c.A / 255f;
        Array.Fill(_r, c.R / 255f * a); Array.Fill(_g, c.G / 255f * a); Array.Fill(_b, c.B / 255f * a); Array.Fill(_a, a);
    }

    /// <summary>A plain studio backdrop: vertical gradient plus faint noise, the usual "on a white background" result.</summary>
    public void Backdrop(Color top, Color bottom, int seed, float noise = 0.012f)
    {
        for (int y = 0; y < Height; y++)
        {
            float t = Height > 1 ? (float)y / (Height - 1) : 0;
            float r = Lerp(top.R, bottom.R, t) / 255f, g = Lerp(top.G, bottom.G, t) / 255f, b = Lerp(top.B, bottom.B, t) / 255f;
            for (int x = 0; x < Width; x++)
            {
                float n = (Noise.Hash(x, y, seed) - 0.5f) * 2 * noise;
                int i = y * Width + x;
                _r[i] = Math.Clamp(r + n, 0, 1); _g[i] = Math.Clamp(g + n, 0, 1); _b[i] = Math.Clamp(b + n, 0, 1); _a[i] = 1;
            }
        }
    }

    // ------------------------------------------------------------------ shapes (design units)

    public void Ellipse(Vector2 c, Vector2 r, Color color, bool outline = true, float shade = 1f) =>
        Shape(c - r, c + r, c, r, color, outline, shade, q =>
        {
            var p = (q - c) / r;
            return (p.Length() - 1f) * MathF.Min(r.X, r.Y);
        });

    public void Circle(Vector2 c, float r, Color color, bool outline = true, float shade = 1f) => Ellipse(c, new Vector2(r), color, outline, shade);

    public void RoundRect(Vector2 c, Vector2 half, float radius, Color color, bool outline = true, float shade = 1f) =>
        Shape(c - half, c + half, c, half, color, outline, shade, q =>
        {
            var d = Vector2.Abs(q - c) - half + new Vector2(radius);
            return Vector2.Max(d, Vector2.Zero).Length() + MathF.Min(MathF.Max(d.X, d.Y), 0) - radius;
        });

    public void Capsule(Vector2 a, Vector2 b, float r, Color color, bool outline = true, float shade = 1f)
    {
        var min = Vector2.Min(a, b) - new Vector2(r);
        var max = Vector2.Max(a, b) + new Vector2(r);
        Shape(min, max, (a + b) * 0.5f, (max - min) * 0.5f, color, outline, shade, q =>
        {
            var pa = q - a; var ba = b - a;
            float h = Math.Clamp(Vector2.Dot(pa, ba) / MathF.Max(1e-6f, Vector2.Dot(ba, ba)), 0, 1);
            return (pa - ba * h).Length() - r;
        });
    }

    /// <summary>Any simple polygon (convex or not), points in order.</summary>
    public void Polygon(ReadOnlySpan<Vector2> points, Color color, bool outline = true, float shade = 1f)
    {
        var pts = points.ToArray();
        var min = pts[0]; var max = pts[0];
        foreach (var p in pts) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
        Shape(min, max, (min + max) * 0.5f, (max - min) * 0.5f, color, outline, shade, q =>
        {
            float d = float.MaxValue; bool inside = false;
            for (int i = 0, j = pts.Length - 1; i < pts.Length; j = i++)
            {
                var a = pts[j]; var b = pts[i];
                var e = b - a; var w = q - a;
                float h = Math.Clamp(Vector2.Dot(w, e) / MathF.Max(1e-6f, Vector2.Dot(e, e)), 0, 1);
                d = MathF.Min(d, (w - e * h).LengthSquared());
                if ((a.Y > q.Y) != (b.Y > q.Y) && q.X < (b.X - a.X) * (q.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
            }
            float dist = MathF.Sqrt(d);
            return inside ? -dist : dist;
        });
    }

    private void Shape(Vector2 min, Vector2 max, Vector2 center, Vector2 extent, Color color, bool outline, float shade, Func<Vector2, float> sdf)
    {
        float pad = Outline + 2;
        min -= new Vector2(pad); max += new Vector2(pad);
        // Canvas bounds of the transformed design box.
        Span<Vector2> corners = [min, new(max.X, min.Y), max, new(min.X, max.Y)];
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (var c in corners)
        {
            var t = Vector2.Transform(c, _m);
            x0 = MathF.Min(x0, t.X); y0 = MathF.Min(y0, t.Y); x1 = MathF.Max(x1, t.X); y1 = MathF.Max(y1, t.Y);
        }
        var clip = Clip.IsEmpty ? new RectI(0, 0, Width, Height) : Clip;
        int ix0 = Math.Max(clip.X, (int)MathF.Floor(x0)), iy0 = Math.Max(clip.Y, (int)MathF.Floor(y0));
        int ix1 = Math.Min(clip.Right - 1, (int)MathF.Ceiling(x1)), iy1 = Math.Min(clip.Bottom - 1, (int)MathF.Ceiling(y1));

        float cr = color.R / 255f, cg = color.G / 255f, cb = color.B / 255f, ca = color.A / 255f;
        float or = cr * 0.28f + 0.03f, og = cg * 0.24f + 0.03f, ob = cb * 0.3f + 0.06f;
        float outlinePx = outline ? Outline * _scale : 0f;
        var ext = Vector2.Max(extent, new Vector2(1));

        for (int y = iy0; y <= iy1; y++)
        for (int x = ix0; x <= ix1; x++)
        {
            var q = Vector2.Transform(new Vector2(x + 0.5f, y + 0.5f), _inv);
            float d = sdf(q) * _scale;
            float cov = Math.Clamp(0.5f - d, 0, 1);
            if (cov <= 0) continue;
            // Light from the top-left: brighter towards (-1,-1) of the shape's extent.
            var n = (q - center) / ext;
            float light = 1f + Shading * shade * (-(n.X + n.Y) * 0.5f);
            float r = Math.Clamp(cr * light, 0, 1), g = Math.Clamp(cg * light, 0, 1), b = Math.Clamp(cb * light, 0, 1);
            if (outlinePx > 0)
            {
                float t = Math.Clamp(0.5f - (d + outlinePx), 0, 1); // 1 in the interior, 0 on the outline band
                r = or + (r - or) * t; g = og + (g - og) * t; b = ob + (b - ob) * t;
            }
            Over(y * Width + x, r, g, b, ca * cov);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Over(int i, float r, float g, float b, float a)
    {
        float k = 1 - a;
        _r[i] = r * a + _r[i] * k; _g[i] = g * a + _g[i] * k; _b[i] = b * a + _b[i] * k; _a[i] = a + _a[i] * k;
    }

    /// <summary>Writes one pixel directly (straight color), used by the tile renderers.</summary>
    public void Set(int x, int y, float r, float g, float b, float a = 1)
    {
        int i = y * Width + x;
        _r[i] = Math.Clamp(r, 0, 1) * a; _g[i] = Math.Clamp(g, 0, 1) * a; _b[i] = Math.Clamp(b, 0, 1) * a; _a[i] = a;
    }

    public Texture2D ToTexture()
    {
        var t = new Texture2D(Width, Height);
        for (int i = 0; i < t.Pixels.Length; i++)
        {
            uint r = (uint)(Math.Clamp(_r[i], 0, 1) * 255 + 0.5f), g = (uint)(Math.Clamp(_g[i], 0, 1) * 255 + 0.5f);
            uint b = (uint)(Math.Clamp(_b[i], 0, 1) * 255 + 0.5f), a = (uint)(Math.Clamp(_a[i], 0, 1) * 255 + 0.5f);
            t.Pixels[i] = Math.Min(r, a) | Math.Min(g, a) << 8 | Math.Min(b, a) << 16 | a << 24;
        }
        return t;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}

/// <summary>Deterministic hash and tileable value / cellular noise for the offline generator.</summary>
internal static class Noise
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Hash(int x, int y, int seed)
    {
        unchecked
        {
            uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)seed * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }

    private static int Wrap(int v, int period) => period <= 0 ? v : ((v % period) + period) % period;

    /// <summary>Smooth value noise; with <paramref name="period"/> &gt; 0 the lattice wraps, so the result tiles.</summary>
    public static float Value(float x, float y, int period, int seed)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy);
        float a = Hash(Wrap(xi, period), Wrap(yi, period), seed), b = Hash(Wrap(xi + 1, period), Wrap(yi, period), seed);
        float c = Hash(Wrap(xi, period), Wrap(yi + 1, period), seed), d = Hash(Wrap(xi + 1, period), Wrap(yi + 1, period), seed);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    /// <summary>Fractal value noise in [0,1]. <paramref name="cells"/> lattice cells span the image at octave 0.</summary>
    public static float Fbm(float u, float v, int cells, bool tileable, int seed, int octaves = 3)
    {
        float sum = 0, amp = 1, norm = 0; int c = cells;
        for (int o = 0; o < octaves; o++)
        {
            sum += Value(u * c, v * c, tileable ? c : 0, seed + o * 101) * amp;
            norm += amp; amp *= 0.5f; c *= 2;
        }
        return sum / norm;
    }

    /// <summary>Cellular (Worley) noise: distances to the nearest and second nearest feature point, plus the nearest cell id.</summary>
    public static (float F1, float F2, int Id) Cells(float u, float v, int cells, bool tileable, int seed)
    {
        float x = u * cells, y = v * cells;
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float f1 = 9, f2 = 9; int id = 0;
        for (int j = -1; j <= 1; j++)
        for (int i = -1; i <= 1; i++)
        {
            int cx = xi + i, cy = yi + j;
            int wx = tileable ? Wrap(cx, cells) : cx, wy = tileable ? Wrap(cy, cells) : cy;
            float px = cx + 0.15f + 0.7f * Hash(wx, wy, seed), py = cy + 0.15f + 0.7f * Hash(wx, wy, seed + 7);
            float d = MathF.Sqrt((px - x) * (px - x) + (py - y) * (py - y));
            if (d < f1) { f2 = f1; f1 = d; id = wx * 7349 + wy * 131; }
            else if (d < f2) f2 = d;
        }
        return (f1, f2, id);
    }
}

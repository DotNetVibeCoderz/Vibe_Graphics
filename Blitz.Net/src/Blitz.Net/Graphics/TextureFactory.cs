using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics;

/// <summary>
/// Procedural textures, so prototypes, samples and tests can run with no image files at all.
/// </summary>
public static class TextureFactory
{
    public static Texture2D Solid(int width, int height, Color color)
    {
        var t = new Texture2D(width, height);
        t.Pixels.AsSpan().Fill(color.Premultiplied());
        return t;
    }

    /// <summary>White disc with a smooth falloff to transparent; the standard particle and light sprite.</summary>
    public static Texture2D SoftCircle(int size, float hardness = 0f)
    {
        var t = new Texture2D(size, size);
        float r = size * 0.5f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = (x + 0.5f - r) / r, dy = (y + 0.5f - r) / r;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            float a = d >= 1f ? 0f : d <= hardness ? 1f : 1f - (d - hardness) / (1f - hardness);
            a = a * a * (3 - 2 * a);
            t.Pixels[y * size + x] = new Color(1f, 1f, 1f, a).Premultiplied();
        }
        return t;
    }

    /// <summary>Anti-aliased solid circle.</summary>
    public static Texture2D Circle(int size, Color color)
    {
        var t = new Texture2D(size, size);
        Rasterizer.FillCircle(t, t.Bounds, new System.Numerics.Vector2(size * 0.5f), size * 0.5f - 0.5f, 0, color.Premultiplied(), BlendMode.Alpha);
        return t;
    }

    public static Texture2D Checkerboard(int width, int height, int cell, Color a, Color b)
    {
        var t = new Texture2D(width, height);
        uint pa = a.Premultiplied(), pb = b.Premultiplied();
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            t.Pixels[y * width + x] = ((x / cell + y / cell) & 1) == 0 ? pa : pb;
        return t;
    }

    /// <summary>Rounded rectangle with an optional darker border; handy for UI panels and blocky sprites.</summary>
    public static Texture2D RoundedRect(int width, int height, int radius, Color fill, Color? border = null, int borderWidth = 1)
    {
        var t = new Texture2D(width, height);
        uint pf = fill.Premultiplied(), pbd = (border ?? fill).Premultiplied();
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float cx = Math.Clamp(x + 0.5f, radius, width - radius), cy = Math.Clamp(y + 0.5f, radius, height - radius);
            float dx = x + 0.5f - cx, dy = y + 0.5f - cy;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            float cov = Math.Clamp(radius - d + 0.5f, 0f, 1f);
            if (radius == 0) cov = 1;
            if (cov <= 0) continue;
            bool edge = border.HasValue && (x < borderWidth || y < borderWidth || x >= width - borderWidth || y >= height - borderWidth || d > radius - borderWidth);
            t.Pixels[y * width + x] = Px.Scale(edge ? pbd : pf, (uint)(cov * 255));
        }
        return t;
    }

    /// <summary>Vertical gradient, e.g. for skies.</summary>
    public static Texture2D VerticalGradient(int width, int height, Color top, Color bottom)
    {
        var t = new Texture2D(width, height);
        for (int y = 0; y < height; y++)
            t.GetRow(y).Fill(Color.Lerp(top, bottom, height == 1 ? 0 : y / (float)(height - 1)).Premultiplied());
        return t;
    }

    /// <summary>
    /// Builds a texture from an ASCII drawing: each character is a pixel looked up in <paramref name="palette"/>;
    /// characters not in the palette are transparent. Great for tiny pixel-art sprites in code.
    /// </summary>
    public static Texture2D FromAscii(string[] rows, IReadOnlyDictionary<char, Color> palette, int pixelScale = 1)
    {
        int h = rows.Length, w = rows.Max(r => r.Length);
        var t = new Texture2D(w * pixelScale, h * pixelScale);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < rows[y].Length; x++)
        {
            if (!palette.TryGetValue(rows[y][x], out var c)) continue;
            uint p = c.Premultiplied();
            for (int sy = 0; sy < pixelScale; sy++)
                t.Pixels.AsSpan((y * pixelScale + sy) * t.Width + x * pixelScale, pixelScale).Fill(p);
        }
        return t;
    }
}

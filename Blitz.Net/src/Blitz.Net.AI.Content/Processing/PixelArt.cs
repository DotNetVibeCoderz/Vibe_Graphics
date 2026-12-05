using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Content;

/// <summary>How <see cref="PixelArt.Downscale"/> picks each output pixel from its block of source pixels.</summary>
public enum DownscaleFilter : byte
{
    /// <summary>The block's centre pixel. Fast and crisp, but can drop thin details.</summary>
    Nearest,
    /// <summary>The block's average. Smooth, best for textures and tiles; blurs sprite edges.</summary>
    Average,
    /// <summary>
    /// The block's most common colour (alpha by majority coverage). Keeps outlines and flat areas crisp while still
    /// seeing every pixel: the usual choice for turning an illustration into pixel art.
    /// </summary>
    Majority,
}

/// <summary>Pixel-art conversion: downscaling and outlines. Palettes live in <see cref="Palette"/>.</summary>
public static class PixelArt
{
    /// <summary>Downscales to exactly <paramref name="width"/>×<paramref name="height"/>.</summary>
    public static Texture2D Downscale(Texture2D image, int width, int height, DownscaleFilter filter = DownscaleFilter.Majority)
    {
        if (filter == DownscaleFilter.Average) return ImageOps.ResizeBox(image, width, height);
        if (filter == DownscaleFilter.Nearest || width >= image.Width || height >= image.Height) return ImageOps.ResizeNearest(image, width, height);

        var t = new Texture2D(width, height);
        // Colours are bucketed at 4 bits per channel to find the mode; the output is the mean of the winning bucket,
        // so the exact shade survives instead of being snapped to the bucket centre.
        var keys = new List<int>(64);
        var sums = new List<(long R, long G, long B, int N)>(64);
        for (int y = 0; y < height; y++)
        {
            int y0 = y * image.Height / height, y1 = Math.Max(y0 + 1, (y + 1) * image.Height / height);
            for (int x = 0; x < width; x++)
            {
                int x0 = x * image.Width / width, x1 = Math.Max(x0 + 1, (x + 1) * image.Width / width);
                keys.Clear(); sums.Clear();
                int opaque = 0, total = 0;
                for (int py = y0; py < y1; py++)
                for (int px = x0; px < x1; px++)
                {
                    total++;
                    uint p = image.Pixels[py * image.Width + px];
                    if ((p >> 24) < 128) continue;
                    opaque++;
                    var c = Pixels.Straight(p);
                    int key = (c.R >> 4) << 8 | (c.G >> 4) << 4 | c.B >> 4;
                    int k = keys.IndexOf(key);
                    if (k < 0) { keys.Add(key); sums.Add((c.R, c.G, c.B, 1)); }
                    else { var s = sums[k]; sums[k] = (s.R + c.R, s.G + c.G, s.B + c.B, s.N + 1); }
                }
                if (opaque * 2 < total || sums.Count == 0) continue; // majority transparent
                int best = 0;
                for (int k = 1; k < sums.Count; k++) if (sums[k].N > sums[best].N) best = k;
                var w = sums[best];
                t.Pixels[y * width + x] = new Color((byte)(w.R / w.N), (byte)(w.G / w.N), (byte)(w.B / w.N), (byte)255).Packed;
            }
        }
        return t;
    }

    /// <summary>
    /// Shrinks so the longest side is <paramref name="maxSize"/>, keeping the aspect ratio.
    /// </summary>
    public static Texture2D DownscaleToFit(Texture2D image, int maxSize, DownscaleFilter filter = DownscaleFilter.Majority)
    {
        var (w, h) = ImageOps.FitSize(image.Width, image.Height, maxSize, maxSize);
        return Downscale(image, w, h, filter);
    }

    /// <summary>
    /// Draws a 1-pixel outline in <paramref name="color"/> on transparent pixels touching opaque ones
    /// (4-neighbourhood, or 8 with <paramref name="diagonals"/>). With <paramref name="expandCanvas"/> the image is
    /// first padded by one pixel so the outline is never clipped.
    /// </summary>
    public static Texture2D Outline(Texture2D image, Color color, bool diagonals = false, bool expandCanvas = true, byte threshold = 128)
    {
        var src = expandCanvas ? ImageOps.Pad(image, 1) : image;
        int w = src.Width, h = src.Height;
        var result = src.Clone();
        uint ink = color.Premultiplied();
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if ((src.Pixels[y * w + x] >> 24) >= threshold) continue;
            bool touch = false;
            for (int dy = -1; dy <= 1 && !touch; dy++)
            for (int dx = -1; dx <= 1 && !touch; dx++)
            {
                if ((dx == 0 && dy == 0) || (!diagonals && dx != 0 && dy != 0)) continue;
                int nx = x + dx, ny = y + dy;
                touch = (uint)nx < (uint)w && (uint)ny < (uint)h && (src.Pixels[ny * w + nx] >> 24) >= threshold;
            }
            if (touch) result.Pixels[y * w + x] = ink;
        }
        result.MarkDirty();
        return result;
    }

    /// <summary>Darkens the outermost opaque pixels instead of adding new ones ("inner outline"), keeping the size.</summary>
    public static Texture2D InnerOutline(Texture2D image, float darken = 0.45f, byte threshold = 128)
    {
        int w = image.Width, h = image.Height;
        var result = image.Clone();
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            uint p = image.Pixels[y * w + x];
            if ((p >> 24) < threshold) continue;
            bool edge = false;
            for (int k = 0; k < 4 && !edge; k++)
            {
                int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = y + (k == 2 ? 1 : k == 3 ? -1 : 0);
                edge = (uint)nx >= (uint)w || (uint)ny >= (uint)h || (image.Pixels[ny * w + nx] >> 24) < threshold;
            }
            if (!edge) continue;
            var c = Pixels.Straight(p);
            result.Pixels[y * w + x] = Pixels.Premul((int)(c.R * darken), (int)(c.G * darken), (int)(c.B * darken), c.A);
        }
        result.MarkDirty();
        return result;
    }
}

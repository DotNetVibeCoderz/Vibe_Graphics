using Blitz.Net.Graphics;

namespace Blitz.Net.AI.Content;

/// <summary>How well a texture wraps. Values are mean RGB differences normalised to 0..1.</summary>
/// <param name="HorizontalSeam">Mean difference between the last and first column (the seam when tiled left-right).</param>
/// <param name="VerticalSeam">Mean difference between the last and first row.</param>
/// <param name="Interior">Mean difference between neighbouring columns and rows inside the image: the texture's own "noise floor".</param>
public readonly record struct SeamReport(float HorizontalSeam, float VerticalSeam, float Interior)
{
    /// <summary>The worse of the two seams relative to the interior (1 ≈ invisible, 3+ ≈ an obvious grid).</summary>
    public float Ratio => MathF.Max(HorizontalSeam, VerticalSeam) / MathF.Max(Interior, 0.004f);

    /// <summary>True when neither seam stands out from the texture's own pixel-to-pixel variation.</summary>
    public bool IsSeamless(float maxRatio = 1.6f) => Ratio <= maxRatio;

    public override string ToString() => $"seams H {HorizontalSeam:0.000} V {VerticalSeam:0.000} vs interior {Interior:0.000} (ratio {Ratio:0.00})";
}

/// <summary>Seamless-tile check and fix.</summary>
public static class Seamless
{
    /// <summary>Measures how visible the wrap-around seams are.</summary>
    public static SeamReport Measure(Texture2D tile)
    {
        int w = tile.Width, h = tile.Height;
        double hs = 0, vs = 0, interior = 0; long n = 0;
        for (int y = 0; y < h; y++) hs += Diff(tile.GetPixel(w - 1, y), tile.GetPixel(0, y));
        for (int x = 0; x < w; x++) vs += Diff(tile.GetPixel(x, h - 1), tile.GetPixel(x, 0));
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (x + 1 < w) { interior += Diff(tile.GetPixel(x, y), tile.GetPixel(x + 1, y)); n++; }
            if (y + 1 < h) { interior += Diff(tile.GetPixel(x, y), tile.GetPixel(x, y + 1)); n++; }
        }
        return new SeamReport((float)(hs / h), (float)(vs / w), (float)(interior / Math.Max(1, n)));
    }

    private static float Diff(uint a, uint b) => Pixels.Distance(Pixels.Straight(a), Pixels.Straight(b));

    /// <summary>
    /// Makes a texture tile by cross-fading it with a copy shifted by half its size. The shifted copy wraps
    /// perfectly at the original edges (its edge pixels were neighbours in the middle of the source), so the result
    /// is the shifted copy at the borders, the original in the middle, and a smooth blend over
    /// <paramref name="band"/> pixels in between. Default band: a quarter of the size.
    /// </summary>
    public static Texture2D MakeTileable(Texture2D tile, int? band = null)
    {
        int w = tile.Width, h = tile.Height;
        int bx = Math.Clamp(band ?? Math.Max(1, w / 4), 1, Math.Max(1, w / 2));
        int by = Math.Clamp(band ?? Math.Max(1, h / 4), 1, Math.Max(1, h / 2));
        var result = new Texture2D(w, h);
        for (int y = 0; y < h; y++)
        {
            float wy = Smooth((float)Math.Min(y, h - 1 - y) / by);
            for (int x = 0; x < w; x++)
            {
                float wx = Smooth((float)Math.Min(x, w - 1 - x) / bx);
                float k = wx * wy; // 1 = original, 0 = shifted copy
                uint a = tile.GetPixel(x, y), b = tile.GetPixel((x + w / 2) % w, (y + h / 2) % h);
                result.Pixels[y * w + x] = Lerp(b, a, k);
            }
        }
        return result;
    }

    private static float Smooth(float t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

    private static uint Lerp(uint a, uint b, float t)
    {
        uint Ch(int s) => (uint)Math.Clamp(((a >> s) & 0xFF) + (((int)((b >> s) & 0xFF) - (int)((a >> s) & 0xFF)) * t) + 0.5f, 0, 255);
        return Ch(0) | Ch(8) << 8 | Ch(16) << 16 | Ch(24) << 24;
    }

    /// <summary>Tiles <paramref name="tile"/> <paramref name="countX"/>×<paramref name="countY"/> times, for previews.</summary>
    public static Texture2D Repeat(Texture2D tile, int countX = 3, int countY = 3)
    {
        var t = new Texture2D(tile.Width * countX, tile.Height * countY);
        for (int y = 0; y < countY; y++)
        for (int x = 0; x < countX; x++) t.Blit(tile, x * tile.Width, y * tile.Height);
        return t;
    }
}

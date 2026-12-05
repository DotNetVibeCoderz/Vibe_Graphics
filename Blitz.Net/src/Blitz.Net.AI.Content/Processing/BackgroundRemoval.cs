using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Content;

/// <summary>Options for <see cref="BackgroundRemoval.CleanupAlpha"/>.</summary>
public sealed record AlphaCleanupOptions
{
    /// <summary>Pixels with less alpha than this become fully transparent.</summary>
    public byte Threshold { get; init; } = 24;
    /// <summary>Make every remaining pixel fully opaque (what pixel art wants: no half-transparent fringe).</summary>
    public bool Binary { get; init; }
    /// <summary>Opaque islands smaller than this many pixels are removed (stray specks the key missed). 0 keeps all.</summary>
    public int MinIslandArea { get; init; } = 6;
    /// <summary>Keep only the largest connected island (single-object sprites).</summary>
    public bool KeepLargestOnly { get; init; }
}

/// <summary>
/// Removes the plain backdrop image models put behind a subject. <see cref="FloodFromCorners"/> is the robust
/// default: it grows the background inwards from the image border, so subject pixels that happen to share the
/// backdrop colour (white eyes on a white background) survive because they are not connected to it.
/// Soft, anti-aliased edges get partial alpha and are "un-blended" from the backdrop colour, so no light halo is
/// left around the subject.
/// </summary>
public static class BackgroundRemoval
{
    /// <summary>Estimates the backdrop colour from the four corner patches (median per channel).</summary>
    public static Color EstimateBackground(Texture2D image, int patch = 4)
    {
        var rs = new List<int>(); var gs = new List<int>(); var bs = new List<int>();
        int pw = Math.Min(patch, image.Width), ph = Math.Min(patch, image.Height);
        foreach (var (cx, cy) in new[] { (0, 0), (image.Width - pw, 0), (0, image.Height - ph), (image.Width - pw, image.Height - ph) })
            for (int y = cy; y < cy + ph; y++)
            for (int x = cx; x < cx + pw; x++)
            {
                var c = Pixels.Straight(image.GetPixel(x, y));
                rs.Add(c.R); gs.Add(c.G); bs.Add(c.B);
            }
        rs.Sort(); gs.Sort(); bs.Sort();
        int m = rs.Count / 2;
        return new Color((byte)rs[m], (byte)gs[m], (byte)bs[m]);
    }

    /// <summary>
    /// Makes every pixel within <paramref name="tolerance"/> (normalised RGB distance, 0..1) of <paramref name="key"/>
    /// transparent, wherever it is. Pixels up to <paramref name="softness"/> beyond the tolerance get partial alpha.
    /// Use for true chroma keys (a magenta backdrop); prefer <see cref="FloodFromCorners"/> for white or grey ones.
    /// </summary>
    public static Texture2D ColorKey(Texture2D image, Color key, float tolerance = 0.1f, float softness = 0.08f)
    {
        var result = image.Clone();
        var px = result.Pixels;
        for (int i = 0; i < px.Length; i++)
        {
            var c = Pixels.Straight(px[i]);
            if (c.A == 0) continue;
            float d = Pixels.Distance(c, key);
            if (d <= tolerance) px[i] = 0;
            else if (softness > 0 && d < tolerance + softness)
                px[i] = Unblend(c, key, (d - tolerance) / softness);
        }
        result.MarkDirty();
        return result;
    }

    /// <summary>
    /// Flood fill from every border pixel that matches the backdrop. A pixel joins the background when it is within
    /// <paramref name="tolerance"/> of the estimated backdrop colour and within <paramref name="stepTolerance"/> of the
    /// neighbour it was reached from, which lets the fill follow gentle gradients without leaking into the subject.
    /// Edge pixels next to the background get partial alpha over a <paramref name="softness"/> band.
    /// </summary>
    public static Texture2D FloodFromCorners(Texture2D image, float tolerance = 0.16f, float stepTolerance = 0.05f, float softness = 0.22f)
    {
        int w = image.Width, h = image.Height;
        var bg = EstimateBackground(image);
        var src = image.Pixels;
        var straight = new Color[src.Length];
        for (int i = 0; i < src.Length; i++) straight[i] = Pixels.Straight(src[i]);

        var isBg = new bool[src.Length];
        var queue = new Queue<int>();
        void Seed(int x, int y)
        {
            int i = y * w + x;
            if (isBg[i]) return;
            if (straight[i].A == 0 || Pixels.Distance(straight[i], bg) <= tolerance) { isBg[i] = true; queue.Enqueue(i); }
        }
        for (int x = 0; x < w; x++) { Seed(x, 0); Seed(x, h - 1); }
        for (int y = 0; y < h; y++) { Seed(0, y); Seed(w - 1, y); }

        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            int x = i % w, y = i / w;
            var c = straight[i];
            for (int k = 0; k < 4; k++)
            {
                int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = y + (k == 2 ? 1 : k == 3 ? -1 : 0);
                if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                int j = ny * w + nx;
                if (isBg[j]) continue;
                var n = straight[j];
                if (n.A == 0 || (Pixels.Distance(n, bg) <= tolerance && Pixels.Distance(n, c) <= stepTolerance + 0.02f))
                {
                    isBg[j] = true; queue.Enqueue(j);
                }
            }
        }

        var result = new Texture2D(w, h);
        var dst = result.Pixels;
        for (int i = 0; i < dst.Length; i++)
        {
            if (isBg[i]) { dst[i] = 0; continue; }
            int x = i % w, y = i / w;
            bool edge = (x > 0 && isBg[i - 1]) || (x < w - 1 && isBg[i + 1]) || (y > 0 && isBg[i - w]) || (y < h - 1 && isBg[i + w]);
            if (!edge || softness <= 0) { dst[i] = src[i]; continue; }
            float d = Pixels.Distance(straight[i], bg);
            float a = Math.Clamp((d - tolerance * 0.5f) / softness, 0, 1);
            dst[i] = a >= 1 ? src[i] : Unblend(straight[i], bg, a);
        }
        return result;
    }

    /// <summary>
    /// Undoes a blend with the backdrop: given an observed edge colour and its estimated coverage, recovers the
    /// subject colour (<c>(observed - bg·(1-a)) / a</c>) so edges do not keep a halo of the old background.
    /// </summary>
    private static uint Unblend(Color observed, Color bg, float a)
    {
        a = Math.Clamp(a, 0, 1) * (observed.A / 255f);
        if (a <= 0.004f) return 0;
        float k = 1 - a;
        int r = (int)((observed.R - bg.R * k) / a), g = (int)((observed.G - bg.G * k) / a), b = (int)((observed.B - bg.B * k) / a);
        return Pixels.Premul(r, g, b, (int)(a * 255 + 0.5f));
    }

    /// <summary>
    /// Tidies alpha after keying: drops near-transparent pixels, optionally binarises alpha, and removes small
    /// islands (and, optionally, everything but the largest island).
    /// </summary>
    public static Texture2D CleanupAlpha(Texture2D image, AlphaCleanupOptions? options = null)
    {
        var o = options ?? new AlphaCleanupOptions();
        var result = image.Clone();
        var px = result.Pixels;
        for (int i = 0; i < px.Length; i++)
        {
            uint a = px[i] >> 24;
            if (a < o.Threshold) px[i] = 0;
            else if (o.Binary && a < 255)
            {
                var c = Pixels.Straight(px[i]);
                px[i] = new Color(c.R, c.G, c.B, (byte)255).Packed;
            }
        }
        if (o.MinIslandArea > 0 || o.KeepLargestOnly) RemoveIslands(result, o.MinIslandArea, o.KeepLargestOnly);
        result.MarkDirty();
        return result;
    }

    /// <summary>Labels 8-connected opaque islands and clears the small ones.</summary>
    internal static void RemoveIslands(Texture2D image, int minArea, bool keepLargestOnly)
    {
        int w = image.Width, h = image.Height;
        var px = image.Pixels;
        var label = new int[px.Length];
        var areas = new List<int> { 0 };
        var stack = new Stack<int>();
        for (int s = 0; s < px.Length; s++)
        {
            if (label[s] != 0 || (px[s] >> 24) == 0) continue;
            int id = areas.Count, area = 0;
            label[s] = id; stack.Push(s);
            while (stack.Count > 0)
            {
                int i = stack.Pop(); area++;
                int x = i % w, y = i / w;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int nx = x + dx, ny = y + dy;
                    if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                    int j = ny * w + nx;
                    if (label[j] == 0 && (px[j] >> 24) != 0) { label[j] = id; stack.Push(j); }
                }
            }
            areas.Add(area);
        }
        int largest = 0;
        for (int i = 1; i < areas.Count; i++) if (largest == 0 || areas[i] > areas[largest]) largest = i;
        for (int i = 0; i < px.Length; i++)
        {
            int id = label[i];
            if (id == 0) continue;
            if ((keepLargestOnly && id != largest) || areas[id] < minArea) px[i] = 0;
        }
    }
}

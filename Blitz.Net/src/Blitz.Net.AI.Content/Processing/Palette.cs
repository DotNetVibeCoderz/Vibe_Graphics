using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Content;

/// <summary>How a palette is built from an image.</summary>
public enum PaletteMethod : byte
{
    /// <summary>Recursively split the colour box with the widest range at its median. Fast, deterministic, good spread.</summary>
    MedianCut,
    /// <summary>Median cut, then refined with k-means (Lloyd) iterations. Slightly closer colours, slower.</summary>
    KMeans,
}

/// <summary>Dithering applied when mapping to a palette.</summary>
public enum Dither : byte
{
    None,
    /// <summary>4×4 Bayer ordered dithering: stable, tiles well, the classic pixel-art pattern.</summary>
    Ordered,
}

/// <summary>
/// A list of colours, built from an image (<see cref="MedianCut(Texture2D, int)"/>, <see cref="KMeans(Texture2D, int, int)"/>) or fixed (<see cref="Pico8"/>,
/// <see cref="Sweetie16"/>, <see cref="GameBoy"/>), and <see cref="Apply"/> to map an image onto it. Sharing one palette
/// across every frame of a sheet, or every tile of a set, is what makes generated assets look like one game.
/// </summary>
public sealed class Palette
{
    private readonly Color[] _colors;

    public Palette(IEnumerable<Color> colors)
    {
        _colors = colors.Select(c => c.WithAlpha((byte)255)).ToArray();
        if (_colors.Length == 0) throw new ArgumentException("A palette needs at least one colour.");
    }

    public IReadOnlyList<Color> Colors => _colors;
    public int Count => _colors.Length;
    public Color this[int index] => _colors[index];

    /// <summary>Parses <c>#RRGGBB</c> strings.</summary>
    public static Palette FromHex(params string[] hex) => new(hex.Select(Color.FromHex));

    /// <summary>The PICO-8 fantasy console's 16 colours.</summary>
    public static Palette Pico8 { get; } = FromHex("#000000", "#1D2B53", "#7E2553", "#008751", "#AB5236", "#5F574F", "#C2C3C7", "#FFF1E8",
        "#FF004D", "#FFA300", "#FFEC27", "#00E436", "#29ADFF", "#83769C", "#FF77A8", "#FFCCAA");

    /// <summary>GrafxKid's Sweetie 16.</summary>
    public static Palette Sweetie16 { get; } = FromHex("#1A1C2C", "#5D275D", "#B13E53", "#EF7D57", "#FFCD75", "#A7F070", "#38B764", "#257179",
        "#29366F", "#3B5DC9", "#41A6F6", "#73EFF7", "#F4F4F4", "#94B0C2", "#566C86", "#333C57");

    /// <summary>The original Game Boy's four greens.</summary>
    public static Palette GameBoy { get; } = FromHex("#0F380F", "#306230", "#8BAC0F", "#9BBC0F");

    /// <summary>Looks up a built-in palette by name (pico8, sweetie16, gameboy); null when unknown.</summary>
    public static Palette? Named(string? name) => name?.Trim().ToLowerInvariant().Replace("-", "") switch
    {
        "pico8" => Pico8,
        "sweetie16" or "sweetie" => Sweetie16,
        "gameboy" or "gb" or "dmg" => GameBoy,
        _ => null,
    };

    /// <summary>Index of the closest colour (perceptually weighted RGB distance).</summary>
    public int NearestIndex(Color c) => NearestIndex(c.R, c.G, c.B);

    public int NearestIndex(int r, int g, int b)
    {
        int best = 0, bestD = int.MaxValue;
        for (int i = 0; i < _colors.Length; i++)
        {
            var p = _colors[i];
            int d = Pixels.WeightedDistance(r, g, b, p.R, p.G, p.B);
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    public Color Nearest(Color c) => _colors[NearestIndex(c)];

    private static readonly int[] Bayer4 = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];

    /// <summary>
    /// Maps every visible pixel to its nearest palette colour, keeping alpha. Ordered dithering nudges each pixel by a
    /// Bayer threshold of <paramref name="ditherStrength"/> (0..255 units) first.
    /// </summary>
    public Texture2D Apply(Texture2D image, Dither dither = Dither.None, int ditherStrength = 24)
    {
        var result = new Texture2D(image.Width, image.Height);
        // Cache lookups: pixel art has few distinct colours, so most pixels hit.
        var cache = new Dictionary<int, int>();
        for (int y = 0; y < image.Height; y++)
        for (int x = 0; x < image.Width; x++)
        {
            int i = y * image.Width + x;
            uint p = image.Pixels[i];
            if ((p >> 24) == 0) continue;
            var c = Pixels.Straight(p);
            int r = c.R, g = c.G, b = c.B;
            if (dither == Dither.Ordered)
            {
                int t = (Bayer4[(y & 3) * 4 + (x & 3)] - 8) * ditherStrength / 16;
                r = Math.Clamp(r + t, 0, 255); g = Math.Clamp(g + t, 0, 255); b = Math.Clamp(b + t, 0, 255);
            }
            int key = r << 16 | g << 8 | b;
            if (!cache.TryGetValue(key, out int idx)) cache[key] = idx = NearestIndex(r, g, b);
            var q = _colors[idx];
            result.Pixels[i] = new Color(q.R, q.G, q.B, c.A).Premultiplied();
        }
        return result;
    }

    /// <summary>Distinct visible colours in an image (ignores alpha).</summary>
    public static int CountColors(Texture2D image)
    {
        var set = new HashSet<uint>();
        foreach (var p in image.Pixels) if ((p >> 24) != 0) set.Add(Pixels.Straight(p).Packed & 0xFFFFFF);
        return set.Count;
    }

    // ------------------------------------------------------------------ building palettes

    private static List<(byte R, byte G, byte B)> Samples(IEnumerable<Texture2D> images, int maxSamples)
    {
        var all = new List<(byte, byte, byte)>();
        foreach (var img in images)
            foreach (var p in img.Pixels)
            {
                if ((p >> 24) < 128) continue;
                var c = Pixels.Straight(p);
                all.Add((c.R, c.G, c.B));
            }
        if (all.Count <= maxSamples) return all;
        // Deterministic stride sampling keeps the result reproducible.
        var s = new List<(byte, byte, byte)>(maxSamples);
        double step = (double)all.Count / maxSamples;
        for (int i = 0; i < maxSamples; i++) s.Add(all[(int)(i * step)]);
        return s;
    }

    /// <summary>Median-cut palette of at most <paramref name="count"/> colours from the opaque pixels.</summary>
    public static Palette MedianCut(Texture2D image, int count) => MedianCut([image], count);

    /// <summary>Median-cut palette shared across several images (every frame of a sheet, every tile of a set).</summary>
    public static Palette MedianCut(IEnumerable<Texture2D> images, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        var samples = Samples(images, 65536);
        if (samples.Count == 0) return new Palette([Color.Black]);
        var boxes = new List<List<(byte R, byte G, byte B)>> { samples };
        while (boxes.Count < count)
        {
            // Split the box with the widest channel range (ties: the most populated).
            int bi = -1, bestRange = 0, channel = 0;
            for (int i = 0; i < boxes.Count; i++)
            {
                if (boxes[i].Count < 2) continue;
                var (rr, ch) = Range(boxes[i]);
                if (rr > bestRange || (rr == bestRange && bi >= 0 && boxes[i].Count > boxes[bi].Count)) { bestRange = rr; bi = i; channel = ch; }
            }
            if (bi < 0 || bestRange == 0) break;
            var box = boxes[bi];
            box.Sort((a, b) => channel switch { 0 => a.R.CompareTo(b.R), 1 => a.G.CompareTo(b.G), _ => a.B.CompareTo(b.B) });
            int mid = box.Count / 2;
            boxes[bi] = box.GetRange(0, mid);
            boxes.Add(box.GetRange(mid, box.Count - mid));
        }
        var colors = boxes.Where(b => b.Count > 0).Select(b =>
        {
            long r = 0, g = 0, bl = 0;
            foreach (var c in b) { r += c.R; g += c.G; bl += c.B; }
            return new Color((byte)(r / b.Count), (byte)(g / b.Count), (byte)(bl / b.Count));
        });
        return new Palette(Dedupe(colors));
    }

    private static (int Range, int Channel) Range(List<(byte R, byte G, byte B)> box)
    {
        byte r0 = 255, r1 = 0, g0 = 255, g1 = 0, b0 = 255, b1 = 0;
        foreach (var c in box)
        {
            if (c.R < r0) r0 = c.R; if (c.R > r1) r1 = c.R;
            if (c.G < g0) g0 = c.G; if (c.G > g1) g1 = c.G;
            if (c.B < b0) b0 = c.B; if (c.B > b1) b1 = c.B;
        }
        int rr = r1 - r0, gr = g1 - g0, br = b1 - b0;
        return gr >= rr && gr >= br ? (gr, 1) : rr >= br ? (rr, 0) : (br, 2);
    }

    /// <summary>
    /// k-means palette: starts from the median-cut colours (so it is deterministic and converges fast) and runs
    /// <paramref name="iterations"/> rounds of assign-and-average.
    /// </summary>
    public static Palette KMeans(Texture2D image, int count, int iterations = 8) => KMeans([image], count, iterations);

    public static Palette KMeans(IEnumerable<Texture2D> images, int count, int iterations = 8)
    {
        var list = images.ToList();
        var samples = Samples(list, 16384);
        if (samples.Count == 0) return new Palette([Color.Black]);
        var centers = MedianCut(list, count).Colors.Select(c => (R: (double)c.R, G: (double)c.G, B: (double)c.B)).ToArray();
        var sums = new (double R, double G, double B, int N)[centers.Length];
        for (int it = 0; it < iterations; it++)
        {
            Array.Clear(sums);
            foreach (var s in samples)
            {
                int best = 0; double bd = double.MaxValue;
                for (int k = 0; k < centers.Length; k++)
                {
                    double dr = s.R - centers[k].R, dg = s.G - centers[k].G, db = s.B - centers[k].B;
                    double d = 2 * dr * dr + 4 * dg * dg + 3 * db * db;
                    if (d < bd) { bd = d; best = k; }
                }
                sums[best] = (sums[best].R + s.R, sums[best].G + s.G, sums[best].B + s.B, sums[best].N + 1);
            }
            bool moved = false;
            for (int k = 0; k < centers.Length; k++)
            {
                if (sums[k].N == 0) continue;
                var nc = (sums[k].R / sums[k].N, sums[k].G / sums[k].N, sums[k].B / sums[k].N);
                if (Math.Abs(nc.Item1 - centers[k].R) + Math.Abs(nc.Item2 - centers[k].G) + Math.Abs(nc.Item3 - centers[k].B) > 0.5) moved = true;
                centers[k] = nc;
            }
            if (!moved) break;
        }
        return new Palette(Dedupe(centers.Select(c => new Color((byte)Math.Round(c.R), (byte)Math.Round(c.G), (byte)Math.Round(c.B)))));
    }

    /// <summary>Builds a palette with the chosen method.</summary>
    public static Palette Build(IEnumerable<Texture2D> images, int count, PaletteMethod method) =>
        method == PaletteMethod.KMeans ? KMeans(images, count) : MedianCut(images, count);

    private static IEnumerable<Color> Dedupe(IEnumerable<Color> colors) => colors.DistinctBy(c => c.Packed & 0xFFFFFF);

    /// <summary>Sorted by luminance, for swatch display.</summary>
    public IEnumerable<Color> ByLuminance() => _colors.OrderBy(c => c.R * 0.299 + c.G * 0.587 + c.B * 0.114);
}

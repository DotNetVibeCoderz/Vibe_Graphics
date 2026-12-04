using System.Runtime.CompilerServices;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Procedural;

/// <summary>A seeded, deterministic 2D noise function returning values in roughly [-1, 1].</summary>
public interface INoise2D
{
    float Sample(float x, float y);
}

/// <summary>Shared seeded permutation table (doubled to avoid index wrapping).</summary>
internal static class Perm
{
    public static byte[] Create(int seed)
    {
        var p = new byte[512];
        for (int i = 0; i < 256; i++) p[i] = (byte)i;
        var rng = new FastRandom((ulong)(uint)seed * 0x9E3779B97F4A7C15UL + 1);
        for (int i = 255; i > 0; i--) { int j = rng.Next(i + 1); (p[i], p[j]) = (p[j], p[i]); }
        for (int i = 0; i < 256; i++) p[256 + i] = p[i];
        return p;
    }
}

/// <summary>Improved Perlin gradient noise (Ken Perlin 2002) in 2D. Output in about [-1, 1], zero at integer lattice points.</summary>
public sealed class PerlinNoise(int seed = 0) : INoise2D
{
    private readonly byte[] _p = Perm.Create(seed);
    public int Seed { get; } = seed;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Grad(int hash, float x, float y) => (hash & 7) switch
    {
        0 => x + y, 1 => -x + y, 2 => x - y, 3 => -x - y,
        4 => x, 5 => -x, 6 => y, _ => -y,
    };

    public float Sample(float x, float y)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float xf = x - xi, yf = y - yi;
        xi &= 255; yi &= 255;
        float u = Fade(xf), v = Fade(yf);
        var p = _p;
        int aa = p[p[xi] + yi], ab = p[p[xi] + yi + 1], ba = p[p[xi + 1] + yi], bb = p[p[xi + 1] + yi + 1];
        float x1 = MathB.Lerp(Grad(aa, xf, yf), Grad(ba, xf - 1, yf), u);
        float x2 = MathB.Lerp(Grad(ab, xf, yf - 1), Grad(bb, xf - 1, yf - 1), u);
        return Math.Clamp(MathB.Lerp(x1, x2, v), -1f, 1f);
    }
}

/// <summary>
/// 2D simplex noise (the OpenSimplex-style triangular lattice): fewer directional artefacts than Perlin and
/// cheaper per sample. Seeded via a permutation table. Output in about [-1, 1].
/// </summary>
public sealed class SimplexNoise(int seed = 0) : INoise2D
{
    private readonly byte[] _p = Perm.Create(seed);
    public int Seed { get; } = seed;

    private const float F2 = 0.36602540378f; // (sqrt(3)-1)/2
    private const float G2 = 0.2113248654f;  // (3-sqrt(3))/6

    private static readonly float[] GradX = [1, -1, 1, -1, 1, -1, 0, 0, 0.7071f, -0.7071f, 0.7071f, -0.7071f];
    private static readonly float[] GradY = [0, 0, 1, 1, -1, -1, 1, -1, 0.7071f, 0.7071f, -0.7071f, -0.7071f];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Corner(int gi, float x, float y)
    {
        float t = 0.5f - x * x - y * y;
        if (t < 0) return 0;
        t *= t;
        return t * t * (GradX[gi] * x + GradY[gi] * y);
    }

    public float Sample(float x, float y)
    {
        float s = (x + y) * F2;
        int i = (int)MathF.Floor(x + s), j = (int)MathF.Floor(y + s);
        float t = (i + j) * G2;
        float x0 = x - (i - t), y0 = y - (j - t);
        int i1, j1;
        if (x0 > y0) { i1 = 1; j1 = 0; } else { i1 = 0; j1 = 1; }
        float x1 = x0 - i1 + G2, y1 = y0 - j1 + G2;
        float x2 = x0 - 1 + 2 * G2, y2 = y0 - 1 + 2 * G2;
        int ii = i & 255, jj = j & 255;
        var p = _p;
        int g0 = p[ii + p[jj]] % 12, g1 = p[ii + i1 + p[jj + j1]] % 12, g2 = p[ii + 1 + p[jj + 1]] % 12;
        float n = Corner(g0, x0, y0) + Corner(g1, x1, y1) + Corner(g2, x2, y2);
        return Math.Clamp(70f * n, -1f, 1f);
    }
}

/// <summary>Value noise: random values on the lattice, smoothly interpolated. Blobby and cheap. Output in [-1, 1].</summary>
public sealed class ValueNoise(int seed = 0) : INoise2D
{
    private readonly int _seed = seed;
    public int Seed => _seed;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private float Lattice(int x, int y)
    {
        uint h = (uint)x * 0x27D4EB2Du ^ (uint)y * 0x165667B1u ^ (uint)_seed * 0x9E3779B9u;
        h ^= h >> 15; h *= 0x85EBCA6Bu; h ^= h >> 13; h *= 0xC2B2AE35u; h ^= h >> 16;
        return (h & 0xFFFFFF) / 8388607.5f - 1f;
    }

    public float Sample(float x, float y)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float tx = x - xi, ty = y - yi;
        tx = tx * tx * (3 - 2 * tx); ty = ty * ty * (3 - 2 * ty);
        float a = Lattice(xi, yi), b = Lattice(xi + 1, yi), c = Lattice(xi, yi + 1), d = Lattice(xi + 1, yi + 1);
        return MathB.Lerp(MathB.Lerp(a, b, tx), MathB.Lerp(c, d, tx), ty);
    }
}

/// <summary>Fractal combinations of a base noise: fBm, ridged multifractal and turbulence, plus map filling.</summary>
public static class FractalNoise
{
    /// <summary>
    /// Fractional Brownian motion: sums <paramref name="octaves"/> layers, each at <paramref name="lacunarity"/>×
    /// the frequency and <paramref name="gain"/>× the amplitude of the previous. Normalised to about [-1, 1].
    /// </summary>
    public static float Fbm<TNoise>(TNoise noise, float x, float y, int octaves = 5, float lacunarity = 2f, float gain = 0.5f) where TNoise : INoise2D
    {
        float sum = 0, amp = 1, norm = 0, freq = 1;
        for (int o = 0; o < octaves; o++)
        {
            sum += noise.Sample(x * freq + o * 19.19f, y * freq + o * 7.37f) * amp;
            norm += amp; amp *= gain; freq *= lacunarity;
        }
        return norm > 0 ? sum / norm : 0;
    }

    /// <summary>Ridged multifractal: sharp crests (mountain ridges, cracks). Output in [0, 1].</summary>
    public static float Ridged<TNoise>(TNoise noise, float x, float y, int octaves = 5, float lacunarity = 2f, float gain = 0.5f) where TNoise : INoise2D
    {
        float sum = 0, amp = 0.5f, norm = 0, freq = 1, weight = 1;
        for (int o = 0; o < octaves; o++)
        {
            float n = 1f - MathF.Abs(noise.Sample(x * freq + o * 19.19f, y * freq + o * 7.37f));
            n *= n * weight;
            weight = Math.Clamp(n * 2f, 0f, 1f);
            sum += n * amp; norm += amp;
            amp *= gain; freq *= lacunarity;
        }
        return norm > 0 ? Math.Clamp(sum / norm, 0f, 1f) : 0;
    }

    /// <summary>Sum of absolute octaves (billowy clouds, fire). Output in [0, 1].</summary>
    public static float Turbulence<TNoise>(TNoise noise, float x, float y, int octaves = 5, float lacunarity = 2f, float gain = 0.5f) where TNoise : INoise2D
    {
        float sum = 0, amp = 1, norm = 0, freq = 1;
        for (int o = 0; o < octaves; o++)
        {
            sum += MathF.Abs(noise.Sample(x * freq, y * freq)) * amp;
            norm += amp; amp *= gain; freq *= lacunarity;
        }
        return norm > 0 ? sum / norm : 0;
    }

    /// <summary>Fills a row-major <paramref name="width"/>×<paramref name="height"/> map with fBm sampled at <paramref name="scale"/> cells per unit.</summary>
    public static void FillFbm<TNoise>(TNoise noise, Span<float> map, int width, int height, float scale, int octaves = 5, float offsetX = 0, float offsetY = 0) where TNoise : INoise2D
    {
        if (map.Length < width * height) throw new ArgumentException("map too small");
        float inv = 1f / scale;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            map[y * width + x] = Fbm(noise, (x + offsetX) * inv, (y + offsetY) * inv, octaves);
    }
}

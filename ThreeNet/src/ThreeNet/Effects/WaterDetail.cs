using System.Numerics;

namespace ThreeNet.Effects;

/// <summary>
/// The small things on a water surface, as one texture that repeats: ripples, foam and the light on the bottom.
/// </summary>
/// <remarks>
/// <para>
/// Red and green hold the slope of the ripples, drawn from a wind spectrum with a Fourier transform, so that every
/// wavelength is there at once the way it is on real water. Blue holds caustics: light sent through those ripples
/// and caught on a floor. Alpha says how long foam survives at a place, 0 in the middle of a hole and 1 in a knot;
/// the shader compares it with how much foam there is, which makes thin foam a net and thick foam a blanket.
/// </para>
/// <para>
/// Reading a texture costs less than working noise out per pixel, and its smaller levels keep far water calm
/// instead of letting it sparkle.
/// </para>
/// </remarks>
public static class WaterDetail
{
    /// <summary>Slopes are stored in units of this many standard deviations either way.</summary>
    internal const float SlopeRange = 3.2f;

    private const float MeanCaustic = 0.25f;
    private static readonly Lock Gate = new();
    private static readonly Dictionary<int, byte[]> Cache = [];

    /// <summary>Creates the texture in a scene. The pixels are worked out once per process and size.</summary>
    /// <param name="scene">The scene the water belongs to.</param>
    /// <param name="size">Texels along each side, a power of two.</param>
    /// <param name="anisotropy">Sharpness at a glancing angle. Water reads this texture many times per pixel, so on a phone every step is felt.</param>
    public static Texture Create(Scene scene, int size = 512, int anisotropy = 8)
    {
        byte[] pixels;
        lock (Gate)
        {
            if (!Cache.TryGetValue(size, out pixels!))
            {
                Cache[size] = pixels = Build(size);
            }
        }

        return Create(scene, size, pixels, anisotropy);
    }

    /// <summary>Creates the texture from pixels made with <see cref="Build"/>.</summary>
    public static Texture Create(Scene scene, int size, ReadOnlySpan<byte> pixels, int anisotropy = 8)
    {
        ArgumentNullException.ThrowIfNull(scene);
        Texture texture = scene.CreateTexture(size, size, pixels, TextureFormat.Rgba8Unorm);
        texture.SetSampler(WrapMode.Repeat, WrapMode.Repeat, linearFilter: true, mipmaps: true, anisotropy: anisotropy);
        return texture;
    }

    /// <summary>Works the texture out.</summary>
    /// <param name="size">Texels along each side, a power of two.</param>
    /// <param name="foam">Foam of your own, one byte per texel, or nothing for a net of rounded cells.</param>
    public static byte[] Build(int size, ReadOnlySpan<byte> foam = default)
    {
        if (size is < 32 or > 4096 || !BitOperations.IsPow2(size))
        {
            throw new ArgumentOutOfRangeException(nameof(size), "The size must be a power of two between 32 and 4096.");
        }

        if (!foam.IsEmpty && foam.Length != size * size)
        {
            throw new ArgumentException($"The foam needs {size * size} bytes, got {foam.Length}.", nameof(foam));
        }

        byte[] pixels = new byte[size * size * 4];
        Complex32[] noise = WhiteNoise(size);
        Complex32[] slopes = Slopes(noise, size, float.PositiveInfinity);
        Normalize(slopes);
        for (int i = 0; i < slopes.Length; i++)
        {
            pixels[i * 4] = Pack(0.5f + (slopes[i].Re / (2f * SlopeRange)));
            pixels[(i * 4) + 1] = Pack(0.5f + (slopes[i].Im / (2f * SlopeRange)));
        }

        // Light only gathers behind the broad ripples; the fine ones blur it.
        Complex32[] broad = Slopes(noise, size, 15f);
        Normalize(broad);
        float[] light = Caustics(broad, size);
        for (int i = 0; i < light.Length; i++)
        {
            pixels[(i * 4) + 2] = Pack(light[i] * MeanCaustic);
        }

        if (foam.IsEmpty)
        {
            float[] net = FoamNet(size);
            for (int i = 0; i < net.Length; i++)
            {
                pixels[(i * 4) + 3] = Pack(net[i]);
            }
        }
        else
        {
            for (int i = 0; i < foam.Length; i++)
            {
                pixels[(i * 4) + 3] = foam[i];
            }
        }

        return pixels;
    }

    private static byte Pack(float value) => (byte)Math.Clamp((value * 255f) + 0.5f, 0f, 255f);

    private static Complex32[] WhiteNoise(int size)
    {
        Random random = new(20260);
        Complex32[] field = new Complex32[size * size];
        for (int i = 0; i < field.Length; i++)
        {
            float radius = MathF.Sqrt(-2f * MathF.Log(1f - random.NextSingle()));
            field[i] = new Complex32(radius * MathF.Cos(MathF.Tau * random.NextSingle()), 0f);
        }

        Transform(field, size, inverse: false);
        return field;
    }

    /// <summary>
    /// The two slopes of a surface with a wind spectrum, one in the real part and one in the imaginary part: the
    /// transform of a real field stays real, so one pass gives both.
    /// </summary>
    private static Complex32[] Slopes(Complex32[] noise, int size, float cutoff)
    {
        Complex32[] field = new Complex32[noise.Length];
        for (int y = 0; y < size; y++)
        {
            float ky = y <= size / 2 ? y : y - size;
            for (int x = 0; x < size; x++)
            {
                float kx = x <= size / 2 ? x : x - size;
                float k = MathF.Sqrt((kx * kx) + (ky * ky));
                if (k < 2f || x == size / 2 || y == size / 2)
                {
                    // Anything longer would show as a repeat.
                    continue;
                }

                float along = kx / k;
                float spread = 0.35f + (0.65f * along * along);
                float amplitude = spread * MathF.Pow(k, -1.85f) * (1f - MathF.Exp(-k * k / 14f));
                if (float.IsFinite(cutoff))
                {
                    amplitude *= MathF.Exp(-(k * k) / (cutoff * cutoff));
                }

                Complex32 h = noise[(y * size) + x];
                // i * kx * h  +  i * (i * ky * h)
                field[(y * size) + x] = new Complex32((-kx * h.Im) - (ky * h.Re), (kx * h.Re) - (ky * h.Im)) * amplitude;
            }
        }

        Transform(field, size, inverse: true);
        return field;
    }

    private static void Normalize(Complex32[] slopes)
    {
        double sum = 0;
        foreach (Complex32 s in slopes)
        {
            sum += (s.Re * s.Re) + (s.Im * s.Im);
        }

        float scale = 1f / MathF.Max((float)Math.Sqrt(sum / (2.0 * slopes.Length)), 1e-12f);
        for (int i = 0; i < slopes.Length; i++)
        {
            slopes[i] *= scale;
        }
    }

    /// <summary>Drops light through every texel, bent by its slope, and counts where it lands. 1 is the mean.</summary>
    private static float[] Caustics(Complex32[] slopes, int size)
    {
        float[] light = new float[size * size];
        float bend = size * 0.013f;
        const int rays = 2;
        for (int y = 0; y < size * rays; y++)
        {
            for (int x = 0; x < size * rays; x++)
            {
                float px = (x + 0.5f) / rays, py = (y + 0.5f) / rays;
                Complex32 s = slopes[((int)py * size) + (int)px];
                Splat(light, size, px + (s.Re * bend), py + (s.Im * bend), 1f / (rays * rays));
            }
        }

        return light;
    }

    private static void Splat(float[] field, int size, float x, float y, float amount)
    {
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        int mask = size - 1;
        int x1 = (x0 + 1) & mask, y1 = (y0 + 1) & mask;
        x0 &= mask;
        y0 &= mask;
        field[(y0 * size) + x0] += amount * (1f - fx) * (1f - fy);
        field[(y0 * size) + x1] += amount * fx * (1f - fy);
        field[(y1 * size) + x0] += amount * (1f - fx) * fy;
        field[(y1 * size) + x1] += amount * fx * fy;
    }

    /// <summary>Rounded cells of several sizes. What is left between them is where foam lasts.</summary>
    private static float[] FoamNet(int size)
    {
        float[] value = new float[size * size];
        (int Cells, float Weight)[] layers = [(7, 1f), (17, 0.82f), (41, 0.62f)];
        Vector2[][] centers = [.. layers.Select((layer, i) => Centers(layer.Cells, 77 + i))];
        Parallel.For(0, size, y =>
        {
            for (int x = 0; x < size; x++)
            {
                float best = 0f;
                for (int i = 0; i < layers.Length; i++)
                {
                    float gap = Gap(centers[i], layers[i].Cells, (x + 0.5f) / size, (y + 0.5f) / size);
                    best = MathF.Max(best, MathF.Exp(-gap * 5.5f) * layers[i].Weight);
                }

                value[(y * size) + x] = best;
            }
        });

        // Every density should cover its share of the water, so spread the values evenly.
        int[] order = [.. Enumerable.Range(0, value.Length)];
        float[] keys = [.. value];
        Array.Sort(keys, order);
        for (int i = 0; i < order.Length; i++)
        {
            value[order[i]] = i / (float)(order.Length - 1);
        }

        return value;
    }

    private static Vector2[] Centers(int cells, int seed)
    {
        Random random = new(seed);
        Vector2[] centers = new Vector2[cells * cells];
        for (int i = 0; i < centers.Length; i++)
        {
            centers[i] = new Vector2(random.NextSingle(), random.NextSingle());
        }

        return centers;
    }

    /// <summary>Distance to the second nearest centre less that to the nearest, in cells: 0 on the border.</summary>
    private static float Gap(Vector2[] centers, int cells, float u, float v)
    {
        float x = u * cells, y = v * cells;
        int cx = (int)x, cy = (int)y;
        float first = float.MaxValue, second = float.MaxValue;
        for (int j = -2; j <= 2; j++)
        {
            for (int i = -2; i <= 2; i++)
            {
                int gx = (cx + i + cells) % cells, gy = (cy + j + cells) % cells;
                Vector2 center = centers[(gy * cells) + gx];
                float dx = cx + i + center.X - x, dy = cy + j + center.Y - y;
                float distance = MathF.Sqrt((dx * dx) + (dy * dy));
                if (distance < first)
                {
                    (second, first) = (first, distance);
                }
                else if (distance < second)
                {
                    second = distance;
                }
            }
        }

        return second - first;
    }

    private static void Transform(Complex32[] field, int size, bool inverse)
    {
        Complex32[] turns = new Complex32[size / 2];
        for (int i = 0; i < turns.Length; i++)
        {
            float angle = (inverse ? MathF.Tau : -MathF.Tau) * i / size;
            turns[i] = new Complex32(MathF.Cos(angle), MathF.Sin(angle));
        }

        Parallel.For(0, size, y => Line(field.AsSpan(y * size, size), turns));
        Parallel.For(0, size, x =>
        {
            Complex32[] column = new Complex32[size];
            for (int y = 0; y < size; y++)
            {
                column[y] = field[(y * size) + x];
            }

            Line(column, turns);
            for (int y = 0; y < size; y++)
            {
                field[(y * size) + x] = column[y];
            }
        });
    }

    private static void Line(Span<Complex32> a, Complex32[] turns)
    {
        int n = a.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1)
            {
                j ^= bit;
            }

            j ^= bit;
            if (i < j)
            {
                (a[i], a[j]) = (a[j], a[i]);
            }
        }

        for (int length = 2; length <= n; length <<= 1)
        {
            int half = length / 2, stride = n / length;
            for (int start = 0; start < n; start += length)
            {
                for (int k = 0; k < half; k++)
                {
                    Complex32 even = a[start + k];
                    Complex32 odd = a[start + k + half] * turns[k * stride];
                    a[start + k] = even + odd;
                    a[start + k + half] = even - odd;
                }
            }
        }
    }

    private readonly record struct Complex32(float Re, float Im)
    {
        public static Complex32 operator +(Complex32 a, Complex32 b) => new(a.Re + b.Re, a.Im + b.Im);

        public static Complex32 operator -(Complex32 a, Complex32 b) => new(a.Re - b.Re, a.Im - b.Im);

        public static Complex32 operator *(Complex32 a, Complex32 b) => new((a.Re * b.Re) - (a.Im * b.Im), (a.Re * b.Im) + (a.Im * b.Re));

        public static Complex32 operator *(Complex32 a, float s) => new(a.Re * s, a.Im * s);
    }
}

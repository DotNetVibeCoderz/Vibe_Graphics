using System.Numerics;

namespace ThreeNet.Effects;

/// <summary>What the sky looks like, for <see cref="SkyBaker"/>. Colours are linear.</summary>
public readonly record struct SkyRecipe
{
    /// <summary>Direction towards the sun.</summary>
    public Vector3 SunDirection { get; init; }

    public Vector3 Zenith { get; init; }

    public Vector3 Horizon { get; init; }

    /// <summary>Colour of the glow around the sun.</summary>
    public Vector3 SunGlow { get; init; }

    /// <summary>Colour the sky takes under the horizon, which water mirrors at a glancing angle.</summary>
    public Vector3 Ground { get; init; }

    /// <summary>Sunlit side of the clouds.</summary>
    public Vector3 CloudLight { get; init; }

    /// <summary>Shaded side of the clouds.</summary>
    public Vector3 CloudShade { get; init; }

    /// <summary>0 is clear, 1 overcast.</summary>
    public float Coverage { get; init; }

    /// <summary>How sharply the clouds are cut out: 0.1 is cumulus, 0.6 a veil.</summary>
    public float Softness { get; init; }

    /// <summary>Brightness of the stars, 0 by day.</summary>
    public float Stars { get; init; }

    /// <summary>Changes the clouds and nothing else.</summary>
    public int Seed { get; init; }

    /// <summary>A fair weather tropical noon.</summary>
    public static SkyRecipe Tropical => new()
    {
        SunDirection = Vector3.Normalize(new Vector3(0.35f, 0.75f, -0.5f)),
        Zenith = new Vector3(0.045f, 0.17f, 0.50f),
        Horizon = new Vector3(0.50f, 0.68f, 0.86f),
        SunGlow = new Vector3(1.0f, 0.86f, 0.62f),
        Ground = new Vector3(0.12f, 0.24f, 0.32f),
        CloudLight = new Vector3(1.25f, 1.22f, 1.16f),
        CloudShade = new Vector3(0.46f, 0.53f, 0.64f),
        Coverage = 0.42f,
        Softness = 0.22f,
        Seed = 11,
    };
}

/// <summary>
/// Paints a sky into an equirectangular map once, instead of evaluating it for
/// every pixel of every frame.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="SkyMode.Procedural"/> is convenient and animates, but image based
/// lighting then evaluates that sky - clouds and all - twice for every lit
/// pixel. On a desktop card nobody notices. On integrated graphics it can cost
/// more than the rest of the frame. A baked map is one texture fetch, and since
/// it is only painted when the weather changes it can afford clouds that shade
/// themselves.
/// </para>
/// <para>
/// The map is 8 bit sRGB with a dither, not float: that filters on every
/// adapter, phones included. Brightness over 1 is recovered with
/// <see cref="Range"/>, which <see cref="Apply"/> puts into the environment.
/// </para>
/// </remarks>
public static class SkyBaker
{
    /// <summary>The radiance a white texel stands for.</summary>
    public const float Range = 1.6f;

    /// <summary>Bakes the recipe and makes it the scene's sky and its image based light.</summary>
    /// <returns>The map. Destroy the previous one when baking again.</returns>
    public static Texture Apply(Scene scene, in SkyRecipe recipe, int width = 2048, float intensity = 1f)
    {
        ArgumentNullException.ThrowIfNull(scene);
        width = Math.Clamp(width, 64, 8192);
        Texture map = scene.CreateTexture(width, width / 2, Paint(recipe, width));
        map.SetSampler(WrapMode.Repeat, WrapMode.ClampToEdge, linearFilter: true, mipmaps: true, anisotropy: 1);
        scene.Environment = scene.Environment with
        {
            Sky = SkyMode.Texture,
            EnvironmentMap = map,
            EnvironmentIntensity = Range * intensity,
            SkyIntensity = 1f,
            SkyRotation = 0f,
            SunDirection = recipe.SunDirection,
        };
        return map;
    }

    /// <summary>Paints the map: RGBA, 8 bit sRGB, twice as wide as it is high.</summary>
    public static byte[] Paint(SkyRecipe recipe, int width)
    {
        int height = width / 2;
        byte[] pixels = new byte[width * height * 4];
        Vector3 sun = Vector3.Normalize(recipe.SunDirection);
        Vector2 offset = new((recipe.Seed * 17.31f) % 97f, (recipe.Seed * 7.77f) % 89f);

        Parallel.For(0, height, y =>
        {
            float polar = (y + 0.5f) / height * MathF.PI;
            (float sinPolar, float cosPolar) = MathF.SinCos(polar);
            for (int x = 0; x < width; x++)
            {
                // The inverse of sample_environment: u = atan2(z, x) / 2pi + 0.5.
                float azimuth = (((x + 0.5f) / width) - 0.5f) * MathF.Tau;
                (float sinAzimuth, float cosAzimuth) = MathF.SinCos(azimuth);
                Vector3 direction = new(sinPolar * cosAzimuth, cosPolar, sinPolar * sinAzimuth);
                Vector3 color = Radiance(recipe, sun, offset, direction, x, y);

                int i = ((y * width) + x) * 4;
                // Triangular dither: an 8 bit gradient over half the sky bands otherwise.
                float dither = (Hash(x, y, 1) + Hash(x, y, 2) - 1f) * 0.9f;
                pixels[i] = Encode(color.X, dither);
                pixels[i + 1] = Encode(color.Y, dither);
                pixels[i + 2] = Encode(color.Z, dither);
                pixels[i + 3] = 255;
            }
        });

        return pixels;
    }

    private static Vector3 Radiance(in SkyRecipe recipe, Vector3 sun, Vector2 offset, Vector3 direction, int px, int py)
    {
        float up = direction.Y;
        float sunDot = Math.Clamp(Vector3.Dot(direction, sun), 0f, 1f);
        float horizon = MathF.Pow(1f - Math.Clamp(up, 0f, 1f), 3.6f);
        Vector3 color = Vector3.Lerp(recipe.Zenith, recipe.Horizon, horizon);

        // The haze lights up towards the sun, more so when the sun is low.
        float low = 1f - Math.Clamp(sun.Y * 1.8f, 0f, 1f);
        color += recipe.SunGlow * ((MathF.Pow(sunDot, 6f) * (0.10f + (0.32f * low) * (0.3f + (0.7f * horizon)))) + (MathF.Pow(sunDot, 60f) * 0.45f));
        color += recipe.SunGlow * (SmoothStep(0.99935f, 0.9998f, sunDot) * 6f);

        if (recipe.Stars > 0f && up > 0.02f)
        {
            float star = Hash(px / 2, py / 2, 7);
            if (star > 0.9985f)
            {
                color += new Vector3(0.85f, 0.9f, 1f) * (recipe.Stars * (star - 0.9985f) * 700f);
            }
        }

        if (up > 0f && recipe.Coverage > 0.01f)
        {
            // A flat layer seen from below: distant clouds crowd together.
            float stretch = 1f / (up + 0.11f);
            Vector2 p = (new Vector2(direction.X, direction.Z) * stretch * 1.15f) + offset;
            float density = Fbm(p);
            float edge = 1f - recipe.Coverage;
            float softness = MathF.Max(recipe.Softness, 0.02f);
            float cover = SmoothStep(edge, edge + softness, density);
            if (cover > 0.002f)
            {
                // How much cloud stands between here and the sun decides which
                // side is lit, and the belly of a thick one goes grey.
                Vector2 towards = new Vector2(sun.X, sun.Z) * 0.16f;
                float shadow = Fbm(p + towards);
                float lit = Math.Clamp(0.62f + ((density - shadow) * 3.4f) - (SmoothStep(edge + softness, 1.05f, density) * 0.42f), 0f, 1f);
                Vector3 cloud = Vector3.Lerp(recipe.CloudShade, recipe.CloudLight, lit);
                // Thin edges near the sun carry its light.
                cloud += recipe.SunGlow * (MathF.Pow(sunDot, 10f) * (1f - (cover * 0.7f)) * 0.8f);
                float fade = SmoothStep(0.0f, 0.16f, up);
                Vector3 far = Vector3.Lerp(recipe.Horizon, cloud, 0.35f + (0.65f * fade));
                color = Vector3.Lerp(color, far, cover * (0.25f + (0.75f * fade)));
            }
        }

        if (up < 0f)
        {
            color = Vector3.Lerp(color, recipe.Ground, SmoothStep(0f, 0.22f, -up));
        }

        return color;
    }

    private static float Fbm(Vector2 p)
    {
        float sum = 0f, amplitude = 0.5f, total = 0f;
        for (int i = 0; i < 6; i++)
        {
            sum += Value(p) * amplitude;
            total += amplitude;
            amplitude *= 0.52f;
            // Turned as well as scaled, so the lattice does not line up with itself.
            p = new Vector2((p.X * 1.62f) - (p.Y * 1.18f), (p.X * 1.18f) + (p.Y * 1.62f)) + new Vector2(3.1f, 1.7f);
        }

        return sum / total;
    }

    private static float Value(Vector2 p)
    {
        int ix = (int)MathF.Floor(p.X);
        int iy = (int)MathF.Floor(p.Y);
        float fx = p.X - ix;
        float fy = p.Y - iy;
        fx = fx * fx * (3f - (2f * fx));
        fy = fy * fy * (3f - (2f * fy));
        float top = Hash(ix, iy, 0) + ((Hash(ix + 1, iy, 0) - Hash(ix, iy, 0)) * fx);
        float bottom = Hash(ix, iy + 1, 0) + ((Hash(ix + 1, iy + 1, 0) - Hash(ix, iy + 1, 0)) * fx);
        return top + ((bottom - top) * fy);
    }

    private static float Hash(int x, int y, int seed)
    {
        uint h = ((uint)x * 374761393u) + ((uint)y * 668265263u) + ((uint)seed * 2147483647u);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xFFFFFF) / 16777215f;
    }

    private static float SmoothStep(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / (to - from), 0f, 1f);
        return t * t * (3f - (2f * t));
    }

    private static byte Encode(float linear, float dither)
    {
        float value = Math.Clamp(linear / Range, 0f, 1f);
        float srgb = value <= 0.0031308f ? value * 12.92f : (1.055f * MathF.Pow(value, 1f / 2.4f)) - 0.055f;
        return (byte)Math.Clamp((srgb * 255f) + 0.5f + dither, 0f, 255f);
    }
}

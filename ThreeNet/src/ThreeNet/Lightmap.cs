using ThreeNet.Interop;

namespace ThreeNet;

/// <summary>
/// Settings for CPU raytraced lightmap baking (<see cref="Scene.BakeLightmap"/>),
/// precomputing direct shadows, ambient occlusion and multi-bounce diffuse
/// global illumination into a texture for fast runtime playback.
/// </summary>
public struct LightmapOptions
{
    /// <summary>Lightmap texture width in pixels (8-2048).</summary>
    public int Width;
    /// <summary>Lightmap texture height in pixels (8-2048).</summary>
    public int Height;
    /// <summary>Indirect GI / soft-shadow samples per texel (1-512).</summary>
    public int Samples;
    /// <summary>Multi-bounce diffuse global illumination depth (0-4).</summary>
    public int Bounces;
    /// <summary>Bake direct scene lights and raytraced shadows.</summary>
    public bool DirectLighting;
    /// <summary>Modulate ambient/hemisphere light with raytraced ambient occlusion.</summary>
    public bool AmbientOcclusion;
    /// <summary>Maximum occlusion ray distance in world units.</summary>
    public float AoDistance;
    /// <summary>Angular light softness for baked soft shadows (0 = hard).</summary>
    public float ShadowSoftness;
    /// <summary>Edge gutter dilation passes to prevent UV seam bleeding.</summary>
    public int DilationPixels;
    /// <summary>Store HDR <see cref="TextureFormat.Rgba32Float"/> irradiance when true, sRGB 8-bit when false.</summary>
    public bool Hdr;

    public static LightmapOptions Default => new();

    public LightmapOptions()
    {
        Width = 256;
        Height = 256;
        Samples = 32;
        Bounces = 2;
        DirectLighting = true;
        AmbientOcclusion = true;
        AoDistance = 2.5f;
        ShadowSoftness = 0.04f;
        DilationPixels = 4;
        Hdr = true;
    }

    internal NativeLightmapDesc ToNative() => new()
    {
        Width = (uint)Math.Clamp(Width, 8, 2048),
        Height = (uint)Math.Clamp(Height, 8, 2048),
        Samples = (uint)Math.Clamp(Samples, 1, 512),
        Bounces = (uint)Math.Clamp(Bounces, 0, 4),
        DirectLighting = DirectLighting ? 1 : 0,
        AmbientOcclusion = AmbientOcclusion ? 1 : 0,
        AoDistance = AoDistance,
        ShadowSoftness = ShadowSoftness,
        DilationPixels = (uint)Math.Clamp(DilationPixels, 0, 16),
        Hdr = Hdr ? 1 : 0,
    };
}

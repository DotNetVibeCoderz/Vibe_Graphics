using System.Numerics;
using ThreeNet.Interop;

namespace ThreeNet;

/// <summary>
/// A local reflection probe attached to a scene <see cref="Node"/>. Captures
/// a cube map of the surroundings for cheap local reflections (with optional
/// parallax box projection) and acts as a fallback when screen-space
/// reflections (SSR) miss or exit the viewport.
/// </summary>
public struct ReflectionProbe
{
    /// <summary>Cube map texture holding the baked reflection environment.</summary>
    public Texture? Texture;
    /// <summary>Half-extents of the probe influence and box-projection volume.</summary>
    public Vector3 BoxExtents;
    /// <summary>Reflection brightness multiplier.</summary>
    public float Intensity;
    /// <summary>Soft falloff band near the boundary of the influence box, in world units.</summary>
    public float BlendDistance;
    /// <summary>
    /// Intersects reflection rays against the probe box so indoor walls and
    /// floors reflect with accurate parallax instead of projecting to infinity.
    /// </summary>
    public bool BoxProjection;
    public bool Enabled;

    public static ReflectionProbe Default => new();

    public ReflectionProbe()
    {
        Texture = null;
        BoxExtents = new Vector3(10f, 10f, 10f);
        Intensity = 1f;
        BlendDistance = 1f;
        BoxProjection = true;
        Enabled = true;
    }

    internal NativeReflectionProbeDesc ToNative() => new()
    {
        Texture = Texture?.Id ?? 0,
        BoxExtents = BoxExtents,
        Intensity = Intensity,
        BlendDistance = BlendDistance,
        BoxProjection = BoxProjection ? 1 : 0,
        Enabled = Enabled ? 1 : 0,
    };

    internal static ReflectionProbe FromNative(Scene scene, in NativeReflectionProbeDesc desc) => new()
    {
        Texture = desc.Texture == 0 ? null : new Texture(scene, desc.Texture),
        BoxExtents = desc.BoxExtents,
        Intensity = desc.Intensity,
        BlendDistance = desc.BlendDistance,
        BoxProjection = desc.BoxProjection != 0,
        Enabled = desc.Enabled != 0,
    };
}

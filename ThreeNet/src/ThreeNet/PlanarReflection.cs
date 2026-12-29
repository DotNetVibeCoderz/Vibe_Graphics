using System.Numerics;
using ThreeNet.Interop;

namespace ThreeNet;

/// <summary>
/// A real-time planar reflection plane attached to a scene <see cref="Node"/>
/// (mirror, calm lake, polished showroom floor). Re-renders the scene from the
/// mirrored camera viewpoint so objects outside the screen frustum still reflect
/// accurately, at the cost of an extra scene render pass.
/// </summary>
public struct PlanarReflection
{
    /// <summary>
    /// Plane normal in the node's local space. Use <see cref="Vector3.UnitY"/>
    /// for horizontal XZ water/floors, or <see cref="Vector3.UnitZ"/> for
    /// Three.Net's built-in <c>PlaneGeometry</c> / <c>CircleGeometry</c>.
    /// </summary>
    public Vector3 Normal;
    /// <summary>Reflection target resolution relative to the main render size (0.25 to 1.0).</summary>
    public float ResolutionScale;
    /// <summary>Reflection brightness multiplier (0 to 2).</summary>
    public float Intensity;
    /// <summary>
    /// UV distortion driven by surface normal ripples (0 for flat glass mirrors,
    /// 0.015 to 0.06 for calm rippled water).
    /// </summary>
    public float Distortion;
    /// <summary>Small normal-direction offset on the reflection clip plane to prevent shoreline seams.</summary>
    public float ClipBias;
    /// <summary>Surface roughness above which planar reflections smoothly fade out.</summary>
    public float MaxRoughness;
    /// <summary>Maximum world-space distance from the plane that receives the planar reflection.</summary>
    public float PlaneTolerance;
    public bool Enabled;

    public static PlanarReflection Default => new();

    /// <summary>Horizontal calm-water or floor reflector (local <c>+Y</c> normal).</summary>
    public static PlanarReflection Horizontal(
        float intensity = 1f,
        float resolutionScale = 0.5f,
        float distortion = 0.02f) => Default with
    {
        Normal = Vector3.UnitY,
        Intensity = intensity,
        ResolutionScale = resolutionScale,
        Distortion = distortion,
    };

    /// <summary>Mirror plane aligned with local <c>+Z</c> (matches <see cref="Scene.CreatePlaneGeometry"/> and <see cref="Scene.CreateCircleGeometry"/>).</summary>
    public static PlanarReflection PlaneZ(
        float intensity = 1f,
        float resolutionScale = 0.5f,
        float distortion = 0f) => Default with
    {
        Normal = Vector3.UnitZ,
        Intensity = intensity,
        ResolutionScale = resolutionScale,
        Distortion = distortion,
    };

    public PlanarReflection()
    {
        Normal = Vector3.UnitY;
        ResolutionScale = 0.5f;
        Intensity = 1f;
        Distortion = 0.02f;
        ClipBias = 0.02f;
        MaxRoughness = 0.45f;
        PlaneTolerance = 0.35f;
        Enabled = true;
    }

    internal NativePlanarReflectionDesc ToNative() => new()
    {
        Normal = Normal,
        ResolutionScale = Math.Clamp(ResolutionScale, 0.25f, 1f),
        Intensity = Math.Clamp(Intensity, 0f, 2f),
        Distortion = Math.Clamp(Distortion, 0f, 0.25f),
        ClipBias = ClipBias,
        MaxRoughness = Math.Clamp(MaxRoughness, 0.02f, 1f),
        PlaneTolerance = Math.Clamp(PlaneTolerance, 0.01f, 20f),
        Enabled = Enabled ? 1 : 0,
    };

    internal static PlanarReflection FromNative(in NativePlanarReflectionDesc desc) => new()
    {
        Normal = desc.Normal,
        ResolutionScale = desc.ResolutionScale,
        Intensity = desc.Intensity,
        Distortion = desc.Distortion,
        ClipBias = desc.ClipBias,
        MaxRoughness = desc.MaxRoughness,
        PlaneTolerance = desc.PlaneTolerance,
        Enabled = desc.Enabled != 0,
    };
}

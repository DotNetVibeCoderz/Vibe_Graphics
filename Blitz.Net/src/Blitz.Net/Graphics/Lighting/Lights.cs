using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics.Lighting;

/// <summary>Base class for 2D lights. Positions are in world space.</summary>
public abstract class Light2D
{
    public Vector2 Position { get; set; }
    public Color Color { get; set; } = Color.White;
    /// <summary>Brightness multiplier. Values above 1 over-expose the scene (HDR-style) and feed bloom.</summary>
    public float Intensity { get; set; } = 1f;
    public bool Enabled { get; set; } = true;
    public bool CastShadows { get; set; } = true;
}

/// <summary>Omnidirectional light with smooth falloff to zero at <see cref="Radius"/>.</summary>
public sealed class PointLight2D : Light2D
{
    public float Radius { get; set; } = 160f;
    /// <summary>Falloff exponent: 1 is linear, 2 (default) is a natural-looking quadratic.</summary>
    public float Falloff { get; set; } = 2f;

    /// <summary>Optional flicker amount (0..1) for torches; animated by <see cref="LightingSystem.Update"/>.</summary>
    public float Flicker { get; set; }
    internal float FlickerValue = 1f;
}

/// <summary>Cone light pointing along <see cref="Direction"/> (radians).</summary>
public sealed class SpotLight2D : Light2D
{
    public float Radius { get; set; } = 240f;
    public float Direction { get; set; }
    /// <summary>Full cone angle in radians.</summary>
    public float ConeAngle { get; set; } = MathF.PI / 3f;
    /// <summary>Fraction of the cone (0..1) over which the edge fades.</summary>
    public float EdgeSoftness { get; set; } = 0.35f;
    public float Falloff { get; set; } = 1.5f;
}

/// <summary>
/// Global light from a direction, like the sun or moon. It lights everything uniformly (added to the
/// ambient term); it does not cast shadows.
/// </summary>
public sealed class DirectionalLight2D : Light2D
{
    public float Direction { get; set; } = MathF.PI / 2;
}

/// <summary>A line segment that blocks light, in world space.</summary>
public readonly record struct Occluder(Vector2 A, Vector2 B);

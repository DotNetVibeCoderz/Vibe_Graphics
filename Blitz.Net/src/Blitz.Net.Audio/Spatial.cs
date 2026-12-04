using System.Numerics;

namespace Blitz.Net.Audio;

/// <summary>How a spatial voice gets quieter with distance.</summary>
public enum AttenuationModel
{
    /// <summary>No distance attenuation (panning only).</summary>
    None,
    /// <summary>
    /// Physically inspired inverse distance: <c>min / (min + rolloff * (d - min))</c>. Never fully silent, sounds the
    /// most natural; clamped to zero beyond MaxDistance so far sources can be culled.
    /// </summary>
    Inverse,
    /// <summary>Linear fade from 1 at MinDistance to 0 at MaxDistance; predictable for gameplay tuning.</summary>
    Linear,
    /// <summary>Exponential: <c>(d / min) ^ -rolloff</c>, clamped to zero beyond MaxDistance.</summary>
    Exponential,
}

/// <summary>Distance settings for a spatial voice.</summary>
public struct SpatialSettings
{
    /// <summary>Attenuation curve.</summary>
    public AttenuationModel Model;
    /// <summary>Distance within which the sound plays at full volume.</summary>
    public float MinDistance;
    /// <summary>Distance at/after which the sound is silent (Linear) or culled (Inverse/Exponential).</summary>
    public float MaxDistance;
    /// <summary>Rolloff factor for Inverse/Exponential.</summary>
    public float Rolloff;
    /// <summary>0 = always centred, 1 = full panning from the listener-relative direction.</summary>
    public float PanStrength;

    /// <summary>Sensible defaults for a 2D game measured in pixels.</summary>
    public static SpatialSettings Default => new() { Model = AttenuationModel.Inverse, MinDistance = 64f, MaxDistance = 2000f, Rolloff = 1f, PanStrength = 1f };

    /// <summary>Gain (0..1) at <paramref name="distance"/>; monotonically non-increasing in distance.</summary>
    public readonly float Attenuation(float distance) => SpatialMath.Attenuation(Model, distance, MinDistance, MaxDistance, Rolloff);
}

/// <summary>The "ears" of the scene. Positions are in world units (2D, matching the engine's world space).</summary>
public sealed class AudioListener
{
    private volatile float _x, _y;

    /// <summary>World position. Update once per frame from the camera or the player.</summary>
    public Vector2 Position
    {
        get => new(_x, _y);
        set { _x = value.X; _y = value.Y; }
    }
}

/// <summary>Pure functions behind spatial audio (exposed for tests and custom sources).</summary>
public static class SpatialMath
{
    /// <summary>Distance attenuation gain in [0, 1].</summary>
    public static float Attenuation(AttenuationModel model, float distance, float minDistance, float maxDistance, float rolloff)
    {
        minDistance = MathF.Max(minDistance, 1e-4f);
        maxDistance = MathF.Max(maxDistance, minDistance);
        if (distance <= minDistance) return 1f;
        switch (model)
        {
            case AttenuationModel.None:
                return 1f;
            case AttenuationModel.Linear:
                return Math.Clamp(1f - (distance - minDistance) / MathF.Max(maxDistance - minDistance, 1e-4f), 0f, 1f);
            case AttenuationModel.Inverse:
                if (distance >= maxDistance) return 0f;
                return minDistance / (minDistance + MathF.Max(rolloff, 0f) * (distance - minDistance));
            case AttenuationModel.Exponential:
                if (distance >= maxDistance) return 0f;
                return MathF.Pow(distance / minDistance, -MathF.Max(rolloff, 0f));
            default:
                return 1f;
        }
    }

    /// <summary>
    /// Pan in [-1, 1] for a source at <paramref name="source"/> heard from <paramref name="listener"/>. Uses the sine of
    /// the horizontal angle, softened inside MinDistance so a source passing through the listener does not snap
    /// from hard left to hard right.
    /// </summary>
    public static float Pan(Vector2 listener, Vector2 source, float minDistance, float strength)
    {
        float dx = source.X - listener.X;
        float dist = Vector2.Distance(listener, source);
        float denom = MathF.Max(dist, MathF.Max(minDistance, 1e-4f));
        return Math.Clamp(dx / denom * strength, -1f, 1f);
    }
}

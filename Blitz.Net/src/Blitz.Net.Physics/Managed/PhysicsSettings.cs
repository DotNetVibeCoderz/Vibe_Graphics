namespace Blitz.Net.Physics;

/// <summary>
/// Tuning for <see cref="ManagedPhysicsWorld"/>. Defaults assume a pixel world with roughly 100 units per
/// meter (gravity 980): the Box2D tolerances, which are tuned for meters, are scaled accordingly. Use
/// <see cref="ForUnitsPerMeter"/> for other scales.
/// </summary>
public sealed class PhysicsSettings
{
    /// <summary>Velocity (impulse) iterations per sub-step. 8 is Box2D's recommendation.</summary>
    public int VelocityIterations { get; set; } = 8;
    /// <summary>Position correction iterations per sub-step.</summary>
    public int PositionIterations { get; set; } = 3;
    /// <summary>Sub-steps per <see cref="IPhysicsWorld.Step"/>.</summary>
    public int SubSteps { get; set; } = 1;
    /// <summary>Reuse last frame's impulses as a starting guess. Essential for stable stacking.</summary>
    public bool WarmStarting { get; set; } = true;

    /// <summary>Allowed penetration; keeps contacts persistent instead of flickering. World units.</summary>
    public float LinearSlop { get; set; } = 0.25f;
    /// <summary>Angular tolerance (radians).</summary>
    public float AngularSlop { get; set; } = 2f / 180f * MathF.PI;
    /// <summary>Fraction of the remaining overlap fixed per position iteration.</summary>
    public float Baumgarte { get; set; } = 0.2f;
    /// <summary>Largest position correction per iteration (prevents overshoot). World units.</summary>
    public float MaxLinearCorrection { get; set; } = 20f;
    /// <summary>Approach speeds below this do not bounce (avoids jitter on resting bodies). Units/s.</summary>
    public float RestitutionThreshold { get; set; } = 60f;
    /// <summary>Largest movement per sub-step (a safety clamp). World units.</summary>
    public float MaxTranslation { get; set; } = 400f;
    /// <summary>Largest rotation per sub-step (radians).</summary>
    public float MaxRotation { get; set; } = 0.5f * MathF.PI;
    /// <summary>Fat AABB margin of the broad phase. World units.</summary>
    public float AabbMargin { get; set; } = 8f;

    /// <summary>Settings scaled for a world with <paramref name="unitsPerMeter"/> length units per meter.</summary>
    public static PhysicsSettings ForUnitsPerMeter(float unitsPerMeter) => new()
    {
        LinearSlop = 0.0025f * unitsPerMeter,
        MaxLinearCorrection = 0.2f * unitsPerMeter,
        RestitutionThreshold = 0.6f * unitsPerMeter,
        MaxTranslation = 4f * unitsPerMeter,
        AabbMargin = 0.08f * unitsPerMeter,
    };
}

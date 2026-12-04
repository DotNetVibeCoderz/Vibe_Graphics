using System.Numerics;
using System.Runtime.CompilerServices;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Behavior;

/// <summary>A circular obstacle for <see cref="Steering.ObstacleAvoidance"/>.</summary>
public readonly record struct CircleObstacle(Vector2 Center, float Radius);

/// <summary>Per-agent state for <see cref="Steering.Wander"/>.</summary>
public struct WanderState
{
    /// <summary>Current angle of the wander target on the wander circle (radians).</summary>
    public float Angle;
}

/// <summary>
/// Minimal point-mass agent for steering: integrate the summed steering force with
/// <see cref="Integrate"/>. Plain struct so arrays of thousands stay cache-friendly.
/// </summary>
public struct SteeringAgent
{
    public Vector2 Position;
    public Vector2 Velocity;
    public float MaxSpeed;
    public float MaxForce;
    public float Mass;

    public SteeringAgent(Vector2 position, float maxSpeed = 100f, float maxForce = 200f)
    {
        Position = position; Velocity = Vector2.Zero; MaxSpeed = maxSpeed; MaxForce = maxForce; Mass = 1f;
    }

    /// <summary>Applies a steering force (clamped to MaxForce) for <paramref name="dt"/> seconds, clamping speed.</summary>
    public void Integrate(Vector2 force, float dt)
    {
        force = MathB.ClampLength(force, MaxForce);
        Velocity = MathB.ClampLength(Velocity + force / MathF.Max(Mass, 1e-4f) * dt, MaxSpeed);
        Position += Velocity * dt;
    }

    /// <summary>Unit heading (or zero when standing still).</summary>
    public readonly Vector2 Heading => Velocity.LengthSquared() > 1e-8f ? Vector2.Normalize(Velocity) : Vector2.Zero;
}

/// <summary>
/// Classic Reynolds steering behaviours. Every function returns a steering <em>force</em> (desired velocity
/// minus current velocity, or a weighted push); sum the forces you want and pass them to
/// <see cref="SteeringAgent.Integrate"/>. All functions are pure and allocation-free.
/// </summary>
public static class Steering
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector2 SafeNormalize(Vector2 v)
    {
        float l = v.LengthSquared();
        return l > 1e-12f ? v / MathF.Sqrt(l) : Vector2.Zero;
    }

    /// <summary>Full speed towards the target.</summary>
    public static Vector2 Seek(Vector2 position, Vector2 velocity, Vector2 target, float maxSpeed) =>
        SafeNormalize(target - position) * maxSpeed - velocity;

    /// <summary>Full speed away from the threat; zero when farther than <paramref name="panicDistance"/> (if positive).</summary>
    public static Vector2 Flee(Vector2 position, Vector2 velocity, Vector2 threat, float maxSpeed, float panicDistance = 0f)
    {
        var away = position - threat;
        if (panicDistance > 0 && away.LengthSquared() > panicDistance * panicDistance) return Vector2.Zero;
        return SafeNormalize(away) * maxSpeed - velocity;
    }

    /// <summary>Seek that slows down linearly inside <paramref name="slowingRadius"/> and stops on the target.</summary>
    public static Vector2 Arrive(Vector2 position, Vector2 velocity, Vector2 target, float maxSpeed, float slowingRadius)
    {
        var toTarget = target - position;
        float dist = toTarget.Length();
        if (dist < 1e-4f) return -velocity;
        float speed = dist < slowingRadius ? maxSpeed * dist / slowingRadius : maxSpeed;
        return toTarget / dist * speed - velocity;
    }

    /// <summary>
    /// Seeks a point on a circle projected ahead of the agent whose angle jitters each call: smooth random wandering.
    /// </summary>
    public static Vector2 Wander(Vector2 velocity, ref WanderState state, ref FastRandom rng, float maxSpeed,
        float circleDistance = 40f, float circleRadius = 20f, float angleJitter = 0.6f)
    {
        state.Angle += (rng.NextFloat() * 2f - 1f) * angleJitter;
        var heading = SafeNormalize(velocity);
        if (heading == Vector2.Zero) heading = MathB.FromAngle(state.Angle);
        var circleCenter = heading * circleDistance;
        var displacement = MathB.FromAngle(state.Angle, circleRadius);
        return SafeNormalize(circleCenter + displacement) * maxSpeed - velocity;
    }

    /// <summary>Seeks where the target will be, predicting with its velocity over the time needed to reach it.</summary>
    public static Vector2 Pursue(Vector2 position, Vector2 velocity, Vector2 targetPosition, Vector2 targetVelocity, float maxSpeed, float maxPrediction = 2f)
    {
        float dist = Vector2.Distance(position, targetPosition);
        float t = maxSpeed > 0 ? MathF.Min(dist / maxSpeed, maxPrediction) : 0f;
        return Seek(position, velocity, targetPosition + targetVelocity * t, maxSpeed);
    }

    /// <summary>Flees from where the pursuer will be.</summary>
    public static Vector2 Evade(Vector2 position, Vector2 velocity, Vector2 pursuerPosition, Vector2 pursuerVelocity, float maxSpeed, float maxPrediction = 2f, float panicDistance = 0f)
    {
        float dist = Vector2.Distance(position, pursuerPosition);
        float t = maxSpeed > 0 ? MathF.Min(dist / maxSpeed, maxPrediction) : 0f;
        return Flee(position, velocity, pursuerPosition + pursuerVelocity * t, maxSpeed, panicDistance);
    }

    /// <summary>
    /// Looks ahead along the velocity for <paramref name="lookAhead"/> units and pushes sideways away from the
    /// closest circle that intersects the agent's swept corridor (radius <paramref name="agentRadius"/>).
    /// </summary>
    public static Vector2 ObstacleAvoidance(Vector2 position, Vector2 velocity, ReadOnlySpan<CircleObstacle> obstacles, float lookAhead, float agentRadius, float maxForce)
    {
        var heading = SafeNormalize(velocity);
        if (heading == Vector2.Zero) return Vector2.Zero;
        var side = new Vector2(-heading.Y, heading.X);
        float closestAhead = float.MaxValue;
        Vector2 force = Vector2.Zero;
        foreach (var o in obstacles)
        {
            var rel = o.Center - position;
            float ahead = Vector2.Dot(rel, heading);
            if (ahead < -o.Radius || ahead > lookAhead + o.Radius) continue;
            float lateral = Vector2.Dot(rel, side);
            float r = o.Radius + agentRadius;
            if (MathF.Abs(lateral) >= r) continue;
            if (ahead < closestAhead)
            {
                closestAhead = ahead;
                // Steer to the side opposite the obstacle; stronger when closer and more centred.
                float urgency = 1f + (lookAhead - MathF.Max(ahead, 0f)) / MathF.Max(lookAhead, 1e-3f);
                float dir = lateral >= 0 ? -1f : 1f;
                force = side * (dir * maxForce * urgency * (1f - MathF.Abs(lateral) / r * 0.5f)) - heading * (maxForce * 0.25f);
            }
        }
        return force;
    }

    /// <summary>Pushes away from neighbours, weighted by 1/distance. Neighbours at the same position are ignored.</summary>
    public static Vector2 Separation(Vector2 position, ReadOnlySpan<Vector2> neighbourPositions, float radius)
    {
        Vector2 sum = Vector2.Zero;
        float r2 = radius * radius;
        foreach (var n in neighbourPositions)
        {
            var away = position - n;
            float d2 = away.LengthSquared();
            if (d2 < 1e-8f || d2 > r2) continue;
            sum += away / d2; // normalised direction / distance
        }
        return sum;
    }

    /// <summary>Steers towards the average neighbour heading (returns desired velocity change).</summary>
    public static Vector2 Alignment(Vector2 velocity, ReadOnlySpan<Vector2> neighbourVelocities, float maxSpeed)
    {
        if (neighbourVelocities.IsEmpty) return Vector2.Zero;
        Vector2 avg = Vector2.Zero;
        foreach (var v in neighbourVelocities) avg += v;
        return SafeNormalize(avg) * maxSpeed - velocity;
    }

    /// <summary>Seeks the centre of mass of the neighbours.</summary>
    public static Vector2 Cohesion(Vector2 position, Vector2 velocity, ReadOnlySpan<Vector2> neighbourPositions, float maxSpeed)
    {
        if (neighbourPositions.IsEmpty) return Vector2.Zero;
        Vector2 c = Vector2.Zero;
        foreach (var p in neighbourPositions) c += p;
        return Seek(position, velocity, c / neighbourPositions.Length, maxSpeed);
    }
}

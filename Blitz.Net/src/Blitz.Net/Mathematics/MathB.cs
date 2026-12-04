using System.Numerics;
using System.Runtime.CompilerServices;

namespace Blitz.Net.Mathematics;

/// <summary>Small math helpers that <see cref="MathF"/> and <see cref="Vector2"/> lack.</summary>
public static class MathB
{
    public const float Tau = MathF.PI * 2f;
    public const float Deg2Rad = MathF.PI / 180f;
    public const float Rad2Deg = 180f / MathF.PI;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Lerp(float a, float b, float t) => a + (b - a) * t;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float InverseLerp(float a, float b, float v) => a == b ? 0f : (v - a) / (b - a);

    public static float Remap(float v, float inMin, float inMax, float outMin, float outMax) =>
        Lerp(outMin, outMax, InverseLerp(inMin, inMax, v));

    /// <summary>Moves <paramref name="current"/> towards <paramref name="target"/> by at most <paramref name="maxDelta"/>.</summary>
    public static float Approach(float current, float target, float maxDelta) =>
        current < target ? MathF.Min(current + maxDelta, target) : MathF.Max(current - maxDelta, target);

    /// <summary>Frame-rate independent exponential smoothing: <c>1 - exp(-speed * dt)</c>.</summary>
    public static float Damp(float current, float target, float speed, float dt) =>
        Lerp(current, target, 1f - MathF.Exp(-speed * dt));

    public static Vector2 Damp(Vector2 current, Vector2 target, float speed, float dt) =>
        Vector2.Lerp(current, target, 1f - MathF.Exp(-speed * dt));

    /// <summary>Wraps an angle into [-PI, PI).</summary>
    public static float WrapAngle(float a)
    {
        a = (a + MathF.PI) % Tau;
        if (a < 0) a += Tau;
        return a - MathF.PI;
    }

    public static float LerpAngle(float a, float b, float t) => a + WrapAngle(b - a) * t;

    public static Vector2 FromAngle(float radians, float length = 1f) =>
        new(MathF.Cos(radians) * length, MathF.Sin(radians) * length);

    public static float Angle(Vector2 v) => MathF.Atan2(v.Y, v.X);

    public static Vector2 Rotate(Vector2 v, float radians)
    {
        float c = MathF.Cos(radians), s = MathF.Sin(radians);
        return new Vector2(v.X * c - v.Y * s, v.X * s + v.Y * c);
    }

    public static Vector2 Perpendicular(Vector2 v) => new(-v.Y, v.X);

    public static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    public static Vector2 ClampLength(Vector2 v, float max)
    {
        float l2 = v.LengthSquared();
        return l2 > max * max ? v * (max / MathF.Sqrt(l2)) : v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorToInt(float v) => (int)MathF.Floor(v);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int FloorDiv(int a, int b) => a >= 0 ? a / b : (a - b + 1) / b;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int PositiveMod(int a, int b) { int m = a % b; return m < 0 ? m + b : m; }

    public static int NextPowerOfTwo(int v) => v <= 1 ? 1 : (int)BitOperations.RoundUpToPowerOf2((uint)v);
}

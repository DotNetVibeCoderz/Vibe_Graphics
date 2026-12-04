using System.Numerics;
using System.Runtime.CompilerServices;

namespace Blitz.Net.Mathematics;

/// <summary>
/// Deterministic xoshiro128** generator. Unlike <see cref="Random"/> it is a value type, never allocates,
/// produces the same sequence on every platform and runtime version, and can be copied to snapshot its
/// state — which rollback netcode relies on.
/// </summary>
public struct FastRandom
{
    private uint _s0, _s1, _s2, _s3;

    public FastRandom(ulong seed)
    {
        // SplitMix64 expands the seed so that nearby seeds give unrelated sequences.
        ulong z = seed;
        _s0 = (uint)SplitMix(ref z); _s1 = (uint)SplitMix(ref z); _s2 = (uint)SplitMix(ref z); _s3 = (uint)SplitMix(ref z);
        if ((_s0 | _s1 | _s2 | _s3) == 0) _s0 = 1;
    }

    private static ulong SplitMix(ref ulong x)
    {
        ulong z = x += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint NextUInt()
    {
        uint result = BitOperations.RotateLeft(_s1 * 5, 7) * 9;
        uint t = _s1 << 9;
        _s2 ^= _s0; _s3 ^= _s1; _s1 ^= _s2; _s0 ^= _s3; _s2 ^= t;
        _s3 = BitOperations.RotateLeft(_s3, 11);
        return result;
    }

    /// <summary>Uniform float in [0, 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float NextFloat() => (NextUInt() >> 8) * (1f / 16777216f);

    public float NextFloat(float min, float max) => min + (max - min) * NextFloat();

    /// <summary>Uniform int in [min, max).</summary>
    public int Next(int min, int max) => max <= min ? min : min + (int)((ulong)NextUInt() * (ulong)(max - min) >> 32);

    public int Next(int max) => Next(0, max);

    public bool NextBool(float chance = 0.5f) => NextFloat() < chance;

    public Vector2 NextUnitVector() => MathB.FromAngle(NextFloat() * MathB.Tau);

    public Vector2 NextInCircle(float radius) => NextUnitVector() * (MathF.Sqrt(NextFloat()) * radius);

    public T Pick<T>(ReadOnlySpan<T> items) => items[Next(items.Length)];
}

using System.Runtime.CompilerServices;

namespace Blitz.Net.Audio;

/// <summary>Small audio math helpers shared by the mixer, effects and output backends.</summary>
public static class AudioMath
{
    /// <summary>Converts decibels to a linear gain factor.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DbToLinear(float db) => MathF.Pow(10f, db / 20f);

    /// <summary>Converts a linear gain to decibels (clamped to -120 dB for silence).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float LinearToDb(float linear) => linear <= 1e-6f ? -120f : 20f * MathF.Log10(linear);

    /// <summary>
    /// Constant-power pan law: pan -1 = hard left, 0 = centre (-3 dB per channel), +1 = hard right.
    /// Constant power keeps perceived loudness steady while a sound sweeps across the stereo field, unlike a linear
    /// crossfade which dips in the middle.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ConstantPowerPan(float pan, out float left, out float right)
    {
        pan = Math.Clamp(pan, -1f, 1f);
        float angle = (pan + 1f) * (MathF.PI * 0.25f);
        left = MathF.Cos(angle);
        right = MathF.Sin(angle);
    }

    /// <summary>Converts one float sample to signed 16-bit with clamping.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short ToPcm16(float s)
    {
        s = Math.Clamp(s, -1f, 1f);
        return (short)MathF.Round(s * 32767f);
    }

    /// <summary>Converts a float buffer to 16-bit PCM (used by output backends that lack float support).</summary>
    public static void ToPcm16(ReadOnlySpan<float> source, Span<short> destination)
    {
        if (destination.Length < source.Length) throw new ArgumentException("Destination too small.", nameof(destination));
        for (int i = 0; i < source.Length; i++) destination[i] = ToPcm16(source[i]);
    }

    /// <summary>Equal-tempered frequency of a MIDI note number (69 = A4 = 440 Hz).</summary>
    public static float MidiToFrequency(float note) => 440f * MathF.Pow(2f, (note - 69f) / 12f);
}

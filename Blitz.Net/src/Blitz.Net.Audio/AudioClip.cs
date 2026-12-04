namespace Blitz.Net.Audio;

/// <summary>
/// An immutable block of 32-bit float PCM audio (mono or stereo, interleaved when stereo).
/// Clips are the unit the <see cref="AudioMixer"/> plays. Samples are kept in [-1, 1] by convention but the mixer
/// does not require it.
/// </summary>
/// <remarks>
/// Clips should ideally share the mixer's sample rate (see <see cref="Resample"/> and
/// <see cref="WavCodec.Read(ReadOnlySpan{byte}, int)"/>) so voices step through them at exactly one frame per output
/// frame; a mismatched rate still plays correctly but costs an extra interpolation on every sample.
/// </remarks>
public sealed class AudioClip
{
    private readonly float[] _samples;

    /// <summary>Creates a clip that takes ownership of <paramref name="samples"/> (interleaved when stereo).</summary>
    public AudioClip(float[] samples, int channels, int sampleRate, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (channels is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channels), "Only mono and stereo clips are supported.");
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (samples.Length % channels != 0) throw new ArgumentException("Sample count must be a multiple of the channel count.", nameof(samples));
        _samples = samples;
        Channels = channels;
        SampleRate = sampleRate;
        Name = name ?? string.Empty;
    }

    /// <summary>Optional name, handy for debugging and logs.</summary>
    public string Name { get; }

    /// <summary>1 (mono) or 2 (stereo).</summary>
    public int Channels { get; }

    /// <summary>Samples per second per channel.</summary>
    public int SampleRate { get; }

    /// <summary>Number of frames (one frame = one sample per channel).</summary>
    public int FrameCount => _samples.Length / Channels;

    /// <summary>Duration in seconds.</summary>
    public double Duration => (double)FrameCount / SampleRate;

    /// <summary>The interleaved samples.</summary>
    public ReadOnlySpan<float> Samples => _samples;

    /// <summary>Direct array access for the mixer's inner loop (never mutate it).</summary>
    internal float[] RawSamples => _samples;

    /// <summary>Creates a clip by copying samples.</summary>
    public static AudioClip FromSamples(ReadOnlySpan<float> samples, int channels, int sampleRate, string? name = null)
        => new(samples.ToArray(), channels, sampleRate, name);

    /// <summary>Peak absolute sample value.</summary>
    public float Peak()
    {
        float peak = 0;
        foreach (float s in _samples) peak = MathF.Max(peak, MathF.Abs(s));
        return peak;
    }

    /// <summary>Returns a copy scaled so that the peak equals <paramref name="targetPeak"/>.</summary>
    public AudioClip Normalize(float targetPeak = 0.95f)
    {
        float peak = Peak();
        var copy = (float[])_samples.Clone();
        if (peak > 1e-9f)
        {
            float g = targetPeak / peak;
            for (int i = 0; i < copy.Length; i++) copy[i] *= g;
        }
        return new AudioClip(copy, Channels, SampleRate, Name);
    }

    /// <summary>
    /// Returns a clip converted to <paramref name="targetRate"/> using linear interpolation (or this instance when the
    /// rate already matches). Linear interpolation is cheap and adequate for game SFX; for music mastered at a
    /// different rate prefer resampling offline with a proper polyphase filter.
    /// </summary>
    public AudioClip Resample(int targetRate)
    {
        if (targetRate <= 0) throw new ArgumentOutOfRangeException(nameof(targetRate));
        if (targetRate == SampleRate) return this;
        int srcFrames = FrameCount;
        if (srcFrames == 0) return new AudioClip([], Channels, targetRate, Name);
        int dstFrames = (int)Math.Max(1, Math.Round((long)srcFrames * targetRate / (double)SampleRate));
        var dst = new float[dstFrames * Channels];
        double step = (double)SampleRate / targetRate;
        for (int f = 0; f < dstFrames; f++)
        {
            double pos = f * step;
            int i0 = (int)pos;
            float t = (float)(pos - i0);
            int i1 = Math.Min(i0 + 1, srcFrames - 1);
            i0 = Math.Min(i0, srcFrames - 1);
            for (int c = 0; c < Channels; c++)
            {
                float a = _samples[i0 * Channels + c], b = _samples[i1 * Channels + c];
                dst[f * Channels + c] = a + (b - a) * t;
            }
        }
        return new AudioClip(dst, Channels, targetRate, Name);
    }

    /// <summary>Returns a mono mixdown (average of channels), or this instance when already mono.</summary>
    public AudioClip ToMono()
    {
        if (Channels == 1) return this;
        var dst = new float[FrameCount];
        for (int f = 0; f < dst.Length; f++) dst[f] = 0.5f * (_samples[2 * f] + _samples[2 * f + 1]);
        return new AudioClip(dst, 1, SampleRate, Name);
    }

    /// <inheritdoc />
    public override string ToString() => $"AudioClip '{Name}' {Channels}ch {SampleRate}Hz {Duration:0.###}s";
}

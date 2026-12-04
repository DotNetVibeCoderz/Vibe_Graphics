namespace Blitz.Net.Audio;

/// <summary>Filter shapes from Robert Bristow-Johnson's "Audio EQ Cookbook".</summary>
public enum BiquadType
{
    LowPass,
    HighPass,
    /// <summary>Band pass with 0 dB peak gain.</summary>
    BandPass,
    Notch,
    AllPass,
    /// <summary>Bell boost/cut around the centre frequency (uses GainDb).</summary>
    Peaking,
    /// <summary>Boost/cut below the corner frequency (uses GainDb).</summary>
    LowShelf,
    /// <summary>Boost/cut above the corner frequency (uses GainDb).</summary>
    HighShelf,
}

/// <summary>Normalised biquad coefficients (a0 = 1).</summary>
public readonly struct BiquadCoefficients
{
    public readonly float B0, B1, B2, A1, A2;

    public BiquadCoefficients(float b0, float b1, float b2, float a1, float a2)
    {
        B0 = b0; B1 = b1; B2 = b2; A1 = a1; A2 = a2;
    }

    /// <summary>Identity (pass-through) filter.</summary>
    public static BiquadCoefficients Identity => new(1, 0, 0, 0, 0);

    /// <summary>Computes RBJ cookbook coefficients.</summary>
    public static BiquadCoefficients Compute(BiquadType type, float frequency, float q, float gainDb, int sampleRate)
    {
        frequency = Math.Clamp(frequency, 1f, sampleRate * 0.499f);
        q = MathF.Max(q, 0.01f);
        double w0 = 2 * Math.PI * frequency / sampleRate;
        double cos = Math.Cos(w0), sin = Math.Sin(w0);
        double alpha = sin / (2 * q);
        double a = Math.Pow(10, gainDb / 40.0);
        double sqA2Alpha = 2 * Math.Sqrt(a) * alpha;
        double b0, b1, b2, a0, a1, a2;
        switch (type)
        {
            case BiquadType.LowPass:
                b0 = (1 - cos) / 2; b1 = 1 - cos; b2 = (1 - cos) / 2; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case BiquadType.HighPass:
                b0 = (1 + cos) / 2; b1 = -(1 + cos); b2 = (1 + cos) / 2; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case BiquadType.BandPass:
                b0 = alpha; b1 = 0; b2 = -alpha; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case BiquadType.Notch:
                b0 = 1; b1 = -2 * cos; b2 = 1; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case BiquadType.AllPass:
                b0 = 1 - alpha; b1 = -2 * cos; b2 = 1 + alpha; a0 = 1 + alpha; a1 = -2 * cos; a2 = 1 - alpha; break;
            case BiquadType.Peaking:
                b0 = 1 + alpha * a; b1 = -2 * cos; b2 = 1 - alpha * a; a0 = 1 + alpha / a; a1 = -2 * cos; a2 = 1 - alpha / a; break;
            case BiquadType.LowShelf:
                b0 = a * ((a + 1) - (a - 1) * cos + sqA2Alpha);
                b1 = 2 * a * ((a - 1) - (a + 1) * cos);
                b2 = a * ((a + 1) - (a - 1) * cos - sqA2Alpha);
                a0 = (a + 1) + (a - 1) * cos + sqA2Alpha;
                a1 = -2 * ((a - 1) + (a + 1) * cos);
                a2 = (a + 1) + (a - 1) * cos - sqA2Alpha;
                break;
            case BiquadType.HighShelf:
                b0 = a * ((a + 1) + (a - 1) * cos + sqA2Alpha);
                b1 = -2 * a * ((a - 1) + (a + 1) * cos);
                b2 = a * ((a + 1) + (a - 1) * cos - sqA2Alpha);
                a0 = (a + 1) - (a - 1) * cos + sqA2Alpha;
                a1 = 2 * ((a - 1) - (a + 1) * cos);
                a2 = (a + 1) - (a - 1) * cos - sqA2Alpha;
                break;
            default: throw new ArgumentOutOfRangeException(nameof(type));
        }
        return new BiquadCoefficients((float)(b0 / a0), (float)(b1 / a0), (float)(b2 / a0), (float)(a1 / a0), (float)(a2 / a0));
    }

    /// <summary>Magnitude response |H| at <paramref name="frequency"/> (linear gain).</summary>
    public float Magnitude(float frequency, int sampleRate)
    {
        double w = 2 * Math.PI * frequency / sampleRate;
        // H(z) evaluated at z = e^{jw}: numerator and denominator as complex numbers.
        double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
        double nr = B0 + B1 * c1 + B2 * c2, ni = -(B1 * s1 + B2 * s2);
        double dr = 1 + A1 * c1 + A2 * c2, di = -(A1 * s1 + A2 * s2);
        return (float)Math.Sqrt((nr * nr + ni * ni) / (dr * dr + di * di));
    }
}

/// <summary>
/// Stereo biquad filter (transposed direct form II). Use for low/high/band pass sweeps, notch, peaking EQ and shelves.
/// </summary>
public sealed class BiquadFilter : AudioEffect
{
    private BiquadType _type;
    private float _frequency, _q, _gainDb;
    private BiquadCoefficients _c = BiquadCoefficients.Identity;
    private float _z1L, _z2L, _z1R, _z2R;

    public BiquadFilter(BiquadType type = BiquadType.LowPass, float frequency = 1000f, float q = 0.7071f, float gainDb = 0f, int sampleRate = 48000)
        : base(sampleRate)
    {
        _type = type; _frequency = frequency; _q = q; _gainDb = gainDb;
        _c = BiquadCoefficients.Compute(type, frequency, q, gainDb, sampleRate);
    }

    public BiquadType Type { get => _type; set { _type = value; MarkDirty(); } }

    /// <summary>Cutoff / centre frequency in Hz.</summary>
    public float Frequency { get => _frequency; set { _frequency = value; MarkDirty(); } }

    /// <summary>Resonance / bandwidth. 0.7071 gives a Butterworth (maximally flat) response for low/high pass.</summary>
    public float Q { get => _q; set { _q = value; MarkDirty(); } }

    /// <summary>Gain in dB for peaking and shelf types.</summary>
    public float GainDb { get => _gainDb; set { _gainDb = value; MarkDirty(); } }

    /// <summary>Coefficients currently in use.</summary>
    public BiquadCoefficients Coefficients => _c;

    protected override void UpdateParameters() => _c = BiquadCoefficients.Compute(_type, _frequency, _q, _gainDb, SampleRate);

    protected override void ProcessCore(Span<float> buffer)
    {
        var c = _c;
        float z1L = _z1L, z2L = _z2L, z1R = _z1R, z2R = _z2R;
        for (int i = 0; i + 1 < buffer.Length; i += 2)
        {
            float xl = buffer[i];
            float yl = c.B0 * xl + z1L;
            z1L = c.B1 * xl - c.A1 * yl + z2L;
            z2L = c.B2 * xl - c.A2 * yl;
            buffer[i] = yl;

            float xr = buffer[i + 1];
            float yr = c.B0 * xr + z1R;
            z1R = c.B1 * xr - c.A1 * yr + z2R;
            z2R = c.B2 * xr - c.A2 * yr;
            buffer[i + 1] = yr;
        }
        // Flush denormals so a filter fed silence does not slow to a crawl on x87-style paths.
        _z1L = Flush(z1L); _z2L = Flush(z2L); _z1R = Flush(z1R); _z2R = Flush(z2R);
    }

    private static float Flush(float v) => MathF.Abs(v) < 1e-20f ? 0f : v;

    public override void Reset() { _z1L = _z2L = _z1R = _z2R = 0; }
}

/// <summary>Three-band equaliser: low shelf, peaking mid and high shelf.</summary>
public sealed class Equalizer : AudioEffect
{
    private readonly BiquadFilter _low, _mid, _high;

    public Equalizer(float lowGainDb = 0, float midGainDb = 0, float highGainDb = 0, int sampleRate = 48000) : base(sampleRate)
    {
        _low = new BiquadFilter(BiquadType.LowShelf, 250f, 0.7071f, lowGainDb, sampleRate);
        _mid = new BiquadFilter(BiquadType.Peaking, 1200f, 0.8f, midGainDb, sampleRate);
        _high = new BiquadFilter(BiquadType.HighShelf, 5000f, 0.7071f, highGainDb, sampleRate);
    }

    public float LowGainDb { get => _low.GainDb; set => _low.GainDb = value; }
    public float MidGainDb { get => _mid.GainDb; set => _mid.GainDb = value; }
    public float HighGainDb { get => _high.GainDb; set => _high.GainDb = value; }
    public float LowFrequency { get => _low.Frequency; set => _low.Frequency = value; }
    public float MidFrequency { get => _mid.Frequency; set => _mid.Frequency = value; }
    public float HighFrequency { get => _high.Frequency; set => _high.Frequency = value; }

    protected override void OnSampleRateChanged()
    {
        _low.SetSampleRate(SampleRate); _mid.SetSampleRate(SampleRate); _high.SetSampleRate(SampleRate);
    }

    protected override void ProcessCore(Span<float> buffer)
    {
        _low.Process(buffer); _mid.Process(buffer); _high.Process(buffer);
    }

    public override void Reset() { _low.Reset(); _mid.Reset(); _high.Reset(); }
}

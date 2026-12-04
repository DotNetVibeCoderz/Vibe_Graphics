namespace Blitz.Net.Audio;

/// <summary>
/// Stereo-linked feed-forward compressor with a peak envelope follower and soft knee. Linking the channels keeps the
/// stereo image from wandering when only one side is loud.
/// </summary>
public sealed class Compressor : AudioEffect
{
    private float _thresholdDb = -18f, _ratio = 4f, _attack = 0.005f, _release = 0.15f, _makeupDb, _kneeDb = 6f;
    private float _attackCoef, _releaseCoef, _makeup;
    private float _envDb = -120f;

    public Compressor(float thresholdDb = -18f, float ratio = 4f, float attackSeconds = 0.005f, float releaseSeconds = 0.15f, float makeupDb = 0f, int sampleRate = 48000)
        : base(sampleRate)
    {
        _thresholdDb = thresholdDb; _ratio = ratio; _attack = attackSeconds; _release = releaseSeconds; _makeupDb = makeupDb;
        UpdateParameters();
    }

    public float ThresholdDb { get => _thresholdDb; set { _thresholdDb = value; MarkDirty(); } }
    public float Ratio { get => _ratio; set { _ratio = MathF.Max(1f, value); MarkDirty(); } }
    public float AttackSeconds { get => _attack; set { _attack = MathF.Max(0f, value); MarkDirty(); } }
    public float ReleaseSeconds { get => _release; set { _release = MathF.Max(0.001f, value); MarkDirty(); } }
    public float MakeupGainDb { get => _makeupDb; set { _makeupDb = value; MarkDirty(); } }
    public float KneeDb { get => _kneeDb; set { _kneeDb = MathF.Max(0f, value); MarkDirty(); } }

    /// <summary>Most recent gain reduction in dB (positive number), for metering.</summary>
    public float GainReductionDb { get; private set; }

    protected override void UpdateParameters()
    {
        _attackCoef = _attack <= 0 ? 0f : MathF.Exp(-1f / (_attack * SampleRate));
        _releaseCoef = MathF.Exp(-1f / (_release * SampleRate));
        _makeup = AudioMath.DbToLinear(_makeupDb);
    }

    private float GainComputerDb(float levelDb)
    {
        float over = levelDb - _thresholdDb;
        float slope = 1f - 1f / _ratio;
        if (_kneeDb > 0 && MathF.Abs(over) <= _kneeDb / 2)
        {
            float x = over + _kneeDb / 2;
            return -slope * x * x / (2 * _kneeDb);
        }
        return over > 0 ? -slope * over : 0f;
    }

    protected override void ProcessCore(Span<float> buffer)
    {
        float env = _envDb, maxReduction = 0;
        for (int i = 0; i + 1 < buffer.Length; i += 2)
        {
            float peak = MathF.Max(MathF.Abs(buffer[i]), MathF.Abs(buffer[i + 1]));
            float levelDb = AudioMath.LinearToDb(peak);
            float coef = levelDb > env ? _attackCoef : _releaseCoef;
            env = levelDb + (env - levelDb) * coef;
            float gainDb = GainComputerDb(env);
            if (-gainDb > maxReduction) maxReduction = -gainDb;
            float g = AudioMath.DbToLinear(gainDb) * _makeup;
            buffer[i] *= g; buffer[i + 1] *= g;
        }
        _envDb = env;
        GainReductionDb = maxReduction;
    }

    public override void Reset() { _envDb = -120f; GainReductionDb = 0; }
}

/// <summary>
/// Brick-wall peak limiter: instant attack, smooth release, hard ceiling. The gain applied to a sample is never larger
/// than <c>Ceiling / |sample|</c>, so the output is guaranteed to stay within ±<see cref="Ceiling"/>. The mixer puts one
/// on the master bus by default to prevent clipping when many voices sum.
/// </summary>
public sealed class Limiter : AudioEffect
{
    private float _ceiling = 0.98f, _release = 0.08f, _releaseCoef;
    private float _gain = 1f;

    public Limiter(float ceiling = 0.98f, float releaseSeconds = 0.08f, int sampleRate = 48000) : base(sampleRate)
    {
        _ceiling = ceiling; _release = releaseSeconds;
        UpdateParameters();
    }

    /// <summary>Maximum absolute output (linear, default 0.98 ≈ -0.2 dBFS).</summary>
    public float Ceiling { get => _ceiling; set { _ceiling = Math.Clamp(value, 0.01f, 1f); MarkDirty(); } }

    /// <summary>Time for the gain to recover after a peak.</summary>
    public float ReleaseSeconds { get => _release; set { _release = MathF.Max(0.001f, value); MarkDirty(); } }

    /// <summary>Current gain reduction in dB (positive), for metering.</summary>
    public float GainReductionDb => -AudioMath.LinearToDb(_gain);

    protected override void UpdateParameters() => _releaseCoef = MathF.Exp(-1f / (_release * SampleRate));

    protected override void ProcessCore(Span<float> buffer)
    {
        float g = _gain, ceiling = _ceiling, rc = _releaseCoef;
        for (int i = 0; i + 1 < buffer.Length; i += 2)
        {
            float l = buffer[i], r = buffer[i + 1];
            float peak = MathF.Max(MathF.Abs(l), MathF.Abs(r));
            float target = peak > ceiling ? ceiling / peak : 1f;
            g = 1f + (g - 1f) * rc;            // release toward unity
            if (target < g) g = target;        // instant attack: never exceed the ceiling
            l *= g; r *= g;
            // NaN/Inf guard and float rounding safety: clamp at the ceiling.
            buffer[i] = float.IsFinite(l) ? Math.Clamp(l, -ceiling, ceiling) : 0f;
            buffer[i + 1] = float.IsFinite(r) ? Math.Clamp(r, -ceiling, ceiling) : 0f;
        }
        _gain = g;
    }

    public override void Reset() => _gain = 1f;
}

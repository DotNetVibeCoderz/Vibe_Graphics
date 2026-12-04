namespace Blitz.Net.Audio;

/// <summary>
/// A mixing group. Voices are summed into their bus, the bus applies its volume, mute and effect chain, then sums into
/// the master bus. Buses form a flat two-level graph (named buses → master) which covers the usual Music/SFX/UI split
/// without the cost of an arbitrary routing graph.
/// </summary>
public sealed class AudioBus
{
    private volatile AudioEffect[] _effects = [];
    private readonly object _effectsLock = new();
    private volatile float _volume = 1f;
    private volatile bool _muted;

    internal AudioBus(string name, int index, int sampleRate, int maxBlockFrames)
    {
        Name = name;
        Index = index;
        SampleRate = sampleRate;
        Buffer = new float[maxBlockFrames * 2];
    }

    /// <summary>Bus name (unique within a mixer, case-insensitive).</summary>
    public string Name { get; }

    /// <summary>Index within <see cref="AudioMixer.Buses"/>; 0 is master.</summary>
    public int Index { get; }

    /// <summary>True for the master bus.</summary>
    public bool IsMaster => Index == 0;

    internal int SampleRate { get; }

    /// <summary>Linear volume (1 = unity). Changes are ramped over one block to avoid clicks.</summary>
    public float Volume { get => _volume; set => _volume = MathF.Max(0f, value); }

    /// <summary>Volume in decibels.</summary>
    public float VolumeDb { get => AudioMath.LinearToDb(Volume); set => Volume = AudioMath.DbToLinear(value); }

    /// <summary>Muted buses output silence (effects still run so tails stay consistent on unmute).</summary>
    public bool Muted { get => _muted; set => _muted = value; }

    /// <summary>Peak and RMS meter, updated every rendered block.</summary>
    public AudioMeter Meter { get; } = new();

    /// <summary>The current effect chain (snapshot; modify with <see cref="AddEffect"/>/<see cref="RemoveEffect"/>).</summary>
    public IReadOnlyList<AudioEffect> Effects => _effects;

    /// <summary>
    /// Appends an effect. The chain is copy-on-write: the audio thread keeps using the old array until the swap, so
    /// adding effects never blocks or races the renderer.
    /// </summary>
    public T AddEffect<T>(T effect) where T : AudioEffect
    {
        ArgumentNullException.ThrowIfNull(effect);
        effect.SetSampleRate(SampleRate);
        lock (_effectsLock)
        {
            var current = _effects;
            var next = new AudioEffect[current.Length + 1];
            current.CopyTo(next, 0);
            next[^1] = effect;
            _effects = next;
        }
        return effect;
    }

    /// <summary>Removes an effect from the chain.</summary>
    public bool RemoveEffect(AudioEffect effect)
    {
        lock (_effectsLock)
        {
            var current = _effects;
            int idx = Array.IndexOf(current, effect);
            if (idx < 0) return false;
            var next = new AudioEffect[current.Length - 1];
            for (int i = 0, j = 0; i < current.Length; i++) if (i != idx) next[j++] = current[i];
            _effects = next;
            return true;
        }
    }

    /// <summary>Removes all effects.</summary>
    public void ClearEffects() { lock (_effectsLock) _effects = []; }

    /// <summary>Finds the first effect of a given type.</summary>
    public T? GetEffect<T>() where T : AudioEffect
    {
        foreach (var e in _effects) if (e is T t) return t;
        return null;
    }

    // ---- audio thread state ----
    internal readonly float[] Buffer;
    internal float AppliedVolume = 1f;
    internal bool HasSignal;

    internal void ApplyEffects(Span<float> block)
    {
        var effects = _effects;
        for (int i = 0; i < effects.Length; i++)
        {
            var e = effects[i];
            if (e.Enabled) e.Process(block);
        }
    }

    /// <inheritdoc />
    public override string ToString() => $"AudioBus '{Name}'";
}

/// <summary>Peak/RMS levels of a bus, written by the audio thread and read by UI code.</summary>
public sealed class AudioMeter
{
    private volatile float _peakL, _peakR, _rmsL, _rmsR;

    /// <summary>Decaying peak of the left channel (linear).</summary>
    public float PeakLeft => _peakL;
    /// <summary>Decaying peak of the right channel (linear).</summary>
    public float PeakRight => _peakR;
    /// <summary>RMS of the last block, left channel.</summary>
    public float RmsLeft => _rmsL;
    /// <summary>RMS of the last block, right channel.</summary>
    public float RmsRight => _rmsR;
    /// <summary>Max of both peaks.</summary>
    public float Peak => MathF.Max(_peakL, _peakR);
    /// <summary>Mean of both RMS values.</summary>
    public float Rms => 0.5f * (_rmsL + _rmsR);

    internal void Update(ReadOnlySpan<float> block, float decay)
    {
        float pl = 0, pr = 0, sl = 0, sr = 0;
        int frames = block.Length / 2;
        for (int i = 0; i + 1 < block.Length; i += 2)
        {
            float l = block[i], r = block[i + 1];
            pl = MathF.Max(pl, MathF.Abs(l)); pr = MathF.Max(pr, MathF.Abs(r));
            sl += l * l; sr += r * r;
        }
        _peakL = MathF.Max(pl, _peakL * decay);
        _peakR = MathF.Max(pr, _peakR * decay);
        if (frames > 0) { _rmsL = MathF.Sqrt(sl / frames); _rmsR = MathF.Sqrt(sr / frames); }
    }

    internal void Clear() { _peakL = _peakR = _rmsL = _rmsR = 0; }
}

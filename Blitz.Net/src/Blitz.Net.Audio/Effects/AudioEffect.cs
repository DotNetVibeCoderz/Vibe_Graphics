namespace Blitz.Net.Audio;

/// <summary>
/// Base class for bus effects. <see cref="Process"/> runs on the audio thread and must not allocate or block.
/// Parameter setters are called from the game thread; effects mark themselves dirty and recompute coefficients at the
/// start of the next block, so a parameter change never tears a coefficient set mid-sample-loop.
/// </summary>
public abstract class AudioEffect
{
    private volatile bool _dirty = true;

    /// <summary>Creates an effect for the given sample rate (re-targeted automatically when added to a bus).</summary>
    protected AudioEffect(int sampleRate = 48000) => SampleRate = sampleRate;

    /// <summary>Sample rate the effect is configured for.</summary>
    public int SampleRate { get; private set; }

    /// <summary>Disabled effects are skipped (bypass).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Changes the sample rate, recomputing coefficients and clearing state.</summary>
    public void SetSampleRate(int sampleRate)
    {
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        if (sampleRate == SampleRate) return;
        SampleRate = sampleRate;
        OnSampleRateChanged();
        MarkDirty();
    }

    /// <summary>Flags parameters as changed; <see cref="UpdateParameters"/> runs before the next block.</summary>
    protected void MarkDirty() => _dirty = true;

    /// <summary>Processes an interleaved stereo buffer in place.</summary>
    public void Process(Span<float> interleavedStereo)
    {
        if (_dirty)
        {
            _dirty = false;
            UpdateParameters();
        }
        ProcessCore(interleavedStereo);
    }

    /// <summary>Recomputes derived coefficients (called on the audio thread).</summary>
    protected virtual void UpdateParameters() { }

    /// <summary>Called when the sample rate changes, to reallocate delay lines etc. (game thread, before use).</summary>
    protected virtual void OnSampleRateChanged() { }

    /// <summary>Effect body: interleaved stereo, in place, allocation free.</summary>
    protected abstract void ProcessCore(Span<float> interleavedStereo);

    /// <summary>Clears internal state (delay lines, filter memory).</summary>
    public abstract void Reset();
}

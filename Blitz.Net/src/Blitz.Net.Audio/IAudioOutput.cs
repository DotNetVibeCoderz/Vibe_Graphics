namespace Blitz.Net.Audio;

/// <summary>
/// A host audio backend. Implementations pull samples from <see cref="AudioMixer.Render"/> on their own schedule
/// (a streaming thread, a WebAudio callback...). Keeping the mixer pull-based means the same mixer runs unchanged on
/// desktop, WebAssembly and in headless tests.
/// </summary>
public interface IAudioOutput : IDisposable
{
    /// <summary>Human readable backend/device name.</summary>
    string Name { get; }

    /// <summary>True between Start and Stop.</summary>
    bool IsRunning { get; }

    /// <summary>Begins pulling audio from <paramref name="mixer"/>.</summary>
    void Start(AudioMixer mixer);

    /// <summary>Stops pulling audio. The output may be restarted.</summary>
    void Stop();
}

/// <summary>
/// Silent output used when no device exists (servers, CI, missing drivers). By default it renders nothing; call
/// <see cref="Advance"/> to consume audio manually so voices still progress (e.g. in headless tests).
/// </summary>
public sealed class NullAudioOutput : IAudioOutput
{
    private AudioMixer? _mixer;
    private float[] _scratch = new float[AudioMixer.MaxBlockFrames * 2];

    public string Name => "Null";
    public bool IsRunning => _mixer is not null;

    public void Start(AudioMixer mixer) => _mixer = mixer ?? throw new ArgumentNullException(nameof(mixer));
    public void Stop() => _mixer = null;

    /// <summary>Renders and discards <paramref name="seconds"/> of audio.</summary>
    public void Advance(double seconds)
    {
        var mixer = _mixer;
        if (mixer is null) return;
        long frames = (long)(seconds * mixer.SampleRate);
        while (frames > 0)
        {
            int n = (int)Math.Min(frames, AudioMixer.MaxBlockFrames);
            mixer.Render(_scratch.AsSpan(0, n * 2));
            frames -= n;
        }
    }

    public void Dispose() { Stop(); _scratch = []; }
}

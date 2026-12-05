using AudioToolbox;
using AVFoundation;
using Blitz.Net.Audio;
using Blitz.Net.Mobile;

namespace Blitz.Net.iOS;

/// <summary>
/// Streams an <see cref="AudioMixer"/> through <see cref="AVAudioEngine"/>: an <see cref="AVAudioSourceNode"/> whose
/// render block (called on the real-time audio thread) pulls interleaved stereo from the mixer and de-interleaves it
/// into the engine's float buffers. The audio session uses the Ambient category (respects the silent switch, mixes with
/// other apps' audio) and asks for a 5 ms IO buffer. No allocations on the audio thread.
/// </summary>
public sealed class AppleAudioOutput : IAudioOutput
{
    private AVAudioEngine? _engine;
    private AVAudioSourceNode? _source;
    private AudioMixer? _mixer;
    private readonly float[] _scratch = new float[AudioMixer.MaxBlockFrames * 2];

    /// <inheritdoc />
    public string Name { get; private set; } = "AVAudioEngine";

    /// <inheritdoc />
    public bool IsRunning => _engine?.Running == true;

    /// <summary>Starts an output and tracks it in <see cref="MobilePlatform.Lifecycle"/>; on failure returns a silent <see cref="NullAudioOutput"/>.</summary>
    public static IAudioOutput CreateOrFallback(AudioMixer mixer)
    {
        IAudioOutput output;
        try
        {
            var a = new AppleAudioOutput();
            a.Start(mixer);
            output = a;
        }
        catch (Exception ex)
        {
            Console.WriteLine("[Blitz.Net] AVAudioEngine unavailable, audio is silent: " + ex.Message);
            var n = new NullAudioOutput();
            n.Start(mixer);
            output = n;
        }
        MobilePlatform.Lifecycle.TrackAudio(output, mixer);
        return output;
    }

    /// <inheritdoc />
    public void Start(AudioMixer mixer)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        if (IsRunning) return;
        _mixer = mixer;

        var session = AVAudioSession.SharedInstance();
        session.SetCategory(AVAudioSessionCategory.Ambient);
        session.SetPreferredIOBufferDuration(0.005, out _);
        session.SetActive(true, out _);

        _engine = new AVAudioEngine();
        var format = new AVAudioFormat(mixer.SampleRate, 2); // standard: float32, non-interleaved
        _source = new AVAudioSourceNode(format, Render);
        _engine.AttachNode(_source);
        _engine.Connect(_source, _engine.MainMixerNode, format);
        _engine.Prepare();
        if (!_engine.StartAndReturnError(out var error))
            throw new InvalidOperationException("AVAudioEngine failed to start: " + error?.LocalizedDescription);
        Name = $"AVAudioEngine ({mixer.SampleRate} Hz)";
    }

    private unsafe int Render(ref bool isSilence, ref AudioTimeStamp timestamp, uint frameCount, AudioBuffers outputData)
    {
        var mixer = _mixer;
        if (mixer is null || outputData.Count < 2) { isSilence = true; return 0; }
        var left = (float*)outputData[0].Data;
        var right = (float*)outputData[1].Data;
        int done = 0;
        while (done < frameCount)
        {
            int n = (int)Math.Min(frameCount - (uint)done, (uint)AudioMixer.MaxBlockFrames);
            var block = _scratch.AsSpan(0, n * 2);
            mixer.Render(block);
            for (int i = 0; i < n; i++)
            {
                left[done + i] = block[i * 2];
                right[done + i] = block[i * 2 + 1];
            }
            done += n;
        }
        return 0;
    }

    /// <inheritdoc />
    public void Stop()
    {
        if (_engine is null) return;
        _engine.Stop();
        if (_source != null) _engine.DetachNode(_source);
        _source?.Dispose();
        _engine.Dispose();
        _source = null;
        _engine = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        MobilePlatform.Lifecycle.UntrackAudio(this);
        Stop();
    }
}

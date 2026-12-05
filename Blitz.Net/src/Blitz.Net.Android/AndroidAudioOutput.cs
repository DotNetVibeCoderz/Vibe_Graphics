using Android.Content;
using Android.Media;
using Android.Runtime;
using Blitz.Net.Audio;
using Blitz.Net.Mobile;

namespace Blitz.Net.Android;

/// <summary>
/// Streams an <see cref="AudioMixer"/> to an <see cref="AudioTrack"/>: 32-bit float stereo PCM, low-latency performance
/// mode, and a dedicated thread that renders straight into a direct <c>ByteBuffer</c> (no copies, no per-block
/// allocations) and blocks in <c>AudioTrack.write</c>, which paces it. Latency ≈ the track buffer (a few blocks of
/// <c>framesPerBlock</c>). For the lowest latency create the mixer at <see cref="GetNativeSampleRate"/>.
/// </summary>
public sealed class AndroidAudioOutput : IAudioOutput
{
    private readonly int _framesPerBlock;
    private AudioTrack? _track;
    private Thread? _thread;
    private volatile bool _running;
    private AudioMixer? _mixer;

    /// <summary>Creates an (unstarted) output.</summary>
    /// <param name="framesPerBlock">Frames rendered per write (64–<see cref="AudioMixer.MaxBlockFrames"/>). Default 256.</param>
    public AndroidAudioOutput(int framesPerBlock = 256) =>
        _framesPerBlock = Math.Clamp(framesPerBlock, 64, AudioMixer.MaxBlockFrames);

    /// <inheritdoc />
    public string Name { get; private set; } = "Android AudioTrack";

    /// <inheritdoc />
    public bool IsRunning => _running;

    /// <summary>The device's preferred output rate (48000 if unknown). Mixers at this rate skip the system resampler.</summary>
    public static int GetNativeSampleRate(Context context)
    {
        var am = context.GetSystemService(Context.AudioService) as AudioManager;
        var s = am?.GetProperty(AudioManager.PropertyOutputSampleRate);
        return int.TryParse(s, out int rate) && rate > 0 ? rate : 48000;
    }

    /// <summary>Starts an output and tracks it in <see cref="MobilePlatform.Lifecycle"/> (stopped in the background); on failure returns a silent <see cref="NullAudioOutput"/>.</summary>
    public static IAudioOutput CreateOrFallback(AudioMixer mixer, int framesPerBlock = 256)
    {
        IAudioOutput output;
        try
        {
            var a = new AndroidAudioOutput(framesPerBlock);
            a.Start(mixer);
            output = a;
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Blitz.Net", "AudioTrack unavailable, audio is silent: " + ex.Message);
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
        if (_running) return;
        _mixer = mixer;
        int rate = mixer.SampleRate;
        int blockBytes = _framesPerBlock * 2 * sizeof(float);
        int min = AudioTrack.GetMinBufferSize(rate, ChannelOut.Stereo, Encoding.PcmFloat);
        var attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Game)!
            .SetContentType(AudioContentType.Sonification)!
            .Build()!;
        var format = new AudioFormat.Builder()
            .SetEncoding(Encoding.PcmFloat)!
            .SetSampleRate(rate)!
            .SetChannelMask(ChannelOut.Stereo)!
            .Build()!;
        _track = new AudioTrack.Builder()
            .SetAudioAttributes(attributes)!
            .SetAudioFormat(format)!
            .SetBufferSizeInBytes(Math.Max(min, blockBytes * 3))!
            .SetTransferMode(AudioTrackMode.Stream)!
            .SetPerformanceMode(AudioTrackPerformanceMode.LowLatency)!
            .Build()!;
        if (_track.State != AudioTrackState.Initialized)
        {
            _track.Release();
            _track = null;
            throw new InvalidOperationException("AudioTrack failed to initialise.");
        }
        Name = $"Android AudioTrack ({rate} Hz float, {_track.BufferSizeInFrames} frame buffer)";
        _track.Play();
        _running = true;
        _thread = new Thread(Pump) { IsBackground = true, Name = "Blitz.Net AudioTrack", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    private unsafe void Pump()
    {
        var track = _track!;
        var mixer = _mixer!;
        int floats = _framesPerBlock * 2;
        int bytes = floats * sizeof(float);
        using var buffer = Java.Nio.ByteBuffer.AllocateDirect(bytes)!;
        buffer.Order(Java.Nio.ByteOrder.NativeOrder()!);
        var address = (float*)JNIEnv.GetDirectBufferAddress(buffer.Handle);
        try
        {
            while (_running)
            {
                mixer.Render(new Span<float>(address, floats));
                buffer.Rewind();
                int written = track.Write(buffer, bytes, WriteMode.Blocking);
                if (written < 0) break; // track released or dead
            }
        }
        catch (Exception ex)
        {
            global::Android.Util.Log.Warn("Blitz.Net", "Audio streaming stopped: " + ex.Message);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        if (!_running) return;
        _running = false;
        var track = _track;
        try { track?.Pause(); track?.Flush(); } catch (Exception) { /* already gone */ }
        _thread?.Join(500);
        _thread = null;
        try { track?.Stop(); track?.Release(); } catch (Exception) { /* already gone */ }
        track?.Dispose();
        _track = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        MobilePlatform.Lifecycle.UntrackAudio(this);
        Stop();
    }
}

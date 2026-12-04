using System.Diagnostics;
using Silk.NET.OpenAL;

namespace Blitz.Net.Audio.OpenAL;

/// <summary>
/// Desktop audio output: streams an <see cref="AudioMixer"/> to OpenAL Soft. A dedicated thread keeps a small queue of
/// 16-bit stereo buffers filled by calling <see cref="AudioMixer.Render"/>, which keeps the mixer itself completely
/// platform independent. Latency ≈ BufferCount × BufferFrames / SampleRate (default 4 × 512 @ 48 kHz ≈ 43 ms).
/// </summary>
/// <remarks>
/// OpenAL only exposes float32 buffers through an extension, so the backend converts to 16-bit PCM, which every
/// OpenAL implementation supports. All OpenAL calls happen on the streaming thread (the context is made current there).
/// </remarks>
public sealed unsafe class OpenALAudioOutput : IAudioOutput
{
    private readonly int _bufferFrames;
    private readonly int _bufferCount;
    private readonly string? _deviceName;
    private readonly Action<string> _log;
    private Thread? _thread;
    private volatile bool _running;
    private AudioMixer? _mixer;
    private Exception? _startError;
    private readonly ManualResetEventSlim _started = new(false);

    /// <summary>Creates an (unstarted) OpenAL output.</summary>
    /// <param name="bufferFrames">Frames per streaming buffer.</param>
    /// <param name="bufferCount">Number of queued buffers (2–8).</param>
    /// <param name="deviceName">Specific device, or null for the default device.</param>
    /// <param name="log">Log sink (defaults to stderr).</param>
    public OpenALAudioOutput(int bufferFrames = 512, int bufferCount = 4, string? deviceName = null, Action<string>? log = null)
    {
        _bufferFrames = Math.Clamp(bufferFrames, 64, 8192);
        _bufferCount = Math.Clamp(bufferCount, 2, 8);
        _deviceName = deviceName;
        _log = log ?? (m => Console.Error.WriteLine(m));
    }

    /// <inheritdoc />
    public string Name { get; private set; } = "OpenAL";

    /// <inheritdoc />
    public bool IsRunning => _running;

    /// <summary>Number of times the source ran dry and had to be restarted (useful to tune buffer sizes).</summary>
    public int Underruns { get; private set; }

    /// <summary>
    /// Tries to open an OpenAL device; returns a started <see cref="NullAudioOutput"/> if that fails (no device, no
    /// native library...). Games can call this unconditionally and always get a working output.
    /// </summary>
    public static IAudioOutput CreateOrFallback(AudioMixer mixer, Action<string>? log = null, int bufferFrames = 512, int bufferCount = 4)
    {
        log ??= m => Console.Error.WriteLine(m);
        var output = new OpenALAudioOutput(bufferFrames, bufferCount, log: log);
        try
        {
            output.Start(mixer);
            return output;
        }
        catch (Exception ex)
        {
            output.Dispose();
            log($"[Blitz.Net.Audio] OpenAL unavailable ({ex.Message}); falling back to silent output.");
            var nul = new NullAudioOutput();
            nul.Start(mixer);
            return nul;
        }
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">No device could be opened.</exception>
    public void Start(AudioMixer mixer)
    {
        ArgumentNullException.ThrowIfNull(mixer);
        if (_running) return;
        _mixer = mixer;
        _startError = null;
        _started.Reset();
        _running = true;
        _thread = new Thread(ThreadMain) { IsBackground = true, Name = "Blitz.Net OpenAL", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _started.Wait();
        if (_startError is not null)
        {
            _running = false;
            _thread.Join();
            _thread = null;
            throw new InvalidOperationException(_startError.Message, _startError);
        }
    }

    /// <inheritdoc />
    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _thread?.Join();
        _thread = null;
    }

    private void ThreadMain()
    {
        ALContext? alc = null;
        AL? al = null;
        Device* device = null;
        Context* context = null;
        uint source = 0;
        uint[] buffers = [];
        try
        {
            alc = ALContext.GetApi(true);
            al = AL.GetApi(true);
            device = alc.OpenDevice(_deviceName ?? string.Empty);
            if (device == null) throw new InvalidOperationException("No OpenAL audio device available.");
            context = alc.CreateContext(device, null);
            if (context == null || !alc.MakeContextCurrent(context)) throw new InvalidOperationException("Could not create an OpenAL context.");
            Name = "OpenAL: " + (alc.GetContextProperty(device, GetContextString.DeviceSpecifier) ?? "default");

            source = al.GenSource();
            buffers = al.GenBuffers(_bufferCount);
            var mixer = _mixer!;
            var floatBuf = new float[_bufferFrames * 2];
            var pcm = new short[_bufferFrames * 2];
            int bytes = pcm.Length * sizeof(short);

            // Prime every buffer before playing.
            foreach (uint b in buffers)
            {
                Fill(mixer, floatBuf, pcm);
                fixed (short* p = pcm) al.BufferData(b, BufferFormat.Stereo16, p, bytes, mixer.SampleRate);
                al.SourceQueueBuffers(source, 1, &b);
            }
            al.SourcePlay(source);
            var err = al.GetError();
            if (err != AudioError.NoError) throw new InvalidOperationException($"OpenAL error while starting: {err}.");
            _started.Set();

            // Sleep for roughly a quarter of a buffer between polls: low CPU, plenty of headroom.
            int sleepMs = Math.Max(1, _bufferFrames * 1000 / mixer.SampleRate / 4);
            while (_running)
            {
                al.GetSourceProperty(source, GetSourceInteger.BuffersProcessed, out int processed);
                while (processed-- > 0)
                {
                    uint b;
                    al.SourceUnqueueBuffers(source, 1, &b);
                    Fill(mixer, floatBuf, pcm);
                    fixed (short* p = pcm) al.BufferData(b, BufferFormat.Stereo16, p, bytes, mixer.SampleRate);
                    al.SourceQueueBuffers(source, 1, &b);
                }
                al.GetSourceProperty(source, GetSourceInteger.SourceState, out int state);
                if (state != (int)SourceState.Playing)
                {
                    Underruns++;
                    al.SourcePlay(source);
                }
                Thread.Sleep(sleepMs);
            }
            al.SourceStop(source);
        }
        catch (Exception ex)
        {
            if (!_started.IsSet)
            {
                _startError = ex;
                _started.Set();
            }
            else
            {
                _log($"[Blitz.Net.Audio] OpenAL streaming stopped: {ex.Message}");
            }
            _running = false;
        }
        finally
        {
            try
            {
                if (al is not null)
                {
                    if (source != 0) al.DeleteSource(source);
                    if (buffers.Length > 0) al.DeleteBuffers(buffers);
                }
                if (alc is not null)
                {
                    if (context != null) { alc.MakeContextCurrent(null); alc.DestroyContext(context); }
                    if (device != null) alc.CloseDevice(device);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("OpenAL cleanup failed: " + ex.Message);
            }
            al?.Dispose();
            alc?.Dispose();
        }
    }

    private static void Fill(AudioMixer mixer, float[] floatBuf, short[] pcm)
    {
        mixer.Render(floatBuf);
        AudioMath.ToPcm16(floatBuf, pcm);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Stop();
        _started.Dispose();
    }
}

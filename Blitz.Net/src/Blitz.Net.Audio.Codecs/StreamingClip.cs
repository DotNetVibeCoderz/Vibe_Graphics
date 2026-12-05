namespace Blitz.Net.Audio.Codecs;

/// <summary>
/// Streams an encoded file (OGG, MP3, WAV) into the <see cref="AudioMixer"/> without ever decoding all of it: a
/// producer decodes and resamples small chunks into a lock-free ring buffer, and the mixer's audio thread pulls from
/// that buffer through <see cref="IAudioVoiceSource"/>. Typical memory use is ~1 second of PCM instead of minutes.
/// </summary>
/// <remarks>
/// <para><b>Threads.</b> On desktop and mobile the producer is a dedicated background thread that sleeps until the
/// mixer consumes data. In the browser (single-threaded WebAssembly) there is no thread: <see cref="Read"/> tops the
/// buffer up itself, which is cheap because decoding is a few hundred microseconds per block. Call <see cref="Pump"/>
/// from your update loop to move that work off the audio callback if you prefer.</para>
/// <para><b>Allocation.</b> All buffers are allocated in the constructor; <see cref="Read"/> and the producer loop do
/// not allocate (NVorbis and NLayer allocate a little internally while decoding, on the producer side).</para>
/// <para><b>Looping</b> is gapless: on end of file the decoder rewinds and the resampler keeps interpolating across
/// the seam.</para>
/// </remarks>
public sealed class StreamingClip : IAudioVoiceSource, IDisposable
{
    private const int DecodeChunk = 2048;

    private readonly IAudioStreamDecoder _decoder;
    private readonly int _srcChannels;
    private readonly float[] _decode;     // raw decoder output, source channels
    private readonly float[] _src;        // channel-mapped source frames awaiting resampling
    private int _srcCount;
    private double _pos;                  // fractional read position within _src
    private readonly double _step;        // source frames per output frame
    private bool _srcEof;

    private readonly float[] _ring;
    private readonly int _capacity;       // frames
    private long _write, _read;           // frame counters (producer / consumer)

    private readonly Thread? _thread;
    private readonly AutoResetEvent? _wake;
    private readonly object _fillLock = new();
    private volatile bool _disposed;
    private volatile bool _ended;
    private volatile bool _loop;
    private long _underruns;
    private long _framesPlayed;

    /// <summary>Creates a stream over an open decoder, which the clip owns and disposes.</summary>
    /// <param name="decoder">Source of encoded frames, e.g. from <see cref="AudioDecoder.OpenDecoder"/>.</param>
    /// <param name="mixerSampleRate">Output rate; pass <see cref="AudioMixer.SampleRate"/>.</param>
    /// <param name="loop">Loop gaplessly at end of file.</param>
    /// <param name="bufferSeconds">Ring buffer length. Larger survives longer hitches; 0.5–2 s is typical.</param>
    /// <param name="backgroundThread">Decode on a dedicated thread. Defaults to true except in the browser.</param>
    public StreamingClip(IAudioStreamDecoder decoder, int mixerSampleRate, bool loop = true, float bufferSeconds = 1f, bool? backgroundThread = null)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        if (mixerSampleRate < 8000) throw new ArgumentOutOfRangeException(nameof(mixerSampleRate));
        _decoder = decoder;
        _srcChannels = decoder.Channels;
        Channels = Math.Min(2, _srcChannels);
        SampleRate = mixerSampleRate;
        SourceSampleRate = decoder.SampleRate;
        _loop = loop;
        _step = (double)decoder.SampleRate / mixerSampleRate;
        _decode = new float[DecodeChunk * _srcChannels];
        _src = new float[(DecodeChunk + 4) * Channels];
        _capacity = Math.Max(AudioMixer.MaxBlockFrames * 4, (int)(mixerSampleRate * Math.Clamp(bufferSeconds, 0.05f, 30f)));
        _ring = new float[_capacity * Channels];
        Duration = decoder.TotalFrames is { } total ? (double)total / decoder.SampleRate : null;

        bool threaded = backgroundThread ?? !OperatingSystem.IsBrowser();
        if (threaded)
        {
            _wake = new AutoResetEvent(false);
            _thread = new Thread(ProducerLoop) { IsBackground = true, Name = "Blitz StreamingClip", Priority = ThreadPriority.AboveNormal };
            Fill(); // prime the buffer so playback starts without an underrun
            _thread.Start();
        }
        else Fill();
    }

    /// <summary>Opens a file and streams it (format sniffed from its header).</summary>
    public static StreamingClip Open(string path, int mixerSampleRate, bool loop = true, float bufferSeconds = 1f) =>
        new(AudioDecoder.OpenDecoder(File.OpenRead(path)), mixerSampleRate, loop, bufferSeconds);

    /// <summary>Streams from a stream (taken over and disposed with the clip).</summary>
    public static StreamingClip Open(Stream stream, int mixerSampleRate, bool loop = true, float bufferSeconds = 1f) =>
        new(AudioDecoder.OpenDecoder(stream), mixerSampleRate, loop, bufferSeconds);

    /// <inheritdoc />
    public int Channels { get; }

    /// <summary>Output (mixer) sample rate.</summary>
    public int SampleRate { get; }

    /// <summary>The file's own sample rate.</summary>
    public int SourceSampleRate { get; }

    /// <summary>Length of one pass through the file in seconds, when known.</summary>
    public double? Duration { get; }

    /// <summary>Format being decoded.</summary>
    public AudioFormat Format => _decoder.Format;

    /// <summary>Loop at end of file. Can be changed while playing.</summary>
    public bool Loop { get => _loop; set => _loop = value; }

    /// <summary>True once a non-looping stream has delivered its last frame.</summary>
    public bool IsEnded => _ended && Volatile.Read(ref _write) == Volatile.Read(ref _read);

    /// <summary>Seconds of decoded audio waiting in the ring buffer.</summary>
    public double BufferedSeconds => (double)(Volatile.Read(ref _write) - Volatile.Read(ref _read)) / SampleRate;

    /// <summary>Ring buffer capacity in seconds.</summary>
    public double CapacitySeconds => (double)_capacity / SampleRate;

    /// <summary>Seconds delivered to the mixer so far (keeps counting across loops).</summary>
    public double PlayedSeconds => (double)Interlocked.Read(ref _framesPlayed) / SampleRate;

    /// <summary>Playback position within the file, when its duration is known.</summary>
    public double Position => Duration is { } d && d > 0 ? PlayedSeconds % d : PlayedSeconds;

    /// <summary>Blocks in which the mixer found the buffer empty (should stay 0).</summary>
    public long Underruns => Interlocked.Read(ref _underruns);

    /// <summary>A decoder error raised on the producer, if any; the stream ends when one occurs.</summary>
    public Exception? Error { get; private set; }

    /// <summary>True when a background thread does the decoding.</summary>
    public bool IsThreaded => _thread != null;

    /// <summary>Tops the buffer up on the calling thread (useful when <see cref="IsThreaded"/> is false).</summary>
    public void Pump() { if (_thread == null) Fill(); }

    /// <inheritdoc />
    public int Read(Span<float> destination, int frames)
    {
        if (_thread == null && Volatile.Read(ref _write) - _read < frames) Fill();
        long available = Volatile.Read(ref _write) - _read;
        int n = (int)Math.Min(available, frames);
        int ch = Channels;
        int start = (int)(_read % _capacity);
        int first = Math.Min(n, _capacity - start);
        _ring.AsSpan(start * ch, first * ch).CopyTo(destination);
        if (n > first) _ring.AsSpan(0, (n - first) * ch).CopyTo(destination[(first * ch)..]);
        Volatile.Write(ref _read, _read + n);
        Interlocked.Add(ref _framesPlayed, n);
        _wake?.Set();
        if (n == frames) return n;
        if (_ended && Volatile.Read(ref _write) == _read) return n; // end of a non-looping stream
        // Underrun: the producer fell behind. Pad with silence and keep the voice alive.
        destination.Slice(n * ch, (frames - n) * ch).Clear();
        Interlocked.Increment(ref _underruns);
        return frames;
    }

    private void ProducerLoop()
    {
        while (!_disposed)
        {
            Fill();
            if (_ended) break;
            _wake!.WaitOne(20);
        }
    }

    /// <summary>Decodes and resamples until the ring is full or the stream ends.</summary>
    private void Fill()
    {
        lock (_fillLock)
        {
            try
            {
                while (!_disposed && !_ended)
                {
                    long free = _capacity - (Volatile.Read(ref _write) - Volatile.Read(ref _read));
                    if (free <= 0) return;
                    if (!Produce((int)Math.Min(free, DecodeChunk))) return;
                }
            }
            catch (Exception ex)
            {
                Error = ex;
                _ended = true;
            }
        }
    }

    // Produces up to maxFrames output frames into the ring. Returns false when nothing more can be produced right now.
    private bool Produce(int maxFrames)
    {
        int ch = Channels;
        if (_srcCount - (int)_pos < 2 && !_srcEof)
        {
            // Compact the consumed source frames, then decode another chunk behind the remainder.
            int ip = Math.Min((int)_pos, _srcCount);
            int keep = _srcCount - ip;
            if (keep > 0 && ip > 0) _src.AsSpan(ip * ch, keep * ch).CopyTo(_src);
            _srcCount = keep;
            _pos -= ip;
            int room = _src.Length / ch - _srcCount;
            int got = _decoder.Read(_decode, 0, Math.Min(DecodeChunk, room));
            if (got <= 0)
            {
                if (_loop)
                {
                    _decoder.Rewind();
                    got = _decoder.Read(_decode, 0, Math.Min(DecodeChunk, room));
                }
                if (got <= 0) _srcEof = true;
            }
            if (got > 0)
            {
                ChannelMap.Copy(_decode.AsSpan(0, got * _srcChannels), _srcChannels, _src.AsSpan(_srcCount * ch, got * ch), ch);
                _srcCount += got;
            }
        }

        int produced = 0;
        long w = _write;
        while (produced < maxFrames && _pos + 1 < _srcCount)
        {
            int i0 = (int)_pos;
            float t = (float)(_pos - i0);
            int o = (int)(w % _capacity) * ch;
            int a = i0 * ch, b = a + ch;
            for (int c = 0; c < ch; c++)
            {
                float s0 = _src[a + c];
                _ring[o + c] = s0 + (_src[b + c] - s0) * t;
            }
            w++;
            produced++;
            _pos += _step;
        }
        if (produced > 0) Volatile.Write(ref _write, w);
        if (produced == 0 && _srcEof && _pos + 1 >= _srcCount)
        {
            _ended = true;
            return false;
        }
        return produced > 0 || !_srcEof;
    }

    /// <summary>Stops the producer thread and disposes the decoder.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wake?.Set();
        _thread?.Join(500);
        lock (_fillLock) _decoder.Dispose();
        _wake?.Dispose();
    }
}

using NLayer;
using NVorbis;

namespace Blitz.Net.Audio.Codecs;

/// <summary>Encoded audio container formats understood by <see cref="AudioDecoder"/>.</summary>
public enum AudioFormat : byte
{
    /// <summary>Not recognised.</summary>
    Unknown,
    /// <summary>RIFF/WAVE PCM or float.</summary>
    Wav,
    /// <summary>Ogg container with a Vorbis stream (decoded by NVorbis).</summary>
    OggVorbis,
    /// <summary>MPEG-1/2 Layer III (decoded by NLayer).</summary>
    Mp3,
}

/// <summary>
/// Pull decoder for one encoded stream. Produces interleaved float frames at the file's own rate and channel count;
/// resampling and channel mapping are done by the caller (<see cref="AudioDecoder"/> or <see cref="StreamingClip"/>).
/// </summary>
public interface IAudioStreamDecoder : IDisposable
{
    /// <summary>Format being decoded.</summary>
    AudioFormat Format { get; }
    /// <summary>Channels in the file (may be more than two).</summary>
    int Channels { get; }
    /// <summary>Samples per second per channel.</summary>
    int SampleRate { get; }
    /// <summary>Total frames, when the container knows it (otherwise null).</summary>
    long? TotalFrames { get; }
    /// <summary>
    /// Decodes up to <paramref name="frames"/> frames into <paramref name="buffer"/> starting at <paramref name="offset"/>
    /// (interleaved, <see cref="Channels"/> samples per frame). Returns frames decoded; 0 means end of stream.
    /// </summary>
    int Read(float[] buffer, int offset, int frames);
    /// <summary>Seeks back to the first frame (used for looping).</summary>
    void Rewind();
}

/// <summary>OGG Vorbis via NVorbis (MIT).</summary>
internal sealed class VorbisStreamDecoder : IAudioStreamDecoder
{
    private readonly VorbisReader _reader;

    public VorbisStreamDecoder(Stream stream, bool leaveOpen)
    {
        _reader = new VorbisReader(stream, closeOnDispose: !leaveOpen);
        if (_reader.Channels <= 0 || _reader.SampleRate <= 0) throw new InvalidDataException("Not a decodable Vorbis stream.");
    }

    public AudioFormat Format => AudioFormat.OggVorbis;
    public int Channels => _reader.Channels;
    public int SampleRate => _reader.SampleRate;
    public long? TotalFrames { get { long n = _reader.TotalSamples; return n > 0 ? n : null; } }

    public int Read(float[] buffer, int offset, int frames)
    {
        int ch = _reader.Channels;
        int got = _reader.ReadSamples(buffer, offset, frames * ch);
        return got / ch;
    }

    public void Rewind() => _reader.SeekTo(0L);

    public void Dispose() => _reader.Dispose();
}

/// <summary>MP3 via NLayer (MIT).</summary>
internal sealed class Mp3StreamDecoder : IAudioStreamDecoder
{
    private readonly MpegFile _file;
    private readonly Stream _stream;
    private readonly bool _leaveOpen;

    public Mp3StreamDecoder(Stream stream, bool leaveOpen)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        _file = new MpegFile(stream);
        if (_file.Channels <= 0 || _file.SampleRate <= 0) throw new InvalidDataException("Not a decodable MP3 stream.");
    }

    public AudioFormat Format => AudioFormat.Mp3;
    public int Channels => _file.Channels;
    public int SampleRate => _file.SampleRate;
    public long? TotalFrames { get { long n = _file.Length / (sizeof(float) * Math.Max(1, _file.Channels)); return n > 0 ? n : null; } }

    public int Read(float[] buffer, int offset, int frames)
    {
        int ch = _file.Channels;
        int got = _file.ReadSamples(buffer, offset, frames * ch);
        return got / ch;
    }

    public void Rewind() => _file.Time = TimeSpan.Zero;

    public void Dispose()
    {
        _file.Dispose();
        if (!_leaveOpen) _stream.Dispose();
    }
}

/// <summary>WAV: decoded up front with the core <see cref="WavCodec"/>, then served frame by frame.</summary>
internal sealed class ClipStreamDecoder(AudioClip clip) : IAudioStreamDecoder
{
    private int _frame;

    public AudioFormat Format => AudioFormat.Wav;
    public int Channels => clip.Channels;
    public int SampleRate => clip.SampleRate;
    public long? TotalFrames => clip.FrameCount;

    public int Read(float[] buffer, int offset, int frames)
    {
        int n = Math.Min(frames, clip.FrameCount - _frame);
        if (n <= 0) return 0;
        clip.Samples.Slice(_frame * clip.Channels, n * clip.Channels).CopyTo(buffer.AsSpan(offset));
        _frame += n;
        return n;
    }

    public void Rewind() => _frame = 0;
    public void Dispose() { }
}

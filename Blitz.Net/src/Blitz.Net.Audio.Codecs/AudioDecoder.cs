namespace Blitz.Net.Audio.Codecs;

/// <summary>
/// Decodes OGG Vorbis, MP3 and WAV into <see cref="AudioClip"/>s, or opens them as streams for
/// <see cref="StreamingClip"/>. The format is sniffed from the first bytes, so file extensions do not matter.
/// </summary>
/// <remarks>
/// Use <see cref="Load(string, int)"/> for short sound effects (fully decoded, ready for the mixer's zero-cost
/// playback path) and <see cref="StreamingClip"/> for music (decoded a little at a time). Files with more than two
/// channels keep their first two (front left/right).
/// </remarks>
public static class AudioDecoder
{
    /// <summary>Identifies the format from the first bytes of a file (12 bytes are enough).</summary>
    public static AudioFormat Detect(ReadOnlySpan<byte> header)
    {
        if (header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) && header.Slice(8, 4).SequenceEqual("WAVE"u8)) return AudioFormat.Wav;
        if (header.Length >= 4 && header[..4].SequenceEqual("OggS"u8)) return AudioFormat.OggVorbis;
        if (header.Length >= 3 && header[..3].SequenceEqual("ID3"u8)) return AudioFormat.Mp3;
        // MPEG audio frame sync: 11 set bits, layer bits 01 (Layer III).
        if (header.Length >= 2 && header[0] == 0xFF && (header[1] & 0xE0) == 0xE0 && (header[1] & 0x06) == 0x02) return AudioFormat.Mp3;
        return AudioFormat.Unknown;
    }

    /// <summary>Guesses a format from a file extension (<c>.ogg</c>, <c>.oga</c>, <c>.mp3</c>, <c>.wav</c>).</summary>
    public static AudioFormat FromExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".ogg" or ".oga" => AudioFormat.OggVorbis,
        ".mp3" => AudioFormat.Mp3,
        ".wav" or ".wave" => AudioFormat.Wav,
        _ => AudioFormat.Unknown,
    };

    /// <summary>
    /// Opens a pull decoder over a seekable stream. The decoder takes ownership of the stream unless
    /// <paramref name="leaveOpen"/> is set. Throws <see cref="InvalidDataException"/> for unknown formats.
    /// </summary>
    public static IAudioStreamDecoder OpenDecoder(Stream stream, AudioFormat format = AudioFormat.Unknown, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanSeek)
        {
            // Both decoders seek (Vorbis to find the last page, NLayer to rewind); buffer non-seekable input.
            var ms = new MemoryStream();
            stream.CopyTo(ms);
            if (!leaveOpen) stream.Dispose();
            ms.Position = 0;
            stream = ms;
            leaveOpen = false;
        }
        if (format == AudioFormat.Unknown)
        {
            Span<byte> head = stackalloc byte[12];
            long start = stream.Position;
            int n = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            stream.Position = start;
            format = Detect(head[..n]);
        }
        switch (format)
        {
            case AudioFormat.OggVorbis: return new VorbisStreamDecoder(stream, leaveOpen);
            case AudioFormat.Mp3: return new Mp3StreamDecoder(stream, leaveOpen);
            case AudioFormat.Wav:
                var clip = WavCodec.Read(stream);
                if (!leaveOpen) stream.Dispose();
                return new ClipStreamDecoder(clip);
            default:
                throw new InvalidDataException("Unrecognised audio format (expected OGG Vorbis, MP3 or WAV).");
        }
    }

    /// <summary>
    /// Fully decodes a file. When <paramref name="targetSampleRate"/> is positive (pass <see cref="AudioMixer.SampleRate"/>)
    /// the clip is resampled to it.
    /// </summary>
    public static AudioClip Load(string path, int targetSampleRate = 0)
    {
        using var fs = File.OpenRead(path);
        return Load(fs, targetSampleRate, Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>Fully decodes a stream (format sniffed). The stream is left open.</summary>
    public static AudioClip Load(Stream stream, int targetSampleRate = 0, string? name = null)
    {
        using var decoder = OpenDecoder(stream, AudioFormat.Unknown, leaveOpen: true);
        return Decode(decoder, targetSampleRate, name);
    }

    /// <summary>Fully decodes in-memory file bytes.</summary>
    public static AudioClip Load(byte[] data, int targetSampleRate = 0, string? name = null)
    {
        using var ms = new MemoryStream(data, writable: false);
        return Load(ms, targetSampleRate, name);
    }

    /// <summary>Drains a decoder into a clip (mono stays mono; two or more channels become stereo).</summary>
    public static AudioClip Decode(IAudioStreamDecoder decoder, int targetSampleRate = 0, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(decoder);
        int srcCh = decoder.Channels, outCh = Math.Min(2, srcCh);
        const int chunk = 4096;
        var buf = new float[chunk * srcCh];
        long hint = decoder.TotalFrames ?? decoder.SampleRate;
        var output = new float[(int)Math.Clamp(hint, 1, int.MaxValue / 4) * outCh];
        int frames = 0;
        while (true)
        {
            int got = decoder.Read(buf, 0, chunk);
            if (got <= 0) break;
            if ((long)(frames + got) * outCh > output.Length) Array.Resize(ref output, Math.Max(output.Length * 2, (frames + got) * outCh));
            ChannelMap.Copy(buf.AsSpan(0, got * srcCh), srcCh, output.AsSpan(frames * outCh, got * outCh), outCh);
            frames += got;
        }
        if (output.Length != frames * outCh) Array.Resize(ref output, frames * outCh);
        var clip = new AudioClip(output, outCh, decoder.SampleRate, name);
        return targetSampleRate > 0 ? clip.Resample(targetSampleRate) : clip;
    }
}

/// <summary>Channel conversion helpers shared by the decoders.</summary>
internal static class ChannelMap
{
    /// <summary>Copies interleaved frames, keeping the first <paramref name="dstCh"/> channels (dstCh ≤ srcCh) or duplicating mono.</summary>
    public static void Copy(ReadOnlySpan<float> src, int srcCh, Span<float> dst, int dstCh)
    {
        if (srcCh == dstCh) { src.CopyTo(dst); return; }
        int frames = src.Length / srcCh;
        if (srcCh == 1)
        {
            for (int f = 0; f < frames; f++) { float s = src[f]; dst[f * 2] = s; dst[f * 2 + 1] = s; }
            return;
        }
        for (int f = 0; f < frames; f++)
            for (int c = 0; c < dstCh; c++) dst[f * dstCh + c] = src[f * srcCh + c];
    }
}

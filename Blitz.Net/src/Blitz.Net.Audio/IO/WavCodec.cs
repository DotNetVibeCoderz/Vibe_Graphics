using System.Buffers.Binary;

namespace Blitz.Net.Audio;

/// <summary>
/// Minimal RIFF/WAVE codec. Reads PCM 8/16/24/32-bit integer and IEEE float 32/64-bit files (including
/// WAVE_FORMAT_EXTENSIBLE headers) and writes 16-bit PCM. Files with more than two channels are downmixed to stereo
/// by keeping the first two channels.
/// </summary>
public static class WavCodec
{
    private const ushort FormatPcm = 1;
    private const ushort FormatFloat = 3;
    private const ushort FormatExtensible = 0xFFFE;

    /// <summary>Reads a WAV file from disk.</summary>
    public static AudioClip Load(string path, int targetSampleRate = 0)
    {
        var clip = Read(File.ReadAllBytes(path), targetSampleRate);
        return clip;
    }

    /// <summary>Reads a WAV stream.</summary>
    public static AudioClip Read(Stream stream, int targetSampleRate = 0)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Read(ms.GetBuffer().AsSpan(0, (int)ms.Length), targetSampleRate);
    }

    /// <summary>
    /// Decodes WAV bytes. When <paramref name="targetSampleRate"/> is positive the clip is resampled to it, which is
    /// what you want when loading for an <see cref="AudioMixer"/> (pass <see cref="AudioMixer.SampleRate"/>).
    /// </summary>
    public static AudioClip Read(ReadOnlySpan<byte> data, int targetSampleRate = 0)
    {
        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Not a RIFF/WAVE file.");

        ushort format = 0, channels = 0, bits = 0;
        int sampleRate = 0;
        ReadOnlySpan<byte> pcm = default;
        bool haveFmt = false, haveData = false;
        int pos = 12;
        while (pos + 8 <= data.Length)
        {
            var id = data.Slice(pos, 4);
            int size = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(pos + 4, 4));
            int body = pos + 8;
            if (size < 0) throw new InvalidDataException("Corrupt chunk size.");
            int available = Math.Min(size, data.Length - body);
            if (id.SequenceEqual("fmt "u8))
            {
                var f = data.Slice(body, available);
                if (f.Length < 16) throw new InvalidDataException("fmt chunk too small.");
                format = BinaryPrimitives.ReadUInt16LittleEndian(f);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(f[2..]);
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(f[4..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(f[14..]);
                if (format == FormatExtensible && f.Length >= 26)
                    format = BinaryPrimitives.ReadUInt16LittleEndian(f[24..]); // first two bytes of the sub-format GUID
                haveFmt = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                pcm = data.Slice(body, available);
                haveData = true;
            }
            pos = body + size + (size & 1); // chunks are word aligned
        }
        if (!haveFmt || !haveData) throw new InvalidDataException("WAV file is missing fmt or data chunk.");
        if (channels == 0 || sampleRate <= 0) throw new InvalidDataException("Invalid WAV format.");

        int bytesPerSample = bits / 8;
        if (bytesPerSample == 0) throw new InvalidDataException("Invalid bit depth.");
        int frameBytes = bytesPerSample * channels;
        int frames = pcm.Length / frameBytes;
        int outChannels = Math.Min((int)channels, 2);
        var samples = new float[frames * outChannels];

        for (int f = 0; f < frames; f++)
        {
            var frame = pcm.Slice(f * frameBytes, frameBytes);
            for (int c = 0; c < outChannels; c++)
                samples[f * outChannels + c] = DecodeSample(frame.Slice(c * bytesPerSample, bytesPerSample), format, bits);
        }

        var clip = new AudioClip(samples, outChannels, sampleRate);
        return targetSampleRate > 0 ? clip.Resample(targetSampleRate) : clip;
    }

    private static float DecodeSample(ReadOnlySpan<byte> s, ushort format, ushort bits)
    {
        if (format == FormatFloat)
        {
            return bits switch
            {
                32 => BinaryPrimitives.ReadSingleLittleEndian(s),
                64 => (float)BinaryPrimitives.ReadDoubleLittleEndian(s),
                _ => throw new NotSupportedException($"Unsupported float WAV bit depth {bits}."),
            };
        }
        if (format != FormatPcm) throw new NotSupportedException($"Unsupported WAV format tag {format}.");
        return bits switch
        {
            8 => (s[0] - 128) / 128f,
            16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
            24 => ((s[0] | (s[1] << 8) | (s[2] << 16)) << 8 >> 8) / 8388608f,
            32 => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
            _ => throw new NotSupportedException($"Unsupported PCM WAV bit depth {bits}."),
        };
    }

    /// <summary>Encodes a clip as 16-bit PCM WAV (samples are clamped to [-1, 1]).</summary>
    public static byte[] Write(AudioClip clip)
    {
        var ms = new MemoryStream(44 + clip.Samples.Length * 2);
        Write(clip, ms);
        return ms.ToArray();
    }

    /// <summary>Saves a clip as 16-bit PCM WAV.</summary>
    public static void Save(AudioClip clip, string path)
    {
        using var fs = File.Create(path);
        Write(clip, fs);
    }

    /// <summary>Encodes a clip as 16-bit PCM WAV into a stream.</summary>
    public static void Write(AudioClip clip, Stream stream)
    {
        ArgumentNullException.ThrowIfNull(clip);
        var samples = clip.Samples;
        int dataBytes = samples.Length * 2;
        Span<byte> header = stackalloc byte[44];
        "RIFF"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], 36 + dataBytes);
        "WAVE"u8.CopyTo(header[8..]);
        "fmt "u8.CopyTo(header[12..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..], FormatPcm);
        BinaryPrimitives.WriteUInt16LittleEndian(header[22..], (ushort)clip.Channels);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], clip.SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(header[28..], clip.SampleRate * clip.Channels * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..], (ushort)(clip.Channels * 2));
        BinaryPrimitives.WriteUInt16LittleEndian(header[34..], 16);
        "data"u8.CopyTo(header[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(header[40..], dataBytes);
        stream.Write(header);

        Span<byte> chunk = stackalloc byte[4096];
        int n = 0;
        foreach (float s in samples)
        {
            BinaryPrimitives.WriteInt16LittleEndian(chunk[n..], AudioMath.ToPcm16(s));
            n += 2;
            if (n == chunk.Length) { stream.Write(chunk); n = 0; }
        }
        if (n > 0) stream.Write(chunk[..n]);
    }
}

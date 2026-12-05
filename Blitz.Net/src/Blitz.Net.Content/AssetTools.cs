using System.Runtime.InteropServices;
using Blitz.Net.Audio;
using Blitz.Net.Audio.Codecs;
using Blitz.Net.Content.Native;
using Blitz.Net.Graphics;

namespace Blitz.Net.Content;

/// <summary>Whether the native blitz_assets library is usable; every tool falls back to managed code without it.</summary>
public static class AssetsRuntime
{
    private static readonly Lazy<string?> Probe = new(() =>
    {
        try
        {
            uint v = AssetsNative.ba_version();
            return v >> 16 == 1 ? null : $"blitz_assets API {v >> 16}.{v & 0xFFFF} does not match the bindings (1.x)";
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return $"native library blitz_assets not found ({e.GetType().Name})";
        }
    });

    /// <summary>True when the native library loaded (unless <see cref="ForceManaged"/>).</summary>
    public static bool IsAvailable => !ForceManaged && Probe.Value == null;

    /// <summary>Why <see cref="IsAvailable"/> is false.</summary>
    public static string? UnavailableReason => ForceManaged ? "managed fallback forced" : Probe.Value;

    /// <summary>Use the managed fallbacks even when the native library exists (tests, comparisons).</summary>
    public static bool ForceManaged { get; set; }
}

/// <summary>GPU block-compression format (values match <c>Blitz.Net.Gpu.BlockCompression</c>).</summary>
public enum BcFormat { Bc1 = 1, Bc3 = 3, Bc7 = 7 }

/// <summary>Resampling filter for <see cref="TextureTools.Resize"/>.</summary>
public enum ResizeFilter { Nearest = 0, Bilinear = 1, CatmullRom = 2, Lanczos3 = 3 }

/// <summary>Texture processing: PNG decode, resize, premultiply, BC compression. Native (Rust) when available.</summary>
public static unsafe class TextureTools
{
    /// <summary>Decodes a PNG into a premultiplied <see cref="Texture2D"/> (same rounding as <c>Texture2D.LoadPng</c>).</summary>
    public static Texture2D DecodePng(byte[] data)
    {
        if (!AssetsRuntime.IsAvailable) { using var ms = new MemoryStream(data, false); return PngCodec.Decode(ms); }
        uint w, h;
        nint buf;
        fixed (byte* p = data)
            if (AssetsNative.ba_image_decode(p, (ulong)data.Length, 1, &w, &h, &buf) != 0)
                throw new InvalidDataException(AssetsNative.LastError());
        var bytes = AssetsNative.Take(buf);
        return new Texture2D((int)w, (int)h, MemoryMarshal.Cast<byte, uint>(bytes).ToArray());
    }

    /// <summary>Resizes a premultiplied texture (premultiplied input filters edges correctly).</summary>
    public static Texture2D Resize(Texture2D source, int width, int height, ResizeFilter filter = ResizeFilter.Lanczos3)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (width == source.Width && height == source.Height) return source.Clone();
        var dst = new Texture2D(width, height);
        if (AssetsRuntime.IsAvailable)
        {
            fixed (uint* s = source.Pixels)
            fixed (uint* d = dst.Pixels)
                if (AssetsNative.ba_image_resize((byte*)s, (uint)source.Width, (uint)source.Height, (uint)width, (uint)height, (uint)filter, (byte*)d) != 0)
                    throw new InvalidOperationException(AssetsNative.LastError());
            dst.MarkDirty();
            return dst;
        }
        // Managed fallback: area average when shrinking, bilinear when growing.
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float x0 = x * (float)source.Width / width, x1 = (x + 1) * (float)source.Width / width;
            float y0 = y * (float)source.Height / height, y1 = (y + 1) * (float)source.Height / height;
            float r = 0, g = 0, b = 0, a = 0, n = 0;
            int sx0 = (int)x0, sx1 = Math.Max(sx0 + 1, (int)MathF.Ceiling(x1)), sy0 = (int)y0, sy1 = Math.Max(sy0 + 1, (int)MathF.Ceiling(y1));
            for (int sy = sy0; sy < Math.Min(sy1, source.Height); sy++)
            for (int sx = sx0; sx < Math.Min(sx1, source.Width); sx++)
            {
                uint p = source.Pixels[sy * source.Width + sx];
                r += p & 0xFF; g += (p >> 8) & 0xFF; b += (p >> 16) & 0xFF; a += p >> 24; n++;
            }
            if (n == 0) n = 1;
            dst.Pixels[y * width + x] = (uint)MathF.Round(r / n) | (uint)MathF.Round(g / n) << 8 | (uint)MathF.Round(b / n) << 16 | (uint)MathF.Round(a / n) << 24;
        }
        dst.MarkDirty();
        return dst;
    }

    /// <summary>True when <see cref="CompressBc"/> can run (it needs the native library; there is no managed encoder).</summary>
    public static bool CanCompress => AssetsRuntime.IsAvailable;

    /// <summary>Bytes of <paramref name="format"/> data for an image.</summary>
    public static int CompressedSize(BcFormat format, int width, int height) => ((width + 3) / 4) * ((height + 3) / 4) * (format == BcFormat.Bc1 ? 8 : 16);

    /// <summary>
    /// Block-compresses the texture's pixels as stored (premultiplied) with the Intel ISPC texture compressor.
    /// <paramref name="quality"/>: 0 fastest .. 3 best (BC7). Throws <see cref="NotSupportedException"/> without the native library.
    /// </summary>
    public static byte[] CompressBc(Texture2D source, BcFormat format, int quality = 2)
    {
        if (!CanCompress) throw new NotSupportedException($"BC texture compression is unavailable: {AssetsRuntime.UnavailableReason}. There is no managed encoder.");
        var output = new byte[CompressedSize(format, source.Width, source.Height)];
        fixed (uint* s = source.Pixels)
        fixed (byte* d = output)
            if (AssetsNative.ba_bc_compress((uint)format, (uint)Math.Clamp(quality, 0, 3), (byte*)s, (uint)source.Width, (uint)source.Height, d, (ulong)output.Length) != 0)
                throw new InvalidOperationException(AssetsNative.LastError());
        return output;
    }

    /// <summary>Decodes BC data back to a texture (native only), for previews and tests.</summary>
    public static Texture2D DecompressBc(byte[] data, int width, int height, BcFormat format)
    {
        if (!CanCompress) throw new NotSupportedException($"BC decompression is unavailable: {AssetsRuntime.UnavailableReason}.");
        var t = new Texture2D(width, height);
        fixed (byte* s = data)
        fixed (uint* d = t.Pixels)
            if (AssetsNative.ba_bc_decompress((uint)format, s, (ulong)data.Length, (uint)width, (uint)height, (byte*)d) != 0)
                throw new InvalidOperationException(AssetsNative.LastError());
        t.MarkDirty();
        return t;
    }

    /// <summary>Peak signal-to-noise ratio (dB) over RGBA between two equally sized textures.</summary>
    public static double Psnr(Texture2D a, Texture2D b)
    {
        double mse = 0;
        for (int i = 0; i < a.Pixels.Length; i++)
            for (int s = 0; s < 32; s += 8)
            {
                double d = (int)((a.Pixels[i] >> s) & 0xFF) - (int)((b.Pixels[i] >> s) & 0xFF);
                mse += d * d;
            }
        mse /= a.Pixels.Length * 4.0;
        return mse == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    /// <summary>Writes BC data as a DDS file (DXT1/DXT5, or a DX10 header for BC7): what <c>Blitz.Net.Gpu.CompressedTexture.LoadDds</c> reads.</summary>
    public static void WriteDds(Stream stream, int width, int height, BcFormat format, ReadOnlySpan<byte> data)
    {
        bool dx10 = format == BcFormat.Bc7;
        var h = new byte[dx10 ? 148 : 128];
        var s = h.AsSpan();
        static void U(Span<byte> s, int at, uint v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(s[at..], v);
        static uint Cc(string x) => (uint)(x[0] | x[1] << 8 | x[2] << 16 | x[3] << 24);
        U(s, 0, 0x20534444); U(s, 4, 124); U(s, 8, 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000);
        U(s, 12, (uint)height); U(s, 16, (uint)width); U(s, 20, (uint)CompressedSize(format, width, height));
        U(s, 28, 1); U(s, 76, 32); U(s, 80, 0x4);
        U(s, 84, format switch { BcFormat.Bc1 => Cc("DXT1"), BcFormat.Bc3 => Cc("DXT5"), _ => Cc("DX10") });
        U(s, 108, 0x1000);
        if (dx10) { U(s, 128, 98); U(s, 132, 3); U(s, 140, 1); }
        stream.Write(h);
        stream.Write(data[..CompressedSize(format, width, height)]);
    }
}

/// <summary>Decoded PCM audio: interleaved float samples.</summary>
public sealed record DecodedAudio(float[] Samples, int Channels, int SampleRate)
{
    public int Frames => Samples.Length / Math.Max(1, Channels);
}

/// <summary>Audio processing: decode (OGG/MP3/WAV), resample, encode WAV. Native (symphonia) when available, else Blitz.Net.Audio.Codecs.</summary>
public static unsafe class AudioTools
{
    /// <summary>Decodes a whole file. <paramref name="extension"/> ("ogg", "mp3", "wav") speeds up probing.</summary>
    public static DecodedAudio Decode(byte[] data, string? extension = null)
    {
        if (AssetsRuntime.IsAvailable)
        {
            byte[] hint = System.Text.Encoding.UTF8.GetBytes((extension ?? "").TrimStart('.'));
            uint ch, rate;
            nint buf;
            fixed (byte* p = data)
            fixed (byte* hp = hint)
                if (AssetsNative.ba_audio_decode(p, (ulong)data.Length, hp, (uint)hint.Length, &ch, &rate, &buf) != 0)
                    throw new InvalidDataException(AssetsNative.LastError());
            return new DecodedAudio(AssetsNative.TakeFloats(buf), (int)ch, (int)rate);
        }
        var clip = AudioDecoder.Load(data);
        return new DecodedAudio(clip.Samples.ToArray(), clip.Channels, clip.SampleRate);
    }

    /// <summary>Resamples to <paramref name="targetRate"/> (windowed sinc natively; Blitz.Net.Audio's resampler otherwise).</summary>
    public static DecodedAudio Resample(DecodedAudio audio, int targetRate)
    {
        if (audio.SampleRate == targetRate) return audio;
        if (AssetsRuntime.IsAvailable)
        {
            nint buf;
            fixed (float* p = audio.Samples)
                if (AssetsNative.ba_audio_resample(p, (ulong)audio.Frames, (uint)audio.Channels, (uint)audio.SampleRate, (uint)targetRate, &buf) != 0)
                    throw new InvalidOperationException(AssetsNative.LastError());
            return new DecodedAudio(AssetsNative.TakeFloats(buf), audio.Channels, targetRate);
        }
        if (audio.Channels is not (1 or 2)) throw new NotSupportedException("The managed resampler handles mono and stereo only.");
        var clip = new AudioClip(audio.Samples, audio.Channels, audio.SampleRate).Resample(targetRate);
        return new DecodedAudio(clip.Samples.ToArray(), clip.Channels, clip.SampleRate);
    }

    /// <summary>Mixes down to mono, or duplicates mono to stereo.</summary>
    public static DecodedAudio ToChannels(DecodedAudio a, int channels)
    {
        if (channels <= 0 || channels == a.Channels) return a;
        var o = new float[a.Frames * channels];
        for (int f = 0; f < a.Frames; f++)
        {
            if (channels == 1)
            {
                float s = 0;
                for (int c = 0; c < a.Channels; c++) s += a.Samples[f * a.Channels + c];
                o[f] = s / a.Channels;
            }
            else
                for (int c = 0; c < channels; c++) o[f * channels + c] = a.Samples[f * a.Channels + Math.Min(c, a.Channels - 1)];
        }
        return new DecodedAudio(o, channels, a.SampleRate);
    }

    /// <summary>Encodes a RIFF WAV: 16-bit PCM or 32-bit float.</summary>
    public static byte[] EncodeWav(DecodedAudio a, int bits = 16)
    {
        if (bits is not (16 or 32)) throw new ArgumentOutOfRangeException(nameof(bits), "16 or 32");
        if (AssetsRuntime.IsAvailable)
        {
            nint buf;
            fixed (float* p = a.Samples)
                if (AssetsNative.ba_wav_encode(p, (ulong)a.Frames, (uint)a.Channels, (uint)a.SampleRate, (uint)bits, &buf) != 0)
                    throw new InvalidOperationException(AssetsNative.LastError());
            return AssetsNative.Take(buf);
        }
        int bps = bits / 8, dataLen = a.Samples.Length * bps;
        var o = new byte[44 + dataLen];
        var s = o.AsSpan();
        static void U32(Span<byte> s, int at, uint v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(s[at..], v);
        static void U16(Span<byte> s, int at, ushort v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(s[at..], v);
        "RIFF"u8.CopyTo(s); U32(s, 4, (uint)(36 + dataLen)); "WAVEfmt "u8.CopyTo(s[8..]); U32(s, 16, 16);
        U16(s, 20, (ushort)(bits == 16 ? 1 : 3)); U16(s, 22, (ushort)a.Channels); U32(s, 24, (uint)a.SampleRate);
        U32(s, 28, (uint)(a.SampleRate * a.Channels * bps)); U16(s, 32, (ushort)(a.Channels * bps)); U16(s, 34, (ushort)bits);
        "data"u8.CopyTo(s[36..]); U32(s, 40, (uint)dataLen);
        for (int i = 0; i < a.Samples.Length; i++)
        {
            if (bits == 16) System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(s[(44 + i * 2)..], (short)MathF.Round(Math.Clamp(a.Samples[i], -1f, 1f) * 32767f));
            else System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(s[(44 + i * 4)..], a.Samples[i]);
        }
        return o;
    }
}

using Blitz.Net.Assets;

namespace Blitz.Net.Audio.Codecs;

/// <summary>
/// An encoded audio file kept compressed in memory (a few hundred KB for minutes of music). Create any number of
/// independent <see cref="StreamingClip"/>s from it, or decode it fully with <see cref="Decode"/>.
/// </summary>
public sealed class EncodedAudio
{
    /// <summary>Wraps file bytes; the format is sniffed from the header.</summary>
    public EncodedAudio(byte[] data, string? name = null)
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        Format = AudioDecoder.Detect(data.AsSpan(0, Math.Min(16, data.Length)));
        if (Format == AudioFormat.Unknown) throw new InvalidDataException($"'{name}' is not OGG Vorbis, MP3 or WAV.");
        Name = name ?? string.Empty;
    }

    /// <summary>The encoded bytes.</summary>
    public byte[] Data { get; }
    /// <summary>Detected format.</summary>
    public AudioFormat Format { get; }
    /// <summary>Asset path or name.</summary>
    public string Name { get; }

    /// <summary>Starts a new stream over the bytes (pass <see cref="AudioMixer.SampleRate"/>).</summary>
    public StreamingClip CreateStream(int mixerSampleRate, bool loop = true, float bufferSeconds = 1f, bool? backgroundThread = null) =>
        new(AudioDecoder.OpenDecoder(new MemoryStream(Data, writable: false), Format), mixerSampleRate, loop, bufferSeconds, backgroundThread);

    /// <summary>Decodes the whole file into a clip.</summary>
    public AudioClip Decode(int targetSampleRate = 0) => AudioDecoder.Load(Data, targetSampleRate, Name);
}

/// <summary>Registers audio loaders with an <see cref="AssetManager"/>.</summary>
public static class AudioAssetExtensions
{
    /// <summary>
    /// Adds loaders for <see cref="AudioClip"/> (.ogg, .mp3, .wav, fully decoded and resampled to
    /// <paramref name="mixerSampleRate"/>) and <see cref="EncodedAudio"/> (kept compressed for streaming).
    /// The format is detected from the file header, so any of the three extensions work with either type.
    /// </summary>
    /// <example><code>
    /// assets.RegisterAudioCodecs(mixer.SampleRate);
    /// var jump  = assets.Load&lt;AudioClip&gt;("sfx/jump.ogg");
    /// var music = assets.Load&lt;EncodedAudio&gt;("music/theme.ogg").CreateStream(mixer.SampleRate);
    /// mixer.PlayMusic(music);
    /// </code></example>
    public static AssetManager RegisterAudioCodecs(this AssetManager assets, int mixerSampleRate = 48000)
    {
        ArgumentNullException.ThrowIfNull(assets);
        assets.RegisterLoader((s, path, _) => AudioDecoder.Load(s, mixerSampleRate, path));
        assets.RegisterLoader((s, path, _) =>
        {
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return new EncodedAudio(ms.ToArray(), path);
        });
        return assets;
    }
}

using Blitz.Net.Assets;
using Blitz.Net.Audio;
using Blitz.Net.Audio.Codecs;

namespace Blitz.Net.Audio.Codecs.Tests;

public class AudioCodecTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    /// <summary>Frequency from positive-going zero crossings of one channel, skipping the encoder's edges.</summary>
    private static double Frequency(ReadOnlySpan<float> interleaved, int channels, int channel, int rate)
    {
        int frames = interleaved.Length / channels;
        int start = frames / 10, end = frames - frames / 10;
        int crossings = 0;
        for (int f = start + 1; f < end; f++)
            if (interleaved[(f - 1) * channels + channel] < 0 && interleaved[f * channels + channel] >= 0) crossings++;
        return crossings / ((end - start) / (double)rate);
    }

    [Fact]
    public void DetectRecognisesHeaders()
    {
        Assert.Equal(AudioFormat.OggVorbis, AudioDecoder.Detect("OggS\0\0\0\0\0\0\0\0"u8));
        Assert.Equal(AudioFormat.Wav, AudioDecoder.Detect("RIFF\0\0\0\0WAVEfmt "u8));
        Assert.Equal(AudioFormat.Mp3, AudioDecoder.Detect("ID3\u0004"u8));
        Assert.Equal(AudioFormat.Mp3, AudioDecoder.Detect([0xFF, 0xFB, 0x90, 0x00]));
        Assert.Equal(AudioFormat.Unknown, AudioDecoder.Detect("hello world!"u8));
        Assert.Equal(AudioFormat.OggVorbis, AudioDecoder.FromExtension("music/Theme.OGG"));
    }

    [Fact]
    public void DecodesOggVorbisStereo()
    {
        var clip = AudioDecoder.Load(Fixture("tone_stereo_44k.ogg"));
        Assert.Equal(2, clip.Channels);
        Assert.Equal(44100, clip.SampleRate);
        Assert.InRange(clip.Duration, 0.48, 0.56);
        Assert.InRange(Frequency(clip.Samples, 2, 0, clip.SampleRate), 430, 450);
        Assert.InRange(Frequency(clip.Samples, 2, 1, clip.SampleRate), 645, 675);
    }

    [Fact]
    public void DecodesOggAndResamplesToMixerRate()
    {
        var clip = AudioDecoder.Load(Fixture("tone_stereo_44k.ogg"), 48000);
        Assert.Equal(48000, clip.SampleRate);
        Assert.InRange(clip.Duration, 0.48, 0.56);
        Assert.InRange(Frequency(clip.Samples, 2, 0, 48000), 430, 450);
    }

    [Fact]
    public void DecodesMp3Mono()
    {
        var clip = AudioDecoder.Load(Fixture("tone_mono_22k.mp3"), 48000);
        Assert.Equal(1, clip.Channels);
        Assert.Equal(48000, clip.SampleRate);
        Assert.InRange(clip.Duration, 0.45, 0.65);
        Assert.InRange(Frequency(clip.Samples, 1, 0, 48000), 425, 455);
        Assert.InRange(clip.Peak(), 0.08f, 0.2f); // ffmpeg sine amplitude is 1/8
    }

    [Fact]
    public void DecodesWavThroughTheSameApi()
    {
        var source = AudioDecoder.Load(Fixture("tone_stereo_44k.ogg"));
        var wav = WavCodec.Write(source);
        var clip = AudioDecoder.Load(wav, 48000);
        Assert.Equal(2, clip.Channels);
        Assert.InRange(clip.Duration, 0.48, 0.56);
    }

    [Fact]
    public void UnknownDataThrows() =>
        Assert.Throws<InvalidDataException>(() => AudioDecoder.Load(new byte[64]));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StreamingClipDeliversTheWholeFileOnce(bool threaded)
    {
        using var stream = new StreamingClip(AudioDecoder.OpenDecoder(File.OpenRead(Fixture("tone_stereo_44k.ogg"))), 48000, loop: false, bufferSeconds: 0.1f, backgroundThread: threaded);
        Assert.Equal(2, stream.Channels);
        Assert.Equal(threaded, stream.IsThreaded);
        var block = new float[512 * 2];
        var all = new List<float>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!stream.IsEnded && DateTime.UtcNow < deadline)
        {
            int n = stream.Read(block, 512);
            if (stream.Underruns > 0 && threaded) { Thread.Sleep(1); }
            all.AddRange(block.AsSpan(0, n * 2).ToArray());
            // A short read means either the end of the file or (threaded) a decoder that has not caught up yet
            // on a slow machine; only the former ends the loop.
            if (n < 512 && !stream.IsEnded) Thread.Sleep(1);
        }
        Assert.True(stream.IsEnded);
        // Underruns pad silence, so compare against the decoded length with some slack.
        double seconds = all.Count / 2 / 48000.0;
        Assert.InRange(seconds, 0.48, 0.56 + stream.Underruns * 512 / 48000.0);
        Assert.InRange(Frequency(all.ToArray(), 2, 0, 48000), 425, 455);
    }

    [Fact]
    public void StreamingClipLoopsWithoutEnding()
    {
        using var stream = new StreamingClip(AudioDecoder.OpenDecoder(File.OpenRead(Fixture("tone_mono_22k.mp3"))), 48000, loop: true, backgroundThread: false);
        var block = new float[512];
        long total = 0;
        for (int i = 0; i < 200; i++) total += stream.Read(block, 512); // ~2.1 s from a 0.5 s file
        Assert.Equal(200 * 512, total);
        Assert.False(stream.IsEnded);
        Assert.Equal(0, stream.Underruns);
        Assert.True(stream.PlayedSeconds > 2);
    }

    [Fact]
    public void MixerPlaysStreamingSourceAndStopsAtTheEnd()
    {
        var mixer = new AudioMixer(48000, masterLimiter: false);
        using var stream = new StreamingClip(AudioDecoder.OpenDecoder(File.OpenRead(Fixture("tone_stereo_44k.ogg"))), mixer.SampleRate, loop: false, backgroundThread: false);
        var voice = mixer.PlaySource(stream, new PlayOptions(0.8f) { Bus = mixer.Music });
        var buffer = new float[1024 * 2];
        mixer.Render(buffer);
        Assert.True(buffer.Max(MathF.Abs) > 0.1f);
        Assert.True(mixer.IsPlaying(voice.Id));
        for (int i = 0; i < 40; i++) mixer.Render(buffer); // 0.85 s total, longer than the file
        Assert.False(mixer.IsPlaying(voice.Id));
        Assert.True(stream.IsEnded);
    }

    [Fact]
    public void MixerRenderWithThreadedStreamDoesNotAllocate()
    {
        var mixer = new AudioMixer(48000);
        using var stream = new StreamingClip(AudioDecoder.OpenDecoder(File.OpenRead(Fixture("tone_stereo_44k.ogg"))), mixer.SampleRate, loop: true, bufferSeconds: 0.5f, backgroundThread: true);
        mixer.PlayMusic(stream, 0);
        var buffer = new float[256 * 2];
        for (int i = 0; i < 4; i++) mixer.Render(buffer); // warm up
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++) mixer.Render(buffer);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, after - before);
    }

    [Fact]
    public void AssetManagerLoadsClipsAndEncodedAudio()
    {
        var source = new MemorySource();
        source.Add("sfx/tone.ogg", File.ReadAllBytes(Fixture("tone_stereo_44k.ogg")));
        source.Add("sfx/tone.mp3", File.ReadAllBytes(Fixture("tone_mono_22k.mp3")));
        source.Add("sfx/tone.wav", WavCodec.Write(AudioDecoder.Load(Fixture("tone_mono_22k.mp3"))));
        var assets = new AssetManager().AddSource(source).RegisterAudioCodecs(48000);
        foreach (var path in new[] { "sfx/tone.ogg", "sfx/tone.mp3", "sfx/tone.wav" })
        {
            var clip = assets.Load<AudioClip>(path);
            Assert.Equal(48000, clip.SampleRate);
            Assert.True(clip.Duration > 0.4);
        }
        var encoded = assets.Load<EncodedAudio>("sfx/tone.ogg");
        Assert.Equal(AudioFormat.OggVorbis, encoded.Format);
        using var s = encoded.CreateStream(48000, loop: false, backgroundThread: false);
        Assert.Equal(2, s.Channels);
        Assert.NotNull(s.Duration);
    }

    [Fact]
    public void SampleMusicLoopStreams()
    {
        var path = Fixture("music.ogg");
        Assert.True(File.Exists(path));
        using var s = StreamingClip.Open(path, 48000, loop: true);
        Assert.InRange(s.Duration ?? 0, 7, 10);
        var block = new float[512 * s.Channels];
        Thread.Sleep(50);
        int n = s.Read(block, 512);
        Assert.Equal(512, n);
        Assert.True(block.Max(MathF.Abs) > 0.01f);
    }
}

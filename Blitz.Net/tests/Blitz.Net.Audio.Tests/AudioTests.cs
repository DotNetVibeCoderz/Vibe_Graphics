using System.Buffers.Binary;
using System.Numerics;
using Blitz.Net.Audio;

namespace Blitz.Net.Audio.Tests;

public class WavCodecTests
{
    [Fact]
    public void Pcm16_RoundTrip_PreservesSamples()
    {
        var samples = new float[2000];
        for (int i = 0; i < samples.Length; i++) samples[i] = MathF.Sin(i * 0.05f) * 0.8f;
        var clip = new AudioClip(samples, 2, 44100);

        var bytes = WavCodec.Write(clip);
        var back = WavCodec.Read(bytes);

        Assert.Equal(2, back.Channels);
        Assert.Equal(44100, back.SampleRate);
        Assert.Equal(clip.FrameCount, back.FrameCount);
        for (int i = 0; i < samples.Length; i++) Assert.True(MathF.Abs(samples[i] - back.Samples[i]) < 1.5f / 32768f, $"sample {i}");
    }

    [Fact]
    public void Reads_Pcm24_And_Float32()
    {
        float[] values = [0f, 0.5f, -0.5f, 0.999f, -1f];
        var pcm24 = BuildWav(1, 3, 1, 22050, values.Length, (s, i) =>
        {
            int v = (int)MathF.Round(values[i] * 8388607f);
            s[0] = (byte)v; s[1] = (byte)(v >> 8); s[2] = (byte)(v >> 16);
        });
        var f32 = BuildWav(3, 4, 1, 22050, values.Length, (s, i) => BinaryPrimitives.WriteSingleLittleEndian(s, values[i]));

        var a = WavCodec.Read(pcm24);
        var b = WavCodec.Read(f32);
        for (int i = 0; i < values.Length; i++)
        {
            Assert.True(MathF.Abs(a.Samples[i] - values[i]) < 1e-5f);
            Assert.Equal(values[i], b.Samples[i]);
        }
    }

    [Fact]
    public void Read_ResamplesToTargetRate()
    {
        var clip = ToneGenerator.Generate(Waveform.Sine, 440, 0.5f, 0.5f, 22050);
        var back = WavCodec.Read(WavCodec.Write(clip), targetSampleRate: 48000);
        Assert.Equal(48000, back.SampleRate);
        Assert.InRange(back.Duration, 0.499, 0.501);
    }

    private delegate void SampleWriter(Span<byte> sample, int index);

    private static byte[] BuildWav(ushort format, int bytesPerSample, ushort channels, int rate, int frames, SampleWriter write)
    {
        int dataBytes = frames * channels * bytesPerSample;
        var buf = new byte[44 + dataBytes];
        "RIFF"u8.CopyTo(buf);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), 36 + dataBytes);
        "WAVEfmt "u8.CopyTo(buf.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(16), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(20), format);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(22), channels);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(28), rate * channels * bytesPerSample);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(32), (ushort)(channels * bytesPerSample));
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(34), (ushort)(bytesPerSample * 8));
        "data"u8.CopyTo(buf.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(40), dataBytes);
        for (int i = 0; i < frames; i++) write(buf.AsSpan(44 + i * bytesPerSample, bytesPerSample), i);
        return buf;
    }
}

public class MixerTests
{
    private static AudioClip Dc(float value, int frames = 48000, int rate = 48000)
    {
        var s = new float[frames];
        Array.Fill(s, value);
        return new AudioClip(s, 1, rate);
    }

    private static float[] Render(AudioMixer mixer, int frames)
    {
        var buf = new float[frames * 2];
        mixer.Render(buf);
        return buf;
    }

    [Fact]
    public void Sums_Voices_And_Respects_Volume_And_Pan()
    {
        var mixer = new AudioMixer(masterLimiter: false);
        var clip = Dc(0.25f);
        mixer.Play(clip, volume: 1f, pan: -1f);
        mixer.Play(clip, volume: 0.5f, pan: -1f);
        var outBuf = Render(mixer, 256);
        Assert.Equal(0.375f, outBuf[100], 4);   // left = 0.25 + 0.125
        Assert.Equal(0f, outBuf[101], 4);       // hard left: right silent

        var mixer2 = new AudioMixer(masterLimiter: false);
        mixer2.Play(clip, pan: 1f);
        var o2 = Render(mixer2, 64);
        Assert.Equal(0f, o2[20], 4);
        Assert.Equal(0.25f, o2[21], 4);

        // Centre pan is constant power: each side at -3 dB.
        var mixer3 = new AudioMixer(masterLimiter: false);
        mixer3.Play(clip);
        var o3 = Render(mixer3, 64);
        Assert.Equal(0.25f * MathF.Sqrt(0.5f), o3[20], 4);
        Assert.Equal(o3[20], o3[21], 5);
    }

    [Fact]
    public void Bus_Volume_And_Mute_Apply()
    {
        var mixer = new AudioMixer(masterLimiter: false);
        mixer.Sfx.Volume = 0.5f;
        mixer.Play(Dc(0.5f), pan: -1f);
        Render(mixer, 1024); // let the bus gain ramp settle
        var o = Render(mixer, 64);
        Assert.Equal(0.25f, o[10], 4);
        mixer.Sfx.Muted = true;
        Render(mixer, 1024);
        o = Render(mixer, 64);
        Assert.Equal(0f, o[10], 5);
        Assert.True(mixer.Sfx.Meter.Rms < 1e-4f); // peak decays slowly by design; RMS is per block
    }

    [Fact]
    public void Limiter_Keeps_Output_Within_Unity()
    {
        var mixer = new AudioMixer(); // master limiter on by default
        var loud = Dc(0.9f);
        var tone = ToneGenerator.Generate(Waveform.Square, 220, 1f, 1f);
        for (int i = 0; i < 12; i++) mixer.Play(i % 2 == 0 ? loud : tone, volume: 1.5f, pan: (i % 3 - 1) * 0.5f);
        var o = Render(mixer, 48000);
        float peak = 0;
        foreach (float s in o) peak = MathF.Max(peak, MathF.Abs(s));
        Assert.True(peak <= 1f, $"peak {peak}");
        Assert.True(peak > 0.5f);
        Assert.True(mixer.Master.GetEffect<Limiter>()!.GainReductionDb > 1f);
    }

    [Fact]
    public void Pitch_Changes_Duration()
    {
        var clip = Dc(0.1f, frames: 4800); // 0.1 s
        var mixer = new AudioMixer();
        var fast = mixer.Play(clip, pitch: 2f);
        var normal = mixer.Play(clip, pitch: 1f);
        var slow = mixer.Play(clip, pitch: 0.5f);
        Render(mixer, 3000);
        Assert.False(fast.IsPlaying);   // finished after ~2400 frames
        Assert.True(normal.IsPlaying);
        Render(mixer, 2000);            // total 5000
        Assert.False(normal.IsPlaying);
        Assert.True(slow.IsPlaying);
        Render(mixer, 5000);            // total 10000 > 9600
        Assert.False(slow.IsPlaying);
    }

    [Fact]
    public void Mismatched_Clip_Rate_Plays_At_Correct_Speed()
    {
        var clip = Dc(0.1f, frames: 2400, rate: 24000); // 0.1 s at 24 kHz
        var mixer = new AudioMixer();
        var v = mixer.Play(clip);
        Render(mixer, 4700);
        Assert.True(v.IsPlaying);
        Render(mixer, 200);
        Assert.False(v.IsPlaying);
    }

    [Fact]
    public void Looping_Voice_Keeps_Playing_Until_Stopped_With_Fade()
    {
        var mixer = new AudioMixer();
        var v = mixer.Play(Dc(0.2f, 1000), loop: true);
        Render(mixer, 10000);
        Assert.True(v.IsPlaying);
        v.Stop(fadeOutSeconds: 0.05f); // 2400 frames
        Render(mixer, 1000);
        Assert.True(v.IsPlaying);
        Render(mixer, 2000);
        Assert.False(v.IsPlaying);
    }

    [Fact]
    public void Voice_Limit_Steals_Oldest_Lowest_Priority()
    {
        var mixer = new AudioMixer(maxVoices: 2);
        var clip = Dc(0.1f);
        var a = mixer.Play(clip, PlayOptions.Default with { Priority = 0 });
        var b = mixer.Play(clip, PlayOptions.Default with { Priority = 5 });
        Render(mixer, 64);
        var c = mixer.Play(clip, PlayOptions.Default with { Priority = 1 });
        Render(mixer, 64);
        Assert.False(a.IsPlaying);
        Assert.True(b.IsPlaying);
        Assert.True(c.IsPlaying);
        var d = mixer.Play(clip, PlayOptions.Default with { Priority = 0 }); // lower than everything: dropped
        Render(mixer, 64);
        Assert.False(d.IsPlaying);
        Assert.Equal(2, mixer.ActiveVoiceCount);
    }

    [Fact]
    public void Spatial_Attenuation_Is_Monotonic_With_Distance()
    {
        foreach (var model in new[] { AttenuationModel.Inverse, AttenuationModel.Linear, AttenuationModel.Exponential })
        {
            var s = SpatialSettings.Default with { Model = model };
            float prev = float.MaxValue;
            for (float d = 0; d < 3000; d += 7.5f)
            {
                float g = s.Attenuation(d);
                Assert.InRange(g, 0f, 1f);
                Assert.True(g <= prev + 1e-6f, $"{model} increased at {d}");
                prev = g;
            }
            Assert.Equal(1f, s.Attenuation(10f));
            Assert.Equal(0f, s.Attenuation(5000f));
        }

        // In the mixer: the same sound further away is quieter, and a source to the right pans right.
        float RmsAt(Vector2 pos, out float left, out float right)
        {
            var mixer = new AudioMixer(masterLimiter: false);
            mixer.Listener.Position = Vector2.Zero;
            mixer.PlaySpatial(Dc(0.5f), pos);
            var o = Render(mixer, 512);
            left = o[200]; right = o[201];
            return MathF.Sqrt(left * left + right * right);
        }
        float near = RmsAt(new Vector2(100, 0), out float nl, out float nr);
        float mid = RmsAt(new Vector2(400, 0), out _, out _);
        float far = RmsAt(new Vector2(1500, 0), out _, out _);
        Assert.True(near > mid && mid > far, $"{near} {mid} {far}");
        Assert.True(nr > nl);
    }

    [Fact]
    public void Spatial_Voice_Position_Can_Be_Updated()
    {
        var mixer = new AudioMixer(masterLimiter: false);
        var v = mixer.PlaySpatial(Dc(0.5f), new Vector2(-500, 0), loop: true);
        var o = Render(mixer, 256);
        Assert.True(o[100] > o[101]); // on the left
        v.SetPosition(new Vector2(500, 0));
        Render(mixer, 512);
        o = Render(mixer, 256);
        Assert.True(o[101] > o[100]); // now on the right
    }

    [Fact]
    public void Render_Does_Not_Allocate()
    {
        var mixer = new AudioMixer();
        mixer.Music.AddEffect(new Reverb());
        mixer.Sfx.AddEffect(new Equalizer(3, -2, 4));
        mixer.Sfx.AddEffect(new Delay());
        mixer.Sfx.AddEffect(new Compressor());
        mixer.Ui.AddEffect(new BiquadFilter(BiquadType.HighPass, 300));
        var tone = ToneGenerator.Generate(Waveform.Sawtooth, 330, 2f);
        var music = new StepSequencer(140);
        music.AddTrack(Waveform.Triangle).SetPattern("C3 _ E3 _ G3 _ C4 _");
        mixer.PlayMusic(music.Render(), crossfadeSeconds: 0.2f);
        mixer.Play(tone, pitch: 1.3f, loop: true);
        mixer.Play(SfxSynth.Generate(SfxPreset.Explosion, 3), new PlayOptions(1f, 0.3f, 0.7f) { Bus = mixer.Ui });
        mixer.PlaySpatial(tone, new Vector2(300, 50), loop: true);

        var buffer = new float[1024 * 2];
        mixer.Render(buffer); // warm up (applies commands, JIT)
        mixer.Render(buffer);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) mixer.Render(buffer);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, after - before);
        Assert.True(mixer.ActiveVoiceCount >= 3);
    }

    [Fact]
    public async Task Game_Thread_Commands_Are_Safe_During_Concurrent_Render()
    {
        var mixer = new AudioMixer(maxVoices: 16);
        var clip = SfxSynth.Generate(SfxPreset.Blip, 1);
        using var cts = new CancellationTokenSource();
        var audio = Task.Run(() =>
        {
            var buf = new float[512];
            // do/while: under a loaded test run the game loop below can finish before this task is scheduled.
            do mixer.Render(buf); while (!cts.IsCancellationRequested);
        });
        for (int i = 0; i < 5000; i++)
        {
            var h = mixer.Play(clip, volume: 0.5f, pan: (i % 5 - 2) / 2f, pitch: 1 + i % 3 * 0.1f);
            if (i % 3 == 0) h.SetVolume(0.2f);
            if (i % 7 == 0) h.Stop(0.01f);
            mixer.Sfx.Volume = i % 2 == 0 ? 1f : 0.8f;
        }
        cts.Cancel();
        await audio;
        Assert.True(mixer.FramesRendered > 0);
    }

    [Fact]
    public void Scope_And_Spectrum_Find_Tone()
    {
        var mixer = new AudioMixer(masterLimiter: false);
        mixer.Play(ToneGenerator.Generate(Waveform.Sine, 1500, 1f, 0.8f), loop: true);
        Render(mixer, 8192);
        var analyzer = new SpectrumAnalyzer(1024);
        var mags = analyzer.Analyze(mixer.Scope);
        int best = 0;
        for (int i = 1; i < mags.Length; i++) if (mags[i] > mags[best]) best = i;
        Assert.InRange(analyzer.BinFrequency(best, 48000), 1400f, 1600f);
        Span<float> bands = stackalloc float[16];
        analyzer.GetBands(bands, 48000);
        Assert.Contains(bands.ToArray(), b => b > 0.1f);
        Assert.True(mixer.Master.Meter.Peak > 0.3f);
        Assert.True(mixer.Master.Meter.Rms > 0.1f);
    }
}

public class EffectTests
{
    private static float[] Sine(float freq, int frames, int rate = 48000)
    {
        var buf = new float[frames * 2];
        for (int i = 0; i < frames; i++) buf[2 * i] = buf[2 * i + 1] = MathF.Sin(2 * MathF.PI * freq * i / rate);
        return buf;
    }

    private static float Rms(ReadOnlySpan<float> buf)
    {
        double s = 0;
        foreach (float v in buf) s += v * v;
        return (float)Math.Sqrt(s / buf.Length);
    }

    [Fact]
    public void LowPass_Attenuates_High_Sine_And_Passes_Low_Sine()
    {
        var lp = new BiquadFilter(BiquadType.LowPass, 1000f);
        var high = Sine(10000, 9600);
        lp.Process(high);
        lp.Reset();
        var low = Sine(100, 9600);
        lp.Process(low);
        float highRms = Rms(high.AsSpan(4800)), lowRms = Rms(low.AsSpan(4800));
        Assert.True(highRms < 0.02f, $"high {highRms}");
        Assert.InRange(lowRms, 0.68f, 0.73f);
        // Analytical response agrees: -3 dB at the cutoff for Q = 0.707.
        Assert.InRange(lp.Coefficients.Magnitude(1000f, 48000), 0.69f, 0.72f);
    }

    [Fact]
    public void HighPass_And_Shelves_Behave()
    {
        var hp = BiquadCoefficients.Compute(BiquadType.HighPass, 1000, 0.707f, 0, 48000);
        Assert.True(hp.Magnitude(50, 48000) < 0.01f);
        Assert.InRange(hp.Magnitude(10000, 48000), 0.98f, 1.02f);
        var ls = BiquadCoefficients.Compute(BiquadType.LowShelf, 250, 0.707f, 6, 48000);
        Assert.InRange(AudioMath.LinearToDb(ls.Magnitude(30, 48000)), 5.5f, 6.5f);
        Assert.InRange(AudioMath.LinearToDb(ls.Magnitude(10000, 48000)), -0.5f, 0.5f);
        var pk = BiquadCoefficients.Compute(BiquadType.Peaking, 2000, 1f, -9, 48000);
        Assert.InRange(AudioMath.LinearToDb(pk.Magnitude(2000, 48000)), -9.2f, -8.8f);
    }

    [Fact]
    public void Reverb_Produces_Tail_And_Delay_Echoes()
    {
        var impulse = new float[48000 * 2];
        impulse[0] = impulse[1] = 1f;
        var rev = new Reverb(roomSize: 0.8f, wet: 0.5f, dry: 0f);
        rev.Process(impulse);
        Assert.True(Rms(impulse.AsSpan(48000, 9600)) > 1e-4f);

        var buf = new float[48000 * 2];
        buf[0] = buf[1] = 1f;
        var delay = new Delay(timeSeconds: 0.1f, feedback: 0.5f, mix: 0.5f);
        delay.Process(buf);
        Assert.InRange(buf[4800 * 2], 0.45f, 0.55f);
        Assert.True(MathF.Abs(buf[9600 * 2]) > 0.1f);
    }

    [Fact]
    public void Compressor_Reduces_Loud_Signal()
    {
        var comp = new Compressor(thresholdDb: -20, ratio: 8, attackSeconds: 0.001f);
        var buf = Sine(440, 48000);
        comp.Process(buf);
        Assert.True(Rms(buf.AsSpan(48000)) < 0.4f);
        Assert.True(comp.GainReductionDb > 10);
    }
}

public class SynthTests
{
    [Fact]
    public void SfxSynth_Is_Deterministic_Per_Seed()
    {
        foreach (SfxPreset preset in Enum.GetValues<SfxPreset>())
        {
            var a = SfxSynth.Generate(preset, 42);
            var b = SfxSynth.Generate(preset, 42);
            var c = SfxSynth.Generate(preset, 43);
            Assert.True(a.FrameCount > 100, $"{preset} too short");
            Assert.True(a.Samples.SequenceEqual(b.Samples), $"{preset} not deterministic");
            Assert.False(a.Samples.SequenceEqual(c.Samples) && a.FrameCount == c.FrameCount, $"{preset} ignores seed");
            Assert.InRange(a.Peak(), 0.1f, 1f);
            Assert.Equal(48000, a.SampleRate);
        }
    }

    [Fact]
    public void StepSequencer_Renders_Expected_Length()
    {
        var seq = new StepSequencer(bpm: 120, stepsPerBeat: 4); // 0.125 s per step
        seq.AddTrack(Waveform.Square, 0.3f).SetPattern("C4 . E4 . G4 _ _ .");
        seq.AddTrack(Waveform.Noise, 0.2f, pan: 0.5f).SetPattern("x . x . x . x .");
        var clip = seq.Render(48000, repeats: 2);
        Assert.Equal(2, clip.Channels);
        Assert.Equal(16 * 6000, clip.FrameCount);
        Assert.True(clip.Peak() > 0.1f);
        Assert.Equal(60, ToneGenerator.ParseNote("C4"));
        Assert.Equal(69, ToneGenerator.ParseNote("A4"));
        Assert.Equal(70, ToneGenerator.ParseNote("A#4"));
        Assert.Equal(70, ToneGenerator.ParseNote("Bb4"));
    }
}

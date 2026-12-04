using Blitz.Net.Mathematics;

namespace Blitz.Net.Audio;

/// <summary>Oscillator shape used by <see cref="SfxSynth"/>.</summary>
public enum SfxWave { Square, Sawtooth, Sine, Noise }

/// <summary>Kinds of preset sounds <see cref="SfxSynth"/> can roll.</summary>
public enum SfxPreset { Coin, Laser, Explosion, Powerup, Hit, Jump, Blip }

/// <summary>
/// Parameters of the sfxr synthesis model (DrPetter's sfxr). Most values are normalised 0..1; slides and ramps are
/// -1..1. They are not physical units — they are the knobs of the original tool, which keeps presets portable.
/// </summary>
public struct SfxParams
{
    public SfxWave Wave;
    public float BaseFrequency, FrequencyLimit, FrequencySlide, FrequencyDeltaSlide;
    public float Duty, DutySweep;
    public float VibratoDepth, VibratoSpeed;
    public float Attack, Sustain, Punch, Decay;
    public float LowPassCutoff, LowPassSweep, LowPassResonance, HighPassCutoff, HighPassSweep;
    public float PhaserOffset, PhaserSweep;
    public float RepeatSpeed, ArpeggioSpeed, ArpeggioMod;
    /// <summary>Output peak level after normalisation (0..1).</summary>
    public float Volume;

    /// <summary>sfxr's neutral starting point.</summary>
    public static SfxParams Default => new()
    {
        Wave = SfxWave.Square, BaseFrequency = 0.3f, Sustain = 0.3f, Decay = 0.4f, LowPassCutoff = 1f, Volume = 0.7f,
    };
}

/// <summary>
/// Procedural sound effect generator in the spirit of sfxr: <c>SfxSynth.Generate(SfxPreset.Coin, seed: 7)</c> returns
/// a ready-to-play <see cref="AudioClip"/>. Generation is fully deterministic for a given seed, so a game can ship
/// sounds as a handful of integers instead of asset files.
/// </summary>
public static class SfxSynth
{
    /// <summary>Internal synthesis rate of the sfxr model (the knobs are tuned for it).</summary>
    public const int NativeSampleRate = 44100;

    /// <summary>Rolls preset parameters from a seed.</summary>
    public static SfxParams Roll(SfxPreset preset, ulong seed)
    {
        var rng = new FastRandom(seed);
        var p = SfxParams.Default;
        float F(float range) => rng.NextFloat() * range;
        bool B() => rng.NextBool();
        int R(int max) => rng.Next(max + 1);
        switch (preset)
        {
            case SfxPreset.Coin:
                p.BaseFrequency = 0.4f + F(0.5f);
                p.Attack = 0; p.Sustain = F(0.1f); p.Decay = 0.1f + F(0.4f); p.Punch = 0.3f + F(0.3f);
                if (B()) { p.ArpeggioSpeed = 0.5f + F(0.2f); p.ArpeggioMod = 0.2f + F(0.4f); }
                break;
            case SfxPreset.Laser:
                p.Wave = (SfxWave)R(2);
                if (p.Wave == SfxWave.Sine && B()) p.Wave = (SfxWave)R(1);
                p.BaseFrequency = 0.5f + F(0.5f);
                p.FrequencyLimit = MathF.Max(0.2f, p.BaseFrequency - 0.2f - F(0.6f));
                p.FrequencySlide = -0.15f - F(0.2f);
                if (R(2) == 0) { p.BaseFrequency = 0.3f + F(0.6f); p.FrequencyLimit = F(0.1f); p.FrequencySlide = -0.35f - F(0.3f); }
                if (B()) { p.Duty = F(0.5f); p.DutySweep = F(0.2f); }
                else { p.Duty = 0.4f + F(0.5f); p.DutySweep = -F(0.7f); }
                p.Attack = 0; p.Sustain = 0.1f + F(0.2f); p.Decay = F(0.4f);
                if (B()) p.Punch = F(0.3f);
                if (R(2) == 0) { p.PhaserOffset = F(0.2f); p.PhaserSweep = -F(0.2f); }
                if (B()) p.HighPassCutoff = F(0.3f);
                break;
            case SfxPreset.Explosion:
                p.Wave = SfxWave.Noise;
                if (B()) { p.BaseFrequency = 0.1f + F(0.4f); p.FrequencySlide = -0.1f + F(0.4f); }
                else { p.BaseFrequency = 0.2f + F(0.7f); p.FrequencySlide = -0.2f - F(0.2f); }
                p.BaseFrequency *= p.BaseFrequency;
                if (R(4) == 0) p.FrequencySlide = 0;
                if (R(2) == 0) p.RepeatSpeed = 0.3f + F(0.5f);
                p.Attack = 0; p.Sustain = 0.1f + F(0.3f); p.Decay = F(0.5f);
                if (!B()) { p.PhaserOffset = -0.3f + F(0.9f); p.PhaserSweep = -F(0.3f); }
                p.Punch = 0.2f + F(0.6f);
                if (B()) { p.VibratoDepth = F(0.7f); p.VibratoSpeed = F(0.6f); }
                if (R(2) == 0) { p.ArpeggioSpeed = 0.6f + F(0.3f); p.ArpeggioMod = 0.8f - F(1.6f); }
                break;
            case SfxPreset.Powerup:
                if (B()) p.Wave = SfxWave.Sawtooth; else p.Duty = F(0.6f);
                if (B()) { p.BaseFrequency = 0.2f + F(0.3f); p.FrequencySlide = 0.1f + F(0.4f); p.RepeatSpeed = 0.4f + F(0.4f); }
                else
                {
                    p.BaseFrequency = 0.2f + F(0.3f); p.FrequencySlide = 0.05f + F(0.2f);
                    if (B()) { p.VibratoDepth = F(0.7f); p.VibratoSpeed = F(0.6f); }
                }
                p.Attack = 0; p.Sustain = F(0.4f); p.Decay = 0.1f + F(0.4f);
                break;
            case SfxPreset.Hit:
                p.Wave = (SfxWave)R(2);
                if (p.Wave == SfxWave.Sine) p.Wave = SfxWave.Noise;
                if (p.Wave == SfxWave.Square) p.Duty = F(0.6f);
                p.BaseFrequency = 0.2f + F(0.6f); p.FrequencySlide = -0.3f - F(0.4f);
                p.Attack = 0; p.Sustain = F(0.1f); p.Decay = 0.1f + F(0.2f);
                if (B()) p.HighPassCutoff = F(0.3f);
                break;
            case SfxPreset.Jump:
                p.Wave = SfxWave.Square; p.Duty = F(0.6f);
                p.BaseFrequency = 0.3f + F(0.3f); p.FrequencySlide = 0.1f + F(0.2f);
                p.Attack = 0; p.Sustain = 0.1f + F(0.3f); p.Decay = 0.1f + F(0.2f);
                if (B()) p.HighPassCutoff = F(0.3f);
                if (B()) p.LowPassCutoff = 1f - F(0.6f);
                break;
            case SfxPreset.Blip:
                p.Wave = (SfxWave)R(1);
                if (p.Wave == SfxWave.Square) p.Duty = F(0.6f);
                p.BaseFrequency = 0.2f + F(0.4f);
                p.Attack = 0; p.Sustain = 0.1f + F(0.1f); p.Decay = F(0.2f); p.HighPassCutoff = 0.1f;
                break;
        }
        return p;
    }

    /// <summary>Generates a preset sound. Same preset + seed = bit-identical clip on every platform.</summary>
    public static AudioClip Generate(SfxPreset preset, ulong seed = 0, int sampleRate = 48000)
    {
        var clip = Render(Roll(preset, seed), sampleRate, seed);
        return new AudioClip(clip.RawSamples, 1, clip.SampleRate, $"{preset}#{seed}");
    }

    /// <summary>Synthesises a mono clip from explicit parameters.</summary>
    /// <param name="p">Synthesis parameters.</param>
    /// <param name="sampleRate">Output rate (synthesis runs at 44.1 kHz and is resampled).</param>
    /// <param name="noiseSeed">Seed for the noise oscillator.</param>
    /// <param name="maxSeconds">Safety cap on the length.</param>
    public static AudioClip Render(in SfxParams p, int sampleRate = 48000, ulong noiseSeed = 1, float maxSeconds = 4f)
    {
        var s = new State(p, noiseSeed);
        int max = (int)(maxSeconds * NativeSampleRate);
        var buffer = new List<float>(NativeSampleRate / 2);
        for (int i = 0; i < max && s.Playing; i++) buffer.Add(s.Next());
        var samples = buffer.ToArray();
        // Normalise: sfxr's raw output level varies wildly between presets.
        float peak = 0;
        foreach (float v in samples) peak = MathF.Max(peak, MathF.Abs(v));
        if (peak > 1e-6f)
        {
            float g = Math.Clamp(p.Volume <= 0 ? 0.7f : p.Volume, 0f, 1f) / peak;
            for (int i = 0; i < samples.Length; i++) samples[i] *= g;
        }
        // Short fade-out removes the click when the envelope is cut off by the frequency limit.
        int fade = Math.Min(samples.Length, 64);
        for (int i = 0; i < fade; i++) samples[samples.Length - 1 - i] *= i / (float)fade;
        var clip = new AudioClip(samples, 1, NativeSampleRate, "sfx");
        return clip.Resample(sampleRate);
    }

    /// <summary>Faithful port of the sfxr sample generator.</summary>
    private sealed class State
    {
        private readonly SfxParams _p;
        private FastRandom _rng;
        public bool Playing = true;
        private int _phase;
        private double _fperiod, _fmaxperiod, _fslide, _fdslide;
        private int _period;
        private float _squareDuty, _squareSlide;
        private int _envStage, _envTime;
        private readonly int[] _envLength = new int[3];
        private float _envVol;
        private float _fphase, _fdphase;
        private int _iphase, _ipp;
        private readonly float[] _phaserBuffer = new float[1024];
        private readonly float[] _noiseBuffer = new float[32];
        private float _fltp, _fltdp, _fltw, _fltwD, _fltdmp, _fltphp, _flthp, _flthpD;
        private float _vibPhase, _vibSpeed, _vibAmp;
        private int _repTime, _repLimit;
        private double _arpMod;
        private int _arpTime, _arpLimit;

        public State(in SfxParams p, ulong seed)
        {
            _p = p;
            _rng = new FastRandom(seed ^ 0x5F3759DFUL);
            Reset(false);
        }

        private float Noise() => _rng.NextFloat() * 2f - 1f;

        private void Reset(bool restart)
        {
            var p = _p;
            _fperiod = 100.0 / (p.BaseFrequency * p.BaseFrequency + 0.001);
            _period = (int)_fperiod;
            _fmaxperiod = 100.0 / (p.FrequencyLimit * p.FrequencyLimit + 0.001);
            _fslide = 1.0 - Math.Pow(p.FrequencySlide, 3) * 0.01;
            _fdslide = -Math.Pow(p.FrequencyDeltaSlide, 3) * 0.000001;
            _squareDuty = 0.5f - p.Duty * 0.5f;
            _squareSlide = -p.DutySweep * 0.00005f;
            _arpMod = p.ArpeggioMod >= 0 ? 1.0 - p.ArpeggioMod * p.ArpeggioMod * 0.9 : 1.0 + p.ArpeggioMod * p.ArpeggioMod * 10.0;
            _arpTime = 0;
            _arpLimit = (int)(MathF.Pow(1f - p.ArpeggioSpeed, 2) * 20000 + 32);
            if (p.ArpeggioSpeed >= 1f) _arpLimit = 0;
            if (restart) return;

            _phase = 0;
            _fltp = 0; _fltdp = 0;
            _fltw = MathF.Pow(p.LowPassCutoff, 3) * 0.1f;
            _fltwD = 1f + p.LowPassSweep * 0.0001f;
            _fltdmp = MathF.Min(0.8f, 5f / (1f + p.LowPassResonance * p.LowPassResonance * 20f) * (0.01f + _fltw));
            _fltphp = 0;
            _flthp = p.HighPassCutoff * p.HighPassCutoff * 0.1f;
            _flthpD = 1f + p.HighPassSweep * 0.0003f;
            _vibPhase = 0;
            _vibSpeed = p.VibratoSpeed * p.VibratoSpeed * 0.01f;
            _vibAmp = p.VibratoDepth * 0.5f;
            _envVol = 0; _envStage = 0; _envTime = 0;
            _envLength[0] = (int)(p.Attack * p.Attack * 100000f);
            _envLength[1] = (int)(p.Sustain * p.Sustain * 100000f);
            _envLength[2] = (int)(p.Decay * p.Decay * 100000f);
            _fphase = p.PhaserOffset * p.PhaserOffset * 1020f;
            if (p.PhaserOffset < 0) _fphase = -_fphase;
            _fdphase = p.PhaserSweep * p.PhaserSweep;
            if (p.PhaserSweep < 0) _fdphase = -_fdphase;
            _iphase = Math.Abs((int)_fphase);
            _ipp = 0;
            Array.Clear(_phaserBuffer);
            for (int i = 0; i < _noiseBuffer.Length; i++) _noiseBuffer[i] = Noise();
            _repTime = 0;
            _repLimit = (int)(MathF.Pow(1f - p.RepeatSpeed, 2) * 20000 + 32);
            if (p.RepeatSpeed == 0) _repLimit = 0;
        }

        public float Next()
        {
            var p = _p;
            _repTime++;
            if (_repLimit != 0 && _repTime >= _repLimit) { _repTime = 0; Reset(true); }

            _arpTime++;
            if (_arpLimit != 0 && _arpTime >= _arpLimit) { _arpLimit = 0; _fperiod *= _arpMod; }

            _fslide += _fdslide;
            _fperiod *= _fslide;
            if (_fperiod > _fmaxperiod)
            {
                _fperiod = _fmaxperiod;
                if (p.FrequencyLimit > 0) Playing = false;
            }
            double rfperiod = _fperiod;
            if (_vibAmp > 0)
            {
                _vibPhase += _vibSpeed;
                rfperiod = _fperiod * (1.0 + Math.Sin(_vibPhase) * _vibAmp);
            }
            _period = Math.Max(8, (int)rfperiod);
            _squareDuty = Math.Clamp(_squareDuty + _squareSlide, 0f, 0.5f);

            _envTime++;
            if (_envTime > _envLength[_envStage])
            {
                _envTime = 0;
                _envStage++;
                if (_envStage == 3) { Playing = false; return 0; }
            }
            _envVol = _envStage switch
            {
                0 => _envLength[0] == 0 ? 1f : (float)_envTime / _envLength[0],
                1 => 1f + MathF.Pow(1f - (float)_envTime / Math.Max(1, _envLength[1]), 1f) * 2f * p.Punch,
                _ => 1f - (float)_envTime / Math.Max(1, _envLength[2]),
            };

            _fphase += _fdphase;
            _iphase = Math.Min(1023, Math.Abs((int)_fphase));
            if (_flthpD != 0) _flthp = Math.Clamp(_flthp * _flthpD, 0.00001f, 0.1f);

            float ssample = 0;
            for (int si = 0; si < 8; si++) // 8x supersampling
            {
                _phase++;
                if (_phase >= _period)
                {
                    _phase %= _period;
                    if (p.Wave == SfxWave.Noise) for (int i = 0; i < _noiseBuffer.Length; i++) _noiseBuffer[i] = Noise();
                }
                float fp = (float)_phase / _period;
                float sample = p.Wave switch
                {
                    SfxWave.Square => fp < _squareDuty ? 0.5f : -0.5f,
                    SfxWave.Sawtooth => 1f - fp * 2f,
                    SfxWave.Sine => MathF.Sin(fp * 2f * MathF.PI),
                    _ => _noiseBuffer[_phase * 32 / _period],
                };
                float pp = _fltp;
                _fltw = Math.Clamp(_fltw * _fltwD, 0f, 0.1f);
                if (p.LowPassCutoff < 1f)
                {
                    _fltdp += (sample - _fltp) * _fltw;
                    _fltdp -= _fltdp * _fltdmp;
                }
                else
                {
                    _fltp = sample; _fltdp = 0;
                }
                _fltp += _fltdp;
                _fltphp += _fltp - pp;
                _fltphp -= _fltphp * _flthp;
                sample = _fltphp;
                _phaserBuffer[_ipp & 1023] = sample;
                sample += _phaserBuffer[(_ipp - _iphase + 1024) & 1023];
                _ipp = (_ipp + 1) & 1023;
                ssample += sample * _envVol;
            }
            return ssample / 8f;
        }
    }
}

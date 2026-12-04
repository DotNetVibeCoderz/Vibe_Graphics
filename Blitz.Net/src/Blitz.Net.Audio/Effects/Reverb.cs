namespace Blitz.Net.Audio;

/// <summary>
/// Freeverb-style Schroeder/Moorer reverb: 8 parallel damped comb filters feeding 4 series all-pass diffusers per
/// channel, with the right channel's delay lines offset to decorrelate the stereo image.
/// </summary>
public sealed class Reverb : AudioEffect
{
    private static readonly int[] CombTuning = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
    private static readonly int[] AllPassTuning = [556, 441, 341, 225];
    private const int StereoSpread = 23;
    private const float FixedGain = 0.015f, ScaleWet = 3f, ScaleDry = 2f, ScaleDamp = 0.4f, ScaleRoom = 0.28f, OffsetRoom = 0.7f;

    private Comb[] _combL = [], _combR = [];
    private AllPass[] _apL = [], _apR = [];
    private float _roomSize = 0.6f, _damping = 0.5f, _wet = 0.3f, _dry = 0.8f, _width = 1f;
    private float _gWet1, _gWet2, _gDry, _feedback, _damp;

    public Reverb(float roomSize = 0.6f, float damping = 0.5f, float wet = 0.3f, float dry = 0.8f, int sampleRate = 48000) : base(sampleRate)
    {
        _roomSize = roomSize; _damping = damping; _wet = wet; _dry = dry;
        Allocate();
        UpdateParameters();
    }

    /// <summary>0..1, larger = longer tail.</summary>
    public float RoomSize { get => _roomSize; set { _roomSize = Math.Clamp(value, 0f, 1f); MarkDirty(); } }

    /// <summary>0..1, high-frequency absorption of the tail.</summary>
    public float Damping { get => _damping; set { _damping = Math.Clamp(value, 0f, 1f); MarkDirty(); } }

    /// <summary>Reverberated signal level (0..1).</summary>
    public float Wet { get => _wet; set { _wet = Math.Clamp(value, 0f, 1f); MarkDirty(); } }

    /// <summary>Direct signal level (0..1).</summary>
    public float Dry { get => _dry; set { _dry = Math.Clamp(value, 0f, 1f); MarkDirty(); } }

    /// <summary>Stereo width of the tail (0 = mono, 1 = full).</summary>
    public float Width { get => _width; set { _width = Math.Clamp(value, 0f, 1f); MarkDirty(); } }

    private void Allocate()
    {
        float scale = SampleRate / 44100f;
        _combL = new Comb[CombTuning.Length]; _combR = new Comb[CombTuning.Length];
        for (int i = 0; i < CombTuning.Length; i++)
        {
            _combL[i] = new Comb((int)(CombTuning[i] * scale));
            _combR[i] = new Comb((int)((CombTuning[i] + StereoSpread) * scale));
        }
        _apL = new AllPass[AllPassTuning.Length]; _apR = new AllPass[AllPassTuning.Length];
        for (int i = 0; i < AllPassTuning.Length; i++)
        {
            _apL[i] = new AllPass((int)(AllPassTuning[i] * scale));
            _apR[i] = new AllPass((int)((AllPassTuning[i] + StereoSpread) * scale));
        }
    }

    protected override void OnSampleRateChanged() => Allocate();

    protected override void UpdateParameters()
    {
        float wet = _wet * ScaleWet;
        _gWet1 = wet * (_width / 2f + 0.5f);
        _gWet2 = wet * ((1f - _width) / 2f);
        _gDry = _dry * ScaleDry;
        _feedback = _roomSize * ScaleRoom + OffsetRoom;
        _damp = _damping * ScaleDamp;
    }

    protected override void ProcessCore(Span<float> buffer)
    {
        var combL = _combL; var combR = _combR; var apL = _apL; var apR = _apR;
        float fb = _feedback, damp = _damp;
        for (int i = 0; i + 1 < buffer.Length; i += 2)
        {
            float inL = buffer[i], inR = buffer[i + 1];
            float input = (inL + inR) * FixedGain;
            float outL = 0, outR = 0;
            for (int c = 0; c < combL.Length; c++)
            {
                outL += combL[c].Process(input, fb, damp);
                outR += combR[c].Process(input, fb, damp);
            }
            for (int a = 0; a < apL.Length; a++)
            {
                outL = apL[a].Process(outL);
                outR = apR[a].Process(outR);
            }
            buffer[i] = outL * _gWet1 + outR * _gWet2 + inL * _gDry * 0.5f;
            buffer[i + 1] = outR * _gWet1 + outL * _gWet2 + inR * _gDry * 0.5f;
        }
    }

    public override void Reset()
    {
        foreach (var c in _combL) c.Clear();
        foreach (var c in _combR) c.Clear();
        foreach (var a in _apL) a.Clear();
        foreach (var a in _apR) a.Clear();
    }

    private sealed class Comb(int size)
    {
        private readonly float[] _buf = new float[Math.Max(1, size)];
        private int _idx;
        private float _store;

        public float Process(float input, float feedback, float damp)
        {
            float output = _buf[_idx];
            _store = output * (1f - damp) + _store * damp;
            if (MathF.Abs(_store) < 1e-20f) _store = 0;
            _buf[_idx] = input + _store * feedback;
            if (++_idx >= _buf.Length) _idx = 0;
            return output;
        }

        public void Clear() { Array.Clear(_buf); _store = 0; _idx = 0; }
    }

    private sealed class AllPass(int size)
    {
        private readonly float[] _buf = new float[Math.Max(1, size)];
        private int _idx;

        public float Process(float input)
        {
            float bufOut = _buf[_idx];
            float output = -input + bufOut;
            _buf[_idx] = input + bufOut * 0.5f;
            if (++_idx >= _buf.Length) _idx = 0;
            return output;
        }

        public void Clear() { Array.Clear(_buf); _idx = 0; }
    }
}

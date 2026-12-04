namespace Blitz.Net.Audio;

/// <summary>
/// Stereo feedback delay / echo with optional ping-pong and a one-pole low-pass in the feedback path so repeats darken
/// naturally. The delay line is sized for <see cref="MaxDelaySeconds"/> up front so changing the time never allocates.
/// </summary>
public sealed class Delay : AudioEffect
{
    private float[] _lineL = [], _lineR = [];
    private int _write;
    private float _time, _feedback, _mix, _toneStateL, _toneStateR;
    private int _delayFrames;
    private float _tone = 0.3f;

    public Delay(float timeSeconds = 0.3f, float feedback = 0.4f, float mix = 0.3f, float maxDelaySeconds = 2f, int sampleRate = 48000) : base(sampleRate)
    {
        MaxDelaySeconds = maxDelaySeconds;
        _time = timeSeconds; _feedback = feedback; _mix = mix;
        Allocate();
        UpdateParameters();
    }

    /// <summary>Longest supported delay (fixed at construction).</summary>
    public float MaxDelaySeconds { get; }

    /// <summary>Echo time in seconds.</summary>
    public float Time { get => _time; set { _time = Math.Clamp(value, 0.001f, MaxDelaySeconds); MarkDirty(); } }

    /// <summary>Amount of each echo fed back (0..0.95).</summary>
    public float Feedback { get => _feedback; set => _feedback = Math.Clamp(value, 0f, 0.95f); }

    /// <summary>Wet/dry balance (0 = dry only, 1 = echoes only).</summary>
    public float Mix { get => _mix; set => _mix = Math.Clamp(value, 0f, 1f); }

    /// <summary>Feedback low-pass amount (0 = bright, 0.95 = very dark repeats).</summary>
    public float Tone { get => _tone; set => _tone = Math.Clamp(value, 0f, 0.95f); }

    /// <summary>Alternates echoes between left and right.</summary>
    public bool PingPong { get; set; }

    private void Allocate()
    {
        int len = Math.Max(2, (int)(MaxDelaySeconds * SampleRate) + 1);
        _lineL = new float[len]; _lineR = new float[len]; _write = 0;
    }

    protected override void OnSampleRateChanged() => Allocate();

    protected override void UpdateParameters() => _delayFrames = Math.Clamp((int)(_time * SampleRate), 1, _lineL.Length - 1);

    protected override void ProcessCore(Span<float> buffer)
    {
        var lineL = _lineL; var lineR = _lineR;
        int len = lineL.Length, w = _write, d = _delayFrames;
        float fb = _feedback, mix = _mix, dry = 1f - mix, tone = _tone;
        bool ping = PingPong;
        for (int i = 0; i + 1 < buffer.Length; i += 2)
        {
            int r = w - d; if (r < 0) r += len;
            float dl = lineL[r], dr = lineR[r];
            _toneStateL = dl + (_toneStateL - dl) * tone;
            _toneStateR = dr + (_toneStateR - dr) * tone;
            float inL = buffer[i], inR = buffer[i + 1];
            if (ping)
            {
                lineL[w] = (inL + inR) * 0.5f + _toneStateR * fb;
                lineR[w] = _toneStateL * fb;
            }
            else
            {
                lineL[w] = inL + _toneStateL * fb;
                lineR[w] = inR + _toneStateR * fb;
            }
            buffer[i] = inL * dry + dl * mix;
            buffer[i + 1] = inR * dry + dr * mix;
            if (++w >= len) w = 0;
        }
        _write = w;
        if (MathF.Abs(_toneStateL) < 1e-20f) _toneStateL = 0;
        if (MathF.Abs(_toneStateR) < 1e-20f) _toneStateR = 0;
    }

    public override void Reset()
    {
        Array.Clear(_lineL); Array.Clear(_lineR); _toneStateL = _toneStateR = 0;
    }
}

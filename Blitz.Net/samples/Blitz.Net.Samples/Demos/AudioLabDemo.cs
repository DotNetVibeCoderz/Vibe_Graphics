using System.Globalization;
using System.Numerics;
using Blitz.Net.Audio;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// A small sound lab built only from procedural audio: sfxr-style SFX pads, a chiptune step sequencer, a four-bus
/// mixer with reverb and echo, a live FFT spectrum, an oscilloscope and a spatial emitter that follows the mouse.
/// Everything you see is read back from the mixer (bus meters, <see cref="AudioScope"/>, <see cref="SpectrumAnalyzer"/>),
/// and the per-frame path allocates nothing: text is formatted into a reused char buffer.
/// </summary>
public sealed class AudioLabDemo : DemoGame, IAudioDemo
{
    private const int Variants = 4;          // pre-rolled seeds per pad, cycled on every hit
    private const int BandCount = 40;
    private const int ScopeSamples = 1024;
    private const int ScopeWindow = 600;     // samples shown (12.5 ms at 48 kHz)
    private const float PingPeriod = 0.6f;

    private static readonly SfxPreset[] Presets =
        [SfxPreset.Coin, SfxPreset.Laser, SfxPreset.Explosion, SfxPreset.Powerup, SfxPreset.Hit, SfxPreset.Jump, SfxPreset.Blip];
    private static readonly string[] PadNames = ["COIN", "LASER", "BOOM", "POWER", "HIT", "JUMP", "BLIP", "MUSIC"];
    private static readonly Keys[] PadKeys = [Keys.D1, Keys.D2, Keys.D3, Keys.D4, Keys.D5, Keys.D6, Keys.D7, Keys.M];
    private static readonly string[] PadKeyLabels = ["1", "2", "3", "4", "5", "6", "7", "M"];
    private static readonly Color[] PadColors =
    [
        new(255, 209, 64), new(64, 224, 230), new(255, 128, 56), new(60, 220, 130),
        new(240, 76, 96), new(170, 116, 255), new(84, 150, 255), new(255, 96, 200),
    ];
    private static readonly string[] BusNames = ["MASTER", "MUSIC", "SFX", "AMBIENT"];
    private static readonly Color[] TrackColors = [new(255, 96, 200), new(84, 150, 255), new(255, 209, 64)];

    // 32-step chiptune loop: lead, bass, noise drums (8 tokens per group).
    private static readonly string[] Patterns =
    [
        "E5 . G5 . A5 . G5 E5   . . D5 . C5 . D5 _   E5 . G5 . A5 . C6 .   B5 . G5 . A5 _ _ .",
        "A2 _ . A2 . . A3 .   F2 _ . F2 . . F3 .   C3 _ . C3 . . C4 .   G2 _ . G2 . . G3 .",
        "X . x . X . x .   X . x . X . x x   X . x . X . x .   X . x . X x X x",
    ];

    // Layout (640x360).
    private static readonly Rect PadPanel = new(8, 38, 308, 118);
    private static readonly Rect MixPanel = new(8, 162, 308, 172);
    private static readonly Rect SpecPanel = new(324, 38, 308, 112);
    private static readonly Rect ScopePanel = new(324, 156, 308, 70);
    private static readonly Rect SpacePanel = new(324, 232, 308, 102);
    private static readonly Color PanelFill = new(15, 17, 29, 235);
    private static readonly Color PanelEdge = new(44, 48, 72);
    private static readonly Color Dim = new(120, 126, 156);
    private static readonly Color Ink = new(226, 230, 245);

    public AudioMixer Mixer { get; } = new();

    private readonly AudioClip[] _sfx = new AudioClip[Presets.Length * Variants];
    private readonly int[] _variant = new int[Presets.Length];
    private readonly float[] _padFlash = new float[8];
    private AudioClip _music = null!, _ping = null!;
    private AudioBus _ambience = null!;
    private AudioBus[] _buses = null!;
    private Reverb _sfxReverb = null!, _ambReverb = null!;
    private Delay _echo = null!;
    private bool _musicOn = true;
    private double _musicStart, _pingStart;
    private int _stepCount;
    private double _stepSeconds;
    private byte[][] _grid = null!;           // 0 rest, 1 note, 2 tie (for the sequencer view)
    private int _selectedBus;
    private FastRandom _rng = new(42);

    // Spatial emitter.
    private VoiceHandle _pingVoice;
    private SpatialSettings _spatial;
    private Vector2 _listener, _emitter;
    private float _orbit;

    // Analysis buffers (all preallocated).
    private readonly SpectrumAnalyzer _analyzer = new(2048);
    private readonly float[] _bands = new float[BandCount];
    private readonly float[] _bandLevel = new float[BandCount];
    private readonly float[] _bandPeak = new float[BandCount];
    private readonly float[] _bandHold = new float[BandCount];
    private readonly float[] _scope = new float[ScopeSamples];
    private float _scopeGain = 2f;

    // Headless / no-speaker fallback: render the mixer ourselves so the visualisers still have data.
    private readonly float[] _scratch = new float[2 * 48000 / 4 + 64];
    private long _lastFramesSeen;
    private int _framesWithoutHost;
    private double _renderDebt;
    private bool _selfRendering;

    private readonly char[] _text = new char[64];

    public AudioLabDemo() : base("Audio Lab") { }

    protected override void Initialize()
    {
        int rate = Mixer.SampleRate;
        for (int p = 0; p < Presets.Length; p++)
            for (int v = 0; v < Variants; v++)
                _sfx[p * Variants + v] = SfxSynth.Generate(Presets[p], (ulong)(p * 97 + v * 13 + 5), rate);

        _ambience = Mixer.CreateBus("Ambience");
        _buses = [Mixer.Master, Mixer.Music, Mixer.Sfx, _ambience];
        Mixer.Music.Volume = 0.7f;
        Mixer.Sfx.Volume = 0.9f;
        _ambience.Volume = 0.8f;
        _sfxReverb = Mixer.Sfx.AddEffect(new Reverb(roomSize: 0.78f, damping: 0.4f, wet: 0.32f, dry: 0.85f, sampleRate: rate));
        _echo = Mixer.Sfx.AddEffect(new Delay(timeSeconds: 0.27f, feedback: 0.45f, mix: 0.3f, sampleRate: rate) { PingPong = true });
        _echo.Enabled = false;
        _ambReverb = _ambience.AddEffect(new Reverb(roomSize: 0.85f, damping: 0.3f, wet: 0.4f, dry: 0.8f, sampleRate: rate));

        // Music: a step sequencer rendered once to a seamless loop.
        var seq = new StepSequencer(bpm: 132);
        seq.AddTrack(Waveform.Square, 0.16f, pan: -0.25f).SetPattern(Patterns[0]);
        seq.AddTrack(Waveform.Triangle, 0.34f).SetPattern(Patterns[1]);
        seq.AddTrack(Waveform.Noise, 0.12f, pan: 0.2f).SetPattern(Patterns[2]);
        seq.Tracks[0].Duty = 0.25f;
        seq.Tracks[1].Decay = 0.6f;
        seq.Tracks[2].Decay = 0.05f;
        _music = seq.Render(rate);
        _stepCount = seq.Length;
        _stepSeconds = seq.StepSeconds;
        _grid = new byte[Patterns.Length][];
        for (int t = 0; t < Patterns.Length; t++)
        {
            var tokens = Patterns[t].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            _grid[t] = new byte[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
                _grid[t][i] = tokens[i] is "." or "-" ? (byte)0 : tokens[i] == "_" ? (byte)2 : (byte)1;
        }
        StartMusic();

        // Spatial "sonar ping": a short decaying sine padded with silence, looped at the emitter position.
        var tone = ToneGenerator.Generate(Waveform.Sine, 784f, 0.16f, 0.7f, rate);
        var ping = new float[(int)(PingPeriod * rate)];
        var src = tone.Samples;
        for (int i = 0; i < src.Length && i < ping.Length; i++) ping[i] = src[i] * MathF.Exp(-i / (0.05f * rate));
        _ping = new AudioClip(ping, 1, rate, "Ping");
        _spatial = new SpatialSettings { Model = AttenuationModel.Linear, MinDistance = 16, MaxDistance = 150, Rolloff = 1, PanStrength = 1 };
        _listener = new Vector2(SpacePanel.X + SpacePanel.Width * 0.42f, SpacePanel.Y + SpacePanel.Height * 0.56f);
        _emitter = _listener + new Vector2(80, 0);
        Mixer.Listener.Position = _listener;
        _pingVoice = Mixer.PlaySpatial(_ping, _emitter, new PlayOptions(0.9f, 0, 1, true) { Bus = _ambience }, _spatial);
        _pingStart = Mixer.Time;
    }

    private void StartMusic()
    {
        Mixer.PlayMusic(_music, crossfadeSeconds: 0.3f);
        _musicStart = Mixer.Time;
        _musicOn = true;
    }

    private void TriggerPad(int pad)
    {
        _padFlash[pad] = 1f;
        if (pad == 7)
        {
            if (_musicOn) { Mixer.StopMusic(0.4f); _musicOn = false; }
            else StartMusic();
            return;
        }
        int v = _variant[pad];
        _variant[pad] = (v + 1) % Variants;
        float pan = (pad % 4 - 1.5f) * 0.35f;                 // spread pads across the stereo field
        float pitch = _rng.NextFloat(0.94f, 1.06f);
        Mixer.Play(_sfx[pad * Variants + v], volume: 0.8f, pan: pan, pitch: pitch, bus: Mixer.Sfx);
    }

    private static Rect PadRect(int i)
    {
        int col = i % 4, row = i / 4;
        return new Rect(PadPanel.X + 6 + col * 75, PadPanel.Y + 24 + row * 46, 71, 42);
    }

    private static Rect StripRect(int i) => new(MixPanel.X + 6 + i * 75, MixPanel.Y + 24, 71, 106);
    private static Rect FaderRect(int i) { var s = StripRect(i); return new Rect(s.X + 4, s.Y + 20, s.Width - 8, 64); }

    private static Rect ChipRect(int i) => new(640 - 8 - (3 - i) * 78, 8, 74, 22);

    protected override void Update(in GameTime time)
    {
        float dt = time.Delta;
        var mouse = Input.MousePosition;
        bool click = Input.IsPressed(MouseButton.Left);

        for (int i = 0; i < PadKeys.Length; i++)
        {
            if (Input.IsPressed(PadKeys[i]) || (click && PadRect(i).Contains(mouse))) TriggerPad(i);
            _padFlash[i] = MathF.Max(0, _padFlash[i] - dt * 3.2f);
        }
        if (Input.IsPressed(Keys.R) || (click && ChipRect(1).Contains(mouse)))
        {
            bool on = !_sfxReverb.Enabled;
            _sfxReverb.Enabled = on; _ambReverb.Enabled = on;
        }
        if (Input.IsPressed(Keys.E) || (click && ChipRect(2).Contains(mouse))) _echo.Enabled = !_echo.Enabled;
        if (click && ChipRect(0).Contains(mouse)) TriggerPad(7);

        // Mixer: arrows select a bus and change its volume, X mutes, click/drag sets the fader.
        if (Input.IsPressed(Keys.Left)) _selectedBus = (_selectedBus + 3) % 4;
        if (Input.IsPressed(Keys.Right) || Input.IsPressed(Keys.Tab)) _selectedBus = (_selectedBus + 1) % 4;
        var bus = _buses[_selectedBus];
        if (Input.IsDown(Keys.Up)) bus.Volume = MathF.Min(1f, bus.Volume + dt * 0.6f);
        if (Input.IsDown(Keys.Down)) bus.Volume = MathF.Max(0f, bus.Volume - dt * 0.6f);
        if (Input.IsPressed(Keys.X)) bus.Muted = !bus.Muted;
        if (Input.IsDown(MouseButton.Left))
            for (int i = 0; i < 4; i++)
            {
                var f = FaderRect(i);
                if (!StripRect(i).Contains(mouse)) continue;
                _selectedBus = i;
                _buses[i].Volume = Math.Clamp(1f - (mouse.Y - f.Y) / f.Height, 0f, 1f);
            }

        // Spatial emitter: follows the mouse inside the field, otherwise orbits the listener.
        Vector2 target;
        if (SpacePanel.Contains(mouse)) target = mouse;
        else
        {
            _orbit += dt * 0.7f;
            target = _listener + new Vector2(MathF.Cos(_orbit) * 128f, MathF.Sin(_orbit * 1.7f) * 34f);
        }
        _emitter = MathB.Damp(_emitter, target, 10f, dt);
        _emitter = Vector2.Clamp(_emitter, new Vector2(SpacePanel.X + 6, SpacePanel.Y + 18), new Vector2(SpacePanel.Right - 60, SpacePanel.Bottom - 6));
        _pingVoice.SetPosition(_emitter);

        PumpAudioIfNoHost(dt);
        AnalyzeAudio(dt);
    }

    /// <summary>
    /// The gallery hosts pull samples from <see cref="Mixer"/> on their own. When nothing has pulled for a few frames
    /// (headless capture, a browser that has not unlocked audio yet) we render the elapsed time into a scratch buffer
    /// so the meters, scope and spectrum stay alive. Only one caller ever renders at a time in practice: we stop as
    /// soon as the host's frames show up again.
    /// </summary>
    private void PumpAudioIfNoHost(float dt)
    {
        long frames = Mixer.FramesRendered;
        if (frames != _lastFramesSeen) { _framesWithoutHost = 0; _selfRendering = false; _renderDebt = 0; }
        else if (++_framesWithoutHost > 12) _selfRendering = true;

        if (_selfRendering)
        {
            _renderDebt += dt * Mixer.SampleRate;
            int n = Math.Min((int)_renderDebt, _scratch.Length / 2);
            if (n > 0)
            {
                Mixer.Render(_scratch.AsSpan(0, n * 2));
                _renderDebt -= n;
            }
        }
        _lastFramesSeen = Mixer.FramesRendered;
    }

    private void AnalyzeAudio(float dt)
    {
        _analyzer.Analyze(Mixer.Scope);
        _analyzer.GetBands(_bands, Mixer.SampleRate, 40f, 16000f);
        for (int b = 0; b < BandCount; b++)
        {
            float db = AudioMath.LinearToDb(_bands[b]);
            float v = Math.Clamp((db + 66f) / 60f, 0f, 1f);
            _bandLevel[b] = v > _bandLevel[b] ? v : MathF.Max(v, _bandLevel[b] - dt * 1.8f);
            if (_bandLevel[b] >= _bandPeak[b]) { _bandPeak[b] = _bandLevel[b]; _bandHold[b] = 0.5f; }
            else if ((_bandHold[b] -= dt) < 0) _bandPeak[b] = MathF.Max(0, _bandPeak[b] - dt * 0.6f);
        }
        Mixer.Scope.CopyLatest(_scope);
    }

    // ------------------------------------------------------------------ drawing

    protected override void Draw(in GameTime time)
    {
        // Background: a soft vertical gradient with a faint grid.
        var b = Batch;
        b.Begin(Framebuffer);
        for (int i = 0; i < 18; i++)
        {
            float t = i / 17f;
            b.FillRect(new Rect(0, i * 20, Width, 20), Color.Lerp(new Color(13, 14, 26), new Color(22, 16, 34), t));
        }
        for (int x = 0; x < Width; x += 32) b.FillRect(new Rect(x, 0, 1, Height), new Color(255, 255, 255, 6));
        for (int y = 0; y < Height; y += 32) b.FillRect(new Rect(0, y, Width, 1), new Color(255, 255, 255, 6));

        DrawChips(b);
        DrawPads(b);
        DrawMixer(b);
        DrawSpectrum(b);
        DrawScope(b);
        DrawSpatial(b, (float)time.Total);

        // Footer with controls.
        b.FillRect(new Rect(0, 340, Width, 20), new Color(8, 9, 16, 230));
        b.FillRect(new Rect(0, 340, Width, 1), PanelEdge);
        b.DrawString("1-7/click: SFX  M: music  R: reverb  E: echo  Arrows: bus/vol  X: mute", new Vector2(12, 341), Dim);
        b.End();

        HudLines.Clear();
        DrawHud();
    }

    private void Panel(SpriteBatch b, Rect r, string title, Color accent)
    {
        b.FillRect(r, PanelFill);
        b.DrawRect(r, PanelEdge);
        b.FillRect(new Rect(r.X, r.Y, 3, 17), accent);
        b.DrawString(title, new Vector2(r.X + 8, r.Y + 2), Ink);
    }

    private void DrawChips(SpriteBatch b)
    {
        Chip(b, 0, "MUSIC", _musicOn, PadColors[7]);
        Chip(b, 1, "REVERB", _sfxReverb.Enabled, new Color(84, 150, 255));
        Chip(b, 2, "ECHO", _echo.Enabled, new Color(60, 220, 130));
    }

    private void Chip(SpriteBatch b, int i, string label, bool on, Color color)
    {
        var r = ChipRect(i);
        b.FillRect(r, on ? new Color(28, 30, 48) : new Color(16, 17, 28));
        b.DrawRect(r, on ? color * 0.8f : PanelEdge);
        var led = new Vector2(r.X + 11, r.Y + r.Height / 2);
        if (on) { b.Blend = BlendMode.Additive; b.FillCircle(led, 7, color.WithAlpha((byte)60)); b.Blend = BlendMode.Alpha; }
        b.FillCircle(led, 3.5f, on ? color : new Color(60, 62, 80));
        b.DrawString(label, new Vector2(r.X + 21, r.Y + 3), on ? Ink : Dim);
    }

    private void DrawPads(SpriteBatch b)
    {
        Panel(b, PadPanel, "SFX PADS", PadColors[0]);
        DrawRight(b, "SfxSynth", PadPanel, Dim);
        for (int i = 0; i < 8; i++)
        {
            var r = PadRect(i);
            var c = PadColors[i];
            float f = _padFlash[i];
            bool lit = i == 7 && _musicOn;
            b.FillRect(r, Color.Lerp(new Color(24, 26, 42), c * 0.55f, MathF.Max(f, lit ? 0.25f : 0f)).WithAlpha((byte)255));
            b.FillRect(new Rect(r.X, r.Y, r.Width, 3), c);
            b.DrawRect(r, Color.Lerp(PanelEdge, c, 0.35f + f * 0.65f));
            if (f > 0)
            {
                b.Blend = BlendMode.Additive;
                b.FillRect(new Rect(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4), c.WithAlpha((byte)(f * 70)));
                b.Blend = BlendMode.Alpha;
            }
            b.DrawString(PadKeyLabels[i], new Vector2(r.X + 5, r.Y + 5), c);
            var name = PadNames[i];
            b.DrawStringShadowed(BitmapFont.Default, name, new Vector2(r.X + (r.Width - name.Length * 8) / 2, r.Y + 20), Ink);
        }
    }

    private void DrawMixer(SpriteBatch b)
    {
        Panel(b, MixPanel, "MIXER", new Color(84, 150, 255));
        DrawRight(b, "4 buses", MixPanel, Dim);
        for (int i = 0; i < 4; i++)
        {
            var s = StripRect(i);
            var bus = _buses[i];
            bool sel = i == _selectedBus;
            b.FillRect(s, sel ? new Color(30, 33, 54) : new Color(20, 22, 36));
            b.DrawRect(s, sel ? Color.Blitz * 0.8f : PanelEdge);
            var name = BusNames[i];
            b.DrawString(name, new Vector2(s.X + (s.Width - name.Length * 8) / 2, s.Y + 2), sel ? Color.Blitz : Dim);

            var f = FaderRect(i);
            // Meter scale ticks (0, -12, -24, -36 dB).
            for (int db = 0; db >= -36; db -= 12)
            {
                float y = f.Y + f.Height * (-db / 48f);
                b.FillRect(new Rect(f.X + 2, y, 6, 1), new Color(70, 74, 100));
            }
            var m = bus.Meter;
            DrawMeter(b, new Rect(f.X + 12, f.Y, 8, f.Height), m.PeakLeft, m.RmsLeft, bus.Muted);
            DrawMeter(b, new Rect(f.X + 22, f.Y, 8, f.Height), m.PeakRight, m.RmsRight, bus.Muted);

            // Fader.
            float fx = f.Right - 14;
            b.FillRect(new Rect(fx + 4, f.Y, 3, f.Height), new Color(40, 44, 66));
            float ky = f.Y + f.Height * (1f - bus.Volume);
            b.FillRect(new Rect(fx + 4, ky, 3, f.Bottom - ky), sel ? Color.Blitz * 0.7f : new Color(84, 150, 255) * 0.7f);
            b.FillRect(new Rect(fx - 1, ky - 3, 13, 6), sel ? Color.Blitz : new Color(200, 206, 230));

            var label = bus.Muted ? "MUTE".AsSpan() : Format(bus.Volume * 100f, "0", "%");
            b.DrawString(label, new Vector2(s.X + (s.Width - label.Length * 8) / 2, s.Bottom - 19), bus.Muted ? Color.Red : Ink);
        }

        // Sequencer lane: 3 tracks x 32 steps, the playhead follows the mixer clock (so it matches what you hear).
        float gx = MixPanel.X + 8, gy = MixPanel.Y + 138;
        int step = _musicOn ? (int)((Mixer.Time - _musicStart) / _stepSeconds) % _stepCount : -1;
        for (int t = 0; t < _grid.Length; t++)
        {
            var row = _grid[t];
            for (int i = 0; i < row.Length; i++)
            {
                var cell = new Rect(gx + i * 9 + (i / 8) * 2, gy + t * 9, 7, 7);
                var c = row[i] switch { 1 => TrackColors[t] * 0.75f, 2 => TrackColors[t] * 0.35f, _ => new Color(32, 35, 54) };
                if (i == step) c = row[i] == 0 ? new Color(90, 94, 120) : TrackColors[t];
                b.FillRect(cell, c.WithAlpha((byte)255));
                if (i == step && row[i] != 0)
                {
                    b.Blend = BlendMode.Additive;
                    b.FillRect(new Rect(cell.X - 2, cell.Y - 2, 11, 11), TrackColors[t].WithAlpha((byte)90));
                    b.Blend = BlendMode.Alpha;
                }
            }
        }
    }

    private static void DrawMeter(SpriteBatch b, Rect r, float peak, float rms, bool muted)
    {
        b.FillRect(r, new Color(10, 11, 20));
        float p = muted ? 0 : Math.Clamp((AudioMath.LinearToDb(peak) + 48f) / 48f, 0f, 1f);
        float q = muted ? 0 : Math.Clamp((AudioMath.LinearToDb(rms) + 48f) / 48f, 0f, 1f);
        // LED segments, green -> amber -> red towards 0 dB.
        const int seg = 4;
        int count = (int)(r.Height / seg);
        for (int i = 0; i < count; i++)
        {
            float level = (i + 1f) / count;
            if (level > q + 0.5f / count) break;
            var c = level > 0.9f ? new Color(240, 76, 96) : level > 0.72f ? new Color(255, 196, 0) : new Color(60, 220, 130);
            b.FillRect(new Rect(r.X + 1, r.Bottom - (i + 1) * seg + 1, r.Width - 2, seg - 1), c);
        }
        if (p > 0.01f) b.FillRect(new Rect(r.X + 1, r.Bottom - p * r.Height, r.Width - 2, 2), Ink);
    }

    private void DrawSpectrum(SpriteBatch b)
    {
        Panel(b, SpecPanel, "SPECTRUM", new Color(64, 224, 230));
        DrawRight(b, "FFT 2048", SpecPanel, Dim);
        float x0 = SpecPanel.X + 8, w = SpecPanel.Width - 16, top = SpecPanel.Y + 22, h = 70, bottom = top + h;
        // dB grid.
        for (int i = 0; i <= 3; i++) b.FillRect(new Rect(x0, top + h * i / 3f, w, 1), new Color(255, 255, 255, 12));
        float bw = w / BandCount;
        const float seg = 3f;
        int segs = (int)(h / seg);
        for (int i = 0; i < BandCount; i++)
        {
            float x = x0 + i * bw;
            var hue = Color.FromHsv(185 + i * 3.6f, 0.75f, 1f);
            int lit = (int)(_bandLevel[i] * segs);
            for (int s = 0; s < lit; s++)
            {
                float k = 0.45f + 0.55f * s / segs;
                b.FillRect(new Rect(x + 1, bottom - (s + 1) * seg + 1, bw - 2, seg - 1), (hue * k).WithAlpha((byte)255));
            }
            float py = bottom - _bandPeak[i] * h;
            if (_bandPeak[i] > 0.02f) b.FillRect(new Rect(x + 1, py - 1, bw - 2, 2), Ink);
        }
        // Frequency labels on a log axis.
        LabelHz(b, 100, "100", x0, w);
        LabelHz(b, 1000, "1k", x0, w);
        LabelHz(b, 10000, "10k", x0, w);
    }

    private void LabelHz(SpriteBatch b, float hz, string text, float x0, float w)
    {
        float t = (MathF.Log(hz) - MathF.Log(40)) / (MathF.Log(16000) - MathF.Log(40));
        float x = x0 + t * w;
        float y = SpecPanel.Y + 22 + 70;
        b.FillRect(new Rect(x, y, 1, 4), Dim);
        b.DrawString(text, new Vector2(x - text.Length * 4, y + 2), Dim);
    }

    private void DrawScope(SpriteBatch b)
    {
        var r = ScopePanel;
        b.FillRect(r, PanelFill);
        b.DrawRect(r, PanelEdge);
        float cy = r.Y + r.Height / 2 + 6, x0 = r.X + 8, w = r.Width - 16, half = r.Height / 2 - 12;
        b.FillRect(new Rect(x0, cy, w, 1), new Color(255, 255, 255, 18));
        for (int i = 1; i < 6; i++) b.FillRect(new Rect(x0 + w * i / 6f, r.Y + 18, 1, r.Height - 22), new Color(255, 255, 255, 8));

        // Trigger on a rising zero crossing so periodic sounds stand still.
        int start = 0;
        for (int i = 1; i < ScopeSamples - ScopeWindow; i++)
            if (_scope[i - 1] < 0 && _scope[i] >= 0) { start = i; break; }
        float peak = 0;
        for (int i = 0; i < ScopeWindow; i++) peak = MathF.Max(peak, MathF.Abs(_scope[start + i]));
        float targetGain = Math.Clamp(0.9f / MathF.Max(peak, 0.05f), 1f, 6f);
        _scopeGain += (targetGain - _scopeGain) * 0.08f;

        var glow = new Color(64, 224, 230, 50);
        var line = new Color(140, 250, 255);
        const int points = 150;
        Vector2 prev = default;
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 0) b.Blend = BlendMode.Additive;
            for (int i = 0; i <= points; i++)
            {
                float v = _scope[start + i * (ScopeWindow - 1) / points] * _scopeGain;
                var p = new Vector2(x0 + w * i / points, cy - Math.Clamp(v, -1f, 1f) * half);
                if (i > 0) b.DrawLine(prev, p, pass == 0 ? glow : line, pass == 0 ? 4f : 1.3f);
                prev = p;
            }
            b.Blend = BlendMode.Alpha;
        }
        b.FillRect(new Rect(r.X, r.Y, 3, 17), new Color(64, 224, 230));
        b.DrawString("SCOPE", new Vector2(r.X + 8, r.Y + 2), Ink);
        DrawRight(b, Format(_scopeGain, "0.0", "x gain"), r, Dim);
    }

    private void DrawSpatial(SpriteBatch b, float time)
    {
        var r = SpacePanel;
        Panel(b, r, "SPATIAL", new Color(170, 116, 255));
        var violet = new Color(170, 116, 255);

        // Attenuation rings: MinDistance (full volume) and MaxDistance (silent). Scissor keeps them inside the panel.
        b.End();
        b.Begin(Framebuffer, scissor: new RectI((int)r.X + 1, (int)r.Y + 17, (int)r.Width - 2, (int)r.Height - 18));
        b.FillCircle(_listener, _spatial.MaxDistance, violet.WithAlpha((byte)14));
        b.DrawCircle(_listener, _spatial.MaxDistance, violet.WithAlpha((byte)70));
        b.DrawCircle(_listener, _spatial.MaxDistance * 0.5f, new Color(255, 255, 255, 14));
        b.FillCircle(_listener, _spatial.MinDistance, violet.WithAlpha((byte)40));

        float dist = Vector2.Distance(_listener, _emitter);
        float gain = _spatial.Attenuation(dist);
        float pan = SpatialMath.Pan(_listener, _emitter, _spatial.MinDistance, _spatial.PanStrength);
        AudioMath.ConstantPowerPan(pan, out float gl, out float gr);

        // Expanding ping ring, phase-locked to the mixer clock.
        float phase = (float)((Mixer.Time - _pingStart) % PingPeriod / PingPeriod);
        b.Blend = BlendMode.Additive;
        b.DrawCircle(_emitter, 4 + phase * 30, new Color(255, 209, 64).WithAlpha((byte)((1 - phase) * 160)), 1.5f);
        b.Blend = BlendMode.Alpha;
        b.DrawLine(_listener, _emitter, new Color(255, 209, 64).WithAlpha((byte)(40 + gain * 160)), 1f + gain * 1.5f);

        // Listener (a head with two ears) and the emitter.
        b.FillCircle(_listener, 7, new Color(220, 226, 245));
        b.FillCircle(_listener + new Vector2(-8, 0), 2.5f, new Color(84, 150, 255).WithAlpha((byte)(80 + gl * 175)));
        b.FillCircle(_listener + new Vector2(8, 0), 2.5f, new Color(240, 76, 96).WithAlpha((byte)(80 + gr * 175)));
        b.Blend = BlendMode.Additive;
        b.FillCircle(_emitter, 10, new Color(255, 209, 64).WithAlpha((byte)(30 + gain * 60)));
        b.Blend = BlendMode.Alpha;
        b.FillCircle(_emitter, 4.5f, new Color(255, 209, 64));
        b.End();
        b.Begin(Framebuffer);

        // Readout on the right: L/R gains and distance attenuation.
        float rx = r.Right - 52, ry = r.Y + 22, bh = r.Height - 46;
        b.FillRect(new Rect(rx - 6, r.Y + 18, 57, r.Height - 19), new Color(12, 13, 24, 230));
        GainBar(b, new Rect(rx, ry, 10, bh), gl * gain, new Color(84, 150, 255), "L");
        GainBar(b, new Rect(rx + 16, ry, 10, bh), gr * gain, new Color(240, 76, 96), "R");
        GainBar(b, new Rect(rx + 32, ry, 10, bh), gain, new Color(255, 209, 64), "G");
        DrawRight(b, Format(pan, "+0.00;-0.00;0.00", " pan"), r, Dim, 64);
    }

    private static void GainBar(SpriteBatch b, Rect r, float v, Color c, string label)
    {
        b.FillRect(r, new Color(26, 28, 44));
        float h = r.Height * Math.Clamp(v, 0f, 1f);
        b.FillRect(new Rect(r.X, r.Bottom - h, r.Width, h), c);
        b.DrawString(label, new Vector2(r.X + 1, r.Bottom + 2), Dim);
    }

    private static void DrawRight(SpriteBatch b, ReadOnlySpan<char> text, Rect panel, Color color, float inset = 0)
        => b.DrawString(text, new Vector2(panel.Right - 8 - inset - text.Length * 8, panel.Y + 2), color);

    /// <summary>Formats a number into a reused buffer (no string allocation). Valid until the next call.</summary>
    private ReadOnlySpan<char> Format(float value, string format, string suffix)
    {
        var span = _text.AsSpan();
        value.TryFormat(span, out int n, format, CultureInfo.InvariantCulture);
        suffix.AsSpan().CopyTo(span[n..]);
        return span[..(n + suffix.Length)];
    }
}

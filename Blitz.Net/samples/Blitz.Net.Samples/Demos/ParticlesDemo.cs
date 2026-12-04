using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.PostProcessing;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Particles;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Scene;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Particle presets (fire, smoke, magic, rain) plus click-to-explode fireworks. Each system stores its
/// particles as structure-of-arrays and updates them with a SIMD kernel; swap in the Rust kernel from
/// Blitz.Net.Native with one line: <c>system.Kernel = new NativeParticleKernel();</c>
/// </summary>
public sealed class ParticlesDemo : DemoGame
{
    private ParticleSystem2D _sparks = null!, _magic = null!;
    private readonly List<ParticleSystem2D> _all = [];
    private FastRandom _rng = new(3);
    private float _autoTimer;

    public ParticlesDemo() : base("Particles") { }

    protected override void Initialize()
    {
        Scene = new SceneTree();
        Scene.PostProcess = new PostProcessor();
        Scene.PostProcess.Add(new BloomEffect { Threshold = 0.55f, Intensity = 1.2f });
        Camera.Position = new Vector2(Width / 2f, Height / 2f);

        var rain = Add(new ParticleSystem2D(ParticleEmitterSettings.Rain(Width + 200), 4096) { Position = new(Width / 2f, -20) });
        rain.Settings.Rate = 250;
        var smoke = Add(new ParticleSystem2D(ParticleEmitterSettings.Smoke(), 1024) { Position = new(120, 300) });
        var fire = Add(new ParticleSystem2D(ParticleEmitterSettings.Fire(), 2048) { Position = new(120, 310) });
        fire.Settings.Rate = 220;
        _magic = Add(new ParticleSystem2D(ParticleEmitterSettings.Magic(), 2048) { Position = new(520, 220) });
        _sparks = Add(new ParticleSystem2D(ParticleEmitterSettings.Sparks(), 20_000));
        _ = smoke;

        var ui = Scene.Root.AddChild(new CanvasLayer());
        ui.AddChild(new Label("FIRE + SMOKE") { Position = new(70, 330), Color = Color.Orange });
        ui.AddChild(new Label("MAGIC RING") { Position = new(480, 300), Color = Color.Cyan });
    }

    private ParticleSystem2D Add(ParticleSystem2D s) { _all.Add(s); return Scene!.Root.AddChild(s); }

    private void Firework(Vector2 at)
    {
        var hue = _rng.NextFloat(0, 360);
        _sparks.Settings.StartColor = Color.FromHsv(hue, 0.5f, 1f);
        _sparks.Settings.StartColorAlt = Color.FromHsv(hue + 40, 0.9f, 1f);
        _sparks.Settings.EndColor = Color.FromHsv(hue + 80, 1f, 1f).WithAlpha((byte)0);
        _sparks.Burst(260, at);
    }

    protected override void Update(in GameTime time)
    {
        if (Input.IsPressed(MouseButton.Left)) Firework(Camera.ScreenToWorld(Input.MousePosition));
        _autoTimer -= time.Delta;
        if (_autoTimer <= 0) { _autoTimer = 0.8f; Firework(new Vector2(_rng.NextFloat(220, 600), _rng.NextFloat(60, 160))); }
        float t = (float)time.Total;
        _magic.Position = new Vector2(500, 200) + new Vector2(MathF.Cos(t), MathF.Sin(t * 2) * 0.5f) * 60;
        HudLines.Clear();
        HudLines.Add($"Particles alive: {_all.Sum(s => s.ActiveCount):N0}   kernel: {_sparks.Kernel.Name}");
        HudLines.Add("Click: firework");
    }

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(new Color(12, 12, 24));
        base.Draw(time);
        DrawHud();
    }
}

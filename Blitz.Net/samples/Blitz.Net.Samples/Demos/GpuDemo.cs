using System.Diagnostics;
using System.Numerics;
using Blitz.Net.Gpu;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.Lighting;
using Blitz.Net.Graphics.PostProcessing;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// A 50,000-sprite HDR galaxy rendered by the wgpu backend (Blitz.Net.Gpu): additive glow sprites, GPU 2D lighting
/// with shadows from the pillars, GPU bloom, and a custom WGSL plasma material at the core. G switches between the
/// GPU and the CPU rasterizer live, with the frame time of both on screen. Without a GPU it runs on the CPU and
/// says so.
/// </summary>
public sealed class GpuDemo : DemoGame
{
    private struct Star { public float Angle, Radius, Speed, Size; public Color Tint; }

    // The core material: WGSL compiled by naga at startup. Returns premultiplied color; HDR values above 1 bloom.
    private const string PlasmaWgsl = """
        fn material(input: MaterialInput) -> vec4<f32> {
            let p = (input.uv - vec2<f32>(0.5)) * 2.0;
            let r = length(p);
            if r > 1.0 {
                return vec4<f32>(0.0);
            }
            let t = input.time * params.speed;
            var v = sin(p.x * 6.0 + t) + sin(p.y * 7.0 - t * 1.3) + sin((p.x + p.y) * 5.0 + t * 0.7) + sin(r * 14.0 - t * 2.0);
            v = v * 0.25;
            let c = vec3<f32>(0.6 + 0.4 * sin(v * 3.14), 0.5 + 0.5 * sin(v * 3.14 + 2.1), 0.6 + 0.4 * sin(v * 3.14 + 4.2));
            let edge = smoothstep(1.0, 0.55, r);
            return vec4<f32>(c * params.glow * edge, edge) * input.color.a;
        }
        """;

    private Star[] _stars = [];
    private int _count = 50_000;
    private Texture2D _glow = null!, _floor = null!, _pillar = null!;
    private readonly LightingSystem _lighting = new() { Ambient = new Color(26, 24, 44), ShadowSoftness = 3, Downscale = 2 };
    private readonly PostProcessor _post = new();
    private BloomEffect _bloom = null!;
    private readonly List<PointLight2D> _orbitLights = [];
    private PointLight2D _lantern = null!;
    private readonly Rect[] _pillars = new Rect[8];
    private GpuRenderBackend? _gpu;
    private Material? _plasma;
    private string? _gpuError;
    private double _cpuMs, _gpuMs;
    private FastRandom _rng = new(2026);

    public GpuDemo() : base("GPU Backend") { }

    /// <summary>Render on the GPU when one is available (G toggles at run time).</summary>
    public bool UseGpu { get; set; } = true;

    /// <summary>The backend in use, or null without a GPU.</summary>
    public GpuRenderBackend? Backend => _gpu;

    protected override void Initialize()
    {
        _glow = TextureFactory.SoftCircle(12, 0.15f);
        _floor = MakeFloor();
        _pillar = TextureFactory.RoundedRect(20, 40, 4, new Color(58, 52, 104), new Color(156, 151, 196), 1);

        // Deferred readback: the CPU never waits for the frame it just submitted (one frame of latency).
        _gpu = GpuRenderBackend.CreateOrNull(new GpuOptions { Hdr = true, ToneMapping = GpuToneMapping.Aces, Exposure = 1.2f, Readback = GpuReadbackMode.Deferred });
        if (_gpu == null) _gpuError = GpuRenderBackend.LastCreateError ?? "no GPU adapter";
        else
        {
            try
            {
                _plasma = _gpu.CreateMaterial(new MaterialDescriptor("plasma", PlasmaWgsl)
                {
                    Uniforms = [new("speed", MaterialUniformType.Float), new("glow", MaterialUniformType.Float)],
                });
                _plasma.SetFloat("speed", 1.6f);
                _plasma.SetFloat("glow", 1.25f);
            }
            catch (MaterialCompileException e) { _gpuError = e.Message; }
        }

        _bloom = _post.Add(new BloomEffect { Threshold = 0.55f, Intensity = 1.2f });
        _post.Add(new VignetteEffect { Strength = 0.45f });

        for (int i = 0; i < _pillars.Length; i++)
        {
            float a = i * MathB.Tau / _pillars.Length + 0.3f;
            var c = new Vector2(320 + MathF.Cos(a) * 205, 180 + MathF.Sin(a) * 125);
            _pillars[i] = new Rect(c.X - 10, c.Y - 20, 20, 40);
            _lighting.AddRectOccluder(_pillars[i]);
        }
        Color[] colors = [new(255, 170, 70), new(94, 230, 208), new(255, 90, 200), new(120, 150, 255)];
        foreach (var c in colors)
        {
            var l = new PointLight2D { Radius = 210, Color = c, Intensity = 1.7f };
            _orbitLights.Add(l);
            _lighting.Lights.Add(l);
        }
        _lantern = new PointLight2D { Radius = 130, Color = new Color(236, 234, 247), Intensity = 0.9f };
        _lighting.Lights.Add(_lantern);
        Resize(_count);
    }

    private Texture2D MakeFloor()
    {
        var t = new Texture2D(32, 32);
        var rng = new FastRandom(7);
        for (int y = 0; y < 32; y++)
        for (int x = 0; x < 32; x++)
        {
            bool grout = x % 16 == 0 || y % 16 == 0;
            int n = rng.Next(0, 14);
            t.SetPixel(x, y, grout ? new Color(22, 19, 46) : new Color(52 + n, 48 + n, 92 + n));
        }
        t.MarkDirty();
        return t;
    }

    private void Resize(int count)
    {
        int old = _stars.Length;
        if (count > old) Array.Resize(ref _stars, count);
        for (int i = old; i < count; i++)
        {
            int arm = i % 3;
            float r = 52 + MathF.Pow(_rng.NextFloat(), 0.9f) * 240;
            float hue = arm switch { 0 => 42, 1 => 170, _ => 310 } + _rng.NextFloat(-25, 25);
            _stars[i] = new Star
            {
                Radius = r,
                Angle = arm * MathB.Tau / 3 + r * 0.016f + _rng.NextFloat(-0.55f, 0.55f) * (0.4f + r / 300f),
                Speed = 0.9f / MathF.Sqrt(r * 0.08f + 1) * (_rng.NextBool() ? 1 : 0.85f),
                Size = _rng.NextFloat(0.3f, 0.8f),
                // Faint individually; tens of thousands of additive layers build the HDR arms that feed bloom.
                Tint = Color.FromHsv((hue + 360) % 360, _rng.NextFloat(0.5f, 0.9f), 1f, _rng.NextFloat(0.03f, 0.11f)),
            };
        }
        _count = count;
    }

    protected override void Update(in GameTime time)
    {
        if (Input.IsPressed(Keys.G)) UseGpu = !UseGpu;
        if (Input.IsPressed(Keys.Up)) Resize(Math.Min(200_000, _count + 10_000));
        if (Input.IsPressed(Keys.Down)) _count = Math.Max(10_000, _count - 10_000);
        if (Input.IsPressed(Keys.B)) _bloom.Enabled = !_bloom.Enabled;
        if (Input.IsPressed(Keys.L)) _lighting.Enabled = !_lighting.Enabled;

        float dt = time.Delta, t = (float)time.Total;
        foreach (ref var s in _stars.AsSpan(0, _count)) s.Angle += s.Speed * dt;
        for (int i = 0; i < _orbitLights.Count; i++)
        {
            float a = t * 0.45f + i * MathB.Tau / _orbitLights.Count;
            _orbitLights[i].Position = new Vector2(320 + MathF.Cos(a) * 150, 180 + MathF.Sin(a) * 90);
        }
        _lantern.Position = Input.MousePosition;
        _lighting.Update(dt);

        bool gpu = UseGpu && _gpu != null;
        HudLines.Clear();
        HudLines.Add(gpu ? $"Renderer: GPU  {_gpu!.Info}{(_gpu.Options.Hdr ? "  HDR" : "")}" :
            _gpu == null ? $"Renderer: CPU  (no GPU: {Shorten(_gpuError)})" : "Renderer: CPU rasterizer");
        string speedup = _cpuMs > 0 && _gpuMs > 0 ? $"  (GPU x{_cpuMs / _gpuMs:0.0})" : "";
        HudLines.Add($"Sprites: {_count:N0}   draw  CPU {Ms(_cpuMs)}   GPU {Ms(_gpuMs)}{speedup}");
        HudLines.Add("G: CPU/GPU   Up/Down: +/-10k sprites   B: bloom   L: lights");
    }

    private static string Ms(double v) => v > 0 ? $"{v:0.0} ms" : "--";
    private static string Shorten(string? s) => s == null ? "unknown" : s.Length > 48 ? s[..48] + "..." : s;

    protected override void Draw(in GameTime time)
    {
        long start = Stopwatch.GetTimestamp();
        bool gpu = UseGpu && _gpu != null;
        Batch.Backend = gpu ? _gpu : null;
        _lighting.Backend = gpu ? _gpu!.Lighting : null;
        _post.Backend = gpu ? _gpu!.PostProcessing : null;

        Framebuffer.Clear(new Color(14, 12, 30));
        Batch.Begin(Framebuffer);
        var floor = new TextureRegion(_floor);
        for (int y = 0; y < Height; y += 32)
        for (int x = 0; x < Width; x += 32)
            Batch.Draw(floor, new Vector2(x, y), Color.White);
        foreach (var p in _pillars) Batch.Draw(new TextureRegion(_pillar), p.Position, Color.White);
        Batch.End();

        _lighting.Apply(Framebuffer, Camera);

        // Emissive layer after lighting: 50k additive glow sprites, then the plasma core (a WGSL material on the
        // GPU; the CPU draws its base sprite plainly).
        Batch.Begin(Framebuffer, blend: BlendMode.Additive);
        var glow = new TextureRegion(_glow);
        var origin = glow.Center;
        var center = new Vector2(320, 180);
        foreach (ref readonly var s in _stars.AsSpan(0, _count))
        {
            var pos = center + new Vector2(MathF.Cos(s.Angle) * s.Radius, MathF.Sin(s.Angle) * s.Radius * 0.58f);
            Batch.Draw(glow, pos, s.Tint, 0f, origin, s.Size);
        }
        float pulse = 1f + 0.06f * MathF.Sin((float)time.Total * 3f);
        var core = new Rect(center.X - 44 * pulse, center.Y - 44 * pulse, 88 * pulse, 88 * pulse);
        if (_plasma != null) Batch.Draw(glow, core, Color.White, _plasma);
        else Batch.Draw(glow, core, new Color(255, 200, 120));
        Batch.End();

        _post.Apply(Framebuffer);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (gpu) _gpuMs = _gpuMs == 0 ? ms : _gpuMs * 0.9 + ms * 0.1;
        else _cpuMs = _cpuMs == 0 ? ms : _cpuMs * 0.9 + ms * 0.1;

        DrawHud();
        if (gpu) _gpu!.EndFrame(Framebuffer);
    }

    public override void Dispose()
    {
        _plasma?.Dispose();
        _gpu?.Dispose();
        base.Dispose();
    }
}

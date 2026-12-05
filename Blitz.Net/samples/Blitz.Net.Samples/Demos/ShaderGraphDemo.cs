using System.Numerics;
using Blitz.Net.Gpu;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.PostProcessing;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;
using Blitz.Net.ShaderGraph;
using Graph = Blitz.Net.ShaderGraph.ShaderGraph;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Five node-graph materials (dissolve, hologram, water, lava, toon outline) built with Blitz.Net.ShaderGraph,
/// compiled to WGSL and drawn on a sprite by the GPU backend. The generated <c>fn material</c> is shown on the
/// right. G switches to the CPU preview evaluator (same math, no GPU), which is also the fallback.
/// </summary>
public sealed class ShaderGraphDemo : DemoGame
{
    private static readonly Color Ink = new(22, 19, 46), Panel = new(34, 30, 68), PanelHi = new(44, 39, 87), Line = new(58, 52, 104);
    private static readonly Color Amber = new(255, 196, 0), Cyan = new(94, 230, 208), Text = new(236, 234, 247), Muted = new(156, 151, 196);

    private readonly List<(string Name, Graph Graph, CompiledShader Compiled)> _entries = [];
    private readonly List<Material?> _materials = [];
    private readonly List<ShaderGraphEvaluator> _evaluators = [];
    private readonly List<Texture2D> _cpuFrames = [];
    private Texture2D _crest = null!;
    private GpuRenderBackend? _gpu;
    private readonly PostProcessor _post = new();
    private int _current;
    private bool _useGpu = true;
    private string? _error;
    private string[] _code = [];

    public ShaderGraphDemo() : base("Shader Graph") { }

    /// <summary>Selected material index (0..4).</summary>
    public int Current { get => _current; set { _current = ((value % _entries.Count) + _entries.Count) % _entries.Count; _code = Wrap(_entries[_current].Compiled.MaterialFunction); } }

    protected override void Initialize()
    {
        _crest = MakeCrest(96);
        _gpu = GpuRenderBackend.CreateOrNull(new GpuOptions { Hdr = true, ToneMapping = GpuToneMapping.Aces, Readback = GpuReadbackMode.Deferred });
        if (_gpu == null) _error = GpuRenderBackend.LastCreateError ?? "no GPU adapter";
        foreach (var (name, create) in SampleGraphs.All)
        {
            var g = create();
            var c = g.Compile();
            _entries.Add((name, g, c));
            Material? m = null;
            if (_gpu != null)
            {
                try { m = _gpu.CreateMaterial(c); }
                catch (MaterialCompileException e) { _error = e.Message; }
            }
            _materials.Add(m);
            var ev = ShaderGraphEvaluator.Create(g);
            ev.BaseTexture = _crest;
            ev.TargetSize = new Vector2(Width, Height);
            _evaluators.Add(ev);
            _cpuFrames.Add(new Texture2D(_crest.Width, _crest.Height));
        }
        // HDR emission stays visible through ACES tone mapping; a gentle vignette frames the stage.
        _post.Add(new VignetteEffect { Strength = 0.25f });
        Current = 0;
    }

    /// <summary>A faceted gem crest with transparent padding (the outline material needs room).</summary>
    private static Texture2D MakeCrest(int size)
    {
        var t = new Texture2D(size, size);
        float c = size / 2f, r = size * 0.4f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var p = new Vector2(x + 0.5f - c, y + 0.5f - c);
            // Hexagon distance.
            var q = new Vector2(MathF.Abs(p.X), MathF.Abs(p.Y));
            float hex = MathF.Max(q.X * 0.866f + q.Y * 0.5f, q.Y);
            float a = Math.Clamp(r - hex + 0.5f, 0, 1);
            if (a <= 0) continue;
            float ang = MathF.Atan2(p.Y, p.X);
            int facet = (int)MathF.Floor((ang + MathF.PI) / (MathF.PI / 3)) % 6;
            float shade = 0.55f + 0.45f * MathF.Sin(facet * 1.7f + 0.6f);
            float inner = hex < r * 0.45f ? 1.25f : 1f;
            float rim = hex > r - 4 ? 0.55f : 1f;
            var col = new Vector3(0.45f + 0.5f * x / size, 0.35f + 0.25f * shade, 0.85f - 0.35f * y / size) * shade * inner * rim;
            col = Vector3.Clamp(col, Vector3.Zero, Vector3.One);
            t.SetPixel(x, y, new Color((int)(col.X * 255), (int)(col.Y * 255), (int)(col.Z * 255), (int)(a * 255)));
        }
        t.MarkDirty();
        return t;
    }

    private static string[] Wrap(string code)
    {
        var lines = new List<string>();
        foreach (var raw in code.Split('\n'))
        {
            string l = raw.Replace("vec4<f32>", "vec4").Replace("vec3<f32>", "vec3").Replace("vec2<f32>", "vec2");
            l = l.Replace("    ", "  ");
            while (l.Length > 40) { lines.Add(l[..40]); l = "      " + l[40..]; }
            lines.Add(l);
        }
        return lines.ToArray();
    }

    protected override void Update(in GameTime time)
    {
        if (Input.IsPressed(Keys.Right) || Input.IsPressed(Keys.Space)) Current = _current + 1;
        if (Input.IsPressed(Keys.Left)) Current = _current - 1;
        for (int i = 0; i < _entries.Count; i++) if (Input.IsPressed((Keys)((int)Keys.D1 + i))) Current = i;
        if (Input.IsPressed(Keys.G)) _useGpu = !_useGpu;

        bool gpu = _useGpu && _gpu != null && _materials[_current] != null;
        HudLines.Clear();
        HudLines.Add(gpu ? $"GPU material  {_gpu!.Info}" : _gpu == null ? $"CPU evaluator (no GPU: {Short(_error)})" : "CPU evaluator (same math as the WGSL)");
        HudLines.Add("Left/Right or 1-5: material   G: GPU / CPU evaluator");
    }

    private static string Short(string? s) => s == null ? "unknown" : s.Length > 40 ? s[..40] + "..." : s;

    protected override void Draw(in GameTime time)
    {
        float t = (float)time.Total;
        bool gpu = _useGpu && _gpu != null && _materials[_current] != null;
        Batch.Backend = gpu ? _gpu : null;
        _post.Backend = gpu ? _gpu!.PostProcessing : null;
        if (_gpu != null) _gpu.Time = t;
        var font = BitmapFont.Default;

        if (!gpu)
            for (int i = 0; i < _entries.Count; i++)
            {
                _cpuFrames[i].Clear(Color.Transparent);
                _evaluators[i].Render(_cpuFrames[i], _cpuFrames[i].Bounds, t);
            }

        Framebuffer.Clear(Ink);
        Batch.Begin(Framebuffer);
        // Stage with a faint grid.
        var stage = new Rect(16, 74, 262, 206);
        Batch.FillRect(stage, new Color(28, 24, 58));
        for (float x = stage.X + 18; x < stage.Right; x += 18) Batch.FillRect(new Rect(x, stage.Y, 1, stage.Height), new Color(38, 34, 74));
        for (float y = stage.Y + 18; y < stage.Bottom; y += 18) Batch.FillRect(new Rect(stage.X, y, stage.Width, 1), new Color(38, 34, 74));
        Batch.DrawRect(stage, Line);
        Batch.DrawString(font, _entries[_current].Name.ToUpperInvariant(), new Vector2(stage.X + 8, stage.Y + 6), Amber);
        Batch.DrawString(font, $"{_entries[_current].Graph.Nodes.Count} nodes, {_entries[_current].Graph.Links.Count} links", new Vector2(stage.X + 8, stage.Bottom - 14), Muted);

        // Code panel.
        var code = new Rect(290, 74, 336, 206);
        Batch.FillRect(code, Panel);
        Batch.FillRect(new Rect(code.X, code.Y, code.Width, 16), PanelHi);
        Batch.FillRect(new Rect(code.X, code.Y, 3, code.Height), Cyan);
        Batch.DrawString(font, $"generated WGSL  {_entries[_current].Graph.Name}.wgsl", new Vector2(code.X + 8, code.Y + 4), Cyan);
        int maxLines = (int)((code.Height - 22) / font.LineHeight);
        for (int i = 0; i < Math.Min(maxLines, _code.Length); i++)
        {
            string l = _code[i];
            var c = l.TrimStart().StartsWith("//") ? Muted : l.Contains("return") || l.StartsWith("fn ") ? Amber : l.Contains("let ") ? Text : Cyan;
            if (i == maxLines - 1 && _code.Length > maxLines) { l = $"   ... {_code.Length - maxLines + 1} more lines"; c = Muted; }
            Batch.DrawString(font, l, new Vector2(code.X + 8, code.Y + 20 + i * font.LineHeight), c);
        }

        // Thumbnails.
        for (int i = 0; i < _entries.Count; i++)
        {
            var r = new Rect(16 + i * 122, 290, 116, 62);
            bool sel = i == _current;
            Batch.FillRect(r, sel ? PanelHi : Panel);
            Batch.DrawRect(r, sel ? Amber : Line, sel ? 2 : 1);
            var words = _entries[i].Name.Split(' ');
            Batch.DrawString(font, $"{i + 1}", new Vector2(r.X + 50, r.Y + 8), sel ? Amber : Muted);
            for (int w = 0; w < words.Length; w++)
                Batch.DrawString(font, words[w], new Vector2(r.X + 50, r.Y + 8 + font.LineHeight * (w + 1)), sel ? Amber : Text);
        }
        Batch.End();

        // Materials (or their CPU previews).
        Batch.Begin(Framebuffer);
        var big = new Rect(stage.X + stage.Width / 2 - 84, stage.Y + stage.Height / 2 - 84, 168, 168);
        DrawMaterial(_current, big, gpu);
        for (int i = 0; i < _entries.Count; i++)
            DrawMaterial(i, new Rect(16 + i * 122 + 4, 301, 40, 40), gpu);
        Batch.End();

        if (gpu) _post.Apply(Framebuffer);
        DrawHud();
        if (gpu) _gpu!.EndFrame(Framebuffer);
    }

    private void DrawMaterial(int i, Rect dest, bool gpu)
    {
        if (gpu && _materials[i] is { } m) Batch.Draw(new TextureRegion(_crest), dest, Color.White, m);
        else Batch.Draw(new TextureRegion(_cpuFrames[i]), dest, Color.White);
    }

    public override void Dispose()
    {
        foreach (var m in _materials) m?.Dispose();
        _gpu?.Dispose();
        base.Dispose();
    }
}

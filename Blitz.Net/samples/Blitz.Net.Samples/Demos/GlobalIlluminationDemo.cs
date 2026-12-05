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
/// A dark maze lit by neon tubes. With radiance-cascades GI the tubes (drawn into an emissive map) light the
/// corridors themselves: colored light bleeds around corners, shadows soften with distance and walls bounce
/// light. T switches to the classic point lights for comparison. Without a GPU the classic CPU lighting runs.
/// </summary>
public sealed class GlobalIlluminationDemo : DemoGame
{
    private static readonly string[] Maze =
    [
        "################",
        "#......#.......#",
        "#.##.#.#.####..#",
        "#.#..#...#.....#",
        "#.#.####.#.###.#",
        "#...#....#...#.#",
        "###.#.####.#.#.#",
        "#.....#......#.#",
        "################",
    ];

    private const int Cell = 40;

    private readonly record struct Neon(Rect Rect, Color Color);

    private readonly LightingSystem _lighting = new() { Ambient = new Color(10, 9, 22), ShadowSoftness = 4, Downscale = 2 };
    private readonly PostProcessor _post = new();
    private readonly List<Neon> _neons = [];
    private readonly List<PointLight2D> _neonLights = [];
    private readonly List<Rect> _walls = [];
    private PointLight2D _orb = null!;
    private Texture2D _floor = null!, _wall = null!, _emissive = null!, _glow = null!;
    private GpuRenderBackend? _gpu;
    private string? _error;

    public GlobalIlluminationDemo() : base("Global Illumination") { }

    /// <summary>True: radiance cascades. False: classic point lights.</summary>
    public bool UseGi { get; set; } = true;

    protected override void Initialize()
    {
        _floor = MakeFloor();
        _wall = TextureFactory.RoundedRect(Cell, Cell, 3, new Color(92, 86, 140), new Color(140, 134, 196), 1);
        _glow = TextureFactory.SoftCircle(32, 0.2f);

        // Walls: merge horizontal runs into one occluder rectangle each.
        for (int y = 0; y < Maze.Length; y++)
            for (int x = 0; x < Maze[y].Length; x++)
            {
                if (Maze[y][x] != '#') continue;
                int start = x;
                while (x + 1 < Maze[y].Length && Maze[y][x + 1] == '#') x++;
                var r = new Rect(start * Cell, y * Cell, (x - start + 1) * Cell, Cell);
                _walls.Add(r);
                _lighting.AddRectOccluder(r);
            }

        Color magenta = new(255, 60, 200), cyan = new(94, 230, 208), amber = new(255, 196, 0), lime = new(130, 255, 90), blue = new(90, 120, 255);
        // Tubes sit on floor cells, against a wall: (column, row, side) with side L/R/T/B.
        AddNeon(1, 2, 'L', magenta);
        AddNeon(3, 1, 'T', cyan);
        AddNeon(8, 2, 'R', amber);
        AddNeon(12, 3, 'T', lime);
        AddNeon(3, 7, 'B', blue);
        AddNeon(6, 5, 'T', magenta);
        AddNeon(14, 5, 'R', cyan);
        AddNeon(10, 7, 'B', amber);

        // Classic mode: one point light per tube.
        foreach (var n in _neons)
        {
            var l = new PointLight2D { Position = n.Rect.Center + (new Vector2(MathF.Floor(n.Rect.Center.X / Cell) * Cell + Cell / 2f, MathF.Floor(n.Rect.Center.Y / Cell) * Cell + Cell / 2f) - n.Rect.Center) * 0.5f, Radius = 150, Color = n.Color, Intensity = 1.3f, Enabled = false };
            _neonLights.Add(l);
            _lighting.Lights.Add(l);
        }
        _orb = new PointLight2D { Radius = 170, Color = new Color(236, 234, 247), Intensity = 1.1f };
        _lighting.Lights.Add(_orb);

        // Emissive map for GI: the tubes, drawn once.
        _emissive = new Texture2D(Width, Height);
        var b = new SpriteBatch();
        b.Begin(_emissive);
        foreach (var n in _neons) b.FillRect(n.Rect.Inflate(1), n.Color);
        b.End();

        _gpu = GpuRenderBackend.CreateOrNull(new GpuOptions { Hdr = true, ToneMapping = GpuToneMapping.Aces, Exposure = 1.1f, Readback = GpuReadbackMode.Deferred });
        if (_gpu == null) _error = GpuRenderBackend.LastCreateError ?? "no GPU adapter";
        else
        {
            var gi = _gpu.GlobalIllumination;
            gi.EmissiveMap = _emissive;
            gi.EmissiveScale = 7f;
            gi.Bounce = 0.45f;
            gi.Intensity = 1f;
            gi.SourceRadius = 6f;
            gi.OccluderWidth = 4f;
        }
        _post.Add(new BloomEffect { Threshold = 0.6f, Intensity = 1.0f });
        _post.Add(new VignetteEffect { Strength = 0.35f });
    }

    private void AddNeon(int col, int row, char side, Color c)
    {
        if (Maze[row][col] != '.') throw new InvalidOperationException($"cell {col},{row} is a wall");
        float x = col * Cell, y = row * Cell;
        var r = side switch
        {
            'L' => new Rect(x + 2, y + 6, 4, Cell - 12),
            'R' => new Rect(x + Cell - 6, y + 6, 4, Cell - 12),
            'T' => new Rect(x + 6, y + 2, Cell - 12, 4),
            _ => new Rect(x + 6, y + Cell - 6, Cell - 12, 4),
        };
        _neons.Add(new Neon(r, c));
    }

    private static Texture2D MakeFloor()
    {
        var t = new Texture2D(Cell, Cell);
        var rng = new FastRandom(5);
        for (int y = 0; y < Cell; y++)
        for (int x = 0; x < Cell; x++)
        {
            bool grout = x % 20 == 0 || y % 20 == 0;
            int n = rng.Next(0, 12);
            t.SetPixel(x, y, grout ? new Color(40, 36, 70) : new Color(104 + n, 100 + n, 138 + n));
        }
        t.MarkDirty();
        return t;
    }

    protected override void Update(in GameTime time)
    {
        if (Input.IsPressed(Keys.T)) UseGi = !UseGi;
        if (Input.IsPressed(Keys.B) && _gpu != null) _gpu.GlobalIllumination.Bounce = _gpu.GlobalIllumination.Bounce > 0 ? 0 : 0.45f;

        // The orb patrols the corridors; the mouse takes over when it moves into the maze.
        float t = (float)time.Total * 0.35f;
        Vector2[] path = [new(340, 60), new(580, 60), new(580, 300), new(460, 300), new(300, 300), new(460, 300), new(580, 300), new(580, 60), new(340, 60)];
        float seg = (t % (path.Length - 1));
        int i = (int)seg;
        _orb.Position = Vector2.Lerp(path[i], path[i + 1], seg - i);
        if (Input.MousePosition is { X: > 0 and < 640, Y: > 0 and < 360 } mp && mp != new Vector2(320, 180)) _orb.Position = mp;

        bool gpu = _gpu != null;
        bool gi = gpu && UseGi;
        foreach (var l in _neonLights) l.Enabled = !gi;
        _orb.Intensity = gi ? 0.45f : 1.1f;
        _lighting.Update(time.Delta);

        HudLines.Clear();
        if (!gpu) HudLines.Add($"Classic CPU lighting (no GPU: {Short(_error)})");
        else if (gi)
        {
            var s = _gpu!.GlobalIllumination;
            HudLines.Add($"Radiance cascades GI  {_gpu.Info}");
            HudLines.Add($"rays {s.BaseRayCount}  interval {s.IntervalLength}  1/{s.Downscale} res  bounce {(s.Bounce > 0 ? "on" : "off")}");
        }
        else HudLines.Add($"Classic lights (8 point lights + shadow maps)  {_gpu!.Info}");
        HudLines.Add("T: GI / classic   B: bounce   Mouse: light orb");
    }

    private static string Short(string? s) => s == null ? "unknown" : s.Length > 40 ? s[..40] + "..." : s;

    protected override void Draw(in GameTime time)
    {
        bool gpu = _gpu != null;
        Batch.Backend = gpu ? _gpu : null;
        _lighting.Backend = gpu ? _gpu!.Lighting : null;
        _post.Backend = gpu ? _gpu!.PostProcessing : null;
        if (gpu) _gpu!.LightingMode = UseGi ? GpuLightingMode.RadianceCascades : GpuLightingMode.Classic;

        Framebuffer.Clear(new Color(8, 7, 18));
        Batch.Begin(Framebuffer);
        var floor = new TextureRegion(_floor);
        for (int y = 0; y < Height; y += Cell)
            for (int x = 0; x < Width; x += Cell)
                Batch.Draw(floor, new Vector2(x, y), Color.White);
        var wall = new TextureRegion(_wall);
        foreach (var w in _walls)
            for (float x = w.X; x < w.Right; x += Cell) Batch.Draw(wall, new Vector2(x, w.Y), Color.White);
        Batch.End();

        _lighting.Apply(Framebuffer, Camera);

        // The tubes and the orb themselves, additive and HDR so bloom picks them up.
        Batch.Begin(Framebuffer, blend: BlendMode.Additive);
        var glow = new TextureRegion(_glow);
        foreach (var n in _neons)
        {
            Batch.Draw(glow, n.Rect.Inflate(10), n.Color.WithAlpha((byte)45));
            Batch.FillRect(n.Rect, n.Color);
            Batch.FillRect(n.Rect.Inflate(-1), new Color(255, 255, 255, 110));
        }
        Batch.Draw(glow, new Rect(_orb.Position.X - 12, _orb.Position.Y - 12, 24, 24), Color.White);
        Batch.End();

        _post.Apply(Framebuffer);
        DrawHud();
        if (gpu) _gpu!.EndFrame(Framebuffer);
    }

    public override void Dispose()
    {
        _gpu?.Dispose();
        base.Dispose();
    }
}

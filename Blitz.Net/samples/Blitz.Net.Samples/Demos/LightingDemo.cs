using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.Lighting;
using Blitz.Net.Graphics.PostProcessing;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Particles;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// A dark dungeon lit by flickering torches and a lantern that follows the mouse. Walls are tilemap
/// cells merged into occluders, so light casts real-time soft shadows. Bloom makes the flames glow.
/// </summary>
public sealed class LightingDemo : DemoGame
{
    private PointLight2D _lantern = null!;
    private LightingSystem _lighting = null!;
    private BloomEffect _bloom = null!;
    private readonly List<SpotLight2D> _spots = [];

    public LightingDemo() : base("2D Lighting") { }

    protected override void Initialize()
    {
        Scene = new SceneTree();
        _lighting = new LightingSystem { Ambient = new Color(18, 18, 34), ShadowSoftness = 4 };
        Scene.Lighting = _lighting;
        Scene.PostProcess = new PostProcessor();
        _bloom = Scene.PostProcess.Add(new BloomEffect { Threshold = 0.65f, Intensity = 1.1f });
        Scene.PostProcess.Add(new VignetteEffect { Strength = 0.5f });

        var tiles = SampleArt.CreateTileSet();
        var map = new TileMap(tiles, 16);
        string[] layout =
        [
            "########################################",
            "#......................................#",
            "#..####.........###..........####......#",
            "#..#..#.........#.#..........#..#......#",
            "#..#..#.........#.#..........#..#......#",
            "#..####.........###..........####......#",
            "#......................................#",
            "#..........######........###...........#",
            "#..........#....#........#.#.....##....#",
            "#..........######........###.....##....#",
            "#......................................#",
            "#....##..............................#.#",
            "#....##.......#####......####........#.#",
            "#.............#...#......#..#..........#",
            "#.............#####......####..........#",
            "#......................................#",
            "#......................................#",
            "#......................................#",
            "#......................................#",
            "#......................................#",
            "#......................................#",
            "########################################",
        ];
        for (int y = 0; y < layout.Length; y++)
        for (int x = 0; x < layout[y].Length; x++)
            map.SetTile(x, y, layout[y][x] == '#' ? SampleArt.Tiles.DarkStone : SampleArt.Tiles.Stone);
        tiles.SetFlags(SampleArt.Tiles.Stone, TileFlags.None);

        var floor = Scene.Root.AddChild(new TileMapNode(map));
        floor.ZIndex = -10;
        foreach (var r in map.GetMergedRects(new RectI(0, 0, 40, 23), TileFlags.Opaque)) _lighting.AddRectOccluder(r);

        // Torches: a flickering light + fire particles each.
        Vector2[] torches = [new(48, 40), new(330, 40), new(580, 60), new(200, 200), new(470, 250), new(90, 300)];
        var rng = new FastRandom(5);
        foreach (var p in torches)
        {
            var torch = Scene.Root.AddChild(new Node2D("Torch") { Position = p });
            torch.AddChild(new LightNode2D(new PointLight2D
            {
                Radius = rng.NextFloat(130, 190), Color = new Color(255, 170, 90), Intensity = 1.3f, Flicker = 0.25f,
            }));
            var fire = ParticleEmitterSettings.Fire();
            fire.Rate = 70; fire.StartSize = new(5, 9);
            torch.AddChild(new ParticleSystem2D(fire, 512, (ulong)p.X) { ZIndex = 5 });
        }

        var spot = new SpotLight2D { Position = new(320, 0), Radius = 340, ConeAngle = 0.6f, Color = new Color(120, 180, 255), Intensity = 1.0f, Direction = MathF.PI / 2 };
        _spots.Add(spot);
        _lighting.Lights.Add(spot);

        _lantern = new PointLight2D { Radius = 150, Color = new Color(210, 230, 255), Intensity = 1.2f };
        _lighting.Lights.Add(_lantern);
        Camera.Position = new Vector2(320, 180);
    }

    protected override void Update(in GameTime time)
    {
        _lantern.Position = Camera.ScreenToWorld(Input.MousePosition);
        _spots[0].Direction = MathF.PI / 2 + MathF.Sin((float)time.Total * 0.7f) * 0.9f;
        if (Input.IsPressed(Keys.B) || Input.IsPressed(MouseButton.Right)) _bloom.Enabled = !_bloom.Enabled;
        if (Input.IsPressed(Keys.S)) _lighting.ShadowSoftness = _lighting.ShadowSoftness == 0 ? 4 : 0;
        if (Input.IsPressed(Keys.L)) _lighting.Enabled = !_lighting.Enabled;
        HudLines.Clear();
        HudLines.Add($"Lights: {_lighting.Lights.Count}  occluder segments: {_lighting.Occluders.Count}");
        HudLines.Add($"Mouse: lantern  B/right-click: bloom {(_bloom.Enabled ? "on" : "off")}  S: soft shadows  L: lighting");
    }

    protected override void Draw(in GameTime time)
    {
        base.Draw(time);
        DrawHud();
    }
}

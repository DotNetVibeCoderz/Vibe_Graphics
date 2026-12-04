using System.Diagnostics;
using System.Numerics;
using Blitz.Net.AI.Navigation;
using Blitz.Net.AI.Procedural;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Navigation;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Tilemaps;
using PTiles = Blitz.Net.AI.Procedural.Tiles;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Four seeded generators (BSP dungeon, cellular-automata caves, drunkard walk and Wave Function Collapse)
/// turned into a real <see cref="TileMap"/>: walls go through the <see cref="AutoTiler"/>, floors get a theme,
/// and the level is revealed as a flood spreading out from the spawn. A* then traces spawn to exit.
/// </summary>
public sealed class ProceduralDemo : DemoGame
{
    private const int W = 31, H = 22, Cell = SampleArt.Tile;
    private const float PanelX = W * Cell + 4; // the sidebar starts right of the map
    private const int Sand = 8; // extra logical id used by the WFC sample and its bridges

    private enum Gen { Bsp, Caves, Drunkard, Wfc }

    private static readonly string[] TabNames = ["1 BSP dungeon", "2 CA caves", "3 Drunkard", "4 WFC tiles"];

    private Gen _gen = Gen.Bsp;
    private int _seed = 2026;
    private FastRandom _seedRng = new(99);

    private TileMap _map = null!;
    private AutoTiler _walls = null!;
    private TileGrid _grid = null!;
    private List<RectI> _rooms = [];
    private readonly ushort[] _final = new ushort[W * H];
    private readonly float[] _revealAt = new float[W * H];
    private readonly bool[] _placed = new bool[W * H];
    private readonly byte[] _depth = new byte[W * H]; // wall distance from the nearest floor (for shading)
    private float _reveal, _revealMax, _revealRate;
    private GridPoint _spawn, _exit;
    private readonly List<Vector2> _path = [];
    private float _pathLength;
    private readonly List<(Vector2 Pos, int Kind, int Cell)> _decor = [];
    private Dictionary<string, TextureRegion[]> _hero = null!;
    private TextureRegion[] _coin = null!, _slime = null!;
    private WaveFunctionCollapse _wfc = null!;

    // stats card (strings are built once per generation, not per frame)
    private readonly string[] _card = new string[5];

    public ProceduralDemo() : base("Procedural Generation") { }

    protected override void Initialize()
    {
        _map = new TileMap(SampleArt.CreateTileSet(), 32);
        // Ground variants 1..16 are laid out in N/E/S/W mask order, which is exactly what CreateSequential expects.
        _walls = AutoTiler.CreateSequential(AutoTileMode.Edges16, SampleArt.Tiles.GroundFirst);
        _hero = SampleArt.Hero();
        _coin = SampleArt.Coin();
        _slime = SampleArt.Slime(new Color(230, 90, 120));

        // WFC learns which tiles may touch from this sample: grass meets rocks and beaches, beaches meet ponds.
        // It runs at half resolution and is scaled 2x, so features come out chunky instead of noisy.
        var legend = new Dictionary<char, int> { ['~'] = PTiles.Water, ['s'] = Sand, ['.'] = PTiles.Floor, ['T'] = PTiles.Wall };
        _wfc = new WaveFunctionCollapse(TileGrid.FromAscii(
        [
            "................",
            "....TT...ssssss.",
            "...TTTT..s~~~~s.",
            "....TT..ss~~~~s.",
            "........s~~~~ss.",
            "........s~~~ss..",
            "........sssss...",
            "..TT............",
            ".TTTT..sssss....",
            "..TT..ss~~~ss...",
            "......s~~~~~s...",
            "......ss~~~ss...",
            ".......sssss....",
            "................",
        ], legend).ToArray());

        Camera.Position = new Vector2(320, H * Cell / 2f); // map on the left, sidebar on the right
        Generate();
    }

    // ------------------------------------------------------------------ generation

    private void Generate()
    {
        var sw = Stopwatch.StartNew();
        string extra;
        switch (_gen)
        {
            case Gen.Bsp:
                var d = BspDungeon.Generate(W, H, _seed, new BspDungeon.Options { MinLeafSize = 8, MinRoomSize = 4, MaxDepth = 5 });
                _grid = d.Grid;
                _rooms = d.Rooms;
                extra = $"Rooms    {d.Rooms.Count}";
                break;
            case Gen.Caves:
                _grid = CellularAutomataCaves.Generate(W, H, _seed, new CellularAutomataCaves.Options { FillChance = 0.46f, Iterations = 5 });
                extra = "Rule     B5/S4";
                break;
            case Gen.Drunkard:
                _grid = DrunkardWalk.Generate(W, H, _seed, coverage: 0.42f, walkers: 4);
                extra = "Walkers  4";
                break;
            default:
                // Pin a few lake centres before solving; WFC then has to grow beaches around them.
                var lakes = new FastRandom((ulong)_seed * 31 + 5);
                int ww = (W + 1) / 2, wh = (H + 1) / 2;
                int l1 = lakes.Next(3, ww - 3) + lakes.Next(3, wh - 3) * ww, l2 = lakes.Next(3, ww - 3) + lakes.Next(3, wh - 3) * ww;
                var cells = _wfc.Run(ww, wh, _seed, (x, y) => x + y * ww == l1 || x + y * ww == l2 ? PTiles.Water : null);
                _grid = new TileGrid(W, H, PTiles.Floor);
                if (cells != null)
                    for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                        _grid[x, y] = cells[x / 2, y / 2];
                _grid.SetBorder(PTiles.Wall);
                _grid.ConnectRegions(Sand); // sand causeways join islands the solver left apart
                extra = $"Attempts {_wfc.LastAttempts}";
                break;
        }
        double genMs = sw.Elapsed.TotalMilliseconds;

        // Spawn bottom-left (the HUD lives top-left), exit = farthest walkable cell.
        _grid.FindSpawnAndExit(out _spawn, out _exit, new GridPoint(1, H - 2));
        BuildTiles();
        BuildReveal();
        BuildPath();
        BuildDecor();

        int floor = _grid.CountWalkable();
        _card[0] = $"Seed     {_seed}";
        _card[1] = $"Walkable {floor * 100 / (W * H)}%";
        _card[2] = extra;
        _card[3] = $"Path     {_pathLength:0}";
        _card[4] = $"Time     {genMs:0.00}ms";
    }

    private bool IsWall(int x, int y) => !_grid.InBounds(x, y) || _grid[x, y] == PTiles.Wall;

    /// <summary>Logical tiles -> sample tile ids. Walls are auto-tiled from the final layout so they never flicker.</summary>
    private void BuildTiles()
    {
        var rng = new FastRandom((ulong)_seed);
        bool[] inRoom = new bool[W * H];
        if (_gen == Gen.Bsp)
        {
            // Rooms get light stone; anything else walkable is a corridor and gets dark stone.
            foreach (var r in _rooms)
                for (int y = r.Y; y < r.Bottom; y++)
                for (int x = r.X; x < r.Right; x++)
                    if (_grid.InBounds(x, y)) inRoom[y * W + x] = true;
        }
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            int i = y * W + x;
            int t = _grid[x, y];
            _final[i] = t switch
            {
                PTiles.Wall => _walls.TileForMask(_walls.ComputeMask(x, y, IsWall)),
                PTiles.Water => SampleArt.Tiles.Water,
                Sand => SampleArt.Tiles.Sand,
                _ => _gen switch
                {
                    Gen.Bsp => inRoom[i] ? SampleArt.Tiles.Stone : SampleArt.Tiles.DarkStone,
                    Gen.Caves => SampleArt.Tiles.Stone,
                    Gen.Drunkard => SampleArt.Tiles.Sand,
                    _ => rng.NextBool(0.08f) ? SampleArt.Tiles.MeadowFlower : SampleArt.Tiles.Meadow,
                },
            };
        }

        // Distance of each wall from open ground: deep rock is shaded darker so the playable space pops.
        for (int i = 0; i < _depth.Length; i++) _depth[i] = _grid.Cells[i] == PTiles.Wall ? (byte)255 : (byte)0;
        for (int pass = 1; pass <= 3; pass++)
            for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = y * W + x;
                if (_depth[i] != 255) continue;
                if (Near(x + 1, y, pass) || Near(x - 1, y, pass) || Near(x, y + 1, pass) || Near(x, y - 1, pass)) _depth[i] = (byte)pass;
            }

        _map.Clear();
        Array.Clear(_placed);
    }

    private bool Near(int x, int y, int pass) => (uint)x < W && (uint)y < H && _depth[y * W + x] == pass - 1;

    /// <summary>
    /// Reveal order = Dijkstra distance from spawn where open cells cost 1 and rock costs 3: the reveal races
    /// along corridors and seeps slowly into the rock, which shows the level's actual connectivity.
    /// </summary>
    private void BuildReveal()
    {
        Array.Fill(_revealAt, float.MaxValue);
        var pq = new PriorityQueue<int, float>();
        int s = _spawn.Y * W + _spawn.X;
        _revealAt[s] = 0; pq.Enqueue(s, 0);
        while (pq.TryDequeue(out int cur, out float dist))
        {
            if (dist > _revealAt[cur]) continue;
            int cx = cur % W, cy = cur / W;
            for (int k = 0; k < 4; k++)
            {
                int nx = cx + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = cy + (k == 2 ? 1 : k == 3 ? -1 : 0);
                if ((uint)nx >= W || (uint)ny >= H) continue;
                int ni = ny * W + nx;
                float nd = dist + (_grid.IsWalkable(nx, ny) ? 1f : 3f);
                if (nd < _revealAt[ni]) { _revealAt[ni] = nd; pq.Enqueue(ni, nd); }
            }
        }
        _revealMax = 0;
        foreach (var t in _revealAt) _revealMax = MathF.Max(_revealMax, t);
        _revealRate = _revealMax / 2.2f; // whole level in about 2.2 seconds
        _reveal = -0.15f * _revealRate;
    }

    private void BuildPath()
    {
        _path.Clear();
        _pathLength = 0;
        var nav = _grid.ToNavGrid(Cell);
        var cells = new List<GridPoint>();
        var astar = new AStarPathfinder();
        if (!astar.FindPath(nav, _spawn, _exit, cells)) return;
        _pathLength = (float)astar.LastPathCost;
        foreach (var c in cells) _path.Add(nav.CellToWorld(c));
    }

    private void BuildDecor()
    {
        _decor.Clear();
        // Poisson-disk scatter gives evenly spaced, natural-looking loot and monsters.
        var coins = PoissonDisk.Sample(W * Cell, H * Cell, 72, _seed);
        var mobs = PoissonDisk.Sample(W * Cell, H * Cell, 110, _seed + 1);
        Add(coins, 0, 12);
        Add(mobs, 1, 6);

        void Add(List<Vector2> pts, int kind, int max)
        {
            int n = 0;
            foreach (var p in pts)
            {
                int x = (int)(p.X / Cell), y = (int)(p.Y / Cell);
                if (_grid[x, y] != PTiles.Floor) continue;
                if (Math.Abs(x - _spawn.X) + Math.Abs(y - _spawn.Y) < 6 || (x == _exit.X && y == _exit.Y)) continue;
                _decor.Add((new Vector2((x + 0.5f) * Cell, (y + 0.5f) * Cell), kind, y * W + x));
                if (++n >= max) break;
            }
        }
    }

    // ------------------------------------------------------------------ update

    protected override void Update(in GameTime time)
    {
        var old = _gen;
        if (Input.IsPressed(Keys.D1) || Input.IsPressed(Keys.NumPad1)) _gen = Gen.Bsp;
        if (Input.IsPressed(Keys.D2) || Input.IsPressed(Keys.NumPad2)) _gen = Gen.Caves;
        if (Input.IsPressed(Keys.D3) || Input.IsPressed(Keys.NumPad3)) _gen = Gen.Drunkard;
        if (Input.IsPressed(Keys.D4) || Input.IsPressed(Keys.NumPad4)) _gen = Gen.Wfc;
        bool reseed = Input.IsPressed(Keys.R) || Input.IsPressed(MouseButton.Left);
        if (reseed) _seed = _seedRng.Next(1, 100_000);
        if (old != _gen || reseed) Generate();
        else if (Input.IsPressed(Keys.Space)) { _map.Clear(); Array.Clear(_placed); BuildReveal(); }

        _reveal += _revealRate * time.Delta;
        for (int i = 0; i < _final.Length; i++)
        {
            if (_placed[i] || _revealAt[i] > _reveal) continue;
            _placed[i] = true;
            _map.SetTile(i % W, i / W, _final[i]);
        }
    }

    // ------------------------------------------------------------------ draw

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(new Color(10, 10, 18));
        var b = Batch;
        var font = BitmapFont.Default;
        float t = (float)time.Total;
        b.Begin(Framebuffer, Camera.GetViewMatrix());
        _map.Draw(b, Camera.VisibleBounds, Vector2.Zero, Color.White, time.Total);

        // depth shading on rock + reveal front glow
        float flash = _revealRate * 0.3f;
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            int i = y * W + x;
            if (!_placed[i]) continue;
            byte dpt = _depth[i];
            if (dpt >= 2) b.FillRect(new Rect(x * Cell, y * Cell, Cell, Cell), new Color(8, 6, 16, dpt == 2 ? 90 : 150));
        }
        b.Blend = BlendMode.Additive;
        for (int i = 0; i < _final.Length; i++)
        {
            float age = _reveal - _revealAt[i];
            if (age < 0 || age > flash) continue;
            float k = 1 - age / flash;
            b.FillRect(new Rect(i % W * Cell, i / W * Cell, Cell, Cell), new Color(120, 200, 255, (int)(150 * k)));
        }
        b.Blend = BlendMode.Alpha;

        bool done = _reveal >= _revealMax;
        // spawn -> exit path, marching dots once the flood reached the exit
        if (_path.Count > 1 && _reveal >= _revealAt[_exit.Y * W + _exit.X])
        {
            float off = t * 24 % 8;
            for (int i = 0; i < _path.Count - 1; i++)
            {
                var a = _path[i]; var c = _path[i + 1];
                float len = Vector2.Distance(a, c);
                for (float s = off; s < len; s += 8) b.FillCircle(Vector2.Lerp(a, c, s / len), 1.6f, new Color(255, 230, 120, 210));
            }
        }

        foreach (var (pos, kind, cell) in _decor)
        {
            float age = (_reveal - _revealAt[cell]) / MathF.Max(1e-3f, _revealRate);
            if (age < 0) continue;
            float pop = MathF.Min(1, age * 5);
            if (kind == 0) b.Draw(_coin[(int)(t * 10 + cell) & 7], pos, Color.White, 0, new Vector2(8, 8), 0.8f * pop);
            else b.Draw(_slime[(int)(t * 6 + cell) & 3], pos + new Vector2(0, 3), Color.White, 0, new Vector2(12, 14), 0.7f * pop);
        }

        // exit portal
        var ep = new Vector2((_exit.X + 0.5f) * Cell, (_exit.Y + 0.5f) * Cell);
        if (_placed[_exit.Y * W + _exit.X])
        {
            b.FillCircle(ep, 9, new Color(60, 20, 90, 200));
            for (int r = 0; r < 3; r++)
            {
                float ph = (t * 1.5f + r / 3f) % 1f;
                b.DrawCircle(ep, 2 + ph * 9, new Color(200, 120, 255, (int)(255 * (1 - ph))), 1.5f);
            }
            Tag(b, font, "EXIT", ep - new Vector2(0, 26), new Color(200, 120, 255));
        }
        // spawn hero
        var spp = new Vector2((_spawn.X + 0.5f) * Cell, (_spawn.Y + 0.5f) * Cell);
        b.DrawCircle(spp + new Vector2(0, 5), 8 + MathF.Sin(t * 4) * 1.5f, new Color(120, 255, 150), 1.5f);
        var idle = _hero["idle"];
        b.Draw(idle[(int)(t * 2) % idle.Length], spp, Color.White, 0, new Vector2(16, 26), 0.75f);
        Tag(b, font, "START", spp - new Vector2(0, 34), new Color(120, 255, 150));
        b.End();

        DrawUi(font, done);
        DrawHud();
    }

    private static void Tag(SpriteBatch b, BitmapFont font, string text, Vector2 centerBottom, Color accent)
    {
        float w = text.Length * font.Advance + 6;
        var tl = new Vector2(MathF.Round(centerBottom.X - w / 2), MathF.Round(centerBottom.Y));
        tl.X = Math.Clamp(tl.X, 2, W * Cell - w - 2);
        if (tl.Y < 30) tl.Y += 44; // near the top edge (and the HUD): put the tag under the marker instead
        b.FillRect(new Rect(tl.X, tl.Y, w, 15), new Color(10, 10, 20, 210));
        b.FillRect(new Rect(tl.X, tl.Y + 14, w, 1), accent);
        b.DrawString(font, text, tl + new Vector2(3, -2), Color.White);
    }

    private void DrawUi(BitmapFont font, bool done)
    {
        var b = Batch;
        b.Begin(Framebuffer);
        float px = PanelX - 4, x = PanelX + 4, y = 8, pw = Width - px;
        b.FillRect(new Rect(px, 0, pw, Height), new Color(12, 14, 24, 240));
        b.FillRect(new Rect(px, 0, 2, Height), Color.Blitz);
        b.DrawString(font, "GENERATOR", new Vector2(x, y), Color.Blitz);
        y += 22;
        for (int i = 0; i < TabNames.Length; i++)
        {
            bool on = i == (int)_gen;
            b.FillRect(new Rect(x, y, pw - 14, 18), on ? Color.Blitz : new Color(36, 40, 60));
            b.DrawString(font, TabNames[i], new Vector2(x + 6, y), on ? new Color(20, 16, 8) : new Color(200, 204, 224));
            y += 21;
        }
        y += 8;
        b.FillRect(new Rect(x, y, pw - 14, 1), new Color(60, 64, 86));
        y += 6;
        for (int i = 0; i < _card.Length; i++)
        {
            b.DrawString(font, _card[i], new Vector2(x, y), i == 0 ? new Color(120, 220, 255) : new Color(220, 224, 240));
            y += 17;
        }
        // reveal progress
        y += 4;
        float p = Math.Clamp(_reveal / MathF.Max(1, _revealMax), 0, 1);
        b.FillRect(new Rect(x, y, pw - 14, 4), new Color(50, 54, 76));
        b.FillRect(new Rect(x, y, (pw - 14) * p, 4), done ? new Color(120, 255, 150) : new Color(120, 200, 255));
        y += 12;
        b.FillRect(new Rect(x, y, pw - 14, 1), new Color(60, 64, 86));
        y += 6;
        var dim = new Color(140, 146, 172);
        b.DrawString(font, "1-4  generator", new Vector2(x, y), dim); y += 17;
        b.DrawString(font, "R    new seed", new Vector2(x, y), dim); y += 17;
        b.DrawString(font, "Spc  replay", new Vector2(x, y), dim);
        b.End();
    }
}

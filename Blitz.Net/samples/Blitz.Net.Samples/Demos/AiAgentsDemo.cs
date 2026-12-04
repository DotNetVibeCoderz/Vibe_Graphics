using System.Numerics;
using Blitz.Net.AI.Behavior;
using Blitz.Net.AI.Navigation;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Navigation;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Guards driven by one shared behavior tree (patrol, chase with A*, search the last known position, return
/// to the route) and a swarm of critters steered by a flow field. Every guard shows its running tree node,
/// its vision cone and its path; the side panel is a live tree inspector built from GetSnapshot.
/// </summary>
public sealed class AiAgentsDemo : DemoGame
{
    // ------------------------------------------------------------------ level

    private const int Cols = 30, Rows = 22, Cell = SampleArt.Tile;
    private const float PanelX = 484;

    // '#' wall, '.' floor, '~' shallow water (walkable, nav cost 4: A* and the flow field avoid it when they can)
    private static readonly string[] Layout =
    [
        "##############################",
        "#.........#..................#",
        "#.........#..................#",
        "#...###...#.....~~~~.........#",
        "#...#..........~~~~~~....#...#",
        "#...#...........~~~~.....#...#",
        "#.......####.............#...#",
        "#..........#.....######..#...#",
        "#..........#.....#...........#",
        "####.......#.....#...........#",
        "#.....................###....#",
        "#.....................#......#",
        "#..~~~.....#####......#......#",
        "#..~~~.........#.............#",
        "#..............#....####.....#",
        "#.....###......#.......#.....#",
        "#.......#......#.......#.....#",
        "#.......#...........~~~#.....#",
        "#.......#...........~~~......#",
        "#....................~.......#",
        "#............................#",
        "##############################",
    ];

    private static readonly GridPoint[][] Routes =
    [
        [new(13, 2), new(27, 2), new(27, 8), new(19, 8)],
        [new(2, 10), new(20, 10), new(20, 13), new(8, 13)],
        [new(16, 19), new(27, 20), new(27, 12), new(18, 16)],
    ];

    private static readonly GridPoint PlayerStart = new(2, 19);
    private static readonly GridPoint[] Spawns = [new(2, 19), new(28, 20), new(28, 5), new(6, 7), new(13, 17)];

    // ------------------------------------------------------------------ blackboard keys (shared, typed, no boxing)

    private static readonly BlackboardKey<bool> SeesPlayer = BlackboardKey<bool>.Create("seesPlayer");
    private static readonly BlackboardKey<bool> HasClue = BlackboardKey<bool>.Create("hasClue");
    private static readonly BlackboardKey<bool> Returning = BlackboardKey<bool>.Create("returning");
    private static readonly BlackboardKey<Vector2> LastSeen = BlackboardKey<Vector2>.Create("lastSeen");

    private TileMap _map = null!;
    private NavGrid _grid = null!;
    private readonly AStarPathfinder _astar = new();
    private FlowField _flow = null!;
    private BehaviorTree _tree = null!;
    private readonly List<Guard> _guards = [];
    private int _selected;
    private readonly List<BtNodeDebugInfo> _inspect = [];

    private Vector2 _player;
    private Vector2 _playerVel;
    private bool _playerFlip;
    private Dictionary<string, TextureRegion[]> _hero = null!;
    private int _caught;
    private float _caughtFlash;

    // swarm
    private const int CritterCount = 140;
    private readonly Vector2[] _cPos = new Vector2[CritterCount];
    private readonly Vector2[] _cVel = new Vector2[CritterCount];
    private readonly SpatialHash _hash = new(12f, 512);
    private readonly int[] _neighbours = new int[24];
    private TextureRegion[][] _slimes = null!;
    private GridPoint _flowGoal = new(-1, -1);
    private double _flowMs;
    private bool _showFlow;

    // HUD text is rebuilt a few times per second, not every frame (keeps the frame allocation-free).
    private float _textTimer;
    private string _statsA = "", _statsB = "", _statsC = "";

    public AiAgentsDemo() : base("AI Agents") { }

    // ------------------------------------------------------------------ guard

    private sealed class Guard
    {
        private readonly AiAgentsDemo demo;
        public readonly int Id;
        public readonly GridPoint[] Route;
        public int RouteIndex;
        public Vector2 Pos;
        /// <summary>Where the player is right now (written by the senses each frame).</summary>
        public Vector2 Target;
        public Vector2 Velocity;
        public float Facing;
        public BehaviorTreeInstance Brain = null!;
        public string Label = "PATROL";
        public readonly List<BtNodeDebugInfo> Snapshot = [];
        public readonly Vector2[] Cone = new Vector2[17];
        public float LookTimer, LookBase;

        private readonly List<GridPoint> _raw = [], _smooth = [];
        public readonly List<Vector2> Path = [];
        public int PathIndex;
        private GridPoint _pathGoal = new(-1, -1);
        public int LastExpanded;

        public Guard(AiAgentsDemo demo, int id, GridPoint[] route)
        {
            this.demo = demo; Id = id; Route = route;
            Pos = demo._grid.CellToWorld(route[0]);
        }

        public Vector2 RoutePoint => demo._grid.CellToWorld(Route[RouteIndex]);

        public GridPoint CellPos => demo._grid.WorldToCell(Pos);

        public void ClearPath() { _pathGoal = new(-1, -1); Path.Clear(); }

        /// <summary>Walks along an A* path (re-planned when the goal cell changes). True on arrival.</summary>
        public bool MoveTo(Vector2 goalWorld, float speed, float dt)
        {
            var goal = demo._grid.WorldToCell(goalWorld);
            if (goal != _pathGoal)
            {
                _pathGoal = goal;
                Path.Clear(); PathIndex = 0;
                if (demo._astar.FindPath(demo._grid, CellPos, goal, _raw))
                {
                    LastExpanded = demo._astar.LastExpandedCount;
                    // String-pull across normal floor only, so smoothed segments never cut through water.
                    PathSmoother.Smooth(demo._grid, _raw, _smooth, maxCost: 1);
                    for (int i = 1; i < _smooth.Count; i++) Path.Add(demo._grid.CellToWorld(_smooth[i]));
                }
                Path.Add(goalWorld);
            }
            Path[^1] = goalWorld; // the goal may drift inside its cell (a moving player)
            while (PathIndex < Path.Count)
            {
                var to = Path[PathIndex] - Pos;
                float d = to.Length();
                if (d < 2f) { PathIndex++; continue; }
                // Water slows everyone down, which is exactly why the planner avoids it.
                float s = speed * (demo._grid.GetCost(CellPos.X, CellPos.Y) > 1 ? 0.5f : 1f);
                var step = to / d * MathF.Min(d, s * dt);
                Velocity = step / MathF.Max(dt, 1e-5f);
                Pos += step;
                Facing = MathB.LerpAngle(Facing, MathF.Atan2(to.Y, to.X), MathF.Min(1f, 10f * dt));
                return false;
            }
            Velocity = Vector2.Zero;
            return true;
        }

        public bool Moving => Velocity.LengthSquared() > 1f;
    }

    private static Guard G(BehaviorContext c) => c.AgentAs<Guard>();

    /// <summary>One tree for all guards; each guard gets its own instance (flat state array, no allocations per tick).</summary>
    private static BehaviorTree BuildTree() => new BehaviorTreeBuilder()
        .ReactiveSelector("guard")
            .If(c => c.Blackboard.Get(SeesPlayer), "sees player?")
                .Do("CHASE", c => { var g = G(c); g.MoveTo(g.Target, 88f, c.DeltaTime); return NodeStatus.Running; }, c => G(c).ClearPath())
            .If(c => c.Blackboard.Get(HasClue), "has clue?")
                .Sequence("search")
                    .Do("INVESTIGATE", c => G(c).MoveTo(c.Blackboard.Get(LastSeen), 70f, c.DeltaTime) ? NodeStatus.Success : NodeStatus.Running, c => G(c).ClearPath())
                    .Do("LOOK AROUND", c =>
                    {
                        var g = G(c);
                        if (g.LookTimer == 0) g.LookBase = g.Facing;
                        g.LookTimer += c.DeltaTime;
                        g.Facing = g.LookBase + MathF.Sin(g.LookTimer * 2.4f) * 1.4f;
                        if (g.LookTimer < 2.6f) return NodeStatus.Running;
                        g.LookTimer = 0;
                        return NodeStatus.Success;
                    }, c => G(c).LookTimer = 0)
                    .Do("GIVE UP", c => { c.Blackboard.Set(HasClue, false); c.Blackboard.Set(Returning, true); return NodeStatus.Success; })
                .End()
            .If(c => c.Blackboard.Get(Returning), "off route?")
                .Do("RETURN", c =>
                {
                    var g = G(c);
                    if (!g.MoveTo(g.RoutePoint, 55f, c.DeltaTime)) return NodeStatus.Running;
                    c.Blackboard.Set(Returning, false);
                    return NodeStatus.Success;
                }, c => G(c).ClearPath())
            .Sequence("patrol")
                .Do("PATROL", c =>
                {
                    var g = G(c);
                    if (!g.MoveTo(g.RoutePoint, 50f, c.DeltaTime)) return NodeStatus.Running;
                    g.RouteIndex = (g.RouteIndex + 1) % g.Route.Length;
                    return NodeStatus.Success;
                }, c => G(c).ClearPath())
                .Wait(0.9f, "PAUSE")
            .End()
        .End()
        .Build();

    // ------------------------------------------------------------------ setup

    protected override void Initialize()
    {
        var tiles = SampleArt.CreateTileSet();
        _map = new TileMap(tiles, 32);
        _grid = new NavGrid(Cols, Rows) { CellSize = Cell };
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Cols; x++)
        {
            char ch = Layout[y][x];
            _map.SetTile(x, y, ch switch { '#' => SampleArt.Tiles.Brick, '~' => SampleArt.Tiles.Water, _ => SampleArt.Tiles.Stone });
            _grid.Costs[y * Cols + x] = ch switch { '#' => (byte)0, '~' => (byte)4, _ => (byte)1 };
        }
        _grid.SetCost(0, 0, 0); // bumps Version so cached heuristics see the costs written above
        _flow = new FlowField(_grid);

        _tree = BuildTree();
        for (int i = 0; i < Routes.Length; i++)
        {
            var g = new Guard(this, i + 1, Routes[i]);
            g.Brain = _tree.CreateInstance(agent: g, seed: (ulong)(i + 1));
            g.Brain.Blackboard.Set(SeesPlayer, false);
            g.Brain.Blackboard.Set(HasClue, false);
            g.Brain.Blackboard.Set(Returning, false);
            g.Brain.Blackboard.Set(LastSeen, Vector2.Zero);
            _guards.Add(g);
        }

        _hero = SampleArt.Hero();
        _player = _grid.CellToWorld(PlayerStart);
        _slimes = [SampleArt.Slime(new Color(120, 220, 110)), SampleArt.Slime(new Color(90, 200, 230)), SampleArt.Slime(new Color(240, 140, 200))];
        var rng = new FastRandom(7);
        for (int i = 0; i < CritterCount; i++)
        {
            Vector2 p;
            do p = new Vector2(rng.NextFloat(19 * Cell, 29 * Cell), rng.NextFloat(1 * Cell, 3 * Cell)); while (!Walkable(p));
            _cPos[i] = p;
        }
        Camera.Position = new Vector2(320, 172); // map (480 x 352) on the left, inspector panel on the right
        HudLines.Add("WASD move  F flow  Tab guard  LMB lure");
    }

    private bool Walkable(Vector2 p)
    {
        var c = _grid.WorldToCell(p);
        return _grid.IsWalkable(c.X, c.Y);
    }

    /// <summary>Axis-separated movement against blocked cells for a circle of <paramref name="r"/>.</summary>
    private Vector2 Slide(Vector2 pos, Vector2 delta, float r)
    {
        var nx = pos + new Vector2(delta.X, 0);
        if (Free(nx, r)) pos = nx;
        var ny = pos + new Vector2(0, delta.Y);
        if (Free(ny, r)) pos = ny;
        return pos;
    }

    private bool Free(Vector2 p, float r) =>
        Walkable(p + new Vector2(-r, -r)) && Walkable(p + new Vector2(r, -r)) && Walkable(p + new Vector2(-r, r)) && Walkable(p + new Vector2(r, r));

    // ------------------------------------------------------------------ update

    protected override void Update(in GameTime time)
    {
        float dt = time.Delta;
        if (Input.IsPressed(Keys.F)) _showFlow = !_showFlow;
        if (Input.IsPressed(Keys.Tab)) _selected = (_selected + 1) % _guards.Count;

        // Player
        var move = Input.MoveVector();
        _playerVel = MathB.Damp(_playerVel, move * 100f, 14f, dt);
        float slow = _grid.GetCost(_grid.WorldToCell(_player).X, _grid.WorldToCell(_player).Y) > 1 ? 0.55f : 1f;
        _player = Slide(_player, _playerVel * slow * dt, 5f);
        if (MathF.Abs(_playerVel.X) > 5) _playerFlip = _playerVel.X < 0;

        // Guards: sense -> write the blackboard -> tick the tree
        foreach (var g in _guards)
        {
            var bb = g.Brain.Blackboard;
            bool chasing = bb.Get(SeesPlayer);
            var to = _player - g.Pos;
            float d = to.Length();
            bool sees = false;
            if (_caughtFlash <= 0 && d < (chasing ? 190f : 140f))
            {
                float off = MathF.Abs(MathB.WrapAngle(MathF.Atan2(to.Y, to.X) - g.Facing));
                if (chasing || off < 0.75f) sees = PathSmoother.HasLineOfSight(_grid, g.CellPos, _grid.WorldToCell(_player));
            }
            bb.Set(SeesPlayer, sees);
            if (sees) { bb.Set(LastSeen, _player); bb.Set(HasClue, true); bb.Set(Returning, false); }
            g.Target = _player;

            g.Brain.Tick(dt);
            g.Brain.GetSnapshot(g.Snapshot);
            // Label = the deepest leaf that is running right now (what the guard is actually doing).
            for (int i = g.Snapshot.Count - 1; i >= 0; i--)
            {
                var n = g.Snapshot[i];
                if (n.TickedThisFrame && n.Status == NodeStatus.Running && (n.Type == nameof(ActionNode) || n.Type == nameof(WaitNode))) { g.Label = n.Name; break; }
            }
            if (sees && d < 11f && _caughtFlash <= 0)
            {
                // Respawn at the spawn point farthest from every guard; the guards keep their clue and go search.
                _caught++; _caughtFlash = 1.2f; _textTimer = 0;
                _player = SafestSpawn(); _playerVel = Vector2.Zero;
            }
            CastCone(g, sees);
        }
        _caughtFlash = MathF.Max(0, _caughtFlash - dt);

        UpdateSwarm(dt);

        _textTimer -= dt;
        if (_textTimer <= 0)
        {
            _textTimer = 0.25f;
            var sel = _guards[_selected];
            _statsA = $"A* expanded {sel.LastExpanded,4}";
            _statsB = $"Flow field {_flowMs,5:0.00} ms";
            _statsC = $"Times caught {_caught,3}";
        }
    }

    private Vector2 SafestSpawn()
    {
        Vector2 best = _grid.CellToWorld(PlayerStart);
        float bestD = -1;
        foreach (var s in Spawns)
        {
            var p = _grid.CellToWorld(s);
            float nearest = float.MaxValue;
            foreach (var g in _guards) nearest = MathF.Min(nearest, Vector2.DistanceSquared(p, g.Pos));
            if (nearest > bestD) { bestD = nearest; best = p; }
        }
        return best;
    }

    private void UpdateSwarm(float dt)
    {
        bool lure = Input.IsDown(MouseButton.Left) && Input.MousePosition.X < PanelX;
        Vector2 goalWorld = lure ? Camera.ScreenToWorld(Input.MousePosition) : _player;
        var goal = _grid.WorldToCell(goalWorld);
        if (!_grid.IsWalkable(goal.X, goal.Y)) { goalWorld = _player; goal = _grid.WorldToCell(_player); }
        if (goal != _flowGoal || _flow.IsStale)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            _flow.Compute(goal);
            _flowMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            _flowGoal = goal;
        }

        _hash.Build(_cPos);
        for (int i = 0; i < CritterCount; i++)
        {
            var p = _cPos[i];
            var cell = _grid.WorldToCell(p);
            // Head for the centre of the next cell down the field: smooth, and never clips wall corners.
            Vector2 target = cell == goal ? goalWorld : _grid.CellToWorld(_flow.NextCell(cell));
            var to = target - p;
            float len = to.Length();
            // Slow down near the goal so the swarm gathers in a ring around it instead of burying it.
            float toGoal = Vector2.Distance(p, goalWorld);
            float speed = 62f * Math.Clamp((toGoal - 18f) / 30f, 0f, 1f);
            Vector2 desired = len > 0.5f ? to / len * speed : Vector2.Zero;

            Vector2 sep = Vector2.Zero;
            int n = _hash.Query(p, 9f, _neighbours, i);
            for (int k = 0; k < n; k++)
            {
                var away = p - _cPos[_neighbours[k]];
                float d2 = away.LengthSquared();
                if (d2 > 1e-4f) sep += away / d2;
            }
            _cVel[i] = MathB.Damp(_cVel[i], desired + sep * 260f, 7f, dt);
            _cVel[i] = MathB.ClampLength(_cVel[i], 90f);
            _cPos[i] = Slide(p, _cVel[i] * dt, 3f);
        }
    }

    /// <summary>Ray-marches the vision cone against walls so the fan shows what the guard can really see.</summary>
    private void CastCone(Guard g, bool alert)
    {
        float range = alert ? 190f : 140f, half = 0.75f;
        g.Cone[0] = g.Pos;
        for (int i = 0; i < g.Cone.Length - 1; i++)
        {
            float a = g.Facing - half + 2 * half * i / (g.Cone.Length - 2);
            var dir = MathB.FromAngle(a);
            float dist = 0;
            while (dist < range && Walkable(g.Pos + dir * (dist + 3f))) dist += 3f;
            g.Cone[i + 1] = g.Pos + dir * dist;
        }
    }

    // ------------------------------------------------------------------ draw

    private static readonly Color Panel = new(12, 14, 24, 235);
    private static readonly Color RunningC = Color.Blitz, SuccessC = new(90, 220, 120), FailureC = new(235, 90, 90), IdleC = new(90, 94, 116);

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(new Color(16, 18, 28));
        var font = BitmapFont.Default;
        var b = Batch;
        b.Begin(Framebuffer, Camera.GetViewMatrix());
        _map.Draw(b, Camera.VisibleBounds, Vector2.Zero, Color.White, time.Total);

        if (_showFlow) DrawFlow(b);

        // vision cones
        foreach (var g in _guards)
        {
            bool alert = g.Brain.Blackboard.Get(SeesPlayer);
            bool searching = g.Brain.Blackboard.Get(HasClue);
            var c = alert ? new Color(255, 70, 60, 70) : searching ? new Color(255, 200, 60, 55) : new Color(255, 245, 200, 40);
            for (int i = 1; i < g.Cone.Length - 1; i++) b.FillTriangle(g.Cone[0], g.Cone[i], g.Cone[i + 1], c);
        }

        // paths
        foreach (var g in _guards)
        {
            if (g.Path.Count == 0 || g.PathIndex >= g.Path.Count) continue;
            bool alert = g.Brain.Blackboard.Get(SeesPlayer);
            var c = alert ? new Color(255, 90, 80, 220) : g.Id - 1 == _selected ? new Color(120, 220, 255, 220) : new Color(200, 210, 255, 120);
            var prev = g.Pos;
            for (int i = g.PathIndex; i < g.Path.Count; i++)
            {
                b.DrawLine(prev, g.Path[i], c, 1.5f);
                b.FillCircle(g.Path[i], 2f, c);
                prev = g.Path[i];
            }
        }
        // last known position marker
        foreach (var g in _guards)
        {
            if (!g.Brain.Blackboard.Get(HasClue) || g.Brain.Blackboard.Get(SeesPlayer)) continue;
            var p = g.Brain.Blackboard.Get(LastSeen);
            b.DrawCircle(p, 6f + MathF.Sin((float)time.Total * 6) * 1.5f, new Color(255, 200, 60), 1.5f);
            b.DrawLine(p + new Vector2(-3, -3), p + new Vector2(3, 3), new Color(255, 200, 60), 1.5f);
            b.DrawLine(p + new Vector2(3, -3), p + new Vector2(-3, 3), new Color(255, 200, 60), 1.5f);
        }

        // swarm
        for (int i = 0; i < CritterCount; i++)
        {
            var frames = _slimes[i % 3];
            var f = frames[(int)(time.Total * 8 + i) & 3];
            b.Draw(f, _cPos[i], Color.White, 0, new Vector2(12, 14), 0.55f, _cVel[i].X < 0 ? SpriteEffects.FlipHorizontally : SpriteEffects.None);
        }

        // guards
        foreach (var g in _guards)
        {
            bool alert = g.Brain.Blackboard.Get(SeesPlayer);
            var frames = g.Moving ? _hero["run"] : _hero["idle"];
            var fr = frames[(int)(time.Total * (g.Moving ? 12 : 3)) % frames.Length];
            b.FillCircle(g.Pos + new Vector2(0, 7), 6, new Color(0, 0, 0, 70));
            b.Draw(fr, g.Pos, new Color(255, 120, 110), 0, new Vector2(16, 26), 0.75f, MathF.Cos(g.Facing) < 0 ? SpriteEffects.FlipHorizontally : SpriteEffects.None);
            if (g.Id - 1 == _selected) b.DrawCircle(g.Pos + new Vector2(0, 7), 9, new Color(120, 220, 255), 1.5f);
            if (alert) b.DrawStringShadowed(font, "!", g.Pos + new Vector2(-4, -44), new Color(255, 80, 70));
            else if (g.Brain.Blackboard.Get(HasClue)) b.DrawStringShadowed(font, "?", g.Pos + new Vector2(-4, -44), Color.Blitz);
        }

        // player
        {
            var frames = _playerVel.LengthSquared() > 100 ? _hero["run"] : _hero["idle"];
            var fr = frames[(int)(time.Total * 12) % frames.Length];
            b.FillCircle(_player + new Vector2(0, 7), 6, new Color(0, 0, 0, 70));
            b.Draw(fr, _player, Color.White, 0, new Vector2(16, 26), 0.75f, _playerFlip ? SpriteEffects.FlipHorizontally : SpriteEffects.None);
        }

        // node labels above guards (drawn last so they stay readable)
        foreach (var g in _guards)
        {
            float w = g.Label.Length * font.Advance + 6;
            var tl = new Vector2(MathF.Round(Math.Clamp(g.Pos.X - w / 2, 2, PanelX - 6 - w)), MathF.Round(g.Pos.Y - 38));
            bool alert = g.Brain.Blackboard.Get(SeesPlayer);
            b.FillRect(new Rect(tl.X, tl.Y, w, 15), new Color(10, 12, 20, 200));
            b.FillRect(new Rect(tl.X, tl.Y + 14, w, 1), alert ? FailureC : RunningC);
            b.DrawString(font, g.Label, tl + new Vector2(3, -2), alert ? new Color(255, 150, 140) : Color.White);
        }
        b.End();

        DrawInspector(font);
        if (_caughtFlash > 0)
        {
            b.Begin(Framebuffer);
            b.FillRect(new Rect(0, 0, PanelX, Height), new Color(200, 30, 30, (int)(90 * _caughtFlash / 1.2f)));
            const string msg = "CAUGHT!";
            var sz = font.MeasureString(msg, 2);
            b.DrawStringShadowed(font, msg, new Vector2((PanelX - sz.X) / 2, 150), Color.White, 2);
            b.End();
        }
        DrawHud();
    }

    private void DrawFlow(SpriteBatch b)
    {
        double max = 1;
        var integ = _flow.Integration;
        for (int i = 0; i < integ.Length; i++) if (!double.IsPositiveInfinity(integ[i])) max = Math.Max(max, integ[i]);
        var dirs = _flow.Directions;
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Cols; x++)
        {
            int i = y * Cols + x;
            if (_grid.Costs[i] == 0 || double.IsPositiveInfinity(integ[i])) continue;
            float t = (float)(integ[i] / max);
            var heat = Color.Lerp(new Color(80, 255, 200), new Color(150, 60, 255), t);
            b.FillRect(new Rect(x * Cell, y * Cell, Cell, Cell), heat.WithAlpha(0.22f));
            if (dirs[i] >= FlowField.AtGoal) { b.FillCircle(new Vector2(x * Cell + 8, y * Cell + 8), 3, Color.White); continue; }
            var dir = _flow.GetDirection(new GridPoint(x, y));
            var c = new Vector2(x * Cell + 8, y * Cell + 8);
            b.DrawLine(c - dir * 4.5f, c + dir * 4.5f, new Color(240, 250, 255, 150));
            b.FillCircle(c + dir * 4.5f, 1.4f, new Color(255, 255, 255, 230));
        }
    }

    private void DrawInspector(BitmapFont font)
    {
        var b = Batch;
        b.Begin(Framebuffer);
        b.FillRect(new Rect(PanelX - 4, 0, Width - PanelX + 4, Height), Panel);
        b.FillRect(new Rect(PanelX - 4, 0, 2, Height), Color.Blitz);
        float x = PanelX + 4, y = 6;
        b.DrawString(font, "BEHAVIOR TREE", new Vector2(x, y), Color.Blitz);
        y += 18;
        var sel = _guards[_selected];
        b.DrawString(font, "Guard", new Vector2(x, y), new Color(120, 220, 255));
        b.DrawString(font, sel.Id == 1 ? "1/3" : sel.Id == 2 ? "2/3" : "3/3", new Vector2(x + 48, y), new Color(120, 220, 255));
        b.DrawString(font, "Tab", new Vector2(Width - 32, y), IdleC);
        y += 20;
        b.FillRect(new Rect(x, y - 3, Width - x - 6, 1), new Color(60, 64, 86));
        foreach (var n in sel.Snapshot)
        {
            var c = !n.TickedThisFrame ? IdleC : n.Status switch { NodeStatus.Running => RunningC, NodeStatus.Success => SuccessC, NodeStatus.Failure => FailureC, _ => IdleC };
            float ix = x + n.Depth * 9;
            if (n.TickedThisFrame && n.Status == NodeStatus.Running) b.FillRect(new Rect(PanelX - 2, y, Width - PanelX + 2, 16), new Color(255, 196, 0, 28));
            bool composite = n.Type is nameof(ReactiveSelectorNode) or nameof(SequenceNode);
            bool deco = n.Type == nameof(ConditionDecoratorNode);
            if (composite) b.FillRect(new Rect(ix, y + 5, 7, 7), c);
            else if (deco) b.FillTriangle(new Vector2(ix + 3.5f, y + 4), new Vector2(ix + 7.5f, y + 12), new Vector2(ix - 0.5f, y + 12), c);
            else b.FillCircle(new Vector2(ix + 3.5f, y + 8.5f), 3.5f, c);
            b.DrawString(font, n.Name, new Vector2(ix + 11, y), n.TickedThisFrame ? Color.White : new Color(140, 144, 166));
            y += 16;
        }
        y += 6;
        b.FillRect(new Rect(x, y, Width - x - 6, 1), new Color(60, 64, 86));
        y += 6;
        // legend
        b.FillCircle(new Vector2(x + 4, y + 8), 3.5f, RunningC); b.DrawString(font, "run", new Vector2(x + 11, y), IdleC);
        b.FillCircle(new Vector2(x + 52, y + 8), 3.5f, SuccessC); b.DrawString(font, "ok", new Vector2(x + 59, y), IdleC);
        b.FillCircle(new Vector2(x + 92, y + 8), 3.5f, FailureC); b.DrawString(font, "fail", new Vector2(x + 99, y), IdleC);
        y += 22;
        b.DrawString(font, _statsA, new Vector2(x, y), Color.White); y += 16;
        b.DrawString(font, _statsB, new Vector2(x, y), Color.White); y += 16;
        b.DrawString(font, _statsC, new Vector2(x, y), Color.White); y += 16;
        b.DrawString(font, _showFlow ? "F: flow field ON" : "F: flow field off", new Vector2(x, y), _showFlow ? new Color(80, 255, 200) : IdleC);
        b.End();
    }
}

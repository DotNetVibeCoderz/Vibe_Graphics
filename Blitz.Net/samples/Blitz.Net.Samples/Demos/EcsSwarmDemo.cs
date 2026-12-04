using System.Numerics;
using Blitz.Net.Ecs;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Thousands of flocking boids as ECS entities. Systems declare the components they read and write; the
/// scheduler runs independent systems in parallel and each system parallelises over entities. A uniform
/// grid gives O(n) neighbour queries.
/// </summary>
public sealed class EcsSwarmDemo : DemoGame
{
    public struct Position { public Vector2 Value; }
    public struct Velocity { public Vector2 Value; }
    public struct Boid { public Color Color; }

    private readonly World _world = new();
    private readonly SystemScheduler _systems = new();
    private FlockSystem _flock = null!;
    private Texture2D _dot = null!;

    public EcsSwarmDemo() : base("ECS Swarm") { }

    protected override void Initialize()
    {
        _dot = TextureFactory.Circle(4, Color.White);
        var rng = new FastRandom(7);
        for (int i = 0; i < 4000; i++)
        {
            _world.CreateEntity(
                new Position { Value = new Vector2(rng.NextFloat(0, Width), rng.NextFloat(0, Height)) },
                new Velocity { Value = rng.NextUnitVector() * 60 },
                new Boid { Color = Color.FromHsv(180 + rng.NextFloat(0, 80), 0.6f, 1f) });
        }
        _flock = _systems.Add(new FlockSystem(Width, Height));
        _systems.Add(new MoveSystem(Width, Height));
    }

    /// <summary>Separation, alignment, cohesion and mouse attraction using a uniform grid.</summary>
    private sealed class FlockSystem : SystemBase
    {
        private readonly float _w, _h;
        private const float Cell = 24f;
        private int[] _cellStart = [], _cellCount = [], _sorted = [];
        private Vector2[] _pos = [], _vel = [];
        private int[] _ids = [];
        public Vector2 Attractor; public float AttractStrength;

        public FlockSystem(float w, float h) { _w = w; _h = h; Reads<Position>(); Writes<Velocity>(); }

        public override void Update(World world, in GameTime time)
        {
            var posPool = world.Pool<Position>(); var velPool = world.Pool<Velocity>();
            int n = posPool.Count;
            if (_pos.Length < n) { _pos = new Vector2[n]; _vel = new Vector2[n]; _sorted = new int[n]; _ids = new int[n]; }
            var ents = posPool.Entities; var ps = posPool.Components;
            for (int i = 0; i < n; i++) { _ids[i] = ents[i]; _pos[i] = ps[i].Value; _vel[i] = velPool.Get(ents[i]).Value; }

            // Counting sort into grid cells.
            int gw = (int)(_w / Cell) + 1, gh = (int)(_h / Cell) + 1;
            if (_cellStart.Length != gw * gh) { _cellStart = new int[gw * gh]; _cellCount = new int[gw * gh]; }
            Array.Clear(_cellCount);
            for (int i = 0; i < n; i++) _cellCount[CellOf(_pos[i], gw, gh)]++;
            int acc = 0;
            for (int c = 0; c < _cellCount.Length; c++) { _cellStart[c] = acc; acc += _cellCount[c]; _cellCount[c] = 0; }
            for (int i = 0; i < n; i++) { int c = CellOf(_pos[i], gw, gh); _sorted[_cellStart[c] + _cellCount[c]++] = i; }

            float dt = time.Delta;
            var newVel = velPool; // written per entity below; each task writes only its own entity
            var attractor = Attractor; float strength = AttractStrength;
            var ids = _ids; var pos = _pos; var vel = _vel; var sorted = _sorted; var start = _cellStart; var count = _cellCount;
            Parallel.For(0, (n + 511) / 512, batch =>
            {
                int end = Math.Min(n, (batch + 1) * 512);
                for (int i = batch * 512; i < end; i++)
                {
                    Vector2 p = pos[i], sep = default, align = default, coh = default;
                    int neighbours = 0;
                    int cx = Math.Clamp((int)(p.X / Cell), 0, gw - 1), cy = Math.Clamp((int)(p.Y / Cell), 0, gh - 1);
                    for (int y = Math.Max(0, cy - 1); y <= Math.Min(gh - 1, cy + 1); y++)
                    for (int x = Math.Max(0, cx - 1); x <= Math.Min(gw - 1, cx + 1); x++)
                    {
                        int c = y * gw + x;
                        for (int k = start[c]; k < start[c] + count[c]; k++)
                        {
                            int j = sorted[k];
                            if (j == i) continue;
                            Vector2 d = p - pos[j];
                            float d2 = d.LengthSquared();
                            if (d2 > Cell * Cell || d2 < 1e-4f) continue;
                            if (d2 < 100f) sep += d / d2;
                            align += vel[j];
                            coh += pos[j];
                            if (++neighbours > 24) goto done;
                        }
                    }
                done:
                    Vector2 v = vel[i];
                    if (neighbours > 0)
                    {
                        v += sep * 220f * dt;
                        v += (align / neighbours - v) * 3.0f * dt;
                        v += (coh / neighbours - p) * 1.6f * dt;
                    }
                    if (strength != 0)
                    {
                        Vector2 toward = attractor - p;
                        float dist = toward.Length();
                        if (dist > 1) v += toward / dist * strength * dt;
                    }
                    float speed = v.Length();
                    if (speed > 0) v *= Math.Clamp(speed, 50, 140) / speed;
                    newVel.Get(ids[i]).Value = v;
                }
            });
        }

        private int CellOf(Vector2 p, int gw, int gh) =>
            Math.Clamp((int)(p.Y / Cell), 0, gh - 1) * gw + Math.Clamp((int)(p.X / Cell), 0, gw - 1);
    }

    private sealed class MoveSystem : SystemBase
    {
        private readonly float _w, _h;
        public MoveSystem(float w, float h) { _w = w; _h = h; Reads<Velocity>(); Writes<Position>(); }

        public override void Update(World world, in GameTime time)
        {
            float dt = time.Delta, w = _w, h = _h;
            world.ParallelForEach((Entity _, ref Position p, ref Velocity v) =>
            {
                p.Value += v.Value * dt;
                if (p.Value.X < 0) p.Value.X += w; else if (p.Value.X >= w) p.Value.X -= w;
                if (p.Value.Y < 0) p.Value.Y += h; else if (p.Value.Y >= h) p.Value.Y -= h;
            });
        }
    }

    protected override void Update(in GameTime time)
    {
        _flock.Attractor = Input.MousePosition;
        _flock.AttractStrength = Input.IsDown(MouseButton.Left) ? 260 : Input.IsDown(MouseButton.Right) ? -400 : 0;
        if (Input.IsPressed(Keys.Space))
        {
            var rng = new FastRandom((ulong)time.Frame);
            for (int i = 0; i < 1000; i++)
                _world.CreateEntity(new Position { Value = Input.MousePosition + rng.NextInCircle(20) }, new Velocity { Value = rng.NextUnitVector() * 80 },
                    new Boid { Color = Color.FromHsv(rng.NextFloat(0, 60), 0.8f, 1f) });
        }
        _systems.Update(_world, time);
        HudLines.Clear();
        HudLines.Add($"Entities: {_world.EntityCount:N0}  stages: {_systems.Stages.Count}  flock {_flock.LastMilliseconds:0.0} ms");
        HudLines.Add("Hold left: attract  right: scatter  Space: spawn 1000");
    }

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(new Color(8, 10, 22));
        Batch.Begin(Framebuffer, blend: BlendMode.Additive);
        var region = new TextureRegion(_dot);
        var origin = region.Center;
        var velPool = _world.Pool<Velocity>();
        _world.ForEach((Entity e, ref Position p, ref Boid b) =>
        {
            Batch.Draw(region, p.Value, b.Color, 0, origin, 1f);
            Vector2 v = velPool.Get(e.Id).Value;
            Batch.DrawLine(p.Value, p.Value - v * 0.05f, b.Color.WithAlpha((byte)90));
        });
        Batch.End();
        DrawHud();
    }
}

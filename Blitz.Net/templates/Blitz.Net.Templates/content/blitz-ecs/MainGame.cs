using System.Numerics;
using Blitz.Net;
using Blitz.Net.Ecs;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;

namespace BlitzGame;

// Components are plain structs: no behaviour, stored densely per type.
public struct Position { public Vector2 Value; }
public struct Velocity { public Vector2 Value; }
public struct Tint { public Color Value; }

/// <summary>
/// ECS starter: 20,000 particles orbit the mouse. Each system declares what it reads and writes,
/// so the scheduler can run non-conflicting systems in parallel and you never touch threads yourself.
/// </summary>
public sealed class MainGame : Game
{
    private readonly World _world = new();
    private readonly SystemScheduler _systems = new();
    private GravitySystem _gravity = null!;
    private Texture2D _dot = null!;
    private bool _mouseSeen;

    public MainGame() : base(new GameSettings { Title = "BlitzGame", Width = 640, Height = 360, ClearColor = new Color(8, 8, 20) }) { }

    protected override void Initialize()
    {
        _dot = TextureFactory.Circle(3, Color.White);
        var rng = new FastRandom(1);
        var center = new Vector2(Width / 2f, Height / 2f);
        for (int i = 0; i < 20_000; i++)
        {
            // Start on a near-circular orbit: with a constant pull F, orbital speed is sqrt(F * r).
            Vector2 offset = rng.NextUnitVector() * rng.NextFloat(30, 170);
            float speed = MathF.Sqrt(300 * offset.Length()) * rng.NextFloat(0.85f, 1.1f);
            _world.CreateEntity(
                new Position { Value = center + offset },
                new Velocity { Value = new Vector2(-offset.Y, offset.X) / offset.Length() * speed },
                new Tint { Value = Color.FromHsv(200 + rng.NextFloat(0, 120), 0.7f, 0.55f) });
        }

        _gravity = _systems.Add(new GravitySystem());
        _systems.Add(new MoveSystem(Width, Height));
    }

    protected override void Update(in GameTime time)
    {
        if (Input.MousePosition != Vector2.Zero) _mouseSeen = true;
        _gravity.Target = _mouseSeen ? Input.MousePosition : new Vector2(Width / 2f, Height / 2f);
        _gravity.Strength = Input.IsDown(MouseButton.Left) ? -900 : 300; // hold left to push away
        _systems.Update(_world, time);
    }

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(Settings.ClearColor);
        Batch.Begin(Framebuffer, blend: BlendMode.Additive);
        var dot = new TextureRegion(_dot);
        _world.ForEach((Entity _, ref Position p, ref Tint t) => Batch.Draw(dot, p.Value, t.Value));
        Batch.End();

        Batch.Begin(Framebuffer);
        Batch.DrawString($"{_world.EntityCount:N0} entities | gravity {_gravity.LastMilliseconds:0.00} ms | hold left mouse to push",
            new Vector2(10, 10), Color.Blitz);
        Batch.End();
    }
}

/// <summary>Pulls every entity toward a point. Reads positions, writes velocities.</summary>
public sealed class GravitySystem : SystemBase
{
    public Vector2 Target;
    public float Strength = 300;

    public GravitySystem() { Reads<Position>(); Writes<Velocity>(); }

    public override void Update(World world, in GameTime time)
    {
        Vector2 target = Target;
        float strength = Strength, dt = time.Delta;
        world.ParallelForEach((Entity _, ref Position p, ref Velocity v) =>
        {
            Vector2 d = target - p.Value;
            float dist = MathF.Max(d.Length(), 12f);
            v.Value += d / dist * (strength * dt);
            v.Value *= 1f - 0.05f * dt; // a touch of drag slowly tightens the orbits
        });
    }
}

/// <summary>Integrates velocity and bounces off the screen edges. Writes positions and (on bounce) velocities.</summary>
public sealed class MoveSystem : SystemBase
{
    private readonly float _w, _h;

    public MoveSystem(float width, float height) { _w = width; _h = height; Writes<Position>(); Writes<Velocity>(); }

    public override void Update(World world, in GameTime time)
    {
        float dt = time.Delta, w = _w, h = _h;
        world.ParallelForEach((Entity _, ref Position p, ref Velocity v) =>
        {
            p.Value += v.Value * dt;
            if (p.Value.X < 0 || p.Value.X > w) v.Value.X = -v.Value.X;
            if (p.Value.Y < 0 || p.Value.Y > h) v.Value.Y = -v.Value.Y;
            p.Value = Vector2.Clamp(p.Value, Vector2.Zero, new Vector2(w, h));
        });
    }
}

using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Native;
using Blitz.Net.Particles;
using Blitz.Net.Physics;
using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// The raw <see cref="IPhysicsWorld"/> API with no scene nodes: a box pyramid, a pendulum (distance joint) and
/// a chain (revolute joints) in an arena. Click to spawn bodies, right-click for an explosion impulse.
/// Press N to move the running simulation between the managed solver and the Rust Rapier backend: every body
/// and joint is copied into the new world with its position and velocity, so the scene keeps moving.
/// In the browser only the managed backend exists, and no native code is touched.
/// </summary>
public sealed class PhysicsPlaygroundDemo : DemoGame
{
    private enum Look : byte { Static, Crate, Box, Ball, Link, Weight, Anchor }

    /// <summary>What we need to draw a body and to rebuild it in another backend.</summary>
    private struct BodyRec
    {
        public BodyHandle Handle;
        public BodyType Type;
        public PhysicsShape Shape;
        public float Density, Friction, Restitution;
        public Look Look;
        public byte Palette;
    }

    /// <summary>Joint anchors are stored body-local so the joint can be recreated wherever the bodies are now.</summary>
    private struct JointRec
    {
        public int A, B;
        public Vector2 LocalA, LocalB;
        public float Length;
        public bool Revolute;
    }

    private const float FloorTop = 340, Blast = 115;
    private const int MaxSpawned = 450;

    private IPhysicsWorld _world = null!;
    private bool _rapier;
    private readonly List<BodyRec> _bodies = [];
    private readonly List<JointRec> _joints = [];
    private int _firstSpawned;
    private readonly BodyHandle[] _overlap = new BodyHandle[512];
    private FastRandom _rng = new(7);

    private bool _spawnBalls, _debugDraw;
    private float _spawnCooldown, _hudTimer, _statusTime;
    private double _stepMs;
    private string _status = "";
    private Vector2 _blastPos;
    private float _blastAge = -1;
    private ParticleSystem2D _sparks = null!;

    private readonly Texture2D _crate = SampleArt.Crate(24);
    private readonly Texture2D[] _boxTex = new Texture2D[5], _ballTex = new Texture2D[5];
    private readonly Texture2D _weightTex = SampleArt.Ball(32, Color.Blitz);
    private readonly Texture2D _linkTex = TextureFactory.RoundedRect(16, 8, 3, new Color(170, 178, 200), SampleArt.Outline, 1);
    private readonly Texture2D _background;
    private static readonly Color[] Palette = [new(255, 107, 107), new(78, 205, 196), new(255, 209, 64), new(155, 89, 240), new(84, 160, 255)];

    /// <summary>Average time of one <see cref="IPhysicsWorld.Step"/> in milliseconds (exponential moving average).</summary>
    public double StepMs => _stepMs;
    public string BackendName => _world.BackendName;
    public int BodyCount => _world.BodyCount;

    public PhysicsPlaygroundDemo() : base("Physics Playground")
    {
        for (int i = 0; i < Palette.Length; i++)
        {
            _boxTex[i] = TextureFactory.RoundedRect(24, 24, 4, Palette[i], SampleArt.Outline, 2);
            _ballTex[i] = SampleArt.Ball(32, Palette[i]);
        }
        _background = TextureFactory.VerticalGradient(640, 360, new Color(28, 32, 52), new Color(14, 16, 28));
    }

    protected override void Initialize()
    {
        _sparks = new ParticleSystem2D(new ParticleEmitterSettings
        {
            Rate = 0, Spread = MathF.PI, Speed = new(80, 320), Lifetime = new(0.25f, 0.7f), StartSize = new(3, 6), EndSize = new(0, 1),
            StartColor = new Color(255, 240, 160), StartColorAlt = Color.Orange, EndColor = new Color(255, 60, 0, 0),
            Forces = new ParticleForces { GravityY = 500, Drag = 2f },
        }, 1024) { Emitting = false };
        Reset();
    }

    // =================================================================================================
    // Scene setup
    // =================================================================================================

    private void Reset()
    {
        _world?.Dispose();
        _world = _rapier ? NativeBridge.CreateRapier() : new ManagedPhysicsWorld();
        _bodies.Clear();
        _joints.Clear();

        // Arena: floor, walls and a tilted ramp.
        AddStatic(PhysicsShape.Box(320, 10), new Vector2(320, FloorTop + 10));
        AddStatic(PhysicsShape.Box(6, 300), new Vector2(0, 60));
        AddStatic(PhysicsShape.Box(6, 300), new Vector2(640, 60));
        AddStatic(PhysicsShape.Box(64, 5), new Vector2(225, 282), 0.32f);

        // Pyramid of crates.
        const float half = 9;
        const int rows = 9;
        for (int row = 0; row < rows; row++)
        {
            int count = rows - row;
            float y = FloorTop - half - row * half * 2;
            float x0 = 506 - (count - 1) * half;
            for (int i = 0; i < count; i++)
                AddBody(BodyDef.Dynamic(PhysicsShape.Box(half, half), new Vector2(x0 + i * half * 2, y)), Look.Crate, friction: 0.6f);
        }

        // Pendulum: a heavy ball on a rigid distance joint, released from about 55 degrees.
        var pivot = new Vector2(150, 100);
        int anchor = AddStatic(PhysicsShape.Circle(4), pivot, look: Look.Anchor);
        var start = pivot + MathB.FromAngle(MathF.PI / 2 + 0.95f, 110);
        int weight = AddBody(BodyDef.Dynamic(PhysicsShape.Circle(14), start), Look.Weight, density: 3f, restitution: 0.2f);
        AddDistanceJoint(anchor, weight, pivot, start);

        // Chain: links pinned end to end with revolute joints, starting horizontal so it swings down.
        var chainPivot = new Vector2(300, 92);
        int prev = AddStatic(PhysicsShape.Circle(4), chainPivot, look: Look.Anchor);
        const float link = 14;
        for (int i = 0; i < 10; i++)
        {
            var c = chainPivot + new Vector2(link * (i + 0.5f), 0);
            int cur = AddBody(BodyDef.Dynamic(PhysicsShape.Box(link / 2 + 1, 2.5f), c), Look.Link, density: 1.5f);
            AddRevoluteJoint(prev, cur, chainPivot + new Vector2(link * i, 0));
            prev = cur;
        }
        var end = chainPivot + new Vector2(link * 10 + 9, 0);
        int bob = AddBody(BodyDef.Dynamic(PhysicsShape.Circle(9), end), Look.Ball, density: 2f, palette: 3);
        AddRevoluteJoint(prev, bob, chainPivot + new Vector2(link * 10, 0));

        _firstSpawned = _bodies.Count;
        _stepMs = 0;
        _hudTimer = 0;
    }

    private int AddStatic(in PhysicsShape shape, Vector2 position, float rotation = 0, Look look = Look.Static) =>
        AddBody(BodyDef.Static(shape, position, rotation), look, friction: 0.6f);

    private int AddBody(BodyDef def, Look look, float density = 1f, float friction = 0.4f, float restitution = 0f, byte palette = 0)
    {
        def.Density = density; def.Friction = friction; def.Restitution = restitution;
        _bodies.Add(new BodyRec
        {
            Handle = _world.CreateBody(def), Type = def.Type, Shape = def.Shape,
            Density = density, Friction = friction, Restitution = restitution, Look = look, Palette = palette,
        });
        return _bodies.Count - 1;
    }

    private void AddRevoluteJoint(int a, int b, Vector2 worldAnchor)
    {
        _joints.Add(new JointRec { A = a, B = b, LocalA = ToLocal(a, worldAnchor), LocalB = ToLocal(b, worldAnchor), Revolute = true });
        _world.CreateRevoluteJoint(_bodies[a].Handle, _bodies[b].Handle, worldAnchor);
    }

    private void AddDistanceJoint(int a, int b, Vector2 anchorA, Vector2 anchorB)
    {
        float length = Vector2.Distance(anchorA, anchorB);
        _joints.Add(new JointRec { A = a, B = b, LocalA = ToLocal(a, anchorA), LocalB = ToLocal(b, anchorB), Length = length });
        _world.CreateDistanceJoint(_bodies[a].Handle, _bodies[b].Handle, anchorA, anchorB, length);
    }

    private Vector2 ToLocal(int body, Vector2 world)
    {
        var h = _bodies[body].Handle;
        return MathB.Rotate(world - _world.GetPosition(h), -_world.GetRotation(h));
    }

    private Vector2 ToWorld(int body, Vector2 local)
    {
        var h = _bodies[body].Handle;
        return _world.GetPosition(h) + MathB.Rotate(local, _world.GetRotation(h));
    }

    // =================================================================================================
    // Backend switching
    // =================================================================================================

    private void ToggleBackend()
    {
        // Never touch the native assembly in WebAssembly: there is no native library to load there.
        if (OperatingSystem.IsBrowser()) { ShowStatus("Rust backend unavailable in the browser (managed)"); return; }
        if (!_rapier && !NativeBridge.IsAvailable()) { ShowStatus("Rust backend unavailable (managed)"); return; }
        _rapier = !_rapier;
        Migrate(_rapier ? NativeBridge.CreateRapier() : new ManagedPhysicsWorld());
        ShowStatus(_rapier ? "Switched to Rust (Rapier)" : "Switched to managed solver");
    }

    /// <summary>Copies every body (transform, velocity, material) and joint into <paramref name="target"/>.</summary>
    private void Migrate(IPhysicsWorld target)
    {
        var source = _world;
        target.Gravity = source.Gravity;
        for (int i = 0; i < _bodies.Count; i++)
        {
            var r = _bodies[i];
            var def = new BodyDef
            {
                Type = r.Type, Shape = r.Shape,
                Position = source.GetPosition(r.Handle), Rotation = source.GetRotation(r.Handle),
                LinearVelocity = source.GetLinearVelocity(r.Handle), AngularVelocity = source.GetAngularVelocity(r.Handle),
                Density = r.Density, Friction = r.Friction, Restitution = r.Restitution,
            };
            r.Handle = target.CreateBody(def);
            _bodies[i] = r;
        }
        _world = target;
        foreach (var j in _joints)
        {
            var a = _bodies[j.A].Handle; var b = _bodies[j.B].Handle;
            if (j.Revolute) target.CreateRevoluteJoint(a, b, ToWorld(j.A, j.LocalA));
            else target.CreateDistanceJoint(a, b, ToWorld(j.A, j.LocalA), ToWorld(j.B, j.LocalB), j.Length);
        }
        source.Dispose();
        _stepMs = 0;
    }

    private void ShowStatus(string text) { _status = text; _statusTime = 3f; _hudTimer = 0; }

    // =================================================================================================
    // Update
    // =================================================================================================

    protected override void FixedUpdate(in GameTime time)
    {
        long t0 = Stopwatch.GetTimestamp();
        _world.Step(time.Delta);
        double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        _stepMs = _stepMs == 0 ? ms : _stepMs * 0.9 + ms * 0.1;
    }

    protected override void Update(in GameTime time)
    {
        float dt = time.Delta;
        var mouse = Camera.ScreenToWorld(Input.MousePosition);

        if (Input.IsPressed(Keys.D1)) _spawnBalls = false;
        if (Input.IsPressed(Keys.D2)) _spawnBalls = true;
        if (Input.IsPressed(Keys.D)) _debugDraw = !_debugDraw;
        if (Input.IsPressed(Keys.R)) { Reset(); ShowStatus("Reset"); }
        if (Input.IsPressed(Keys.N)) ToggleBackend();

        // Click spawns one body; holding keeps spraying.
        _spawnCooldown -= dt;
        if (Input.IsPressed(MouseButton.Left) || (Input.IsDown(MouseButton.Left) && _spawnCooldown <= 0))
        {
            Spawn(mouse);
            _spawnCooldown = 0.07f;
        }
        if (Input.IsPressed(MouseButton.Right)) Explode(mouse);

        _sparks.Simulate(dt);
        if (_blastAge >= 0) { _blastAge += dt; if (_blastAge > 0.45f) _blastAge = -1; }
        if (_statusTime > 0) _statusTime -= dt;

        // The HUD text allocates, so refresh it a few times per second rather than every frame.
        _hudTimer -= dt;
        if (_hudTimer <= 0)
        {
            _hudTimer = 0.25f;
            HudLines.Clear();
            HudLines.Add($"Backend: {_world.BackendName}  Bodies: {_world.BodyCount}  Step: {_stepMs:0.00} ms");
            HudLines.Add(_statusTime > 0 ? _status : _spawnBalls ? "Spawning: balls (1: boxes)" : "Spawning: boxes (2: balls)");
        }
    }

    private void Spawn(Vector2 at)
    {
        if (at.Y > FloorTop - 4 || at.X < 10 || at.X > 630) return;
        // Cap the count: recycle the oldest spawned body.
        if (_bodies.Count - _firstSpawned >= MaxSpawned)
        {
            _world.DestroyBody(_bodies[_firstSpawned].Handle);
            _bodies.RemoveAt(_firstSpawned);
        }
        byte palette = (byte)_rng.Next(Palette.Length);
        float rotation = _rng.NextFloat(0, MathF.PI);
        var shape = _spawnBalls ? PhysicsShape.Circle(_rng.NextFloat(6, 12)) : PhysicsShape.Box(_rng.NextFloat(6, 12), _rng.NextFloat(6, 12));
        var def = BodyDef.Dynamic(shape, at, rotation);
        def.LinearVelocity = new Vector2(_rng.NextFloat(-40, 40), 0);
        AddBody(def, _spawnBalls ? Look.Ball : Look.Box, restitution: _spawnBalls ? 0.35f : 0.05f, palette: palette);
    }

    private void Explode(Vector2 center)
    {
        int n = _world.OverlapCircle(center, Blast, _overlap);
        for (int i = 0; i < n; i++)
        {
            var h = _overlap[i];
            if (_world.GetBodyType(h) != BodyType.Dynamic) continue;
            var d = _world.GetPosition(h) - center;
            float dist = MathF.Max(d.Length(), 4);
            float falloff = 1 - MathF.Min(dist / Blast, 1);
            var dir = d / dist + new Vector2(0, -0.35f);
            _world.ApplyImpulse(h, dir * (620 * falloff * _world.GetMass(h)));
            _world.ApplyAngularImpulse(h, _rng.NextFloat(-1, 1) * 40 * falloff * _world.GetMass(h));
        }
        _sparks.Burst(40, center);
        _blastPos = center;
        _blastAge = 0;
        Camera.Shake(5, 0.25f);
    }

    // =================================================================================================
    // Drawing
    // =================================================================================================

    protected override void Draw(in GameTime time)
    {
        var b = Batch;
        b.Begin(Framebuffer);
        b.Draw(_background, Vector2.Zero, Color.White);
        var grid = new Color(255, 255, 255, 10);
        for (int x = 0; x < Width; x += 32) b.FillRect(new Rect(x, 0, 1, Height), grid);
        for (int y = 0; y < Height; y += 32) b.FillRect(new Rect(0, y, Width, 1), grid);
        b.End();

        b.Begin(Framebuffer, Camera.GetViewMatrix());
        DrawJoints(b);
        foreach (var r in _bodies) DrawBody(b, r);
        if (_debugDraw) PhysicsDebugDraw.Draw(b, _world);
        if (_blastAge >= 0)
        {
            float k = _blastAge / 0.45f;
            b.DrawCircle(_blastPos, Blast * (0.2f + 0.8f * k), Color.Blitz.WithAlpha(1 - k), 3);
            b.FillCircle(_blastPos, 18 * (1 - k), new Color(255, 240, 200).WithAlpha(1 - k));
        }
        _sparks.Render(b, Matrix3x2.Identity);
        b.End();

        DrawFooter();
        DrawHud();
    }

    private void DrawJoints(SpriteBatch b)
    {
        foreach (var j in _joints)
        {
            if (j.Revolute) continue;
            b.DrawLine(ToWorld(j.A, j.LocalA), ToWorld(j.B, j.LocalB), new Color(200, 205, 225), 2);
        }
    }

    private void DrawBody(SpriteBatch b, in BodyRec r)
    {
        var p = _world.GetPosition(r.Handle);
        float rot = _world.GetRotation(r.Handle);
        switch (r.Look)
        {
            case Look.Static:
            {
                var he = r.Shape.HalfExtents;
                Span<Vector2> c = [new(-he.X, -he.Y), new(he.X, -he.Y), new(he.X, he.Y), new(-he.X, he.Y)];
                for (int i = 0; i < 4; i++) c[i] = p + MathB.Rotate(c[i], rot);
                b.FillQuad(c[0], c[1], c[2], c[3], new Color(52, 58, 84));
                b.DrawLine(c[0], c[1], new Color(120, 200, 140), 2);
                break;
            }
            case Look.Anchor:
                b.FillCircle(p, 5, SampleArt.Outline);
                b.FillCircle(p, 3.5f, new Color(200, 205, 225));
                break;
            case Look.Crate:
                DrawTex(b, _crate, p, rot, r.Shape.HalfExtents * 2);
                break;
            case Look.Box:
                DrawTex(b, _boxTex[r.Palette], p, rot, r.Shape.HalfExtents * 2);
                break;
            case Look.Link:
                DrawTex(b, _linkTex, p, rot, r.Shape.HalfExtents * 2);
                break;
            case Look.Ball:
                DrawTex(b, _ballTex[r.Palette], p, rot, new Vector2(r.Shape.Radius * 2));
                break;
            case Look.Weight:
                DrawTex(b, _weightTex, p, rot, new Vector2(r.Shape.Radius * 2));
                break;
        }
    }

    private static void DrawTex(SpriteBatch b, Texture2D tex, Vector2 position, float rotation, Vector2 size) =>
        b.Draw(new TextureRegion(tex), position, Color.White, rotation, new Vector2(tex.Width, tex.Height) * 0.5f,
            new Vector2(size.X / tex.Width, size.Y / tex.Height));

    private void DrawFooter()
    {
        const string help = "Click: spawn  1/2: shape  RMB: blast  D: debug  N: backend  R: reset";
        var font = BitmapFont.Default;
        float w = font.MeasureString(help).X;
        Batch.Begin(Framebuffer);
        Batch.DrawString(font, help, new Vector2(MathF.Round((Width - w) / 2), FloorTop + 2), new Color(170, 178, 200));
        Batch.End();
    }

    public override void Dispose()
    {
        _world?.Dispose();
        base.Dispose();
    }

    /// <summary>
    /// Every reference to the native assembly lives here, behind non-inlined methods, so the managed code paths
    /// (and the browser build) never load or JIT anything from Blitz.Net.Native.
    /// </summary>
    private static class NativeBridge
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool IsAvailable() => BlitzNative.IsAvailable;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static IPhysicsWorld CreateRapier() => new RapierPhysicsWorld();
    }
}

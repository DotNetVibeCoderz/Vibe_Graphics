using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Audio;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Particles;
using Blitz.Net.Physics;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// A short side-scrolling level. The ground is a <see cref="TileMap"/> auto-tiled with an
/// <see cref="AutoTiler"/>; its solid tiles are merged into rectangles and handed to the physics world as
/// static boxes. The hero is a <see cref="CharacterBody2D"/> (MoveAndSlide) with coyote time, jump buffering
/// and variable jump height, animated by an <see cref="AnimationStateMachine"/>. Coins are
/// <see cref="Area2D"/> sensors, crates are <see cref="RigidBody2D"/>s you can push, and slimes patrol with
/// a ledge raycast. Uses the managed physics backend, so it runs unchanged in the browser.
/// </summary>
public sealed class PlatformerDemo : DemoGame, IAudioDemo
{
    // ---- level layout (in 16 px tiles) ----------------------------------------------------------
    private const int T = SampleArt.Tile, Cols = 168, Rows = 24, WaterTop = 20;

    // ---- collision layers -------------------------------------------------------------------------
    private const uint LayerWorld = 1, LayerPlayer = 2, LayerCrate = 4, LayerEnemy = 8, LayerPickup = 16;

    // ---- feel ---------------------------------------------------------------------------------------
    private const float RunSpeed = 150, GroundAccel = 1400, GroundDecel = 1800, AirAccel = 900;
    private const float Gravity = 1150, MaxFall = 520, JumpVelocity = -410, JumpCut = -160, StompBounce = -320;
    private const float CoyoteTime = 0.10f, JumpBufferTime = 0.12f, PushSpeed = 70;

    private static readonly int[] Checkpoints = [3, 44, 86, 116, 142];

    private ManagedPhysicsWorld _world = null!;
    private PhysicsWorldNode _physics = null!;
    private TileMap _map = null!;
    private CharacterBody2D _hero = null!;
    private AnimatedSprite2D _heroSprite = null!;
    private AnimationStateMachine _fsm = null!;
    private ParticleSystem2D _sparkles = null!, _dust = null!, _goo = null!, _splash = null!;
    private readonly List<Slime> _slimes = [];

    private float _coyote, _jumpBuffer, _invulnerable, _lookAhead, _fallSpeed, _wonTime;
    private bool _jumping, _wasOnFloor, _won;
    private int _facing = 1, _coins, _totalCoins, _hudCoins = -1;
    private Vector2 _squash = Vector2.One;
    private readonly float _flagX = 160 * T;

    private struct Popup { public Vector2 Position; public float Age; }
    private readonly Popup[] _popups = new Popup[16];

    private readonly AudioClip _jumpSfx, _coinSfx, _hitSfx, _stompSfx, _winSfx;

    public AudioMixer Mixer { get; } = new();

    public PlatformerDemo() : base("Platformer")
    {
        _jumpSfx = SfxSynth.Generate(SfxPreset.Jump, 3);
        _coinSfx = SfxSynth.Generate(SfxPreset.Coin, 5);
        _hitSfx = SfxSynth.Generate(SfxPreset.Hit, 7);
        _stompSfx = SfxSynth.Generate(SfxPreset.Blip, 11);
        _winSfx = SfxSynth.Generate(SfxPreset.Powerup, 2);
    }

    protected override void Initialize() => BuildLevel();

    // =================================================================================================
    // Level construction
    // =================================================================================================

    private void BuildLevel()
    {
        _world?.Dispose();
        _slimes.Clear();
        _coins = 0; _totalCoins = 0; _hudCoins = -1; _won = false; _invulnerable = 0;
        Array.Clear(_popups);

        Scene = new SceneTree();
        Scene.DrawWorld += DrawFlag;

        // The managed backend runs everywhere (WebAssembly included). Swap for RapierPhysicsWorld on desktop.
        _world = new ManagedPhysicsWorld();
        _physics = Scene.Root.AddChild(new PhysicsWorldNode(_world, "Physics") { Gravity = new Vector2(0, Gravity) });

        // --- tilemap: terrain grid -> auto-tiled ground -> merged static colliders -----------------
        _map = new TileMap(SampleArt.CreateTileSet(), 32);
        var ground = BuildTerrain(out var platforms);
        var tiler = AutoTiler.CreateSequential(AutoTileMode.Edges16, SampleArt.Tiles.GroundFirst);
        tiler.Apply(_map, new RectI(0, 0, Cols, Rows), (x, y) => y >= Rows || ground[Math.Clamp(x, 0, Cols - 1), Math.Clamp(y, 0, Rows - 1)]);
        foreach (var (x, y, w, id) in platforms) _map.FillRect(x, y, w, 1, id);
        Decorate(ground);
        Scene.Root.AddChild(new TileMapNode(_map, "Level") { ZIndex = 0 });

        _physics.AddStaticRects(_map.GetMergedRects(new RectI(0, 0, Cols, Rows)), friction: 0.6f, category: LayerWorld);
        // Invisible walls at both ends of the level.
        _physics.AddStaticRects([new Rect(-T, -200, T, Rows * T + 200), new Rect(Cols * T, -200, T, Rows * T + 200)], category: LayerWorld);

        // --- effects --------------------------------------------------------------------------------
        _sparkles = AddBurstEmitter(new ParticleEmitterSettings
        {
            Rate = 0, Spread = MathF.PI, Speed = new(40, 150), Lifetime = new(0.3f, 0.6f), StartSize = new(3, 5), EndSize = new(0, 1),
            StartColor = new Color(255, 240, 150), StartColorAlt = Color.Blitz, EndColor = new Color(255, 160, 0, 0),
            Forces = new ParticleForces { GravityY = 320, Drag = 2f },
        });
        _dust = AddBurstEmitter(new ParticleEmitterSettings
        {
            Rate = 0, Direction = -MathF.PI / 2, Spread = MathF.PI / 2.2f, Speed = new(20, 70), Lifetime = new(0.25f, 0.5f),
            StartSize = new(4, 6), EndSize = new(8, 11), StartColor = new Color(240, 230, 210, 190), EndColor = new Color(220, 210, 190, 0),
            Blend = BlendMode.Alpha, Forces = new ParticleForces { GravityY = -40, Drag = 3f },
        });
        _goo = AddBurstEmitter(new ParticleEmitterSettings
        {
            Rate = 0, Direction = -MathF.PI / 2, Spread = MathF.PI / 1.6f, Speed = new(60, 170), Lifetime = new(0.35f, 0.7f),
            StartSize = new(4, 6), EndSize = new(1, 2), StartColor = new Color(130, 230, 100), StartColorAlt = new Color(80, 190, 70),
            EndColor = new Color(60, 150, 50, 0), Blend = BlendMode.Alpha, Forces = new ParticleForces { GravityY = 600, Drag = 1f },
        });
        _splash = AddBurstEmitter(new ParticleEmitterSettings
        {
            Rate = 0, Direction = -MathF.PI / 2, Spread = 0.6f, Speed = new(80, 220), Lifetime = new(0.4f, 0.8f),
            StartSize = new(3, 5), EndSize = new(1, 2), StartColor = new Color(170, 220, 255), StartColorAlt = Color.White,
            EndColor = new Color(80, 150, 255, 0), Blend = BlendMode.Alpha, Forces = new ParticleForces { GravityY = 700 },
        });

        // --- hero -----------------------------------------------------------------------------------
        _hero = _physics.AddChild(new CharacterBody2D("Hero")
        {
            Shape = PhysicsShape.Box(6, 12),
            CollisionLayer = LayerPlayer,
            CollisionMask = LayerWorld | LayerCrate | LayerPickup,
            Position = SpawnPoint(Checkpoints[0]),
            ZIndex = 6,
        });
        _heroSprite = _hero.AddChild(new AnimatedSprite2D("Sprite") { Position = new(0, -2) });
        var frames = SampleArt.Hero();
        _heroSprite.Animator
            .Add(new SpriteAnimation("idle", frames["idle"], fps: 3))
            .Add(new SpriteAnimation("run", frames["run"], fps: 14))
            .Add(new SpriteAnimation("jump", frames["jump"], 1, LoopMode.Once))
            .Add(new SpriteAnimation("fall", frames["fall"], 1, LoopMode.Once));
        _fsm = new AnimationStateMachine()
            .AddState("idle", "idle")
            .AddState(new AnimationState { Name = "run", Clip = "run", SpeedParameter = "animSpeed" })
            .AddState("jump", "jump")
            .AddState("fall", "fall");
        _fsm.AddTransition(null, "jump").When("vy", CompareOp.Less, -1).When("grounded", CompareOp.IsFalse);
        _fsm.AddTransition(null, "fall").When("vy", CompareOp.Greater, 40).When("grounded", CompareOp.IsFalse);
        _fsm.AddTransition("jump", "fall").When("vy", CompareOp.Greater, 0);
        _fsm.AddTransition("fall", "idle").When("grounded", CompareOp.IsTrue);
        _fsm.AddTransition("jump", "idle").When("grounded", CompareOp.IsTrue);
        _fsm.AddTransition("idle", "run").When("speed", CompareOp.Greater, 8);
        _fsm.AddTransition("run", "idle").When("speed", CompareOp.Less, 8);
        _heroSprite.StateMachine = _fsm;

        // --- crates to push (rigid bodies) ----------------------------------------------------------
        var crateTex = SampleArt.Crate(20);
        foreach (var (cx, stack) in new[] { (60, 1), (65, 2), (100, 1), (146, 3) })
            for (int s = 0; s < stack; s++)
            {
                var crate = _physics.AddChild(new RigidBody2D("Crate")
                {
                    Shape = PhysicsShape.Box(10, 10), Position = new(cx * T + 8, 19 * T - 10 - s * 20.5f),
                    CollisionLayer = LayerCrate, CollisionMask = LayerWorld | LayerPlayer | LayerCrate | LayerEnemy,
                    Friction = 0.5f, Density = 2f, ZIndex = 3,
                });
                crate.AddChild(new Sprite2D(crateTex));
            }

        // --- slimes -----------------------------------------------------------------------------------
        _slimes.Add(_physics.AddChild(new Slime(new Color(110, 210, 90)) { Position = new(96 * T, 19 * T - 7), Dir = -1 }));
        _slimes.Add(_physics.AddChild(new Slime(new Color(240, 120, 170)) { Position = new(126 * T, 15 * T - 7), Dir = 1 }));
        _slimes.Add(_physics.AddChild(new Slime(new Color(110, 180, 240)) { Position = new(50 * T, 18 * T - 7), Dir = 1 }));

        // --- coins (Area2D sensors) -------------------------------------------------------------------
        (int X, int Y)[] coinCells =
        [
            (8, 17), (10, 16), (12, 17), (25, 15), (27, 14), (32, 13), (34, 13), (38, 12), (39, 11), (40, 12),
            (73, 14), (75, 14), (80, 14), (91, 13), (93, 13), (98, 10), (99, 10), (118, 13), (121, 9), (123, 9),
            (128, 13), (137, 12), (150, 17), (152, 16), (154, 17),
        ];
        var coinFrames = SampleArt.Coin();
        foreach (var (x, y) in coinCells)
        {
            var coin = _physics.AddChild(new Area2D("Coin")
            {
                Position = new(x * T + 8, y * T + 8), Shape = PhysicsShape.Circle(7),
                CollisionLayer = LayerPickup, CollisionMask = LayerPlayer, ZIndex = 2,
            });
            var sprite = coin.AddChild(new AnimatedSprite2D("Sprite"));
            sprite.Animator.Add(new SpriteAnimation("spin", coinFrames, 12));
            sprite.Play("spin");
            sprite.Animator.Update(x * 0.13f); // desynchronise the spin so the coins don't flip in unison
            coin.BodyEntered += (node, _) => { if (node == _hero) Collect(coin); };
            _totalCoins++;
        }

        // --- camera -------------------------------------------------------------------------------------
        Camera.Limits = new Rect(0, 0, Cols * T, Rows * T);
        Camera.Position = _hero.Position;
        Camera.ClampToLimits();
        _lookAhead = 0;
        _wasOnFloor = true;
    }

    private ParticleSystem2D AddBurstEmitter(ParticleEmitterSettings settings)
    {
        var p = Scene!.Root.AddChild(new ParticleSystem2D(settings, 512) { Emitting = false, ZIndex = 10 });
        return p;
    }

    /// <summary>Builds the terrain grid (true = ground) and the floating platforms of the level.</summary>
    private static bool[,] BuildTerrain(out List<(int X, int Y, int W, ushort Id)> platforms)
    {
        var g = new bool[Cols, Rows];
        // (first column, last column, top row); -1 marks a water pit.
        (int A, int B, int Top)[] segments =
        [
            (0, 22, 19), (23, 28, 17), (29, 36, 15), (37, 41, -1), (42, 56, 18), (57, 70, 19), (71, 76, 16),
            (77, 83, -1), (84, 108, 19), (109, 110, 18), (111, 112, 17), (113, 114, 16), (115, 134, 15),
            (135, 139, -1), (140, Cols - 1, 19),
        ];
        foreach (var (a, b, top) in segments)
            for (int x = a; x <= b; x++)
                for (int y = top < 0 ? Rows - 1 : top; y < Rows; y++) g[x, y] = true;

        platforms =
        [
            (79, 16, 3, SampleArt.Tiles.Stone),
            (90, 15, 5, SampleArt.Tiles.Brick),
            (97, 12, 4, SampleArt.Tiles.Brick),
            (120, 11, 5, SampleArt.Tiles.Brick),
        ];
        return g;
    }

    /// <summary>Water in the pits, grass and flowers on top of the ground (decoration only, not solid).</summary>
    private void Decorate(bool[,] ground)
    {
        var rng = new FastRandom(42);
        for (int x = 0; x < Cols; x++)
        {
            int top = 0;
            while (top < Rows && !ground[x, top]) top++;
            if (top >= Rows - 1)
            {
                for (int y = WaterTop; y < Rows - 1; y++) _map.SetTile(x, y, SampleArt.Tiles.Water);
                continue;
            }
            float r = rng.NextFloat();
            if (r < 0.35f) _map.SetTile(x, top - 1, SampleArt.Tiles.Grass);
            else if (r < 0.45f) _map.SetTile(x, top - 1, SampleArt.Tiles.Flower);
        }
    }

    private Vector2 SpawnPoint(int column)
    {
        int top = 0;
        while (top < Rows && !_map.IsSolid(column, top)) top++;
        return new Vector2(column * T + 8, top * T - 12.2f);
    }

    // =================================================================================================
    // Gameplay
    // =================================================================================================

    protected override void Update(in GameTime time)
    {
        float dt = time.Delta;
        // Jump presses are read per frame and buffered, so a press is never lost between fixed steps.
        if (Input.IsActionPressed("jump") || Input.IsActionPressed("up")) _jumpBuffer = JumpBufferTime;
        if (Input.IsPressed(Keys.R)) { BuildLevel(); return; }

        var v = _hero.Velocity;
        _fsm.SetFloat("speed", MathF.Abs(v.X));
        _fsm.SetFloat("animSpeed", 0.45f + MathF.Abs(v.X) / RunSpeed * 0.75f);
        _fsm.SetFloat("vy", v.Y);
        _fsm.SetBool("grounded", _hero.IsOnFloor());

        // Squash and stretch, anchored at the feet (sprite centre sits 14 px above them).
        _squash = MathB.Damp(_squash, Vector2.One, 12, dt);
        _heroSprite.Scale = _squash;
        _heroSprite.Position = new Vector2(0, 12 - 14 * _squash.Y);
        _heroSprite.FlipH = _facing < 0;
        _heroSprite.Visible = _invulnerable <= 0 || (int)(_invulnerable * 20) % 2 == 0;

        // Camera: look ahead in the facing direction, with a dead zone so small moves don't scroll.
        _lookAhead = MathB.Damp(_lookAhead, _facing * 40, 2.5f, dt);
        var target = _hero.GlobalPosition + new Vector2(_lookAhead, -20);
        var delta = target - Camera.Position;
        var dz = new Vector2(20, 36);
        delta.X = MathF.Abs(delta.X) <= dz.X ? 0 : delta.X - MathF.CopySign(dz.X, delta.X);
        delta.Y = MathF.Abs(delta.Y) <= dz.Y ? 0 : delta.Y - MathF.CopySign(dz.Y, delta.Y);
        Camera.Position = MathB.Damp(Camera.Position, Camera.Position + delta, 7, dt);
        Camera.ClampToLimits();

        for (int i = 0; i < _popups.Length; i++)
            if (_popups[i].Age > 0) { _popups[i].Age += dt; if (_popups[i].Age > 0.8f) _popups[i].Age = 0; }
        if (_won) _wonTime += dt;

        if (_hudCoins != _coins)
        {
            _hudCoins = _coins;
            HudLines.Clear();
            HudLines.Add($"Coins {_coins}/{_totalCoins}   Physics: {_world.BackendName}");
            HudLines.Add("Arrows/WASD: run  Space/Up: jump  R: restart");
        }
    }

    protected override void FixedUpdate(in GameTime time)
    {
        float dt = time.Delta;
        bool onFloor = _hero.IsOnFloor();
        _coyote = onFloor ? CoyoteTime : _coyote - dt;
        _jumpBuffer -= dt;
        _invulnerable -= dt;
        if (onFloor) _jumping = false;

        float input = _won ? 0 : Input.Axis("left", "right");
        if (input != 0) _facing = input > 0 ? 1 : -1;

        var v = _hero.Velocity;
        float accel = onFloor ? (input != 0 ? GroundAccel : GroundDecel) : AirAccel;
        v.X = MathB.Approach(v.X, input * RunSpeed, accel * dt);
        v.Y = MathF.Min(v.Y + Gravity * dt, MaxFall);

        // Coyote time: a jump is still allowed shortly after running off a ledge.
        // Jump buffering: a press shortly before landing still jumps on touchdown.
        if (_jumpBuffer > 0 && _coyote > 0)
        {
            v.Y = JumpVelocity;
            _jumpBuffer = 0; _coyote = 0; _jumping = true;
            _squash = new Vector2(0.75f, 1.25f);
            _dust.Burst(6, _hero.GlobalPosition + new Vector2(0, 12));
            Mixer.Play(_jumpSfx, 0.35f);
        }
        // Variable jump height: releasing the button early cuts the rise.
        bool held = Input.IsActionDown("jump") || Input.IsActionDown("up");
        if (_jumping && !held && v.Y < JumpCut) v.Y = JumpCut;

        if (v.Y > 0) _fallSpeed = v.Y;
        _hero.Velocity = v;
        _hero.MoveAndSlide(dt);

        // Kinematic characters don't push rigid bodies by themselves: shove crates we walk into.
        bool pushing = false;
        for (int i = 0; i < _hero.GetSlideCollisionCount(); i++)
        {
            var hit = _hero.GetSlideCollision(i);
            if (_physics.GetObject(hit.Body) is RigidBody2D crate && MathF.Abs(hit.Normal.X) > 0.7f && input * hit.Normal.X < 0)
            {
                crate.LinearVelocity = new Vector2(input * PushSpeed * 1.05f, crate.LinearVelocity.Y);
                pushing = true;
            }
        }
        if (pushing) _hero.Velocity = new Vector2(input * PushSpeed, _hero.Velocity.Y);

        bool landed = !_wasOnFloor && _hero.IsOnFloor();
        if (landed && _fallSpeed > 220)
        {
            _squash = new Vector2(1.3f, 0.75f);
            _dust.Burst(8, _hero.GlobalPosition + new Vector2(0, 12));
        }
        if (_hero.IsOnFloor()) _fallSpeed = 0;
        _wasOnFloor = _hero.IsOnFloor();

        CheckSlimes(v);

        // Fell into water: splash and respawn at the last checkpoint behind the hero.
        if (_hero.GlobalPosition.Y > WaterTop * T + 6)
        {
            _splash.Burst(24, new Vector2(_hero.GlobalPosition.X, WaterTop * T + 2));
            Mixer.Play(_hitSfx, 0.4f);
            Respawn();
        }

        if (!_won && _hero.GlobalPosition.X >= _flagX)
        {
            _won = true; _wonTime = 0;
            _sparkles.Burst(60, new Vector2(_flagX, 15 * T));
            Mixer.Play(_winSfx, 0.5f);
        }
    }

    private void CheckSlimes(Vector2 velocityBeforeMove)
    {
        var hp = _hero.GlobalPosition;
        foreach (var slime in _slimes)
        {
            if (slime.Dead) continue;
            var sp = slime.GlobalPosition;
            if (MathF.Abs(hp.X - sp.X) > 6 + 9 || MathF.Abs(hp.Y - sp.Y) > 12 + 6) continue;
            if (velocityBeforeMove.Y > 0 && hp.Y + 12 < sp.Y + 2)
            {
                // Stomp from above.
                slime.Kill();
                _goo.Burst(18, sp);
                _hero.Velocity = new Vector2(_hero.Velocity.X, StompBounce);
                _jumping = false;
                _squash = new Vector2(0.8f, 1.2f);
                Mixer.Play(_stompSfx, 0.45f);
                Camera.Shake(2, 0.15f);
            }
            else if (_invulnerable <= 0)
            {
                // Touched from the side: knock back.
                float away = hp.X < sp.X ? -1 : 1;
                _hero.Velocity = new Vector2(away * 230, -240);
                _invulnerable = 1.2f;
                Mixer.Play(_hitSfx, 0.45f);
                Camera.Shake(4, 0.25f);
            }
        }
    }

    private void Respawn()
    {
        int col = Checkpoints[0];
        float heroCol = _hero.GlobalPosition.X / T;
        foreach (var c in Checkpoints) if (c <= heroCol) col = c;
        _hero.GlobalPosition = SpawnPoint(col);
        _hero.Velocity = Vector2.Zero;
        _invulnerable = 1f;
        _fallSpeed = 0;
    }

    private void Collect(Area2D coin)
    {
        if (coin.IsQueuedForDeletion) return;
        coin.QueueFree();
        _coins++;
        _sparkles.Burst(14, coin.GlobalPosition);
        Mixer.Play(_coinSfx, 0.4f);
        for (int i = 0; i < _popups.Length; i++)
            if (_popups[i].Age <= 0) { _popups[i] = new Popup { Position = coin.GlobalPosition, Age = 0.0001f }; break; }
    }

    // =================================================================================================
    // Drawing
    // =================================================================================================

    protected override void Draw(in GameTime time)
    {
        DrawBackground((float)time.Total);
        Scene!.Draw(this, time);
        DrawWorldOverlay();
        DrawHud();
        if (_won) DrawBanner();
    }

    /// <summary>Sky, drifting clouds and two hill layers, each scrolling at a fraction of the camera (parallax).</summary>
    private void DrawBackground(float t)
    {
        var b = Batch;
        b.Begin(Framebuffer);
        b.Draw(_sky ??= SampleArt.Sky(Width, Height), Vector2.Zero, Color.White);
        var cam = Camera.Position;
        float yShift = (cam.Y - Rows * T * 0.5f);

        // Clouds: parallax 0.08 plus a slow drift.
        float span = Width + 240;
        for (int i = 0; i < 6; i++)
        {
            float x = (i * 173 + t * 6 - cam.X * 0.08f) % span;
            if (x < 0) x += span;
            x -= 120;
            float y = 46 + (i * 37 % 70) - yShift * 0.05f;
            var c = new Color(255, 255, 255, 215);
            b.FillCircle(new Vector2(x, y), 13, c);
            b.FillCircle(new Vector2(x + 15, y - 6), 16, c);
            b.FillCircle(new Vector2(x + 32, y), 12, c);
            b.FillRect(new Rect(x, y, 32, 12), c);
        }

        _farHills ??= SampleArt.Hills(Width, 220, FarHills, 0.3f);
        _nearHills ??= SampleArt.Hills(Width, 200, NearHills, 1.7f);
        DrawHills(_farHills, FarHills, 0.15f, 95 - yShift * 0.1f);
        DrawHills(_nearHills, NearHills, 0.35f, 140 - yShift * 0.2f);
        b.End();
    }

    private static readonly Color FarHills = new(140, 182, 228), NearHills = new(98, 168, 120);
    private Texture2D? _farHills, _nearHills, _sky;

    private void DrawHills(Texture2D hills, Color color, float parallax, float y)
    {
        float x = -((Camera.Position.X * parallax) % hills.Width);
        Batch.Draw(hills, new Vector2(MathF.Floor(x), y), Color.White);
        Batch.Draw(hills, new Vector2(MathF.Floor(x) + hills.Width, y), Color.White);
        // Fill below the texture when the camera looks further down.
        float bottom = y + hills.Height;
        if (bottom < Height) Batch.FillRect(new Rect(0, bottom - 1, Width, Height - bottom + 1), color);
    }

    /// <summary>The goal flag, drawn behind the scene nodes through <see cref="SceneTree.DrawWorld"/>.</summary>
    private void DrawFlag(SpriteBatch b)
    {
        float baseY = 19 * T;
        b.FillRect(new Rect(_flagX - 1, baseY - 80, 3, 80), new Color(225, 225, 235));
        b.FillCircle(new Vector2(_flagX + 0.5f, baseY - 81), 3, Color.Blitz);
        float wave = MathF.Sin((float)TotalTime * 6) * 2;
        var c = _won ? Color.Blitz : new Color(230, 57, 70);
        b.FillTriangle(new Vector2(_flagX + 2, baseY - 78), new Vector2(_flagX + 30, baseY - 70 + wave), new Vector2(_flagX + 2, baseY - 60), c);
        b.FillRect(new Rect(_flagX - 6, baseY - 4, 14, 4), new Color(110, 112, 128));
    }

    /// <summary>World-space text that floats above collected coins.</summary>
    private void DrawWorldOverlay()
    {
        Batch.Begin(Framebuffer, Camera.GetViewMatrix());
        var font = BitmapFont.Default;
        foreach (ref readonly var p in _popups.AsSpan())
        {
            if (p.Age <= 0) continue;
            float k = p.Age / 0.8f;
            var pos = p.Position + new Vector2(-6, -14 - k * 18);
            Batch.DrawStringShadowed(font, "+1", pos, Color.Blitz.WithAlpha(1 - k * k));
        }
        Batch.End();
    }

    private void DrawBanner()
    {
        var font = BitmapFont.Default;
        float k = MathF.Min(1, _wonTime * 3);
        const string title = "LEVEL CLEAR!";
        string sub = _coins == _totalCoins ? "Every coin collected. Press R to play again." : "Press R to play again.";
        float w = 300, h = 64, x = (Width - w) / 2, y = 120 - (1 - k) * 30;
        Batch.Begin(Framebuffer);
        Batch.FillRect(new Rect(x, y, w, h), new Color(10, 12, 20, (int)(200 * k)));
        Batch.FillRect(new Rect(x, y, w, 3), Color.Blitz.WithAlpha(k));
        var ts = font.MeasureString(title) * 2;
        Batch.DrawStringShadowed(font, title, new Vector2((Width - ts.X) / 2, y + 12), Color.Blitz.WithAlpha(k), 2);
        var ss = font.MeasureString(sub);
        Batch.DrawString(font, sub, new Vector2((Width - ss.X) / 2, y + 42), Color.White.WithAlpha(k));
        Batch.End();
    }

    public override void Dispose()
    {
        _world?.Dispose();
        base.Dispose();
    }

    // =================================================================================================
    // Enemy
    // =================================================================================================

    /// <summary>A slime that walks back and forth, turning at walls and at ledges (found with a raycast).</summary>
    private sealed class Slime : CharacterBody2D
    {
        private const float Speed = 32;
        private readonly AnimatedSprite2D _sprite;
        private float _deadTime;

        public int Dir { get; set; } = -1;
        public bool Dead { get; private set; }

        public Slime(Color color) : base("Slime")
        {
            Shape = PhysicsShape.Box(9, 6);
            CollisionLayer = LayerEnemy;
            CollisionMask = LayerWorld | LayerCrate;
            ZIndex = 4;
            _sprite = AddChild(new AnimatedSprite2D("Sprite") { Position = new(0, -2) });
            _sprite.Animator.Add(new SpriteAnimation("bounce", SampleArt.Slime(color), 7));
            _sprite.Play("bounce");
        }

        public void Kill()
        {
            Dead = true;
            _sprite.Animator.Stop();
            _sprite.Scale = new Vector2(1.4f, 0.4f);
            _sprite.Position = new Vector2(0, 2.5f);
            // Leave the physics world right away so nothing collides with the corpse.
            CollisionLayer = 0;
        }

        protected override void OnFixedUpdate(in GameTime time)
        {
            base.OnFixedUpdate(time);
            float dt = time.Delta;
            if (Dead)
            {
                _deadTime += dt;
                _sprite.Modulate = Color.White.WithAlpha(MathF.Max(0, 1 - _deadTime * 2));
                if (_deadTime > 0.5f) QueueFree();
                return;
            }
            var world = PhysicsWorld;
            if (world == null) return;

            Velocity = new Vector2(Dir * Speed, MathF.Min(Velocity.Y + Gravity * dt, MaxFall));
            MoveAndSlide(dt);
            if (IsOnWall()) Dir = -Dir;
            else if (IsOnFloor())
            {
                // No ground ahead of the front edge: turn around instead of walking off.
                var probe = GlobalPosition + new Vector2(Dir * 10, 0);
                if (!world.RayCast(probe, new Vector2(0, 14), out _, new QueryFilter(LayerWorld | LayerCrate, Body))) Dir = -Dir;
            }
            _sprite.FlipH = Dir > 0;
        }
    }
}

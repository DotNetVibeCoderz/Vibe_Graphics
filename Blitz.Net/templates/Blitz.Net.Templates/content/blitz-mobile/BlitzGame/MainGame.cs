using System.Numerics;
using Blitz.Net;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Mobile;
using Blitz.Net.Particles;
using Blitz.Net.Scene;

namespace BlitzGame;

/// <summary>
/// Starter game, touch first: steer the comet with the floating joystick (left half of the screen), DASH with the
/// button, tap anywhere to drop a beacon the comet flies to. Arrows / WASD, X and the mouse work too, so you can test
/// on the desktop head. Grow it from here.
/// </summary>
public sealed class MainGame : Game
{
    private const float Speed = 180f;
    private const float PickupRadius = 14f;

    private readonly Vector2[] _stars = new Vector2[8];
    private FastRandom _rng = new(42);
    private Vector2 _player, _dash, _beacon;
    private bool _hasBeacon;
    private Texture2D _glow = null!;
    private ParticleSystem2D _trail = null!, _burst = null!;
    private TouchControlsOverlay _touch = null!;
    private int _score;

    public MainGame() : base(new GameSettings { Title = "BlitzGame", Width = 640, Height = 360, ClearColor = new Color(18, 16, 40) }) { }

    protected override void Initialize()
    {
        _glow = TextureFactory.SoftCircle(32);
        _player = new Vector2(Width / 2f, Height / 2f);
        for (int i = 0; i < _stars.Length; i++) _stars[i] = RandomSpot();

        Scene = new SceneTree();
        _trail = Scene.Root.AddChild(new ParticleSystem2D(ParticleEmitterSettings.Magic(), 1024));
        _trail.Settings.Rate = 90;
        _burst = Scene.Root.AddChild(new ParticleSystem2D(ParticleEmitterSettings.Sparks(), 2048));

        // Touch controls: sized in dips, placed inside the safe area (notches), injected into Input as actions.
        _touch = new TouchControlsOverlay();
        _touch.Add(new VirtualJoystick());                                   // drives MoveVector() and the direction actions
        _touch.Add(new TouchButton("DASH", "action") { Anchor = ControlAnchor.BottomRight, Offset = new Vector2(80, 80) });
    }

    protected override void Update(in GameTime time)
    {
        _touch.Update(this, time.Total);

        // Taps on the free screen area (not on a control) place a beacon.
        if (_touch.Gestures.TryGet(GestureType.Tap, out var tap)) { _beacon = tap.Position; _hasBeacon = true; }

        var move = Input.MoveVector();
        if (move == Vector2.Zero && _hasBeacon)
        {
            var to = _beacon - _player;
            if (to.Length() < 6) _hasBeacon = false; else move = Vector2.Normalize(to);
        }
        else if (move != Vector2.Zero) _hasBeacon = false;

        if (Input.IsActionPressed("action") && move != Vector2.Zero) { _dash = move * 420; Camera.Shake(2, 0.1f); }
        _dash *= MathF.Exp(-6 * time.Delta);

        _player += (move * Speed + _dash) * time.Delta;
        _player = Vector2.Clamp(_player, new Vector2(8), new Vector2(Width - 8, Height - 8));
        _trail.Position = _player;

        for (int i = 0; i < _stars.Length; i++)
        {
            if (Vector2.DistanceSquared(_player, _stars[i]) > PickupRadius * PickupRadius) continue;
            _burst.Burst(60, _stars[i]);
            _stars[i] = RandomSpot();
            _score++;
        }
    }

    protected override void Draw(in GameTime time)
    {
        base.Draw(time); // clears and draws the scene tree (the particles)

        Batch.Begin(Framebuffer, Camera.GetViewMatrix());
        float pulse = 1f + 0.15f * MathF.Sin((float)time.Total * 6f);
        var glow = new TextureRegion(_glow);
        foreach (var star in _stars)
        {
            Batch.Draw(glow, star, Color.Blitz, 0, glow.Center, 0.9f * pulse);
            Batch.FillCircle(star, 4, new Color(255, 236, 160));
        }
        if (_hasBeacon) Batch.DrawCircle(_beacon, 8 * pulse, Color.Cyan, 2);
        Batch.Draw(glow, _player, Color.Cyan, 0, glow.Center, 1f);
        Batch.FillCircle(_player, 6, Color.White);
        Batch.End();

        var safe = _touch.SafeRect;
        Batch.Begin(Framebuffer);
        Batch.DrawStringShadowed(BitmapFont.Default, $"STARS {_score}", new Vector2(safe.X + 12, safe.Y + 10), Color.Blitz, 2f);
        Batch.End();

        _touch.Draw(Batch, Framebuffer); // controls last, on top of everything
    }

    private Vector2 RandomSpot() => new(_rng.NextFloat(24, Width - 24), _rng.NextFloat(48, Height - 32));
}

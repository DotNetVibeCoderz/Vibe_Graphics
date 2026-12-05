using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Mobile;
using Blitz.Net.Particles;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Scene;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Touch-first controls from Blitz.Net.Mobile driving a little hover-bot: a floating virtual joystick, JUMP and DASH
/// buttons mapped to InputMap actions, and gestures on the free screen area (tap: ping, double tap: shockwave and camera
/// reset, long press: shield, swipe: dash that way, drag: pan, pinch: zoom). Every finger is drawn with its id.
/// On desktop and in the browser the mouse acts as one finger. Until you touch, a scripted "ghost" plays the demo.
/// </summary>
public sealed class TouchControlsDemo : DemoGame
{
    private const float Speed = 150f, Gravity = 900f, JumpSpeed = 300f, DashSpeed = 520f;
    private static readonly Rect Arena = new(-160, -90, 960, 540);

    private TouchControlsOverlay _touch = null!;
    private VirtualJoystick _stick = null!;
    private TouchButton _jump = null!, _dash = null!;
    private ParticleSystem2D _sparks = null!, _trail = null!;
    private Texture2D _glow = null!;
    private FastRandom _rng = new(11);

    private Vector2 _pos = new(320, 190), _vel, _dashVel, _facing = Vector2.UnitX;
    private float _z, _vz, _shield, _shock = 99f, _zoom = 1f;
    private Vector2 _shockAt;
    private readonly Vector2[] _gems = new Vector2[7];
    private int _score;

    private readonly (Vector2 At, float Age)[] _pings = new (Vector2, float)[8];
    private int _pingNext;
    private readonly (string Text, float Age)[] _log = new (string, float)[6];
    private int _logNext;

    // Attract mode: scripted fingers until the player touches, clicks or uses the arrow keys.
    private bool _attract = true;
    private readonly GhostFinger[] _ghosts;
    private readonly TouchPoint[] _ghostTouches = new TouchPoint[4];
    private double _ghostClock;

    public TouchControlsDemo() : base("Touch Controls")
    {
        _ghosts =
        [
            // Thumb on the floating joystick, circling.
            new(1_000_001, 0.25, 5.2, t => new Vector2(118, 268) + new Vector2(MathF.Cos((float)t * 1.6f), MathF.Sin((float)t * 1.6f) * 0.7f) * 52f),
            // Right thumb: JUMP, then a swipe across the free area, then a long DASH press.
            new(1_000_002, 0.9, 1.05, _ => _jumpCenter),
            new(1_000_003, 1.35, 1.55, t => Vector2.Lerp(new Vector2(380, 120), new Vector2(520, 104), (float)((t - 1.35) / 0.2))),
            new(1_000_004, 1.95, 2.05, _ => new Vector2(470, 180)),
            new(1_000_005, 2.3, 2.75, _ => _dashCenter),
            new(1_000_006, 3.6, 3.7, _ => new Vector2(300, 120)),
            new(1_000_007, 3.82, 3.92, _ => new Vector2(304, 122)),
        ];
    }

    private Vector2 _jumpCenter => _jump.Center;
    private Vector2 _dashCenter => _dash.Center;

    protected override void Initialize()
    {
        _glow = TextureFactory.SoftCircle(32);
        Scene = new SceneTree();
        _trail = Scene.Root.AddChild(new ParticleSystem2D(ParticleEmitterSettings.Magic(), 1024));
        _trail.Settings.Rate = 0;
        _sparks = Scene.Root.AddChild(new ParticleSystem2D(ParticleEmitterSettings.Sparks(), 2048));
        for (int i = 0; i < _gems.Length; i++) _gems[i] = RandomSpot();

        _touch = new TouchControlsOverlay();
        _stick = _touch.Add(new VirtualJoystick { Mode = JoystickMode.Floating, Radius = 46, Offset = new Vector2(90, 84) });
        _jump = _touch.Add(new TouchButton("JUMP", "jump") { Anchor = ControlAnchor.BottomRight, Offset = new Vector2(52, 92), Radius = 30 });
        _dash = _touch.Add(new TouchButton("DASH", "action") { Anchor = ControlAnchor.BottomRight, Offset = new Vector2(118, 52), Radius = 26, Accent = TouchTheme.Cyan });
        _touch.Layout(Width, Height);
    }

    protected override void Update(in GameTime time)
    {
        float dt = time.Delta;
        // Hand the demo to the player on the first real touch, click or arrow key.
        if (_attract && (Input.TouchCount > 0 || Input.IsPressed(MouseButton.Left) || Input.IsPressed(Keys.Left) || Input.IsPressed(Keys.Right)
            || Input.IsPressed(Keys.Up) || Input.IsPressed(Keys.Down) || Input.IsPressed(Keys.Enter)))
        {
            _attract = false;
            _touch.ResetAll();
        }

        int ghostCount = 0;
        if (_attract)
        {
            _ghostClock = (_ghostClock + dt) % 6.0;
            foreach (var g in _ghosts) if (g.Step(_ghostClock, out var tp)) _ghostTouches[ghostCount++] = tp;
        }
        _touch.Update(this, time.Total, _ghostTouches.AsSpan(0, ghostCount));

        // Movement: MoveVector sums the arrow/WASD actions and the left stick, which the joystick drives.
        // Reading _stick.Value directly would skip the one frame the injected stick takes to arrive.
        var move = Input.MoveVector();
        if (move != Vector2.Zero) _facing = Vector2.Normalize(move);
        _vel = Vector2.Lerp(_vel, move * Speed, 1 - MathF.Exp(-12 * dt));

        if (Input.IsActionPressed("jump") && _z <= 0) { _vz = JumpSpeed; Burst(_pos, 24, Color.Blitz); }
        if (Input.IsActionPressed("action")) Dash(_facing);

        foreach (ref readonly var g in _touch.Gestures.Events) OnGesture(g);
        if (_touch.Gestures.PinchScale != 1f) _zoom = Math.Clamp(_zoom * _touch.Gestures.PinchScale, 0.6f, 2.2f);
        if (_touch.Gestures.PanDelta != Vector2.Zero && !_touch.Gestures.IsPinching)
            Camera.Position -= _touch.Gestures.PanDelta / Camera.Zoom;

        _dashVel *= MathF.Exp(-6 * dt);
        _pos += (_vel + _dashVel) * dt;
        _pos = Vector2.Clamp(_pos, Arena.Position + new Vector2(12), Arena.Position + Arena.Size - new Vector2(12));
        _vz -= Gravity * dt;
        _z = MathF.Max(0, _z + _vz * dt);
        if (_z <= 0) _vz = 0;
        _shield = MathF.Max(0, _shield - dt);
        _shock += dt;
        _trail.Position = _pos - new Vector2(0, _z);
        _trail.Settings.Rate = _dashVel.LengthSquared() > 200 * 200 ? 240 : 0;

        for (int i = 0; i < _gems.Length; i++)
        {
            if (Vector2.DistanceSquared(_pos, _gems[i]) > 16 * 16 || _z > 18) continue;
            Burst(_gems[i], 40, Color.Cyan);
            _gems[i] = RandomSpot();
            _score++;
        }

        for (int i = 0; i < _pings.Length; i++) _pings[i].Age += dt;
        for (int i = 0; i < _log.Length; i++) _log[i].Age += dt;

        Camera.Zoom += (_zoom - Camera.Zoom) * (1 - MathF.Exp(-10 * dt));
        var focus = _pos;
        Camera.Position += (focus - Camera.Position) * (1 - MathF.Exp(-2.5f * dt));

        HudLines.Clear();
        HudLines.Add($"Stick {_stick.Value.X,5:0.00} {_stick.Value.Y,5:0.00}   JUMP x{_jump.PressCount}  DASH x{_dash.PressCount}");
        HudLines.Add($"Fingers {_touch.LastTouches.Length}   zoom {Camera.Zoom:0.00}   gems {_score}");
        if (_attract) HudLines.Add("AUTO DEMO - touch or click to take over");
    }

    private void OnGesture(in GestureEvent g)
    {
        switch (g.Type)
        {
            case GestureType.Tap:
                Ping(Camera.ScreenToWorld(g.Position));
                Log("TAP");
                break;
            case GestureType.DoubleTap:
                _shock = 0; _shockAt = _pos; _zoom = 1f;
                Camera.Shake(4, 0.25f);
                Log("DOUBLE TAP");
                break;
            case GestureType.LongPress:
                _shield = 2.5f;
                Log("LONG PRESS");
                break;
            case GestureType.Swipe:
                Dash(Vector2.Normalize(g.Delta));
                Log(g.Direction switch
                {
                    SwipeDirection.Left => "SWIPE LEFT", SwipeDirection.Right => "SWIPE RIGHT",
                    SwipeDirection.Up => "SWIPE UP", _ => "SWIPE DOWN",
                });
                break;
            case GestureType.PinchEnded:
                Log("PINCH");
                break;
            case GestureType.PanEnded:
                Log("PAN");
                break;
        }
    }

    private void Dash(Vector2 dir)
    {
        if (dir == Vector2.Zero || float.IsNaN(dir.X)) return;
        _facing = dir;
        _dashVel = dir * DashSpeed;
        Burst(_pos, 30, TouchTheme.Cyan);
    }

    private void Burst(Vector2 at, int n, Color c)
    {
        _sparks.Settings.StartColor = c;
        _sparks.Settings.StartColorAlt = Color.White;
        _sparks.Burst(n, at);
    }

    private void Ping(Vector2 at) { _pings[_pingNext] = (at, 0); _pingNext = (_pingNext + 1) % _pings.Length; }
    private void Log(string text) { _log[_logNext] = (text, 0); _logNext = (_logNext + 1) % _log.Length; }

    private Vector2 RandomSpot() => new(_rng.NextFloat(Arena.X + 30, Arena.Right - 30), _rng.NextFloat(Arena.Y + 30, Arena.Bottom - 30));

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(new Color(22, 19, 46));
        float t = (float)time.Total;

        // World: grid floor, gems, pings, shockwave, bot.
        Batch.Begin(Framebuffer, Camera.GetViewMatrix());
        Batch.FillRect(Arena, new Color(28, 24, 60));
        for (float x = Arena.X; x <= Arena.Right; x += 40) Batch.DrawLine(new Vector2(x, Arena.Y), new Vector2(x, Arena.Bottom), new Color(58, 52, 104, 120));
        for (float y = Arena.Y; y <= Arena.Bottom; y += 40) Batch.DrawLine(new Vector2(Arena.X, y), new Vector2(Arena.Right, y), new Color(58, 52, 104, 120));
        Batch.DrawRect(Arena, new Color(94, 230, 208, 140), 2);

        var glow = new TextureRegion(_glow);
        foreach (var g in _gems)
        {
            float bob = MathF.Sin(t * 3 + g.X * 0.05f) * 2;
            Batch.Draw(glow, g + new Vector2(0, bob), new Color(94, 230, 208, 160), 0, glow.Center, 0.8f);
            Batch.FillTriangle(g + new Vector2(0, -6 + bob), g + new Vector2(5, bob), g + new Vector2(-5, bob), new Color(170, 255, 240));
            Batch.FillTriangle(g + new Vector2(5, bob), g + new Vector2(0, 6 + bob), g + new Vector2(-5, bob), new Color(94, 230, 208));
        }

        foreach (var (at, age) in _pings)
        {
            if (age > 0.8f) continue;
            float k = age / 0.8f;
            Batch.DrawCircle(at, 6 + 34 * k, new Color(255, 196, 0, (int)(220 * (1 - k))), 2);
        }
        if (_shock < 0.7f)
        {
            float k = _shock / 0.7f;
            Batch.DrawCircle(_shockAt, 20 + 160 * k, new Color(94, 230, 208, (int)(255 * (1 - k))), 3);
        }

        // Shadow shrinks while airborne; the bot floats above it.
        float shadow = 1f - MathF.Min(_z / 120f, 0.6f);
        Batch.FillCircle(_pos + new Vector2(0, 10), 11 * shadow, new Color(0, 0, 0, 110));
        var body = _pos - new Vector2(0, _z + 4 + MathF.Sin(t * 5) * 1.5f);
        Batch.Draw(glow, body, new Color(255, 196, 0, 150), 0, glow.Center, 1.3f);
        Batch.FillCircle(body, 10, new Color(255, 214, 80));
        Batch.FillCircle(body + _facing * 4, 4, new Color(22, 19, 46));
        Batch.FillCircle(body + _facing * 5 + new Vector2(-1, -1), 1.5f, Color.White);
        if (_shield > 0)
        {
            float pulse = 1 + 0.08f * MathF.Sin(t * 14);
            Batch.DrawCircle(body, 19 * pulse, new Color(94, 230, 208, (int)(200 * MathF.Min(1, _shield))), 2);
            Batch.Draw(glow, body, new Color(94, 230, 208, (int)(70 * MathF.Min(1, _shield))), 0, glow.Center, 1.6f);
        }
        Batch.End();

        Scene!.Draw(this, time); // particles (scene tree) on top of the world; base.Draw would clear the frame first

        // Screen space: finger markers, gesture log, controls.
        Batch.Begin(Framebuffer);
        var safe = _touch.SafeRect;
        if (safe.X > 0 || safe.Y > 0 || safe.Right < Width || safe.Bottom < Height) Batch.DrawRect(safe, new Color(255, 196, 0, 70), 1);
        foreach (ref readonly var f in _touch.LastTouches)
        {
            if (f.IsReleased) continue;
            Batch.DrawLine(f.StartPosition, f.Position, new Color(255, 255, 255, 60), 1);
            Batch.DrawCircle(f.Position, 14, new Color(255, 255, 255, 200), 2);
            Batch.FillCircle(f.Position, 4, Color.White);
            string id = f.Id >= 1_000_000 ? "G" : f.Id < 0 ? "M" : "T";
            Batch.DrawString(BitmapFont.Default, id, f.Position + new Vector2(14, -18), TouchTheme.Text);
        }

        var font = BitmapFont.Default;
        float lx = safe.Right - 118, ly = safe.Y + 8;
        Batch.FillRect(new Rect(lx - 6, ly - 4, 116, 14 + font.LineHeight * 6), new Color(22, 19, 46, 190));
        Batch.FillRect(new Rect(lx - 6, ly - 4, 116, 2), TouchTheme.Cyan);
        Batch.DrawString(font, "GESTURES", new Vector2(lx, ly + 2), TouchTheme.Cyan);
        for (int i = 0; i < _log.Length; i++)
        {
            var (text, age) = _log[(_logNext - 1 - i + _log.Length * 2) % _log.Length];
            if (text is null || age > 6) continue;
            int a = (int)(255 * Math.Clamp(1.4f - age / 4f, 0.25f, 1f));
            Batch.DrawString(font, text, new Vector2(lx, ly + 4 + font.LineHeight * (i + 1)), i == 0 && age < 0.6f ? new Color(255, 196, 0, a) : new Color(236, 234, 247, a));
        }
        Batch.End();

        _touch.Draw(Batch, Framebuffer);
        DrawHud();
    }

    /// <summary>A scripted finger for attract mode: down between two times, following a path.</summary>
    private sealed class GhostFinger(long id, double down, double up, Func<double, Vector2> path)
    {
        private bool _isDown;
        private Vector2 _start, _last;

        public bool Step(double t, out TouchPoint touch)
        {
            bool inside = t >= down && t < up;
            touch = default;
            if (inside && !_isDown)
            {
                _isDown = true;
                _start = _last = path(t);
                touch = new TouchPoint(id, _start, _start, Vector2.Zero, TouchPhase.Began);
                return true;
            }
            if (inside)
            {
                var p = path(t);
                touch = new TouchPoint(id, p, _start, p - _last, p == _last ? TouchPhase.Stationary : TouchPhase.Moved);
                _last = p;
                return true;
            }
            if (_isDown)
            {
                _isDown = false;
                touch = new TouchPoint(id, _last, _start, Vector2.Zero, TouchPhase.Ended);
                return true;
            }
            return false;
        }
    }
}

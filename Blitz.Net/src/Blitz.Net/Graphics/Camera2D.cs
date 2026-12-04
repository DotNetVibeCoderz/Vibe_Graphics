using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics;

/// <summary>
/// A 2D camera. <see cref="Position"/> is the world point shown at the centre of the viewport.
/// Pass <see cref="GetViewMatrix"/> to <see cref="SpriteBatch.Begin"/> to draw in world space.
/// </summary>
public sealed class Camera2D
{
    public Vector2 Position { get; set; }
    public float Zoom { get; set; } = 1f;
    public float Rotation { get; set; }
    public Vector2 ViewportSize { get; set; }

    /// <summary>When set, the view translation is rounded to whole screen pixels so pixel art does not shimmer.</summary>
    public bool PixelSnap { get; set; } = true;

    /// <summary>Optional world-space bounds the visible area is clamped to.</summary>
    public Rect? Limits { get; set; }

    // Screen shake state.
    private float _shakeTime, _shakeDuration, _shakeStrength;
    private FastRandom _shakeRng = new(1234);
    private Vector2 _shakeOffset;

    public Camera2D(int viewportWidth, int viewportHeight) => ViewportSize = new Vector2(viewportWidth, viewportHeight);

    public Matrix3x2 GetViewMatrix()
    {
        Vector2 pos = Position + _shakeOffset;
        Vector2 half = ViewportSize * 0.5f;
        var m = Matrix3x2.CreateTranslation(-pos) * Matrix3x2.CreateRotation(-Rotation) * Matrix3x2.CreateScale(Zoom) *
                Matrix3x2.CreateTranslation(half);
        if (PixelSnap && Rotation == 0f) { m.M31 = MathF.Round(m.M31); m.M32 = MathF.Round(m.M32); }
        return m;
    }

    public Vector2 ScreenToWorld(Vector2 screen) =>
        Matrix3x2.Invert(GetViewMatrix(), out var inv) ? Vector2.Transform(screen, inv) : screen;

    public Vector2 WorldToScreen(Vector2 world) => Vector2.Transform(world, GetViewMatrix());

    /// <summary>World-space axis-aligned rectangle covering everything on screen.</summary>
    public Rect VisibleBounds
    {
        get
        {
            Span<Vector2> c = [ScreenToWorld(Vector2.Zero), ScreenToWorld(new Vector2(ViewportSize.X, 0)),
                ScreenToWorld(new Vector2(0, ViewportSize.Y)), ScreenToWorld(ViewportSize)];
            Vector2 min = c[0], max = c[0];
            foreach (var p in c) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
            return Rect.FromMinMax(min, max);
        }
    }

    /// <summary>Smoothly follows a target; call once per frame.</summary>
    public void Follow(Vector2 target, float dt, float smoothing = 8f, Vector2 deadZone = default)
    {
        Vector2 delta = target - Position;
        if (MathF.Abs(delta.X) < deadZone.X) delta.X = 0;
        if (MathF.Abs(delta.Y) < deadZone.Y) delta.Y = 0;
        Position = MathB.Damp(Position, Position + delta, smoothing, dt);
        ClampToLimits();
    }

    public void ClampToLimits()
    {
        if (Limits is not { } l) return;
        Vector2 half = ViewportSize * 0.5f / Zoom;
        float x = l.Width <= half.X * 2 ? l.Center.X : Math.Clamp(Position.X, l.X + half.X, l.Right - half.X);
        float y = l.Height <= half.Y * 2 ? l.Center.Y : Math.Clamp(Position.Y, l.Y + half.Y, l.Bottom - half.Y);
        Position = new Vector2(x, y);
    }

    /// <summary>Starts a screen shake that decays over <paramref name="duration"/> seconds.</summary>
    public void Shake(float strength, float duration)
    {
        _shakeStrength = MathF.Max(_shakeStrength * (_shakeTime / MathF.Max(_shakeDuration, 1e-5f)), strength);
        _shakeDuration = _shakeTime = duration;
    }

    /// <summary>Advances camera effects (shake). Call once per frame.</summary>
    public void Update(float dt)
    {
        if (_shakeTime > 0)
        {
            _shakeTime = MathF.Max(0, _shakeTime - dt);
            float k = _shakeTime / _shakeDuration;
            _shakeOffset = _shakeRng.NextInCircle(_shakeStrength * k * k);
        }
        else _shakeOffset = Vector2.Zero;
    }
}

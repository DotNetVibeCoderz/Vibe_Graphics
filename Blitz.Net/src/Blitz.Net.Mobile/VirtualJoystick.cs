using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Mobile;

/// <summary>Pure joystick math, separated from the control so it can be unit tested and reused.</summary>
public static class JoystickMath
{
    /// <summary>
    /// Converts a finger position into a stick value. The knob is clamped to <paramref name="radius"/>; the magnitude
    /// is rescaled so it starts at 0 just outside <paramref name="deadZone"/> (a fraction 0..1 of the radius) and reaches
    /// 1 at the rim, which keeps fine control near the centre instead of jumping to the dead-zone value.
    /// </summary>
    /// <returns>The stick value, length 0..1, Y down (screen space).</returns>
    public static Vector2 Compute(Vector2 center, Vector2 finger, float radius, float deadZone, out Vector2 knobOffset)
    {
        var offset = finger - center;
        float len = offset.Length();
        if (radius <= 0 || len < 1e-5f) { knobOffset = Vector2.Zero; return Vector2.Zero; }
        var dir = offset / len;
        knobOffset = len > radius ? dir * radius : offset;
        float m = MathF.Min(len / radius, 1f);
        deadZone = Math.Clamp(deadZone, 0f, 0.95f);
        if (m <= deadZone) return Vector2.Zero;
        return dir * ((m - deadZone) / (1f - deadZone));
    }

    /// <summary>Digital directions from a stick value: a direction is on when its component passes <paramref name="threshold"/>.</summary>
    public static void ToDigital(Vector2 value, float threshold, out bool left, out bool right, out bool up, out bool down)
    {
        left = value.X <= -threshold;
        right = value.X >= threshold;
        up = value.Y <= -threshold;
        down = value.Y >= threshold;
    }

    /// <summary>
    /// The 8-way direction (0 = right, counter-clockwise in 45° steps on screen: 2 = up, 4 = left, 6 = down), or -1 inside
    /// the dead zone. Used by the d-pad.
    /// </summary>
    public static int EightWay(Vector2 offset, float deadZoneLength)
    {
        if (offset.LengthSquared() <= deadZoneLength * deadZoneLength) return -1;
        float angle = MathF.Atan2(-offset.Y, offset.X); // screen Y is down
        int sector = (int)MathF.Round(angle / (MathF.PI / 4));
        return (sector + 8) % 8;
    }
}

/// <summary>How the joystick base is placed.</summary>
public enum JoystickMode : byte
{
    /// <summary>The base stays at its layout position; a touch must start on it.</summary>
    Fixed,
    /// <summary>The base appears wherever a finger lands inside <see cref="VirtualJoystick.ActivationArea"/> (thumb friendly).</summary>
    Floating,
}

/// <summary>
/// An analogue thumb stick. Reads as <see cref="Value"/> (length 0..1, screen Y down) and, by default, also drives the
/// input left stick (so <c>Input.MoveVector()</c> works) and the four direction actions past
/// <see cref="DigitalThreshold"/> (so <c>Input.Axis("left", "right")</c> and platformers work unchanged).
/// </summary>
public sealed class VirtualJoystick : TouchControl
{
    private Vector2 _rest, _knob;

    /// <summary>Creates a floating joystick in the bottom-left corner.</summary>
    public VirtualJoystick()
    {
        Anchor = ControlAnchor.BottomLeft;
        Offset = new Vector2(110, 100);
        Accent = TouchTheme.Cyan;
    }

    /// <summary>Fixed or floating base. Default floating.</summary>
    public JoystickMode Mode { get; set; } = JoystickMode.Floating;

    /// <summary>Travel radius of the knob, in dips. Default 60.</summary>
    public float Radius { get; set; } = 60f;

    /// <summary>Dead zone as a fraction of the radius (0..0.95). Default 0.15.</summary>
    public float DeadZone { get; set; } = 0.15f;

    /// <summary>
    /// For <see cref="JoystickMode.Floating"/>: where a finger may summon the stick, as fractions (0..1) of the safe area.
    /// Default: the left 45%, below the top 25%.
    /// </summary>
    public Rect ActivationArea { get; set; } = new(0f, 0.25f, 0.45f, 0.75f);

    /// <summary>When the finger goes past the rim, drag the base along (stick never "sticks" at the edge). Default false.</summary>
    public bool FollowFinger { get; set; }

    /// <summary>Write <see cref="Value"/> to the input left stick. Default true.</summary>
    public bool DriveLeftStick { get; set; } = true;

    /// <summary>Hold the direction actions while the stick passes <see cref="DigitalThreshold"/>. Default true.</summary>
    public bool DriveActions { get; set; } = true;

    /// <summary>Component threshold for the digital direction actions. Default 0.45.</summary>
    public float DigitalThreshold { get; set; } = 0.45f;

    /// <summary>Action names driven when <see cref="DriveActions"/> is on.</summary>
    public string LeftAction { get; set; } = "left";
    /// <inheritdoc cref="LeftAction"/>
    public string RightAction { get; set; } = "right";
    /// <inheritdoc cref="LeftAction"/>
    public string UpAction { get; set; } = "up";
    /// <inheritdoc cref="LeftAction"/>
    public string DownAction { get; set; } = "down";

    /// <summary>Current value, length 0..1, screen Y down. Zero when untouched or inside the dead zone.</summary>
    public Vector2 Value { get; private set; }

    /// <summary>Length of <see cref="Value"/>.</summary>
    public float Magnitude => Value.Length();

    /// <summary>Current knob centre in framebuffer pixels (for custom drawing).</summary>
    public Vector2 KnobPosition => Center + _knob;

    /// <summary>Travel radius in framebuffer pixels after layout.</summary>
    public float RadiusPixels => Radius * Scale;

    /// <inheritdoc />
    public override void Layout(Rect safeArea, float pixelsPerDip)
    {
        base.Layout(safeArea, pixelsPerDip);
        _rest = Center;
        _safe = safeArea;
        if (IsTouched && (Mode == JoystickMode.Floating || FollowFinger)) Center = _floatingCenter; // keep the summoned / dragged base while held
    }

    private Rect _safe;
    private Vector2 _floatingCenter;

    /// <summary>The activation area in framebuffer pixels.</summary>
    public Rect ActivationRect => new(
        _safe.X + ActivationArea.X * _safe.Width, _safe.Y + ActivationArea.Y * _safe.Height,
        ActivationArea.Width * _safe.Width, ActivationArea.Height * _safe.Height);

    /// <inheritdoc />
    public override bool TryCapture(in TouchPoint touch)
    {
        if (IsTouched) return false;
        float r = RadiusPixels;
        if (Mode == JoystickMode.Fixed)
        {
            if (Vector2.DistanceSquared(touch.Position, _rest) > r * r * 1.6f * 1.6f) return false;
            Center = _floatingCenter = _rest;
        }
        else
        {
            if (!ActivationRect.Contains(touch.Position)) return false;
            // Keep the whole ring on screen so the finger can reach every direction.
            float minX = _safe.X + r, maxX = _safe.X + _safe.Width - r;
            float minY = _safe.Y + r, maxY = _safe.Y + _safe.Height - r;
            _floatingCenter = new Vector2(
                minX <= maxX ? Math.Clamp(touch.Position.X, minX, maxX) : touch.Position.X,
                minY <= maxY ? Math.Clamp(touch.Position.Y, minY, maxY) : touch.Position.Y);
            Center = _floatingCenter;
        }
        TouchId = touch.Id;
        IdleTime = 0;
        Track(touch.Position);
        return true;
    }

    /// <inheritdoc />
    public override void OnTouch(in TouchPoint touch)
    {
        if (touch.IsReleased) { Reset(); return; }
        Track(touch.Position);
    }

    private void Track(Vector2 finger)
    {
        float r = RadiusPixels;
        if (FollowFinger)
        {
            var off = finger - Center;
            float len = off.Length();
            if (len > r) { Center += off / len * (len - r); _floatingCenter = Center; }
        }
        Value = JoystickMath.Compute(Center, finger, r, DeadZone, out _knob);
    }

    /// <inheritdoc />
    public override void Reset()
    {
        base.Reset();
        Value = Vector2.Zero;
        _knob = Vector2.Zero;
        Center = _rest;
    }

    /// <inheritdoc />
    public override void Inject(InputInjector injector)
    {
        if (!IsTouched) return;
        if (DriveLeftStick) injector.SetLeftStick(Value);
        if (!DriveActions) return;
        JoystickMath.ToDigital(Value, DigitalThreshold, out bool l, out bool rt, out bool u, out bool d);
        if (l) injector.HoldAction(LeftAction);
        if (rt) injector.HoldAction(RightAction);
        if (u) injector.HoldAction(UpAction);
        if (d) injector.HoldAction(DownAction);
    }

    /// <inheritdoc />
    public override void Draw(SpriteBatch batch, float opacity)
    {
        float r = RadiusPixels;
        float knobR = MathF.Max(6f, r * 0.42f);
        bool active = IsTouched;
        var ring = TouchTheme.Fade(active ? Accent : TouchTheme.Text, (active ? 0.9f : 0.45f) * opacity);
        batch.FillCircle(Center, r, TouchTheme.Fade(TouchTheme.Ink, 0.45f * opacity));
        batch.DrawCircle(Center, r, ring, MathF.Max(1.5f, 2f * Scale));
        // Direction ticks.
        for (int i = 0; i < 4; i++)
        {
            var d = i switch { 0 => Vector2.UnitX, 1 => -Vector2.UnitX, 2 => Vector2.UnitY, _ => -Vector2.UnitY };
            batch.FillCircle(Center + d * (r * 0.78f), MathF.Max(1.5f, 2f * Scale), TouchTheme.Fade(TouchTheme.Muted, 0.6f * opacity));
        }
        if (active && Value != Vector2.Zero)
            batch.DrawLine(Center, Center + _knob, TouchTheme.Fade(Accent, 0.55f * opacity), MathF.Max(2f, knobR * 0.35f));
        batch.FillCircle(Center + _knob, knobR, TouchTheme.Fade(active ? Accent : TouchTheme.Text, (active ? 0.85f : 0.5f) * opacity));
        batch.DrawCircle(Center + _knob, knobR, TouchTheme.Fade(TouchTheme.Ink, 0.6f * opacity), MathF.Max(1f, 1.5f * Scale));
    }
}

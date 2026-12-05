using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Mobile;

/// <summary>
/// A round on-screen button. Bind it to an <see cref="InputMap"/> action (so <c>Input.IsActionPressed("jump")</c> works)
/// and/or a raw key (so <c>Input.IsPressed(Keys.R)</c> works), or poll <see cref="IsDown"/> /
/// <see cref="WasPressed"/> directly for zero-latency reads.
/// </summary>
public sealed class TouchButton : TouchControl
{
    private float _flash;

    /// <summary>Creates a button.</summary>
    /// <param name="label">Short text drawn on the button (ASCII).</param>
    /// <param name="action">InputMap action held while pressed (null for none).</param>
    public TouchButton(string label, string? action = null)
    {
        Label = label;
        Action = action;
        Anchor = ControlAnchor.BottomRight;
        Offset = new Vector2(80, 80);
    }

    /// <summary>Text on the button. Keep it short (1–6 characters).</summary>
    public string Label { get; set; }

    /// <summary>InputMap action held while the button is down.</summary>
    public string? Action { get; set; }

    /// <summary>Raw key held while the button is down (for games that read keys directly).</summary>
    public Keys Key { get; set; }

    /// <summary>Radius in dips. Default 36 (a 72-dip target, above the 48-dip touch target guideline).</summary>
    public float Radius { get; set; } = 36f;

    /// <summary>The finger may also land this far outside the drawn circle (fraction of the radius). Default 0.25.</summary>
    public float HitSlop { get; set; } = 0.25f;

    /// <summary>Down this frame.</summary>
    public bool IsDown => IsTouched;

    /// <summary>Went down this frame.</summary>
    public bool WasPressed { get; private set; }

    /// <summary>Released this frame (finger lifted; not set for canceled touches).</summary>
    public bool WasReleased { get; private set; }

    /// <summary>Number of presses since creation (handy for HUDs and tests).</summary>
    public int PressCount { get; private set; }

    /// <summary>Radius in framebuffer pixels after layout.</summary>
    public float RadiusPixels => Radius * Scale;

    /// <inheritdoc />
    public override void BeginFrame()
    {
        WasPressed = false;
        WasReleased = false;
    }

    /// <inheritdoc />
    public override bool TryCapture(in TouchPoint touch)
    {
        if (IsTouched) return false;
        float hit = RadiusPixels * (1f + HitSlop);
        if (Vector2.DistanceSquared(touch.Position, Center) > hit * hit) return false;
        TouchId = touch.Id;
        WasPressed = true;
        PressCount++;
        _flash = 1f;
        IdleTime = 0;
        return true;
    }

    /// <inheritdoc />
    public override void OnTouch(in TouchPoint touch)
    {
        if (!touch.IsReleased) return;
        WasReleased = touch.Phase == TouchPhase.Ended;
        TouchId = NoTouch;
    }

    /// <inheritdoc />
    public override void Inject(InputInjector injector)
    {
        // A press and release inside one frame still holds for that frame, so quick taps are never lost.
        if (!IsTouched && !WasPressed) return;
        if (Action is { Length: > 0 } a) injector.HoldAction(a);
        if (Key != Keys.None) injector.HoldKey(Key);
    }

    /// <inheritdoc />
    public override void Draw(SpriteBatch batch, float opacity)
    {
        float r = RadiusPixels;
        bool down = IsTouched;
        _flash = MathF.Max(0, _flash - 0.08f);
        if (_flash > 0) batch.DrawCircle(Center, r * (1.15f + 0.35f * (1 - _flash)), TouchTheme.Fade(Accent, _flash * 0.8f * opacity), MathF.Max(1.5f, 2f * Scale));
        batch.FillCircle(Center, down ? r * 0.94f : r, TouchTheme.Fade(down ? Accent : TouchTheme.Ink, (down ? 0.85f : 0.5f) * opacity));
        batch.DrawCircle(Center, down ? r * 0.94f : r, TouchTheme.Fade(Accent, (down ? 1f : 0.75f) * opacity), MathF.Max(1.5f, 2f * Scale));
        if (Label.Length == 0) return;
        var font = BitmapFont.Default;
        float s = TouchTheme.TextScale(Scale);
        var size = font.MeasureString(Label, s);
        while (size.X > r * 1.7f && s > 1f) { s -= 1f; size = font.MeasureString(Label, s); }
        batch.DrawString(font, Label, Center - size / 2 + new Vector2(0, 1), TouchTheme.Fade(down ? TouchTheme.Ink : TouchTheme.Text, opacity), s);
    }
}

/// <summary>
/// A four-way (or eight-way) directional pad. Drives the "left" / "right" / "up" / "down" actions by default and exposes
/// the current <see cref="Direction"/> for direct reads. Diagonals press two actions.
/// </summary>
public sealed class DPad : TouchControl
{
    /// <summary>Creates a d-pad in the bottom-left corner.</summary>
    public DPad()
    {
        Anchor = ControlAnchor.BottomLeft;
        Offset = new Vector2(100, 100);
        Accent = TouchTheme.Cyan;
    }

    /// <summary>Half the pad's width, in dips. Default 62.</summary>
    public float Radius { get; set; } = 62f;

    /// <summary>Allow diagonals (8-way). Default true.</summary>
    public bool AllowDiagonals { get; set; } = true;

    /// <summary>Centre dead zone as a fraction of <see cref="Radius"/>. Default 0.2.</summary>
    public float DeadZone { get; set; } = 0.2f;

    /// <summary>Action names.</summary>
    public string LeftAction { get; set; } = "left";
    /// <inheritdoc cref="LeftAction"/>
    public string RightAction { get; set; } = "right";
    /// <inheritdoc cref="LeftAction"/>
    public string UpAction { get; set; } = "up";
    /// <inheritdoc cref="LeftAction"/>
    public string DownAction { get; set; } = "down";

    /// <summary>Current direction as a unit-ish vector (components -1, 0 or 1; screen Y down).</summary>
    public Vector2 Direction { get; private set; }

    /// <summary>Half-size in framebuffer pixels.</summary>
    public float RadiusPixels => Radius * Scale;

    /// <inheritdoc />
    public override bool TryCapture(in TouchPoint touch)
    {
        if (IsTouched) return false;
        float r = RadiusPixels * 1.2f;
        var d = touch.Position - Center;
        if (MathF.Abs(d.X) > r || MathF.Abs(d.Y) > r) return false;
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
        int dir = JoystickMath.EightWay(finger - Center, RadiusPixels * DeadZone);
        if (dir < 0) { Direction = Vector2.Zero; return; }
        if (!AllowDiagonals) dir = (dir + 1) / 2 * 2 % 8; // snap to the nearest cardinal
        // 0 = right, 2 = up, 4 = left, 6 = down (screen Y down).
        float x = dir is 0 or 1 or 7 ? 1 : dir is 3 or 4 or 5 ? -1 : 0;
        float y = dir is 1 or 2 or 3 ? -1 : dir is 5 or 6 or 7 ? 1 : 0;
        Direction = new Vector2(x, y);
    }

    /// <inheritdoc />
    public override void Reset()
    {
        base.Reset();
        Direction = Vector2.Zero;
    }

    /// <inheritdoc />
    public override void Inject(InputInjector injector)
    {
        if (!IsTouched) return;
        if (Direction.X < 0) injector.HoldAction(LeftAction);
        if (Direction.X > 0) injector.HoldAction(RightAction);
        if (Direction.Y < 0) injector.HoldAction(UpAction);
        if (Direction.Y > 0) injector.HoldAction(DownAction);
    }

    /// <inheritdoc />
    public override void Draw(SpriteBatch batch, float opacity)
    {
        float r = RadiusPixels, arm = r * 0.36f;
        var bg = TouchTheme.Fade(TouchTheme.Ink, 0.5f * opacity);
        var edge = TouchTheme.Fade(TouchTheme.Text, 0.45f * opacity);
        batch.FillRect(new Rect(Center.X - r, Center.Y - arm, r * 2, arm * 2), bg);
        batch.FillRect(new Rect(Center.X - arm, Center.Y - r, arm * 2, r * 2), bg);
        batch.DrawRect(new Rect(Center.X - r, Center.Y - arm, r * 2, arm * 2), edge, MathF.Max(1f, 1.5f * Scale));
        batch.DrawRect(new Rect(Center.X - arm, Center.Y - r, arm * 2, r * 2), edge, MathF.Max(1f, 1.5f * Scale));
        for (int i = 0; i < 4; i++)
        {
            var d = i switch { 0 => new Vector2(-1, 0), 1 => new Vector2(1, 0), 2 => new Vector2(0, -1), _ => new Vector2(0, 1) };
            bool lit = IsTouched && ((d.X != 0 && MathF.Sign(Direction.X) == d.X) || (d.Y != 0 && MathF.Sign(Direction.Y) == d.Y));
            var c = Center + d * (r * 0.68f);
            var perp = new Vector2(-d.Y, d.X) * (arm * 0.55f);
            var tip = c + d * (arm * 0.55f);
            var back = c - d * (arm * 0.35f);
            if (lit) batch.FillRect(new Rect(c.X - arm * 0.95f, c.Y - arm * 0.95f, arm * 1.9f, arm * 1.9f), TouchTheme.Fade(Accent, 0.35f * opacity));
            batch.FillTriangle(tip, back + perp, back - perp, TouchTheme.Fade(lit ? Accent : TouchTheme.Text, (lit ? 1f : 0.6f) * opacity));
        }
        batch.FillCircle(Center, arm * 0.45f, TouchTheme.Fade(TouchTheme.Muted, 0.5f * opacity));
    }
}

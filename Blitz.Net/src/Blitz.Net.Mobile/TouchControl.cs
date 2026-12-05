using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Mobile;

/// <summary>Which point of the safe area a control is positioned from.</summary>
public enum ControlAnchor : byte
{
    TopLeft, TopCenter, TopRight,
    MiddleLeft, Center, MiddleRight,
    BottomLeft, BottomCenter, BottomRight,
}

/// <summary>
/// Base class of the on-screen touch controls. A control is placed by an <see cref="Anchor"/> on the safe area plus an
/// <see cref="Offset"/> in device-independent pixels (dips) pointing inwards, so layouts survive rotation, notches and
/// any framebuffer resolution. Each frame the overlay offers new fingers to the controls (<see cref="TryCapture"/>),
/// forwards later phases of captured fingers (<see cref="OnTouch"/>) and lets the control push its state into the
/// input system (<see cref="Inject"/>).
/// </summary>
public abstract class TouchControl
{
    /// <summary>Value of <see cref="TouchId"/> when no finger is captured.</summary>
    public const long NoTouch = long.MinValue;

    /// <summary>Anchor point on the safe area.</summary>
    public ControlAnchor Anchor { get; set; } = ControlAnchor.BottomLeft;

    /// <summary>
    /// Distance from the anchor to the control centre in dips, pointing inwards: for <c>BottomRight</c>, (90, 70) means
    /// 90 dips left of the right edge and 70 dips above the bottom edge. Centre anchors use the sign as given.
    /// </summary>
    public Vector2 Offset { get; set; } = new(100, 100);

    /// <summary>Hidden controls neither draw nor capture fingers.</summary>
    public bool Visible { get; set; } = true;

    /// <summary>Accent colour (defaults to the Blitz amber).</summary>
    public Color Accent { get; set; } = TouchTheme.Amber;

    /// <summary>Centre in framebuffer pixels after the last layout.</summary>
    public Vector2 Center { get; protected set; }

    /// <summary>Framebuffer pixels per dip used by the last layout.</summary>
    public float Scale { get; private set; } = 1f;

    /// <summary>The captured finger, or <see cref="NoTouch"/>.</summary>
    public long TouchId { get; protected set; } = NoTouch;

    /// <summary>True while a finger is captured.</summary>
    public bool IsTouched => TouchId != NoTouch;

    /// <summary>Seconds since the control was last touched; the overlay fades idle controls.</summary>
    public float IdleTime { get; internal set; }

    /// <summary>Places the control. Called every frame by the overlay; cheap.</summary>
    public virtual void Layout(Rect safeArea, float pixelsPerDip)
    {
        Scale = pixelsPerDip;
        Center = AnchorPoint(safeArea, Anchor, Offset * pixelsPerDip);
    }

    /// <summary>Offered a finger that went down this frame; return true to own it until it lifts.</summary>
    public abstract bool TryCapture(in TouchPoint touch);

    /// <summary>A later phase of the captured finger (moved, stationary, ended or canceled).</summary>
    public abstract void OnTouch(in TouchPoint touch);

    /// <summary>Pushes this frame's state (held actions, stick) into the input system.</summary>
    public virtual void Inject(InputInjector injector) { }

    /// <summary>Clears per-frame edge flags; called by the overlay before touches are processed.</summary>
    public virtual void BeginFrame() { }

    /// <summary>Forgets the captured finger (overlay hidden, focus lost).</summary>
    public virtual void Reset() => TouchId = NoTouch;

    /// <summary>Draws the control in screen space. <paramref name="opacity"/> is 0..1.</summary>
    public abstract void Draw(SpriteBatch batch, float opacity);

    /// <summary>The anchor point plus an inward offset.</summary>
    public static Vector2 AnchorPoint(Rect safe, ControlAnchor anchor, Vector2 inwardOffset)
    {
        int col = (int)anchor % 3, row = (int)anchor / 3;
        float x = col switch { 0 => safe.X + inwardOffset.X, 1 => safe.X + safe.Width / 2 + inwardOffset.X, _ => safe.X + safe.Width - inwardOffset.X };
        float y = row switch { 0 => safe.Y + inwardOffset.Y, 1 => safe.Y + safe.Height / 2 + inwardOffset.Y, _ => safe.Y + safe.Height - inwardOffset.Y };
        return new Vector2(x, y);
    }
}

/// <summary>Colours shared by the controls; matches the Blitz.Net gallery design tokens.</summary>
public static class TouchTheme
{
    /// <summary>Amber <c>#FFC400</c>: live / engine.</summary>
    public static readonly Color Amber = new(255, 196, 0);
    /// <summary>Cyan <c>#5EE6D0</c>: code / data.</summary>
    public static readonly Color Cyan = new(94, 230, 208);
    /// <summary>Ink <c>#16132E</c>: surfaces.</summary>
    public static readonly Color Ink = new(22, 19, 46);
    /// <summary>Text <c>#ECEAF7</c>.</summary>
    public static readonly Color Text = new(236, 234, 247);
    /// <summary>Muted <c>#9C97C4</c>.</summary>
    public static readonly Color Muted = new(156, 151, 196);

    /// <summary>Multiplies a colour's alpha.</summary>
    public static Color Fade(Color c, float opacity) => c.WithAlpha((byte)Math.Clamp((int)(c.A * opacity + 0.5f), 0, 255));

    /// <summary>A pixel-crisp text scale for the default bitmap font at the given density.</summary>
    public static float TextScale(float pixelsPerDip) => MathF.Max(1f, MathF.Round(pixelsPerDip * 1.4f));
}

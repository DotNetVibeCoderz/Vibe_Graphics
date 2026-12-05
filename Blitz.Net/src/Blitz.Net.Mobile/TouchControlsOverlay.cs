using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Mobile;

/// <summary>
/// The touch-controls layer of a game: owns the on-screen controls and a <see cref="GestureRecognizer"/>, routes each
/// finger to the control it landed on (fingers that hit no control become gestures), pushes control state into the
/// game's <see cref="InputState"/> and draws everything in screen space on top of the frame.
/// </summary>
/// <example>
/// <code>
/// // In Initialize:
/// _touch = new TouchControlsOverlay();
/// _stick = _touch.Add(new VirtualJoystick());
/// _touch.Add(new TouchButton("JUMP", "jump"));
/// // In Update (first thing):
/// _touch.Update(this, time.Total);
/// // In Draw (last thing):
/// _touch.Draw(Batch, Framebuffer);
/// </code>
/// </example>
public sealed class TouchControlsOverlay
{
    private readonly List<TouchControl> _controls = [];
    private readonly TouchCollector _collector = new();
    private readonly TouchPoint[] _free = new TouchPoint[InputState.MaxTouches + 16];
    private int _freeCount;
    private InputInjector? _injector;
    private double _lastTime = double.NaN;
    private Rect _safe;
    private float _scale = 1f;
    private bool _visible = true;

    /// <summary>Creates an overlay that reads the process-wide <see cref="MobilePlatform.Screen"/>.</summary>
    public TouchControlsOverlay() : this(MobilePlatform.Screen) { }

    /// <summary>Creates an overlay reading safe area and density from <paramref name="screen"/>.</summary>
    public TouchControlsOverlay(ScreenInfo screen) => Screen = screen ?? throw new ArgumentNullException(nameof(screen));

    /// <summary>Safe area and density source.</summary>
    public ScreenInfo Screen { get; }

    /// <summary>The controls, in hit-test order (earlier ones win a finger).</summary>
    public IReadOnlyList<TouchControl> Controls => _controls;

    /// <summary>Recognises gestures from fingers that no control captured.</summary>
    public GestureRecognizer Gestures { get; } = new();

    /// <summary>Recognise gestures at all. Default true.</summary>
    public bool GesturesEnabled { get; set; } = true;

    /// <summary>User size preference on top of the screen density (accessibility). Default 1.</summary>
    public float UiScale { get; set; } = 1f;

    /// <summary>Opacity while a control is in use. Default 0.95.</summary>
    public float ActiveOpacity { get; set; } = 0.95f;

    /// <summary>Opacity of controls nobody touched for <see cref="FadeAfterSeconds"/>. Default 0.55.</summary>
    public float IdleOpacity { get; set; } = 0.55f;

    /// <summary>Idle time before a control fades to <see cref="IdleOpacity"/>. Default 2 s.</summary>
    public float FadeAfterSeconds { get; set; } = 2f;

    /// <summary>Use the mouse as a finger when there are no real touches (desktop / browser testing). Default true.</summary>
    public bool SimulateTouchWithMouse { get => _collector.SimulateWithMouse; set => _collector.SimulateWithMouse = value; }

    /// <summary>Hidden overlays release every control and draw nothing (e.g. when a gamepad is in use).</summary>
    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value) return;
            _visible = value;
            if (!value) ResetAll();
        }
    }

    /// <summary>The safe rectangle used by the last layout, in framebuffer pixels.</summary>
    public Rect SafeRect => _safe;

    /// <summary>Framebuffer pixels per dip used by the last layout (density × <see cref="UiScale"/>).</summary>
    public float PixelsPerDip => _scale;

    /// <summary>The touches gathered for the last update (including the ones the controls captured).</summary>
    public ReadOnlySpan<TouchPoint> LastTouches => _collector.Touches;

    /// <summary>Adds a control and returns it for configuration.</summary>
    public T Add<T>(T control) where T : TouchControl
    {
        ArgumentNullException.ThrowIfNull(control);
        _controls.Add(control);
        return control;
    }

    /// <summary>Removes a control.</summary>
    public bool Remove(TouchControl control)
    {
        control.Reset();
        return _controls.Remove(control);
    }

    /// <summary>
    /// Convenience: reads <paramref name="game"/>'s input (plus optional synthetic touches, e.g. a replay or attract mode),
    /// updates the controls and gestures, and injects the result into <c>game.Input</c>. Call at the start of
    /// <c>Update</c>, or from the host after each tick.
    /// </summary>
    public void Update(Game game, double time, ReadOnlySpan<TouchPoint> extraTouches = default)
    {
        ArgumentNullException.ThrowIfNull(game);
        var touches = _collector.Collect(game.Input, extraTouches);
        if (_injector is null || _injector.Input != game.Input) _injector = new InputInjector(game.Input);
        Update(touches, game.Width, game.Height, time, _injector);
    }

    /// <summary>Core update: lays out for a <paramref name="width"/>×<paramref name="height"/> screen and processes <paramref name="touches"/>.</summary>
    /// <param name="touches">This frame's touches.</param>
    /// <param name="width">Framebuffer width.</param>
    /// <param name="height">Framebuffer height.</param>
    /// <param name="time">Monotonic time in seconds.</param>
    /// <param name="injector">Where to push held actions and the stick, or null to only update the controls.</param>
    public void Update(ReadOnlySpan<TouchPoint> touches, int width, int height, double time, InputInjector? injector)
    {
        float dt = double.IsNaN(_lastTime) ? 0f : (float)Math.Clamp(time - _lastTime, 0, 0.25);
        _lastTime = time;
        Layout(width, height);
        _freeCount = 0;

        if (!_visible)
        {
            injector?.Apply();
            return;
        }

        foreach (var c in _controls) { c.BeginFrame(); c.IdleTime += dt; }

        foreach (ref readonly var t in touches)
        {
            bool owned = false;
            if (t.Phase == TouchPhase.Began)
            {
                foreach (var c in _controls)
                {
                    if (!c.Visible || !c.TryCapture(t)) continue;
                    owned = true;
                    // A finger that went down and up between two frames ends here too.
                    break;
                }
            }
            else
            {
                foreach (var c in _controls)
                {
                    if (c.TouchId != t.Id) continue;
                    c.OnTouch(t);
                    c.IdleTime = 0;
                    owned = true;
                    break;
                }
            }
            if (!owned && _freeCount < _free.Length) _free[_freeCount++] = t;
        }

        if (GesturesEnabled) Gestures.Update(_free.AsSpan(0, _freeCount), time, _scale);

        if (injector is null) return;
        foreach (var c in _controls) if (c.Visible) c.Inject(injector);
        injector.Apply();
    }

    /// <summary>The touches no control captured this frame (the ones fed to the gesture recognizer).</summary>
    public ReadOnlySpan<TouchPoint> UncapturedTouches => _free.AsSpan(0, _freeCount);

    /// <summary>Recomputes control positions for the given framebuffer size. Called by <see cref="Update(Game, double, ReadOnlySpan{TouchPoint})"/>.</summary>
    public void Layout(int width, int height)
    {
        _safe = Screen.GetSafeRect(width, height);
        if (_safe.IsEmpty) _safe = new Rect(0, 0, width, height);
        // Never let controls take more than a sensible share of a tiny framebuffer.
        float density = Screen.PixelsPerDip * (UiScale > 0 ? UiScale : 1f);
        float maxScale = MathF.Min(width, height) / 300f;
        _scale = Math.Clamp(density, 0.25f, MathF.Max(0.25f, maxScale * 1.5f));
        foreach (var c in _controls) c.Layout(_safe, _scale);
    }

    /// <summary>Draws every visible control on <paramref name="target"/> (screen space, after the game's own drawing).</summary>
    public void Draw(SpriteBatch batch, Texture2D target)
    {
        if (!_visible || _controls.Count == 0) return;
        batch.Begin(target);
        foreach (var c in _controls)
        {
            if (!c.Visible) continue;
            float idle = Math.Clamp((c.IdleTime - FadeAfterSeconds) / 0.5f, 0f, 1f);
            float opacity = c.IsTouched ? ActiveOpacity : ActiveOpacity + (IdleOpacity - ActiveOpacity) * idle;
            c.Draw(batch, opacity);
        }
        batch.End();
    }

    /// <summary>Releases every control and forgets all fingers (call when the app returns from the background).</summary>
    public void ResetAll()
    {
        foreach (var c in _controls) c.Reset();
        Gestures.Reset();
        _injector?.ReleaseAll();
    }
}

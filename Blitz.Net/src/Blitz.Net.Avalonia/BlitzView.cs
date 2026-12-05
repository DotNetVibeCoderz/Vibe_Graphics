using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Diagnostics;
using System.Numerics;
using Blitz.Net.Input;

namespace Blitz.Net.Avalonia;

/// <summary>How the game framebuffer is fitted into the control.</summary>
public enum ScaleMode
{
    /// <summary>Uniform scale to fit, letterboxed. Keeps the game's resolution.</summary>
    Fit,
    /// <summary>Largest whole-number scale that fits; crisp pixel art.</summary>
    Integer,
    /// <summary>Non-uniform stretch to fill.</summary>
    Stretch,
    /// <summary>Resizes the game framebuffer to the control size divided by <see cref="BlitzView.PixelScale"/>.</summary>
    Resize,
}

/// <summary>
/// An Avalonia control that runs a Blitz.Net <see cref="Game"/>: it drives the game loop from the
/// compositor's animation frames (vsync-paced), copies the framebuffer into a bitmap (the framebuffer's
/// premultiplied RGBA layout matches Avalonia's, so this is a straight memory copy), and forwards keyboard,
/// mouse and wheel input in framebuffer coordinates. Embed it anywhere — a game window, the editor viewport,
/// the gallery.
/// </summary>
public class BlitzView : Control
{
    public static readonly StyledProperty<Game?> GameProperty = AvaloniaProperty.Register<BlitzView, Game?>(nameof(Game));
    public static readonly StyledProperty<ScaleMode> ScaleModeProperty = AvaloniaProperty.Register<BlitzView, ScaleMode>(nameof(ScaleMode), ScaleMode.Fit);
    public static readonly StyledProperty<bool> IsRunningProperty = AvaloniaProperty.Register<BlitzView, bool>(nameof(IsRunning), true);

    private WriteableBitmap? _bitmap;
    private int _lastVersion = -1;
    private long _lastTimestamp;
    private bool _frameRequested;
    private Rect _destRect;

    static BlitzView()
    {
        FocusableProperty.OverrideDefaultValue<BlitzView>(true);
        AffectsRender<BlitzView>(GameProperty, ScaleModeProperty);
        ClipToBoundsProperty.OverrideDefaultValue<BlitzView>(true);
    }

    public BlitzView()
    {
        RenderOptions.SetBitmapInterpolationMode(this, global::Avalonia.Media.Imaging.BitmapInterpolationMode.None);
    }

    public Game? Game { get => GetValue(GameProperty); set => SetValue(GameProperty, value); }
    public ScaleMode ScaleMode { get => GetValue(ScaleModeProperty); set => SetValue(ScaleModeProperty, value); }
    /// <summary>When false the loop stops ticking (the last frame stays visible).</summary>
    public bool IsRunning { get => GetValue(IsRunningProperty); set => SetValue(IsRunningProperty, value); }
    /// <summary>For <see cref="ScaleMode.Resize"/>: control pixels per game pixel.</summary>
    public int PixelScale { get; set; } = 2;
    /// <summary>Raised after each tick, before the frame is presented (on the UI thread).</summary>
    public event Action<Game>? Ticked;
    /// <summary>Raised when the game calls <see cref="Blitz.Net.Game.Exit"/>.</summary>
    public event Action? ExitRequested;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GameProperty) { _lastVersion = -1; _lastTimestamp = 0; RequestFrame(); }
        if (change.Property == IsRunningProperty && IsRunning) { _lastTimestamp = 0; RequestFrame(); }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lastTimestamp = 0;
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Game?.Input.ReleaseAll();
    }

    private void RequestFrame()
    {
        if (_frameRequested || VisualRoot == null) return;
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        _frameRequested = true;
        top.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan _)
    {
        _frameRequested = false;
        var game = Game;
        if (game == null || VisualRoot == null) return;
        if (IsRunning)
        {
            long now = Stopwatch.GetTimestamp();
            double dt = _lastTimestamp == 0 ? 1.0 / 60 : Stopwatch.GetElapsedTime(_lastTimestamp, now).TotalSeconds;
            _lastTimestamp = now;
            if (ScaleMode == ScaleMode.Resize && Bounds.Width > 0)
                game.Resize(Math.Max(16, (int)(Bounds.Width / PixelScale)), Math.Max(16, (int)(Bounds.Height / PixelScale)));
            game.Tick(dt);
            Ticked?.Invoke(game);
            if (game.ExitRequested) { ExitRequested?.Invoke(); return; }
        }
        InvalidateVisual();
        if (IsRunning) RequestFrame();
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
        var game = Game;
        if (game == null) return;
        var fb = game.Framebuffer;
        if (_bitmap == null || _bitmap.PixelSize.Width != fb.Width || _bitmap.PixelSize.Height != fb.Height)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(fb.Width, fb.Height), new global::Avalonia.Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
            _lastVersion = -1;
        }
        if (_lastVersion != fb.Version)
        {
            using var locked = _bitmap.Lock();
            unsafe
            {
                fixed (uint* src = fb.Pixels)
                {
                    long rowBytes = fb.Width * 4L;
                    for (int y = 0; y < fb.Height; y++)
                        Buffer.MemoryCopy(src + (long)y * fb.Width, (byte*)locked.Address + (long)y * locked.RowBytes, locked.RowBytes, rowBytes);
                }
            }
            _lastVersion = fb.Version;
        }
        _destRect = ComputeDestination(fb.Width, fb.Height);
        context.DrawImage(_bitmap, new Rect(0, 0, fb.Width, fb.Height), _destRect);
    }

    private Rect ComputeDestination(int w, int h)
    {
        double bw = Bounds.Width, bh = Bounds.Height;
        switch (ScaleMode)
        {
            case ScaleMode.Stretch:
            case ScaleMode.Resize:
                return new Rect(0, 0, bw, bh);
            case ScaleMode.Integer:
            {
                double s = Math.Max(1, Math.Floor(Math.Min(bw / w, bh / h)));
                if (s * w > bw || s * h > bh) s = Math.Min(bw / w, bh / h);
                return new Rect((bw - w * s) / 2, (bh - h * s) / 2, w * s, h * s);
            }
            default:
            {
                double s = Math.Min(bw / w, bh / h);
                return new Rect((bw - w * s) / 2, (bh - h * s) / 2, w * s, h * s);
            }
        }
    }

    /// <summary>Converts a point in control coordinates to framebuffer pixels.</summary>
    public Vector2 ToFramebuffer(Point p)
    {
        var game = Game;
        if (game == null || _destRect.Width <= 0) return default;
        return new Vector2(
            (float)((p.X - _destRect.X) / _destRect.Width * game.Framebuffer.Width),
            (float)((p.Y - _destRect.Y) / _destRect.Height * game.Framebuffer.Height));
    }

    // -------------------------------------------------------------------- input

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var k = KeyMapper.Map(e.Key);
        if (k != Keys.None && Game != null) { Game.Input.SetKey(k, true); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        var k = KeyMapper.Map(e.Key);
        if (k != Keys.None && Game != null) { Game.Input.SetKey(k, false); e.Handled = true; }
        base.OnKeyUp(e);
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (e.Text != null) Game?.Input.AddText(e.Text);
        base.OnTextInput(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Touch)
        {
            // Touch moves arrive only while the finger is down; the first finger also drives the mouse (InputState.TouchEmulatesMouse).
            Game?.Input.TouchMove(e.Pointer.Id, ToFramebuffer(e.GetPosition(this)));
            e.Handled = true;
            base.OnPointerMoved(e);
            return;
        }
        Game?.Input.SetMousePosition(ToFramebuffer(e.GetPosition(this)));
        base.OnPointerMoved(e);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var game = Game;
        if (game != null && e.Pointer.Type == PointerType.Touch)
        {
            // Multi-touch: every finger keeps its Avalonia pointer id for its whole life (mobile and Windows touch screens).
            e.Pointer.Capture(this);
            game.Input.TouchDown(e.Pointer.Id, ToFramebuffer(e.GetPosition(this)));
            e.Handled = true;
        }
        else if (game != null)
        {
            var pt = e.GetCurrentPoint(this);
            game.Input.SetMousePosition(ToFramebuffer(pt.Position));
            if (pt.Properties.IsLeftButtonPressed) game.Input.SetMouseButton(Blitz.Net.Input.MouseButton.Left, true);
            if (pt.Properties.IsRightButtonPressed) game.Input.SetMouseButton(Blitz.Net.Input.MouseButton.Right, true);
            if (pt.Properties.IsMiddleButtonPressed) game.Input.SetMouseButton(Blitz.Net.Input.MouseButton.Middle, true);
        }
        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var game = Game;
        if (game != null && e.Pointer.Type == PointerType.Touch)
        {
            game.Input.TouchUp(e.Pointer.Id, ToFramebuffer(e.GetPosition(this)));
            e.Handled = true;
        }
        else if (game != null)
        {
            var b = e.InitialPressMouseButton;
            if (b == global::Avalonia.Input.MouseButton.Left) game.Input.SetMouseButton(Blitz.Net.Input.MouseButton.Left, false);
            if (b == global::Avalonia.Input.MouseButton.Right) game.Input.SetMouseButton(Blitz.Net.Input.MouseButton.Right, false);
            if (b == global::Avalonia.Input.MouseButton.Middle) game.Input.SetMouseButton(Blitz.Net.Input.MouseButton.Middle, false);
        }
        base.OnPointerReleased(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        // Fires after a normal release too; TouchCancel ignores ids that already ended.
        if (e.Pointer.Type == PointerType.Touch) Game?.Input.TouchCancel(e.Pointer.Id);
        base.OnPointerCaptureLost(e);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        Game?.Input.AddWheel((float)e.Delta.Y);
        base.OnPointerWheelChanged(e);
    }

    protected override void OnLostFocus(global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        Game?.Input.ReleaseAll();
        base.OnLostFocus(e);
    }
}

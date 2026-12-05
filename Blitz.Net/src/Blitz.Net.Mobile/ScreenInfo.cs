using Blitz.Net.Mathematics;

namespace Blitz.Net.Mobile;

/// <summary>
/// Screen edges covered by notches, rounded corners, the status bar or the home indicator, in framebuffer pixels.
/// Keep interactive controls and important HUD inside the safe rectangle.
/// </summary>
public readonly record struct SafeAreaInsets(float Left, float Top, float Right, float Bottom)
{
    /// <summary>No insets (desktop, browser, headless).</summary>
    public static readonly SafeAreaInsets None = default;

    /// <summary>The rectangle left after removing the insets from a <paramref name="width"/>×<paramref name="height"/> screen.</summary>
    public Rect Apply(float width, float height) =>
        new(Left, Top, MathF.Max(0, width - Left - Right), MathF.Max(0, height - Top - Bottom));
}

/// <summary>Screen orientation, derived from the framebuffer aspect.</summary>
public enum ScreenOrientation : byte
{
    /// <summary>Wider than tall (or square).</summary>
    Landscape,
    /// <summary>Taller than wide.</summary>
    Portrait,
}

/// <summary>
/// What the host knows about the physical screen, expressed in the game's framebuffer pixels: safe-area insets,
/// density (framebuffer pixels per device-independent pixel) and orientation. Mobile hosts update it on every layout
/// change (rotation, split screen, resolution change); desktop and browser leave the defaults, which are sensible.
/// </summary>
public sealed class ScreenInfo
{
    /// <summary>Current safe-area insets in framebuffer pixels.</summary>
    public SafeAreaInsets SafeArea { get; private set; }

    /// <summary>
    /// Framebuffer pixels per device-independent pixel (Android dp / iOS point). Touch controls are sized in dips so a
    /// joystick has the same physical size on every phone, whatever the game's logical resolution. Default 1.
    /// </summary>
    public float PixelsPerDip { get; private set; } = 1f;

    /// <summary>Framebuffer width at the last update (0 until a host reports).</summary>
    public int Width { get; private set; }

    /// <summary>Framebuffer height at the last update (0 until a host reports).</summary>
    public int Height { get; private set; }

    /// <summary>Orientation at the last update.</summary>
    public ScreenOrientation Orientation => Height > Width ? ScreenOrientation.Portrait : ScreenOrientation.Landscape;

    /// <summary>Incremented on every change, so per-frame code can detect changes without subscribing.</summary>
    public int Version { get; private set; }

    /// <summary>Raised (on the host's UI thread) when any value changes.</summary>
    public event Action<ScreenInfo>? Changed;

    /// <summary>Called by hosts. Raises <see cref="Changed"/> only when something actually changed.</summary>
    public void Update(int width, int height, SafeAreaInsets safeArea, float pixelsPerDip)
    {
        pixelsPerDip = float.IsFinite(pixelsPerDip) && pixelsPerDip > 0 ? pixelsPerDip : 1f;
        if (width == Width && height == Height && safeArea == SafeArea && MathF.Abs(pixelsPerDip - PixelsPerDip) < 1e-4f) return;
        Width = width;
        Height = height;
        SafeArea = safeArea;
        PixelsPerDip = pixelsPerDip;
        Version++;
        Changed?.Invoke(this);
    }

    /// <summary>The safe rectangle for a framebuffer of the given size (insets clamped to it).</summary>
    public Rect GetSafeRect(int width, int height) => SafeArea.Apply(width, height);
}

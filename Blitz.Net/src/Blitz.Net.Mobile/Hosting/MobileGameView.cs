// Shared Avalonia glue for the Android and iOS hosts. This file is linked into Blitz.Net.Android and Blitz.Net.iOS
// (it is excluded from the platform-neutral Blitz.Net.Mobile library, which must not depend on Avalonia).
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Blitz.Net.Avalonia;
using Blitz.Net.Graphics;

namespace Blitz.Net.Mobile.Hosting;

/// <summary>
/// A full-screen game view for phones and tablets: hosts a <see cref="BlitzView"/>, goes edge-to-edge with the system
/// bars hidden, reports safe-area insets, density and orientation to <see cref="MobilePlatform.Screen"/> in framebuffer
/// pixels, pauses the loop in the background (<see cref="MobilePlatform.Lifecycle"/>) and can draw a
/// <see cref="TouchControlsOverlay"/> on top of any game, including games that know nothing about touch.
/// </summary>
public class MobileGameView : Panel
{
    private readonly SpriteBatch _overlayBatch = new(256);
    private IInsetsManager? _insets;
    private IActivatableLifetime? _activatable;
    private bool _subscribed;

    /// <summary>Creates the view.</summary>
    public MobileGameView()
    {
        View = new BlitzView { ScaleMode = ScaleMode.Fit };
        Children.Add(View);
        View.Ticked += OnTicked;
        MobilePlatform.IsMobileHost = true;
    }

    /// <summary>The inner game control.</summary>
    public BlitzView View { get; }

    /// <summary>The running game.</summary>
    public Game? Game { get => View.Game; set { Overlay?.ResetAll(); View.Game = value; } }

    /// <summary>
    /// Optional touch controls drawn and processed after each tick, for games that do not create their own overlay.
    /// Their actions reach the game one frame later through <see cref="InputInjector"/>.
    /// </summary>
    public TouchControlsOverlay? Overlay { get; set; }

    /// <summary>Hide the status and navigation bars (immersive). Default true.</summary>
    public bool HideSystemBars { get; set; } = true;

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var top = TopLevel.GetTopLevel(this);
        _insets = top?.InsetsManager;
        if (_insets != null)
        {
#pragma warning disable CS0618 // DisplayEdgeToEdgePreference is the newer spelling; this works on every 11.x
            _insets.DisplayEdgeToEdge = true;
#pragma warning restore CS0618
            if (HideSystemBars) _insets.IsSystemBarVisible = false;
            _insets.SafeAreaChanged += OnSafeAreaChanged;
        }
        if (!_subscribed)
        {
            _subscribed = true;
            MobilePlatform.Lifecycle.EnteredBackground += OnBackground;
            MobilePlatform.Lifecycle.EnteredForeground += OnForeground;
            _activatable = global::Avalonia.Application.Current?.TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime;
            if (_activatable != null)
            {
                _activatable.Activated += OnActivated;
                _activatable.Deactivated += OnDeactivated;
            }
        }
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_insets != null) _insets.SafeAreaChanged -= OnSafeAreaChanged;
        _insets = null;
        if (_subscribed)
        {
            _subscribed = false;
            MobilePlatform.Lifecycle.EnteredBackground -= OnBackground;
            MobilePlatform.Lifecycle.EnteredForeground -= OnForeground;
            if (_activatable != null)
            {
                _activatable.Activated -= OnActivated;
                _activatable.Deactivated -= OnDeactivated;
                _activatable = null;
            }
        }
    }

    private void OnActivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind == ActivationKind.Background) MobilePlatform.Lifecycle.NotifyEnteredForeground();
    }

    private void OnDeactivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind == ActivationKind.Background) MobilePlatform.Lifecycle.NotifyEnteredBackground();
    }

    private void OnBackground()
    {
        View.IsRunning = false; // no ticks, no battery drain; the last frame stays on screen
        View.Game?.Input.ReleaseAll();
        Overlay?.ResetAll();
    }

    private void OnForeground()
    {
        View.IsRunning = true; // BlitzView restarts its clock, so there is no catch-up burst
        if (HideSystemBars && _insets != null) _insets.IsSystemBarVisible = false;
    }

    private void OnSafeAreaChanged(object? sender, SafeAreaChangedArgs e) => UpdateScreen();

    private void OnTicked(Game game)
    {
        UpdateScreen();
        var overlay = Overlay;
        if (overlay == null) return;
        overlay.Update(game, game.TotalTime);
        overlay.Draw(_overlayBatch, game.Framebuffer);
    }

    /// <summary>Maps the safe area and density from control space to framebuffer pixels.</summary>
    private void UpdateScreen()
    {
        var game = View.Game;
        if (game == null || View.Bounds.Width <= 0) return;
        var pad = _insets?.SafeAreaPadding ?? default;
        double w = View.Bounds.Width, h = View.Bounds.Height;
        var tl = View.ToFramebuffer(new Point(pad.Left, pad.Top));
        var br = View.ToFramebuffer(new Point(w - pad.Right, h - pad.Bottom));
        var one = View.ToFramebuffer(new Point(1, 0)) - View.ToFramebuffer(new Point(0, 0));
        int fw = game.Width, fh = game.Height;
        // Only the part of an inset that overlaps the (letterboxed) game image matters.
        var safe = new SafeAreaInsets(
            Math.Clamp(tl.X, 0, fw), Math.Clamp(tl.Y, 0, fh),
            Math.Clamp(fw - br.X, 0, fw), Math.Clamp(fh - br.Y, 0, fh));
        MobilePlatform.Screen.Update(fw, fh, safe, one.X > 0 ? one.X : 1f);
    }
}

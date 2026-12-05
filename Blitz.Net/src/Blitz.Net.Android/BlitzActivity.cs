using Android.OS;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using Blitz.Net.Mobile;

namespace Blitz.Net.Android;

/// <summary>
/// Base main activity for Blitz.Net games on Android. Adds what games need on top of Avalonia's activity: immersive
/// full screen (system bars hidden, swipe to peek), drawing under display cutouts, the screen kept awake while playing,
/// and app-lifecycle notifications (<see cref="MobilePlatform.Lifecycle"/>) that pause the game loop and audio when the
/// app leaves the screen.
/// </summary>
/// <typeparam name="TApp">The Avalonia application.</typeparam>
/// <example>
/// <code>
/// [Activity(MainLauncher = true, Theme = "@style/BlitzTheme", ScreenOrientation = ScreenOrientation.SensorLandscape,
///     ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize)]
/// public sealed class MainActivity : BlitzActivity&lt;App&gt; { }
/// </code>
/// </example>
public abstract class BlitzActivity<TApp> : AvaloniaMainActivity<TApp> where TApp : global::Avalonia.Application, new()
{
    /// <summary>Keep the screen on while the activity is visible. Default true.</summary>
    protected virtual bool KeepScreenOn => true;

    /// <summary>Hide the status and navigation bars. Default true.</summary>
    protected virtual bool UseImmersiveMode => true;

    /// <inheritdoc />
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        MobilePlatform.IsMobileHost = true;
        if (KeepScreenOn) Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        if (Window?.Attributes is { } attrs && OperatingSystem.IsAndroidVersionAtLeast(28))
        {
            attrs.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
            Window.Attributes = attrs;
        }
        ApplyImmersive();
    }

    /// <inheritdoc />
    protected override void OnResume()
    {
        base.OnResume();
        ApplyImmersive();
        MobilePlatform.Lifecycle.NotifyEnteredForeground();
    }

    /// <inheritdoc />
    protected override void OnPause()
    {
        MobilePlatform.Lifecycle.NotifyEnteredBackground();
        base.OnPause();
    }

    /// <inheritdoc />
    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) ApplyImmersive(); // bars come back after dialogs and the app switcher
    }

    private void ApplyImmersive()
    {
        if (!UseImmersiveMode || Window is not { } window) return;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
#pragma warning disable CA1422 // edge-to-edge is the default from API 35; still needed on 30-34
            window.SetDecorFitsSystemWindows(false);
#pragma warning restore CA1422
            if (window.InsetsController is { } c)
            {
                c.Hide(WindowInsets.Type.SystemBars());
                c.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
            }
        }
        else
        {
#pragma warning disable CA1422, CS0618 // the pre-API-30 path
            window.DecorView.SystemUiFlags = SystemUiFlags.ImmersiveSticky | SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation
                | SystemUiFlags.LayoutFullscreen | SystemUiFlags.LayoutHideNavigation | SystemUiFlags.LayoutStable;
#pragma warning restore CA1422, CS0618
        }
    }
}

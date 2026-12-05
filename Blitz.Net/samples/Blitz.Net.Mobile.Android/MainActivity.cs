using Android.App;
using Android.Content.PM;
using Avalonia;
using Blitz.Net.Android;

namespace Blitz.Net.Mobile.Gallery;

/// <summary>
/// Entry point. BlitzActivity adds immersive full screen, keep-awake and pause-on-background to Avalonia's activity.
/// Logcat tag "BlitzGallery" reports start-up (used by the CI emulator smoke test).
/// </summary>
[Activity(Label = "Blitz.Net Gallery", Theme = "@style/BlitzTheme", Icon = "@drawable/icon", MainLauncher = true,
    Name = "com.gravicode.blitznet.gallery.MainActivity",
    ScreenOrientation = global::Android.Content.PM.ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Density)]
public sealed class MainActivity : BlitzActivity<App>
{
    protected override void OnCreate(global::Android.OS.Bundle? savedInstanceState)
    {
        // Before base.OnCreate: that is where Avalonia builds the app and its main view.
        App.StartDemo = Intent?.GetStringExtra("demo");
        App.AudioFactory = mixer => AndroidAudioOutput.CreateOrFallback(mixer);
        base.OnCreate(savedInstanceState);
        // Registered after Avalonia's own callback, so it runs first: back leaves a demo, then backgrounds the app.
        OnBackPressedDispatcher.AddCallback(this, new BackCallback(this));
    }

    // Avalonia's view consumes the hardware BACK key before the dispatcher sees it, so intercept it here first.
    public override bool DispatchKeyEvent(global::Android.Views.KeyEvent? e)
    {
        if (e?.KeyCode == global::Android.Views.Keycode.Back && GalleryView.Current is { } gallery)
        {
            if (e.Action == global::Android.Views.KeyEventActions.Down && gallery.IsPlaying) { _consumedDown = true; return true; }
            if (e.Action == global::Android.Views.KeyEventActions.Up && _consumedDown) { _consumedDown = false; gallery.TryGoBack(); return true; }
        }
        return base.DispatchKeyEvent(e);
    }

    private bool _consumedDown;

    private sealed class BackCallback(Activity activity) : AndroidX.Activity.OnBackPressedCallback(true)
    {
        public override void HandleOnBackPressed()
        {
            if (GalleryView.Current?.TryGoBack() != true) activity.MoveTaskToBack(true);
        }
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => base.CustomizeAppBuilder(builder).WithInterFont();
}

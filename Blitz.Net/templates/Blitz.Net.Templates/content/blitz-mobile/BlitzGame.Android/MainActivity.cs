using Android.App;
using Android.Content.PM;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Blitz.Net.Android;
using Blitz.Net.Mobile.Hosting;

namespace BlitzGame.Android;

/// <summary>Avalonia app: one full-screen MobileGameView running the shared game.</summary>
public sealed class App : Avalonia.Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new MobileGameView { Game = new MainGame() };
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>BlitzActivity: immersive full screen, screen kept awake, game and audio paused in the background.</summary>
[Activity(Label = "BlitzGame", Theme = "@style/BlitzTheme", MainLauncher = true,
    ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.Density)]
public sealed class MainActivity : BlitzActivity<App>
{
}

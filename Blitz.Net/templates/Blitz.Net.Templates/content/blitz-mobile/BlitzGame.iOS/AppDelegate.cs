using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.iOS;
using Avalonia.Themes.Fluent;
using Blitz.Net.iOS;
using Blitz.Net.Mobile.Hosting;
using Foundation;
using UIKit;

namespace BlitzGame.iOS;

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

[Register("AppDelegate")]
public partial class AppDelegate : AvaloniaAppDelegate<App>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        BlitzIOS.ConfigureForGames(); // keep the screen awake, pause in the background
        return base.CustomizeAppBuilder(builder);
    }
}

public static class Program
{
    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));
}

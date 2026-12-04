using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Themes.Fluent;

namespace Blitz.Net.Avalonia;

/// <summary>Window options for <see cref="BlitzDesktop.Run"/>.</summary>
public sealed record DesktopOptions
{
    /// <summary>Initial window size as a multiple of the game resolution.</summary>
    public int WindowScale { get; init; } = 2;
    public ScaleMode ScaleMode { get; init; } = ScaleMode.Fit;
    public bool Fullscreen { get; init; }
    public bool Resizable { get; init; } = true;
    /// <summary>F11 toggles fullscreen, Alt+F4/Escape handling is left to the game.</summary>
    public bool F11Fullscreen { get; init; } = true;
}

/// <summary>
/// One-line desktop entry point: <c>BlitzDesktop.Run(() =&gt; new MyGame(), args);</c> opens a window running
/// the game on Windows, Linux and macOS. Compatible with Native AOT publishing.
/// </summary>
public static class BlitzDesktop
{
    public static int Run(Func<Game> createGame, string[]? args = null, DesktopOptions? options = null)
    {
        options ??= new DesktopOptions();
        return AppBuilder.Configure(() => new GameApp(createGame, options))
            .UsePlatformDetect()
            .WithInterFont()
            .StartWithClassicDesktopLifetime(args ?? []);
    }

    /// <summary>Creates a window hosting the game (for apps that already run Avalonia).</summary>
    public static Window CreateWindow(Game game, DesktopOptions? options = null)
    {
        options ??= new DesktopOptions();
        var view = new BlitzView { Game = game, ScaleMode = options.ScaleMode };
        var window = new Window
        {
            Title = game.Settings.Title,
            Width = game.Settings.Width * options.WindowScale,
            Height = game.Settings.Height * options.WindowScale,
            CanResize = options.Resizable,
            Background = Brushes.Black,
            Content = view,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            WindowState = options.Fullscreen ? WindowState.FullScreen : WindowState.Normal,
        };
        view.ExitRequested += window.Close;
        if (options.F11Fullscreen)
            window.KeyDown += (_, e) =>
            {
                if (e.Key == global::Avalonia.Input.Key.F11)
                    window.WindowState = window.WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;
            };
        window.Opened += (_, _) => view.Focus();
        window.Closed += (_, _) => game.Dispose();
        return window;
    }

    private sealed class GameApp(Func<Game> createGame, DesktopOptions options) : Application
    {
        public override void Initialize()
        {
            Styles.Add(new FluentTheme());
            RequestedThemeVariant = global::Avalonia.Styling.ThemeVariant.Dark;
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.MainWindow = CreateWindow(createGame(), options);
            base.OnFrameworkInitializationCompleted();
        }
    }
}

using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Blitz.Net.Audio;
using Application = Avalonia.Application;

namespace Blitz.Net.Mobile.Gallery;

/// <summary>The Avalonia application shared by the Android and iOS gallery apps (single-view lifetime).</summary>
public sealed class App : Application
{
    /// <summary>Set by the platform head: opens the speakers for a demo mixer (AudioTrack on Android, AVAudioEngine on iOS).</summary>
    public static Func<AudioMixer, IAudioOutput>? AudioFactory { get; set; }

    /// <summary>Demo to open directly (Android: <c>am start ... --es demo touch</c>), or null for the picker.</summary>
    public static string? StartDemo { get; set; }

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
        Resources["SystemAccentColor"] = Tokens.Amber;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new GalleryView(StartDemo);
        base.OnFrameworkInitializationCompleted();
    }
}

using Avalonia;
using Avalonia.iOS;
using Blitz.Net.iOS;
using Foundation;
using UIKit;

namespace Blitz.Net.Mobile.Gallery;

/// <summary>Avalonia app delegate: keeps the screen awake, wires lifecycle and AVAudioEngine output.</summary>
[Register("AppDelegate")]
public partial class AppDelegate : AvaloniaAppDelegate<App>
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        App.AudioFactory = mixer => AppleAudioOutput.CreateOrFallback(mixer);
        BlitzIOS.ConfigureForGames();
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }
}

/// <summary>Process entry point.</summary>
public static class Program
{
    public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));
}

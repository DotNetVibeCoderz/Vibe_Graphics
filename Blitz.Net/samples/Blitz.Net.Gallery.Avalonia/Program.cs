using Avalonia;

namespace Blitz.Net.Gallery;

internal static class Program
{
    /// <summary>
    /// Blitz.Net Game &amp; Animation Gallery. Pass <c>--capture DIR</c> to render every demo page to PNG and exit
    /// (that is how the documentation screenshots are produced), and <c>--demo ID</c> to open a demo directly.
    /// </summary>
    [STAThread]
    public static int Main(string[] args) =>
        AppBuilder.Configure(() => new App(args)).UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
}

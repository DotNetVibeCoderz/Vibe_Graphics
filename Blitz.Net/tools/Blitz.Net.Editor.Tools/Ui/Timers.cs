using Avalonia.Threading;

namespace Blitz.Net.Editor.Tools.Ui;

/// <summary>Timer helper. (Avalonia's DispatcherTimer(interval, priority, callback) constructor starts the timer at once; this one does not.)</summary>
internal static class Timers
{
    public static DispatcherTimer Create(int milliseconds, DispatcherPriority priority, Action tick)
    {
        var t = new DispatcherTimer(priority) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        t.Tick += (_, _) => tick();
        return t;
    }
}

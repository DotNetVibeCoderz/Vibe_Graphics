using Blitz.Net.Mobile;
using UIKit;

namespace Blitz.Net.iOS;

/// <summary>
/// iOS integration for Blitz.Net games. Call <see cref="ConfigureForGames"/> once from the app delegate. The status bar
/// is hidden by <see cref="Blitz.Net.Mobile.Hosting.MobileGameView"/> (Avalonia's insets manager); set
/// <c>UIStatusBarHidden</c> and <c>UIViewControllerBasedStatusBarAppearance=false</c> in Info.plist so it is hidden from
/// launch too.
/// </summary>
public static class BlitzIOS
{
    /// <summary>
    /// Keeps the screen awake while the app is in the foreground and forwards background / foreground notifications to
    /// <see cref="MobilePlatform.Lifecycle"/> (pausing the game loop and audio).
    /// </summary>
    public static void ConfigureForGames(bool keepScreenOn = true)
    {
        MobilePlatform.IsMobileHost = true;
        UIApplication.SharedApplication.IdleTimerDisabled = keepScreenOn;
        UIApplication.Notifications.ObserveDidEnterBackground((_, _) =>
        {
            UIApplication.SharedApplication.IdleTimerDisabled = false;
            MobilePlatform.Lifecycle.NotifyEnteredBackground();
        });
        UIApplication.Notifications.ObserveWillEnterForeground((_, _) =>
        {
            UIApplication.SharedApplication.IdleTimerDisabled = keepScreenOn;
            MobilePlatform.Lifecycle.NotifyEnteredForeground();
        });
    }
}

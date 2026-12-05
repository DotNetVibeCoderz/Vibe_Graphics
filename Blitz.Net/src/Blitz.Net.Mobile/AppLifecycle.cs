using Blitz.Net.Audio;

namespace Blitz.Net.Mobile;

/// <summary>
/// Foreground / background state of a mobile app. The Android and iOS hosts call <see cref="NotifyEnteredBackground"/>
/// and <see cref="NotifyEnteredForeground"/>; games subscribe to the events to save progress or show a pause menu.
/// Tracked audio outputs are stopped in the background and restarted in the foreground, so a backgrounded game never
/// keeps the audio hardware (and the battery) busy.
/// </summary>
public sealed class AppLifecycle
{
    private readonly List<(IAudioOutput Output, AudioMixer Mixer)> _audio = [];
    private readonly Lock _lock = new();

    /// <summary>True while the app is not visible to the user.</summary>
    public bool IsInBackground { get; private set; }

    /// <summary>Raised once when the app goes to the background (home button, app switcher, incoming call).</summary>
    public event Action? EnteredBackground;

    /// <summary>Raised once when the app becomes visible again.</summary>
    public event Action? EnteredForeground;

    /// <summary>Stops <paramref name="output"/> in the background and restarts it with <paramref name="mixer"/> in the foreground.</summary>
    public void TrackAudio(IAudioOutput output, AudioMixer mixer)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(mixer);
        lock (_lock)
        {
            for (int i = 0; i < _audio.Count; i++) if (ReferenceEquals(_audio[i].Output, output)) { _audio[i] = (output, mixer); return; }
            _audio.Add((output, mixer));
        }
    }

    /// <summary>Stops tracking <paramref name="output"/> (call before disposing it).</summary>
    public void UntrackAudio(IAudioOutput output)
    {
        lock (_lock) _audio.RemoveAll(a => ReferenceEquals(a.Output, output));
    }

    /// <summary>Host callback: the app left the screen. Idempotent.</summary>
    public void NotifyEnteredBackground()
    {
        lock (_lock)
        {
            if (IsInBackground) return;
            IsInBackground = true;
            foreach (var (output, _) in _audio)
                try { output.Stop(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[Blitz.Net.Mobile] audio stop failed: " + ex.Message); }
        }
        EnteredBackground?.Invoke();
    }

    /// <summary>Host callback: the app is visible again. Idempotent.</summary>
    public void NotifyEnteredForeground()
    {
        lock (_lock)
        {
            if (!IsInBackground) return;
            IsInBackground = false;
            foreach (var (output, mixer) in _audio)
                try { if (!output.IsRunning) output.Start(mixer); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine("[Blitz.Net.Mobile] audio restart failed: " + ex.Message); }
        }
        EnteredForeground?.Invoke();
    }
}

/// <summary>
/// Process-wide mobile services, shared by the host (which writes them) and the game (which reads them). There is one
/// screen and one app life cycle per process, so static access keeps game code free of host plumbing.
/// </summary>
public static class MobilePlatform
{
    /// <summary>Safe area, density and orientation of the game view.</summary>
    public static ScreenInfo Screen { get; } = new();

    /// <summary>Foreground / background state and audio pause handling.</summary>
    public static AppLifecycle Lifecycle { get; } = new();

    /// <summary>True when running inside the Android or iOS host (set by the host). Games can use it to show touch controls by default.</summary>
    public static bool IsMobileHost { get; set; }
}

using System.Runtime.InteropServices;
using Blitz.Net.Steam.Native;

namespace Blitz.Net.Steam;

/// <summary>Options for <see cref="SteamPlatform.TryInit"/>.</summary>
public sealed class SteamInitOptions
{
    /// <summary>
    /// When the game is not launched by Steam, set the <c>SteamAppId</c> environment variable for this process so the
    /// API knows which app to run as (what <c>steam_appid.txt</c> does during development). Default true.
    /// </summary>
    public bool SetAppIdEnvironment { get; init; } = true;

    /// <summary>
    /// Call <c>SteamAPI_RestartAppIfNecessary</c> first: when it returns true the game was not launched through Steam
    /// and Steam is relaunching it, so the caller should exit. Reported via <see cref="SteamPlatform.RestartRequested"/>.
    /// Default false (development friendly).
    /// </summary>
    public bool RestartThroughSteamIfNecessary { get; init; }

    /// <summary>Set up Steam Datagram Relay access early (hides the first-connection delay). Default true.</summary>
    public bool InitRelayNetworkAccess { get; init; } = true;
}

/// <summary>
/// Entry point of the Steam integration. <see cref="TryInit"/> never throws and never returns null: when the Steam
/// library or client is missing you get an offline implementation whose operations are harmless no-ops, so the same
/// game code runs on Steam, on other stores and in CI.
/// </summary>
/// <example>
/// <code>
/// using var steam = SteamPlatform.TryInit(480); // 480 = Spacewar, Valve's public test app
/// Console.WriteLine(steam.IsAvailable ? $"Hi {steam.User.PersonaName}" : $"Steam off: {steam.StatusMessage}");
/// steam.Stats.UnlockAchievement("ACH_WIN_ONE_GAME");
/// steam.Stats.StoreStats();
/// // every frame:
/// steam.RunCallbacks();
/// </code>
/// </example>
public static class SteamPlatform
{
    private static ISteamPlatform? s_current;

    /// <summary>The file the game must ship next to its executable for Steam support on this OS.</summary>
    public static string RequiredLibraryFileName => SteamNative.PlatformLibraryName;

    /// <summary>True when the last <see cref="TryInit"/> asked to relaunch through Steam (exit the game).</summary>
    public static bool RestartRequested { get; private set; }

    /// <summary>Initialises Steam, returning a live platform or an offline fallback (check <see cref="ISteamPlatform.IsAvailable"/>).</summary>
    public static ISteamPlatform TryInit(uint appId, SteamInitOptions? options = null)
    {
        options ??= new SteamInitOptions();
        if (s_current is { IsAvailable: true } live && live.AppId == appId) return live; // SteamAPI is process-wide
        if (!SteamNative.TryLoad(out _))
            return new OfflineSteamPlatform(appId, SteamInitResult.LibraryNotFound,
                $"{SteamNative.PlatformLibraryName} not found. Copy it from the Steamworks SDK (redistributable_bin) next to the game executable.");
        try
        {
            if (options.RestartThroughSteamIfNecessary && SteamNative.RestartAppIfNecessary(appId))
            {
                RestartRequested = true;
                return new OfflineSteamPlatform(appId, SteamInitResult.Failed, "Relaunching through Steam; exit now.");
            }
            if (options.SetAppIdEnvironment && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SteamAppId")))
            {
                Environment.SetEnvironmentVariable("SteamAppId", appId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                Environment.SetEnvironmentVariable("SteamGameId", appId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            var platform = NativeSteamPlatform.Create(appId, options);
            if (platform.IsAvailable) s_current = platform;
            return platform;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or MarshalDirectiveException)
        {
            return new OfflineSteamPlatform(appId, SteamInitResult.IncompatibleLibrary, $"Steam API library is not compatible: {ex.Message}");
        }
    }

    /// <summary>Creates the offline (no Steam) implementation directly.</summary>
    public static ISteamPlatform Offline(uint appId = 0, string reason = "Steam disabled") => new OfflineSteamPlatform(appId, SteamInitResult.Failed, reason);
}

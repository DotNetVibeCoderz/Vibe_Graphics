namespace Blitz.Net.Steam;

/// <summary>Outcome of <see cref="SteamPlatform.TryInit"/>.</summary>
public enum SteamInitResult
{
    /// <summary>Connected to the running Steam client.</summary>
    Ok = 0,
    /// <summary>The Steam API reported a generic failure.</summary>
    Failed = 1,
    /// <summary>Steam is not running (or not logged in).</summary>
    NoSteamClient = 2,
    /// <summary>The Steam client is older than the steam_api library the game ships.</summary>
    VersionMismatch = 3,
    /// <summary><c>steam_api64.dll</c> / <c>libsteam_api.so</c> / <c>libsteam_api.dylib</c> was not found next to the game.</summary>
    LibraryNotFound = 100,
    /// <summary>The library loaded but lacks an expected export (an SDK much older or newer than these bindings).</summary>
    IncompatibleLibrary = 101,
    /// <summary>An in-memory fake (tests).</summary>
    Fake = 200,
}

/// <summary>Subset of Steam's <c>EResult</c> that the APIs here return. Other values pass through as numbers.</summary>
public enum SteamResult
{
    None = 0,
    OK = 1,
    Fail = 2,
    NoConnection = 3,
    InvalidParam = 8,
    FileNotFound = 9,
    Busy = 10,
    AccessDenied = 15,
    Timeout = 16,
    ServiceUnavailable = 20,
    NotLoggedOn = 21,
    InsufficientPrivilege = 24,
    LimitExceeded = 25,
}

/// <summary>Root of the Steam integration. Get one from <see cref="SteamPlatform.TryInit"/>; it is never null.</summary>
public interface ISteamPlatform : IDisposable
{
    /// <summary>True when connected to a real (or fake) Steam client. False for the offline implementation.</summary>
    bool IsAvailable { get; }

    /// <summary>How initialisation went.</summary>
    SteamInitResult InitResult { get; }

    /// <summary>Human-readable status (Steam's own error message when initialisation failed).</summary>
    string StatusMessage { get; }

    /// <summary>The app id this process runs as.</summary>
    uint AppId { get; }

    /// <summary>
    /// Pumps Steam callbacks and completes pending async calls. Call once per frame from the game thread; every event and
    /// task continuation of this API happens inside this call.
    /// </summary>
    void RunCallbacks();

    /// <summary>The logged-in user.</summary>
    ISteamUserInfo User { get; }

    /// <summary>Stats and achievements.</summary>
    ISteamStats Stats { get; }

    /// <summary>Workshop (UGC).</summary>
    ISteamWorkshop Workshop { get; }

    /// <summary>Peer-to-peer messaging over Steam Datagram Relay (wrap it in <see cref="SteamRelayTransport"/>).</summary>
    ISteamP2P P2P { get; }
}

/// <summary>The current Steam user.</summary>
public interface ISteamUserInfo
{
    /// <summary>64-bit SteamID (0 when offline).</summary>
    ulong SteamId { get; }

    /// <summary>Display ("persona") name.</summary>
    string PersonaName { get; }

    /// <summary>True when the client has a live connection to Steam's back end.</summary>
    bool IsLoggedOn { get; }
}

/// <summary>Steam stats and achievements. Changes are local until <see cref="StoreStats"/> uploads them.</summary>
public interface ISteamStats
{
    bool TryGetStat(string name, out int value);
    bool TryGetStat(string name, out float value);
    bool SetStat(string name, int value);
    bool SetStat(string name, float value);
    bool TryGetAchievement(string name, out bool achieved);
    /// <summary>Unlocks an achievement (shown to the user after <see cref="StoreStats"/>).</summary>
    bool UnlockAchievement(string name);
    bool ClearAchievement(string name);
    /// <summary>Shows a progress toast (e.g. 40/100). Does not unlock.</summary>
    bool IndicateProgress(string name, uint current, uint max);
    /// <summary>Uploads changed stats and achievements.</summary>
    bool StoreStats();
}

/// <summary>Bit flags of a Workshop item's local state (Steam's <c>EItemState</c>).</summary>
[Flags]
public enum WorkshopItemState : uint
{
    None = 0,
    Subscribed = 1,
    LegacyItem = 2,
    Installed = 4,
    NeedsUpdate = 8,
    Downloading = 16,
    DownloadPending = 32,
}

/// <summary>Where and how big an installed item is.</summary>
public readonly record struct WorkshopInstallInfo(ulong SizeOnDisk, string Folder, DateTimeOffset Updated);

/// <summary>A subscribed Workshop item.</summary>
public sealed record WorkshopItem(ulong Id, WorkshopItemState State, WorkshopInstallInfo? Install)
{
    public bool IsInstalled => (State & WorkshopItemState.Installed) != 0;
}

/// <summary>Upload phase (Steam's <c>EItemUpdateStatus</c>).</summary>
public enum WorkshopUpdateStatus
{
    Invalid = 0,
    PreparingConfig = 1,
    PreparingContent = 2,
    UploadingContent = 3,
    UploadingPreviewFile = 4,
    CommittingChanges = 5,
}

/// <summary>Upload progress.</summary>
public readonly record struct WorkshopUploadProgress(WorkshopUpdateStatus Status, ulong BytesProcessed, ulong BytesTotal)
{
    public double Fraction => BytesTotal == 0 ? 0 : (double)BytesProcessed / BytesTotal;
}

/// <summary>Visibility of a published item (Steam's <c>ERemoteStoragePublishedFileVisibility</c>).</summary>
public enum WorkshopVisibility
{
    Public = 0,
    FriendsOnly = 1,
    Private = 2,
    Unlisted = 3,
}

/// <summary>What to upload. Leave <see cref="ItemId"/> at 0 to create a new item first.</summary>
public sealed class WorkshopItemDraft
{
    public ulong ItemId { get; init; }
    public string? Title { get; init; }
    public string? Description { get; init; }
    /// <summary>Absolute path of the folder whose contents become the item.</summary>
    public string? ContentFolder { get; init; }
    /// <summary>Absolute path of a preview image (under 1 MB, png/jpg/gif).</summary>
    public string? PreviewFile { get; init; }
    public string ChangeNote { get; init; } = "";
    public WorkshopVisibility? Visibility { get; init; }
}

/// <summary>Result of creating or submitting a Workshop item.</summary>
public readonly record struct WorkshopSubmitResult(SteamResult Result, ulong ItemId, bool NeedsLegalAgreement)
{
    public bool Success => Result == SteamResult.OK;
}

/// <summary>Steam Workshop (UGC) operations.</summary>
public interface ISteamWorkshop
{
    /// <summary>Items the user is subscribed to, with state and install info.</summary>
    IReadOnlyList<WorkshopItem> GetSubscribedItems();

    /// <summary>Install location of an item, if installed.</summary>
    bool TryGetInstallInfo(ulong itemId, out WorkshopInstallInfo info);

    WorkshopItemState GetItemState(ulong itemId);

    /// <summary>
    /// Creates the item if needed, sets title/description/content/preview and submits it. Progress is reported from
    /// <see cref="ISteamPlatform.RunCallbacks"/>; the task completes there too.
    /// </summary>
    Task<WorkshopSubmitResult> SubmitItemAsync(WorkshopItemDraft draft, IProgress<WorkshopUploadProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>Send flags (Steam's <c>k_nSteamNetworkingSend_*</c>).</summary>
[Flags]
public enum SteamSendFlags
{
    Unreliable = 0,
    NoNagle = 1,
    NoDelay = 4,
    Reliable = 8,
    AutoRestartBrokenSession = 32,
    /// <summary>The usual choice for game datagrams.</summary>
    UnreliableNoDelay = Unreliable | NoDelay | NoNagle,
}

/// <summary>Session-less peer-to-peer datagrams addressed by SteamID (Steam's <c>ISteamNetworkingMessages</c>).</summary>
public interface ISteamP2P
{
    /// <summary>Our SteamID.</summary>
    ulong LocalSteamId { get; }

    /// <summary>Sends a message. Returns false when Steam refused it (no route, too big, offline).</summary>
    bool SendTo(ulong steamId, ReadOnlySpan<byte> data, SteamSendFlags flags, int channel);

    /// <summary>Pops one received message on <paramref name="channel"/>.</summary>
    bool TryReceive(int channel, Span<byte> buffer, out int length, out ulong fromSteamId);

    /// <summary>Accepts a pending session from a user who messaged us first.</summary>
    bool AcceptSession(ulong steamId);

    /// <summary>Closes a session.</summary>
    void CloseSession(ulong steamId);

    /// <summary>Raised (from RunCallbacks) when an unknown user wants to talk to us.</summary>
    event Action<ulong>? SessionRequested;
}

namespace Blitz.Net.Steam;

/// <summary>
/// The "no Steam" implementation: every query reports nothing and every action returns false or a failed result, so
/// game code does not need <c>if (steam.IsAvailable)</c> around each call.
/// </summary>
internal sealed class OfflineSteamPlatform : ISteamPlatform, ISteamUserInfo, ISteamStats, ISteamWorkshop, ISteamP2P
{
    public OfflineSteamPlatform(uint appId, SteamInitResult result, string message)
    {
        AppId = appId;
        InitResult = result;
        StatusMessage = message;
    }

    public bool IsAvailable => false;
    public SteamInitResult InitResult { get; }
    public string StatusMessage { get; }
    public uint AppId { get; }
    public void RunCallbacks() { }
    public ISteamUserInfo User => this;
    public ISteamStats Stats => this;
    public ISteamWorkshop Workshop => this;
    public ISteamP2P P2P => this;

    ulong ISteamUserInfo.SteamId => 0;
    public string PersonaName => "";
    public bool IsLoggedOn => false;

    public bool TryGetStat(string name, out int value) { value = 0; return false; }
    public bool TryGetStat(string name, out float value) { value = 0; return false; }
    public bool SetStat(string name, int value) => false;
    public bool SetStat(string name, float value) => false;
    public bool TryGetAchievement(string name, out bool achieved) { achieved = false; return false; }
    public bool UnlockAchievement(string name) => false;
    public bool ClearAchievement(string name) => false;
    public bool IndicateProgress(string name, uint current, uint max) => false;
    public bool StoreStats() => false;

    public IReadOnlyList<WorkshopItem> GetSubscribedItems() => [];
    public bool TryGetInstallInfo(ulong itemId, out WorkshopInstallInfo info) { info = default; return false; }
    public WorkshopItemState GetItemState(ulong itemId) => WorkshopItemState.None;
    public Task<WorkshopSubmitResult> SubmitItemAsync(WorkshopItemDraft draft, IProgress<WorkshopUploadProgress>? progress = null, CancellationToken cancellationToken = default)
        => Task.FromResult(new WorkshopSubmitResult(SteamResult.NoConnection, draft?.ItemId ?? 0, false));

    public ulong LocalSteamId => 0;
    public bool SendTo(ulong steamId, ReadOnlySpan<byte> data, SteamSendFlags flags, int channel) => false;
    public bool TryReceive(int channel, Span<byte> buffer, out int length, out ulong fromSteamId) { length = 0; fromSteamId = 0; return false; }
    public bool AcceptSession(ulong steamId) => false;
    public void CloseSession(ulong steamId) { }
    public event Action<ulong>? SessionRequested { add { } remove { } }

    public void Dispose() { }
}

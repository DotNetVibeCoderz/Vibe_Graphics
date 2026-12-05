namespace Blitz.Net.Steam;

/// <summary>
/// An in-process "Steam back end" shared by several <see cref="FakeSteamPlatform"/> instances: it routes P2P messages
/// between fake users, so multiplayer code that runs over <see cref="SteamRelayTransport"/> can be tested without Steam.
/// </summary>
public sealed class FakeSteamNetwork
{
    internal readonly Dictionary<ulong, FakeSteamPlatform> Users = [];

    /// <summary>Probability (0..1) that an unreliable message is dropped.</summary>
    public float LossRate { get; set; }

    /// <summary>Seeded so tests are reproducible.</summary>
    internal Random Rng { get; } = new(1234);

    /// <summary>Messages routed so far.</summary>
    public long MessagesRouted { get; internal set; }
}

/// <summary>
/// In-memory <see cref="ISteamPlatform"/> for tests and offline demos: stats, achievements and Workshop items live in
/// dictionaries, async operations complete on the next <see cref="RunCallbacks"/> (like the real API), and P2P traffic
/// is routed through a <see cref="FakeSteamNetwork"/>. Inspect <see cref="IntStats"/>, <see cref="Achievements"/>,
/// <see cref="StoreCount"/> and <see cref="PublishedItems"/> in assertions.
/// </summary>
public sealed class FakeSteamPlatform : ISteamPlatform, ISteamUserInfo, ISteamStats, ISteamWorkshop, ISteamP2P
{
    private readonly FakeSteamNetwork? _network;
    private readonly Queue<Action> _pending = new();
    private readonly Dictionary<int, Queue<(ulong From, byte[] Data)>> _inbox = [];
    private readonly HashSet<ulong> _sessions = [];
    private readonly HashSet<ulong> _requested = [];
    private ulong _nextItemId = 1_000_000;

    public FakeSteamPlatform(uint appId = 480, ulong steamId = 76561197960265728UL, string personaName = "Tester", FakeSteamNetwork? network = null)
    {
        AppId = appId;
        SteamId = steamId;
        PersonaName = personaName;
        _network = network;
        if (network is not null) network.Users[steamId] = this;
    }

    public bool IsAvailable => true;
    public SteamInitResult InitResult => SteamInitResult.Fake;
    public string StatusMessage => "Fake Steam (in-memory).";
    public uint AppId { get; }
    public ISteamUserInfo User => this;
    public ISteamStats Stats => this;
    public ISteamWorkshop Workshop => this;
    public ISteamP2P P2P => this;

    public ulong SteamId { get; }
    public string PersonaName { get; set; }
    public bool IsLoggedOn { get; set; } = true;

    /// <summary>Integer stats (seed them to simulate values stored on Steam).</summary>
    public Dictionary<string, int> IntStats { get; } = [];
    public Dictionary<string, float> FloatStats { get; } = [];
    /// <summary>Achievement name → unlocked. Only names present here exist (like achievements defined in Steamworks).</summary>
    public Dictionary<string, bool> Achievements { get; } = [];
    /// <summary>Progress notifications shown (name, current, max).</summary>
    public List<(string Name, uint Current, uint Max)> ProgressToasts { get; } = [];
    public int StoreCount { get; private set; }
    /// <summary>Subscribed items and their install info.</summary>
    public List<WorkshopItem> SubscribedItems { get; } = [];
    /// <summary>Items uploaded through <see cref="SubmitItemAsync"/>.</summary>
    public Dictionary<ulong, WorkshopItemDraft> PublishedItems { get; } = [];
    /// <summary>Simulated upload size reported in progress callbacks.</summary>
    public ulong SimulatedUploadBytes { get; set; } = 4 * 1024 * 1024;
    /// <summary>When true, the next submit fails with <see cref="SteamResult.Fail"/>.</summary>
    public bool FailNextSubmit { get; set; }

    public void RunCallbacks()
    {
        int n = _pending.Count;
        for (int i = 0; i < n; i++) _pending.Dequeue()();
    }

    // stats
    public bool TryGetStat(string name, out int value) => IntStats.TryGetValue(name, out value);
    public bool TryGetStat(string name, out float value) => FloatStats.TryGetValue(name, out value);
    public bool SetStat(string name, int value) { if (!IntStats.ContainsKey(name)) return false; IntStats[name] = value; return true; }
    public bool SetStat(string name, float value) { if (!FloatStats.ContainsKey(name)) return false; FloatStats[name] = value; return true; }
    public bool TryGetAchievement(string name, out bool achieved) => Achievements.TryGetValue(name, out achieved);
    public bool UnlockAchievement(string name) { if (!Achievements.ContainsKey(name)) return false; Achievements[name] = true; return true; }
    public bool ClearAchievement(string name) { if (!Achievements.ContainsKey(name)) return false; Achievements[name] = false; return true; }
    public bool IndicateProgress(string name, uint current, uint max)
    {
        if (!Achievements.ContainsKey(name) || current > max) return false;
        ProgressToasts.Add((name, current, max));
        return true;
    }
    public bool StoreStats() { StoreCount++; return IsLoggedOn; }

    // workshop
    public IReadOnlyList<WorkshopItem> GetSubscribedItems() => SubscribedItems.ToList();
    public bool TryGetInstallInfo(ulong itemId, out WorkshopInstallInfo info)
    {
        var item = SubscribedItems.Find(i => i.Id == itemId);
        info = item?.Install ?? default;
        return item?.Install is not null;
    }
    public WorkshopItemState GetItemState(ulong itemId) => SubscribedItems.Find(i => i.Id == itemId)?.State ?? WorkshopItemState.None;

    public Task<WorkshopSubmitResult> SubmitItemAsync(WorkshopItemDraft draft, IProgress<WorkshopUploadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var tcs = new TaskCompletionSource<WorkshopSubmitResult>();
        bool fail = FailNextSubmit;
        FailNextSubmit = false;
        ulong id = draft.ItemId != 0 ? draft.ItemId : ++_nextItemId;
        if (draft.ContentFolder is { } folder && !Directory.Exists(folder))
        {
            _pending.Enqueue(() => tcs.TrySetResult(new WorkshopSubmitResult(SteamResult.FileNotFound, id, false)));
            return tcs.Task;
        }
        // Spread the upload over a few RunCallbacks calls, like the real client.
        var phases = new[] { WorkshopUpdateStatus.PreparingConfig, WorkshopUpdateStatus.PreparingContent, WorkshopUpdateStatus.UploadingContent, WorkshopUpdateStatus.UploadingContent, WorkshopUpdateStatus.UploadingPreviewFile, WorkshopUpdateStatus.CommittingChanges };
        void Step(int i)
        {
            if (cancellationToken.IsCancellationRequested) { tcs.TrySetCanceled(cancellationToken); return; }
            if (i < phases.Length)
            {
                ulong done = phases[i] >= WorkshopUpdateStatus.UploadingPreviewFile ? SimulatedUploadBytes : SimulatedUploadBytes * (ulong)i / (ulong)phases.Length;
                progress?.Report(new WorkshopUploadProgress(phases[i], done, SimulatedUploadBytes));
                _pending.Enqueue(() => Step(i + 1));
                return;
            }
            if (fail) { tcs.TrySetResult(new WorkshopSubmitResult(SteamResult.Fail, id, false)); return; }
            PublishedItems[id] = draft;
            tcs.TrySetResult(new WorkshopSubmitResult(SteamResult.OK, id, false));
        }
        _pending.Enqueue(() => Step(0));
        return tcs.Task;
    }

    // p2p
    private Action<ulong>? _sessionRequested;
    public event Action<ulong>? SessionRequested { add => _sessionRequested += value; remove => _sessionRequested -= value; }

    public ulong LocalSteamId => SteamId;

    /// <summary>Sessions this user has accepted or opened.</summary>
    public IReadOnlyCollection<ulong> Sessions => _sessions;

    public bool SendTo(ulong steamId, ReadOnlySpan<byte> data, SteamSendFlags flags, int channel)
    {
        if (_network is null || !_network.Users.TryGetValue(steamId, out var peer)) return false;
        _sessions.Add(steamId); // sending implicitly accepts/opens a session, as in ISteamNetworkingMessages
        if ((flags & SteamSendFlags.Reliable) == 0 && _network.LossRate > 0 && _network.Rng.NextSingle() < _network.LossRate) return true;
        peer.Deliver(SteamId, data.ToArray(), channel);
        _network.MessagesRouted++;
        return true;
    }

    private void Deliver(ulong from, byte[] data, int channel)
    {
        if (!_sessions.Contains(from))
        {
            // Unknown sender: post a session request and hold the message until accepted. Like Steam, the request is
            // posted again while the sender keeps sending (at most one pending at a time).
            if (_requested.Add(from)) _pending.Enqueue(() => { _requested.Remove(from); if (!_sessions.Contains(from)) _sessionRequested?.Invoke(from); });
        }
        if (!_inbox.TryGetValue(channel, out var q)) _inbox[channel] = q = new();
        q.Enqueue((from, data));
    }

    public bool TryReceive(int channel, Span<byte> buffer, out int length, out ulong fromSteamId)
    {
        length = 0; fromSteamId = 0;
        if (!_inbox.TryGetValue(channel, out var q)) return false;
        int n = q.Count;
        for (int i = 0; i < n; i++)
        {
            var (from, data) = q.Dequeue();
            if (!_sessions.Contains(from)) { q.Enqueue((from, data)); continue; } // still pending acceptance
            length = Math.Min(data.Length, buffer.Length);
            data.AsSpan(0, length).CopyTo(buffer);
            fromSteamId = from;
            return true;
        }
        return false;
    }

    public bool AcceptSession(ulong steamId) { _requested.Remove(steamId); return _sessions.Add(steamId) || true; }
    public void CloseSession(ulong steamId) { _sessions.Remove(steamId); _requested.Remove(steamId); }

    public void Dispose() => _network?.Users.Remove(SteamId);
}

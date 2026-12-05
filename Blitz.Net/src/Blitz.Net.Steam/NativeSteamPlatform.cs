using System.Runtime.InteropServices;
using Blitz.Net.Steam.Native;

namespace Blitz.Net.Steam;

/// <summary>
/// The real Steamworks implementation over <see cref="SteamNative"/>. Uses manual callback dispatch
/// (<c>SteamAPI_ManualDispatch_*</c>) so no C++ callback objects or vtables are needed, which keeps the binding a plain C
/// ABI that is safe under Native AOT.
/// </summary>
/// <remarks>Unverified against a live Steam client in this repository (no Steam in CI); see docs/en/steam.md.</remarks>
internal sealed unsafe class NativeSteamPlatform : ISteamPlatform, ISteamUserInfo, ISteamStats, ISteamWorkshop, ISteamP2P
{
    private const int MaxMessagesPerBatch = 64;

    private readonly int _pipe;
    private readonly IntPtr _user, _friends, _stats, _ugc, _messages, _netUtils;
    private readonly Dictionary<ulong, Action<IntPtr, int, bool>> _pendingCalls = [];
    private readonly List<PendingUpload> _uploads = [];
    private readonly IntPtr[] _batch = new IntPtr[MaxMessagesPerBatch];
    private int _batchCount, _batchIndex, _batchChannel = -1;
    private bool _disposed;

    private sealed class PendingUpload
    {
        public ulong Handle;
        public IProgress<WorkshopUploadProgress>? Progress;
        public WorkshopUploadProgress Last;
    }

    private NativeSteamPlatform(uint appId, SteamInitResult result, string message, int pipe,
        IntPtr user, IntPtr friends, IntPtr stats, IntPtr ugc, IntPtr messages, IntPtr netUtils)
    {
        AppId = appId; InitResult = result; StatusMessage = message; _pipe = pipe;
        _user = user; _friends = friends; _stats = stats; _ugc = ugc; _messages = messages; _netUtils = netUtils;
    }

    public static ISteamPlatform Create(uint appId, SteamInitOptions options)
    {
        byte* err = stackalloc byte[1024];
        err[0] = 0;
        int rc = SteamNative.InitFlat(err);
        if (rc != 0)
        {
            string msg = Marshal.PtrToStringUTF8((IntPtr)err) ?? "";
            var result = rc switch { 2 => SteamInitResult.NoSteamClient, 3 => SteamInitResult.VersionMismatch, -1 => SteamInitResult.IncompatibleLibrary, _ => SteamInitResult.Failed };
            return new OfflineSteamPlatform(appId, result, msg.Length > 0 ? msg : $"SteamAPI init failed ({result}).");
        }
        SteamNative.ManualDispatch_Init();
        int pipe = SteamNative.GetHSteamPipe();
        // Interface versions from steam_api_flat.h; newer first, then older SDKs.
        var user = SteamNative.Accessor("SteamAPI_SteamUser_v023", "SteamAPI_SteamUser_v022", "SteamAPI_SteamUser_v021");
        var friends = SteamNative.Accessor("SteamAPI_SteamFriends_v018", "SteamAPI_SteamFriends_v017");
        var stats = SteamNative.Accessor("SteamAPI_SteamUserStats_v013", "SteamAPI_SteamUserStats_v012");
        var ugc = SteamNative.Accessor("SteamAPI_SteamUGC_v021", "SteamAPI_SteamUGC_v020", "SteamAPI_SteamUGC_v018", "SteamAPI_SteamUGC_v017");
        var messages = SteamNative.Accessor("SteamAPI_SteamNetworkingMessages_SteamAPI_v002");
        var netUtils = SteamNative.Accessor("SteamAPI_SteamNetworkingUtils_SteamAPI_v004", "SteamAPI_SteamNetworkingUtils_SteamAPI_v003");
        if (user == IntPtr.Zero || stats == IntPtr.Zero)
        {
            SteamNative.Shutdown();
            return new OfflineSteamPlatform(appId, SteamInitResult.IncompatibleLibrary, "Steam interfaces not found: the steam_api library version is not supported by these bindings.");
        }
        // Pre-1.61 SDKs need an explicit stats request; newer ones fetch stats at init and removed the call.
        var request = (delegate* unmanaged[Cdecl]<IntPtr, byte>)SteamNative.Export("SteamAPI_ISteamUserStats_RequestCurrentStats");
        if (request != null) request(stats);
        if (options.InitRelayNetworkAccess && netUtils != IntPtr.Zero) SteamNative.ISteamNetworkingUtils_InitRelayNetworkAccess(netUtils);
        return new NativeSteamPlatform(appId, SteamInitResult.Ok, "Connected to Steam.", pipe, user, friends, stats, ugc, messages, netUtils);
    }

    public bool IsAvailable => !_disposed;
    public SteamInitResult InitResult { get; }
    public string StatusMessage { get; }
    public uint AppId { get; }
    public ISteamUserInfo User => this;
    public ISteamStats Stats => this;
    public ISteamWorkshop Workshop => this;
    public ISteamP2P P2P => this;

    // ---------------------------------------------------------------- callbacks

    public void RunCallbacks()
    {
        if (_disposed) return;
        SteamNative.ManualDispatch_RunFrame(_pipe);
        CallbackMsg msg;
        while (SteamNative.ManualDispatch_GetNextCallback(_pipe, &msg))
        {
            try { Dispatch(in msg); }
            finally { SteamNative.ManualDispatch_FreeLastCallback(_pipe); }
        }
        foreach (var u in _uploads)
        {
            ulong done, total;
            var status = (WorkshopUpdateStatus)SteamNative.ISteamUGC_GetItemUpdateProgress(_ugc, u.Handle, &done, &total);
            var p = new WorkshopUploadProgress(status, done, total);
            if (p != u.Last) { u.Last = p; u.Progress?.Report(p); }
        }
    }

    private void Dispatch(in CallbackMsg msg)
    {
        switch (msg.Callback)
        {
            case SteamCallbacks.ApiCallCompleted:
            {
                ulong call = *(ulong*)msg.Param;
                int expected = *(int*)((byte*)msg.Param + 8);
                int size = *(int*)((byte*)msg.Param + 12);
                if (!_pendingCalls.Remove(call, out var handler)) return;
                byte* buffer = stackalloc byte[Math.Clamp(size, 1, 4096)];
                byte failed = 0;
                bool ok = size <= 4096 && SteamNative.ManualDispatch_GetAPICallResult(_pipe, call, buffer, size, expected, &failed);
                handler((IntPtr)buffer, size, ok && failed == 0);
                return;
            }
            case SteamCallbacks.SessionRequest:
            {
                ulong remote = ((SteamNetworkingIdentity*)msg.Param)->SteamId64;
                _sessionRequested?.Invoke(remote);
                return;
            }
        }
    }

    private void OnCallResult(ulong call, Action<IntPtr, int, bool> handler)
    {
        if (call == 0) handler(IntPtr.Zero, 0, false); // k_uAPICallInvalid
        else _pendingCalls[call] = handler;
    }

    // ---------------------------------------------------------------- user

    ulong ISteamUserInfo.SteamId => SteamNative.ISteamUser_GetSteamID(_user);
    public string PersonaName => _friends == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(SteamNative.ISteamFriends_GetPersonaName(_friends)) ?? "";
    public bool IsLoggedOn => SteamNative.ISteamUser_BLoggedOn(_user);

    // ---------------------------------------------------------------- stats

    public bool TryGetStat(string name, out int value)
    {
        int v = 0;
        bool ok = SteamNative.ISteamUserStats_GetStatInt32(_stats, name, &v);
        value = v;
        return ok;
    }

    public bool TryGetStat(string name, out float value)
    {
        float v = 0;
        bool ok = SteamNative.ISteamUserStats_GetStatFloat(_stats, name, &v);
        value = v;
        return ok;
    }

    public bool SetStat(string name, int value) => SteamNative.ISteamUserStats_SetStatInt32(_stats, name, value);
    public bool SetStat(string name, float value) => SteamNative.ISteamUserStats_SetStatFloat(_stats, name, value);

    public bool TryGetAchievement(string name, out bool achieved)
    {
        byte a = 0;
        bool ok = SteamNative.ISteamUserStats_GetAchievement(_stats, name, &a);
        achieved = a != 0;
        return ok;
    }

    public bool UnlockAchievement(string name) => SteamNative.ISteamUserStats_SetAchievement(_stats, name);
    public bool ClearAchievement(string name) => SteamNative.ISteamUserStats_ClearAchievement(_stats, name);
    public bool IndicateProgress(string name, uint current, uint max) => SteamNative.ISteamUserStats_IndicateAchievementProgress(_stats, name, current, max);
    public bool StoreStats() => SteamNative.ISteamUserStats_StoreStats(_stats);

    // ---------------------------------------------------------------- workshop

    public IReadOnlyList<WorkshopItem> GetSubscribedItems()
    {
        if (_ugc == IntPtr.Zero) return [];
        uint count = SteamNative.ISteamUGC_GetNumSubscribedItems(_ugc, false);
        if (count == 0) return [];
        var ids = new ulong[count];
        fixed (ulong* p = ids) count = SteamNative.ISteamUGC_GetSubscribedItems(_ugc, p, count, false);
        var list = new List<WorkshopItem>((int)count);
        for (int i = 0; i < count; i++)
        {
            var state = GetItemState(ids[i]);
            list.Add(new WorkshopItem(ids[i], state, TryGetInstallInfo(ids[i], out var info) ? info : null));
        }
        return list;
    }

    public bool TryGetInstallInfo(ulong itemId, out WorkshopInstallInfo info)
    {
        info = default;
        if (_ugc == IntPtr.Zero) return false;
        const int Max = 1024;
        byte* folder = stackalloc byte[Max];
        ulong size;
        uint stamp;
        if (!SteamNative.ISteamUGC_GetItemInstallInfo(_ugc, itemId, &size, folder, Max, &stamp)) return false;
        info = new WorkshopInstallInfo(size, Marshal.PtrToStringUTF8((IntPtr)folder) ?? "", DateTimeOffset.FromUnixTimeSeconds(stamp));
        return true;
    }

    public WorkshopItemState GetItemState(ulong itemId) => _ugc == IntPtr.Zero ? WorkshopItemState.None : (WorkshopItemState)SteamNative.ISteamUGC_GetItemState(_ugc, itemId);

    public Task<WorkshopSubmitResult> SubmitItemAsync(WorkshopItemDraft draft, IProgress<WorkshopUploadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (_ugc == IntPtr.Zero) return Task.FromResult(new WorkshopSubmitResult(SteamResult.Fail, draft.ItemId, false));
        var tcs = new TaskCompletionSource<WorkshopSubmitResult>();
        cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        if (draft.ItemId != 0) { Submit(draft, draft.ItemId, progress, tcs); return tcs.Task; }

        OnCallResult(SteamNative.ISteamUGC_CreateItem(_ugc, AppId, 0 /* k_EWorkshopFileTypeCommunity */), (buf, size, ok) =>
        {
            if (!ok || size < 16) { tcs.TrySetResult(new WorkshopSubmitResult(SteamResult.Fail, 0, false)); return; }
            var result = (SteamResult)(*(int*)buf);
            ulong id = *(ulong*)((byte*)buf + SteamCallbacks.CreateItemIdOffset);
            bool legal = *((byte*)buf + SteamCallbacks.CreateItemLegalOffset) != 0;
            if (result != SteamResult.OK) { tcs.TrySetResult(new WorkshopSubmitResult(result, id, legal)); return; }
            if (tcs.Task.IsCompleted) return; // cancelled meanwhile
            Submit(draft, id, progress, tcs);
        });
        return tcs.Task;
    }

    private void Submit(WorkshopItemDraft draft, ulong id, IProgress<WorkshopUploadProgress>? progress, TaskCompletionSource<WorkshopSubmitResult> tcs)
    {
        ulong handle = SteamNative.ISteamUGC_StartItemUpdate(_ugc, AppId, id);
        if (draft.Title is { } t) SteamNative.ISteamUGC_SetItemTitle(_ugc, handle, t);
        if (draft.Description is { } d) SteamNative.ISteamUGC_SetItemDescription(_ugc, handle, d);
        if (draft.Visibility is { } v) SteamNative.ISteamUGC_SetItemVisibility(_ugc, handle, (int)v);
        if (draft.ContentFolder is { } c) SteamNative.ISteamUGC_SetItemContent(_ugc, handle, Path.GetFullPath(c));
        if (draft.PreviewFile is { } p) SteamNative.ISteamUGC_SetItemPreview(_ugc, handle, Path.GetFullPath(p));
        var upload = new PendingUpload { Handle = handle, Progress = progress };
        _uploads.Add(upload);
        OnCallResult(SteamNative.ISteamUGC_SubmitItemUpdate(_ugc, handle, draft.ChangeNote), (buf, size, ok) =>
        {
            _uploads.Remove(upload);
            if (!ok || size < 16) { tcs.TrySetResult(new WorkshopSubmitResult(SteamResult.Fail, id, false)); return; }
            var result = (SteamResult)(*(int*)buf);
            bool legal = *((byte*)buf + 4) != 0;
            ulong published = *(ulong*)((byte*)buf + 8);
            tcs.TrySetResult(new WorkshopSubmitResult(result, published != 0 ? published : id, legal));
        });
    }

    // ---------------------------------------------------------------- P2P (ISteamNetworkingMessages)

    private Action<ulong>? _sessionRequested;
    public event Action<ulong>? SessionRequested { add => _sessionRequested += value; remove => _sessionRequested -= value; }

    public ulong LocalSteamId => ((ISteamUserInfo)this).SteamId;

    public bool SendTo(ulong steamId, ReadOnlySpan<byte> data, SteamSendFlags flags, int channel)
    {
        if (_messages == IntPtr.Zero) return false;
        var id = SteamNetworkingIdentity.FromSteamId(steamId);
        fixed (byte* p = data)
            return SteamNative.ISteamNetworkingMessages_SendMessageToUser(_messages, &id, p, (uint)data.Length, (int)flags, channel) == (int)SteamResult.OK;
    }

    public bool TryReceive(int channel, Span<byte> buffer, out int length, out ulong fromSteamId)
    {
        length = 0; fromSteamId = 0;
        if (_messages == IntPtr.Zero) return false;
        if (_batchIndex >= _batchCount || _batchChannel != channel)
        {
            ReleaseBatch();
            fixed (IntPtr* p = _batch) _batchCount = SteamNative.ISteamNetworkingMessages_ReceiveMessagesOnChannel(_messages, channel, p, MaxMessagesPerBatch);
            _batchIndex = 0;
            _batchChannel = channel;
            if (_batchCount <= 0) { _batchCount = 0; return false; }
        }
        IntPtr m = _batch[_batchIndex];
        _batch[_batchIndex++] = IntPtr.Zero;
        byte* data = *(byte**)((byte*)m + SteamCallbacks.MsgData);
        int size = *(int*)((byte*)m + SteamCallbacks.MsgSize);
        fromSteamId = ((SteamNetworkingIdentity*)((byte*)m + SteamCallbacks.MsgIdentity))->SteamId64;
        length = Math.Min(size, buffer.Length);
        new ReadOnlySpan<byte>(data, length).CopyTo(buffer);
        SteamNative.SteamNetworkingMessage_t_Release(m);
        return true;
    }

    private void ReleaseBatch()
    {
        for (int i = _batchIndex; i < _batchCount; i++)
            if (_batch[i] != IntPtr.Zero) { SteamNative.SteamNetworkingMessage_t_Release(_batch[i]); _batch[i] = IntPtr.Zero; }
        _batchCount = _batchIndex = 0;
    }

    public bool AcceptSession(ulong steamId)
    {
        if (_messages == IntPtr.Zero) return false;
        var id = SteamNetworkingIdentity.FromSteamId(steamId);
        return SteamNative.ISteamNetworkingMessages_AcceptSessionWithUser(_messages, &id);
    }

    public void CloseSession(ulong steamId)
    {
        if (_messages == IntPtr.Zero) return;
        var id = SteamNetworkingIdentity.FromSteamId(steamId);
        SteamNative.ISteamNetworkingMessages_CloseSessionWithUser(_messages, &id);
    }

    public void Dispose()
    {
        if (_disposed) return;
        ReleaseBatch();
        _disposed = true;
        SteamNative.Shutdown();
    }
}

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Blitz.Net.Steam.Native;

/// <summary>
/// Hand-written <see cref="LibraryImportAttribute"/> bindings for the Steamworks flat C API (<c>steam_api_flat.h</c>,
/// SDK 1.6x). Only what Blitz.Net uses is bound. Interface accessors are versioned in the SDK
/// (<c>SteamAPI_SteamUGC_v021</c>...), so they are resolved at run time from a list of known versions instead of being
/// imported statically. All exports are <c>extern "C"</c> with the default (cdecl) convention; C++ <c>bool</c> is one
/// byte, hence the <c>U1</c> marshalling.
/// </summary>
/// <remarks>Unverified against a live Steam client in this repository: see docs/en/steam.md.</remarks>
internal static unsafe partial class SteamNative
{
    public const string Library = "steam_api";

    private static IntPtr s_handle;

    /// <summary>Platform file name of the redistributable the game must ship (not included in the NuGet package).</summary>
    public static string PlatformLibraryName =>
        OperatingSystem.IsWindows() ? (Environment.Is64BitProcess ? "steam_api64.dll" : "steam_api.dll")
        : OperatingSystem.IsMacOS() ? "libsteam_api.dylib"
        : "libsteam_api.so";

    static SteamNative()
    {
        try { NativeLibrary.SetDllImportResolver(typeof(SteamNative).Assembly, Resolve); }
        catch (InvalidOperationException) { /* a resolver is already set for this assembly */ }
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
        => name == Library && TryLoad(out var h) ? h : IntPtr.Zero;

    /// <summary>Loads the Steam API library from the app folder or the default search path.</summary>
    public static bool TryLoad(out IntPtr handle)
    {
        if (s_handle != IntPtr.Zero) { handle = s_handle; return true; }
        string file = PlatformLibraryName;
        foreach (var candidate in new[] { Path.Combine(AppContext.BaseDirectory, file), file })
        {
            if (NativeLibrary.TryLoad(candidate, out handle)) { s_handle = handle; return true; }
        }
        handle = IntPtr.Zero;
        return false;
    }

    /// <summary>Looks up an export by name (for optional or versioned functions).</summary>
    public static IntPtr Export(string name) => s_handle != IntPtr.Zero && NativeLibrary.TryGetExport(s_handle, name, out var p) ? p : IntPtr.Zero;

    /// <summary>Calls the first available accessor from a list of versioned names (e.g. <c>SteamAPI_SteamUGC_v021</c>).</summary>
    public static IntPtr Accessor(params string[] versions)
    {
        foreach (var v in versions)
        {
            var fn = (delegate* unmanaged[Cdecl]<IntPtr>)Export(v);
            if (fn != null) return fn();
        }
        return IntPtr.Zero;
    }

    // ---------------------------------------------------------------- lifecycle (steam_api.h)

    /// <summary><c>ESteamAPIInitResult SteamAPI_InitFlat(SteamErrMsg *pOutErrMsg)</c>, SDK 1.58+. Error buffer is 1024 chars.</summary>
    public static int InitFlat(byte* errMsg)
    {
        var fn = (delegate* unmanaged[Cdecl]<byte*, int>)Export("SteamAPI_InitFlat");
        if (fn != null) return fn(errMsg);
        // Older SDKs: bool SteamAPI_InitSafe()
        var legacy = (delegate* unmanaged[Cdecl]<byte>)Export("SteamAPI_InitSafe");
        if (legacy == null) legacy = (delegate* unmanaged[Cdecl]<byte>)Export("SteamAPI_Init");
        if (legacy == null) return -1;
        return legacy() != 0 ? 0 : 1;
    }

    [LibraryImport(Library, EntryPoint = "SteamAPI_Shutdown")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void Shutdown();

    [LibraryImport(Library, EntryPoint = "SteamAPI_RestartAppIfNecessary")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool RestartAppIfNecessary(uint appId);

    [LibraryImport(Library, EntryPoint = "SteamAPI_GetHSteamPipe")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int GetHSteamPipe();

    // ---------------------------------------------------------------- manual dispatch (steam_api.h)

    [LibraryImport(Library, EntryPoint = "SteamAPI_ManualDispatch_Init")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void ManualDispatch_Init();

    [LibraryImport(Library, EntryPoint = "SteamAPI_ManualDispatch_RunFrame")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void ManualDispatch_RunFrame(int pipe);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ManualDispatch_GetNextCallback")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ManualDispatch_GetNextCallback(int pipe, CallbackMsg* message);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ManualDispatch_FreeLastCallback")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void ManualDispatch_FreeLastCallback(int pipe);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ManualDispatch_GetAPICallResult")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ManualDispatch_GetAPICallResult(int pipe, ulong call, void* callback, int callbackSize, int expectedCallback, byte* failed);

    // ---------------------------------------------------------------- ISteamUser / ISteamFriends

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUser_GetSteamID")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong ISteamUser_GetSteamID(IntPtr self);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUser_BLoggedOn")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUser_BLoggedOn(IntPtr self);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamFriends_GetPersonaName")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial IntPtr ISteamFriends_GetPersonaName(IntPtr self);

    // ---------------------------------------------------------------- ISteamUserStats

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUserStats_GetStatInt32", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUserStats_GetStatInt32(IntPtr self, string name, int* data);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUserStats_GetStatFloat", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUserStats_GetStatFloat(IntPtr self, string name, float* data);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUserStats_SetStatInt32", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUserStats_SetStatInt32(IntPtr self, string name, int data);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUserStats_SetStatFloat", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUserStats_SetStatFloat(IntPtr self, string name, float data);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUserStats_GetAchievement", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUserStats_GetAchievement(IntPtr self, string name, byte* achieved);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUserStats_SetAchievement", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUserStats_SetAchievement(IntPtr self, string name);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUserStats_ClearAchievement", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUserStats_ClearAchievement(IntPtr self, string name);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUserStats_IndicateAchievementProgress", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUserStats_IndicateAchievementProgress(IntPtr self, string name, uint current, uint max);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUserStats_StoreStats")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUserStats_StoreStats(IntPtr self);

    // ---------------------------------------------------------------- ISteamUGC

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_GetNumSubscribedItems")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint ISteamUGC_GetNumSubscribedItems(IntPtr self, [MarshalAs(UnmanagedType.U1)] bool includeLocallyDisabled);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_GetSubscribedItems")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint ISteamUGC_GetSubscribedItems(IntPtr self, ulong* ids, uint max, [MarshalAs(UnmanagedType.U1)] bool includeLocallyDisabled);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_GetItemState")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint ISteamUGC_GetItemState(IntPtr self, ulong id);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_GetItemInstallInfo")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUGC_GetItemInstallInfo(IntPtr self, ulong id, ulong* sizeOnDisk, byte* folder, uint folderSize, uint* timeStamp);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_CreateItem")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong ISteamUGC_CreateItem(IntPtr self, uint consumerAppId, int fileType);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_StartItemUpdate")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong ISteamUGC_StartItemUpdate(IntPtr self, uint consumerAppId, ulong publishedFileId);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_SetItemTitle", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUGC_SetItemTitle(IntPtr self, ulong handle, string title);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_SetItemDescription", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUGC_SetItemDescription(IntPtr self, ulong handle, string description);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_SetItemVisibility")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUGC_SetItemVisibility(IntPtr self, ulong handle, int visibility);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_SetItemContent", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUGC_SetItemContent(IntPtr self, ulong handle, string contentFolder);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_SetItemPreview", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamUGC_SetItemPreview(IntPtr self, ulong handle, string previewFile);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_SubmitItemUpdate", StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong ISteamUGC_SubmitItemUpdate(IntPtr self, ulong handle, string? changeNote);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamUGC_GetItemUpdateProgress")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ISteamUGC_GetItemUpdateProgress(IntPtr self, ulong handle, ulong* processed, ulong* total);

    // ---------------------------------------------------------------- ISteamNetworkingMessages / Utils

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamNetworkingMessages_SendMessageToUser")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ISteamNetworkingMessages_SendMessageToUser(IntPtr self, SteamNetworkingIdentity* identity, void* data, uint size, int sendFlags, int remoteChannel);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamNetworkingMessages_ReceiveMessagesOnChannel")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ISteamNetworkingMessages_ReceiveMessagesOnChannel(IntPtr self, int channel, IntPtr* messages, int maxMessages);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamNetworkingMessages_AcceptSessionWithUser")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamNetworkingMessages_AcceptSessionWithUser(IntPtr self, SteamNetworkingIdentity* identity);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamNetworkingMessages_CloseSessionWithUser")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool ISteamNetworkingMessages_CloseSessionWithUser(IntPtr self, SteamNetworkingIdentity* identity);

    [LibraryImport(Library, EntryPoint = "SteamAPI_SteamNetworkingMessage_t_Release")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void SteamNetworkingMessage_t_Release(IntPtr message);

    [LibraryImport(Library, EntryPoint = "SteamAPI_ISteamNetworkingUtils_InitRelayNetworkAccess")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void ISteamNetworkingUtils_InitRelayNetworkAccess(IntPtr self);
}

/// <summary>
/// <c>CallbackMsg_t</c>: { HSteamUser m_hSteamUser; int m_iCallback; uint8 *m_pubParam; int m_cubParam; }. Field
/// offsets are identical under Valve's pack(8) (Windows) and pack(4) (Linux/macOS); the size differs (24 vs 20), so
/// the struct is padded to the larger size because Steam writes the whole struct into our memory.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct CallbackMsg
{
    [FieldOffset(0)] public int SteamUser;
    [FieldOffset(4)] public int Callback;
    [FieldOffset(8)] public IntPtr Param;
    [FieldOffset(16)] public int ParamSize;
}

/// <summary>
/// <c>SteamNetworkingIdentity</c> (declared under <c>#pragma pack(1)</c>): { int m_eType; int m_cbSize; union[128] } =
/// 136 bytes. Only the SteamID form is used here.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 136)]
internal struct SteamNetworkingIdentity
{
    public const int TypeSteamId = 16; // k_ESteamNetworkingIdentityType_SteamID

    [FieldOffset(0)] public int Type;
    [FieldOffset(4)] public int Size;
    [FieldOffset(8)] public ulong SteamId64;

    public static SteamNetworkingIdentity FromSteamId(ulong id) => new() { Type = TypeSteamId, Size = 8, SteamId64 = id };
}

/// <summary>Callback ids and struct offsets taken from the Steamworks headers.</summary>
internal static class SteamCallbacks
{
    public const int UtilsBase = 700, NetworkingMessagesBase = 1250, UgcBase = 3400;

    /// <summary>SteamAPICallCompleted_t: { uint64 m_hAsyncCall @0; int m_iCallback @8; uint32 m_cubParam @12 }.</summary>
    public const int ApiCallCompleted = UtilsBase + 3;

    /// <summary>SteamNetworkingMessagesSessionRequest_t: { SteamNetworkingIdentity m_identityRemote @0 } (pack 1).</summary>
    public const int SessionRequest = NetworkingMessagesBase + 1;

    /// <summary>CreateItemResult_t: { EResult @0; PublishedFileId_t; bool } - offsets depend on packing.</summary>
    public const int CreateItemResult = UgcBase + 3;

    /// <summary>SubmitItemUpdateResult_t: { EResult @0; bool @4; PublishedFileId_t @8 } (same under both packings).</summary>
    public const int SubmitItemUpdateResult = UgcBase + 4;

    /// <summary>True where Valve uses VALVE_CALLBACK_PACK_SMALL (pack 4): Linux, macOS, FreeBSD.</summary>
    public static bool PackSmall => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD();

    /// <summary>Offset of m_nPublishedFileId in CreateItemResult_t (8 under pack 8, 4 under pack 4).</summary>
    public static int CreateItemIdOffset => PackSmall ? 4 : 8;

    /// <summary>Offset of m_bUserNeedsToAcceptWorkshopLegalAgreement in CreateItemResult_t.</summary>
    public static int CreateItemLegalOffset => PackSmall ? 12 : 16;

    /// <summary>SteamNetworkingMessage_t field offsets (64-bit; identical under both packings).</summary>
    public const int MsgData = 0, MsgSize = 8, MsgIdentity = 16, MsgChannel = 192;
}

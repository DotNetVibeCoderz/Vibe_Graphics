# Steam (`Blitz.Net.Steam`)

> **Status: the real-Steam paths are unverified.** The bindings were written against the Steamworks SDK headers
> (`steam_api_flat.h`, SDK 1.6x: `SteamUser_v023`, `SteamUserStats_v013`, `SteamUGC_v021`,
> `SteamNetworkingMessages_SteamAPI_v002`). Struct offsets were checked against Valve's packing rules, and unit
> tests pin them. No test in this repository has run against a live Steam client. The offline fallback, the
> in-memory fake and `SteamRelayTransport` over the fake are covered by tests. Before shipping, smoke-test the real
> paths with app id 480 (Spacewar).

## What it is

- `ISteamPlatform` is the whole integration behind one interface:
  - user info;
  - stats and achievements;
  - Workshop (UGC): subscribed items, install info, create and submit with progress;
  - peer-to-peer messaging.
- `SteamPlatform.TryInit(appId)` returns a live platform when Steam and its library are present. Otherwise it returns
  an **offline** implementation whose calls are harmless no-ops. It never throws and never returns null.
- `SteamRelayTransport` is an `ITransport` over `ISteamNetworkingMessages`, part of the SteamNetworkingSockets
  library. Traffic goes through **Steam Datagram Relay**, so peers never see each other's IPs and NAT traversal is
  Steam's job. `RollbackSession`, `NetClient` and `NetServer` run over it unchanged.
- `FakeSteamPlatform` + `FakeSteamNetwork` are in-memory Steam for tests and offline development.
- The bindings are hand-written `LibraryImport` declarations over the flat C API, with manual callback dispatch, so
  there are no C++ vtables and no reflection: they are Native AOT safe.

## Shipping the Steam library (required)

The Steamworks SDK license does **not** allow redistributing its binaries in a NuGet package. Download the SDK from
partner.steamgames.com and copy the file for each platform you ship next to your game executable:

| Platform | File (from `sdk/redistributable_bin/`) |
|---|---|
| Windows x64 | `win64/steam_api64.dll` |
| Linux x64 | `linux64/libsteam_api.so` |
| macOS | `osx/libsteam_api.dylib` |

During development, outside the Steam client, Steam needs the app id. On Windows, `TryInit` sets `SteamAppId` for
the process automatically. On Linux and macOS, .NET cannot change the native environment, so add `steam_appid.txt`
containing the id next to the executable. Don't ship that file.

## Quick start

```csharp
using Blitz.Net.Steam;

using var steam = SteamPlatform.TryInit(480);      // never null
if (!steam.IsAvailable) Log($"Steam off: {steam.InitResult} - {steam.StatusMessage}");
Log($"Hello {steam.User.PersonaName} ({steam.User.SteamId})");

// achievements and stats (local until StoreStats)
steam.Stats.TryGetStat("NumGames", out int games);
steam.Stats.SetStat("NumGames", games + 1);
steam.Stats.IndicateProgress("ACH_TRAVEL_FAR", 40, 100);
steam.Stats.UnlockAchievement("ACH_WIN_ONE_GAME");
steam.Stats.StoreStats();

// Workshop
foreach (var item in steam.Workshop.GetSubscribedItems())
    if (item.Install is { } info) LoadMod(info.Folder);
var result = await steam.Workshop.SubmitItemAsync(new WorkshopItemDraft
{
    Title = "Canyon run", Description = "A fast level", ContentFolder = "build/mod", PreviewFile = "build/preview.png",
    ChangeNote = "First release", Visibility = WorkshopVisibility.Public,
}, new Progress<WorkshopUploadProgress>(p => bar.Value = p.Fraction));
if (result.NeedsLegalAgreement) OpenWorkshopAgreement();

// P2P over Steam Datagram Relay
var transport = new SteamRelayTransport(steam.P2P);
transport.Allow(friendSteamId);                    // or AcceptAnyone = true for open lobbies
var session = new RollbackSession<Input>(game, transport, new RollbackOptions { LocalPlayer = 0 });
session.AddRemotePlayer(1, SteamRelayTransport.AddressOf(friendSteamId));

// every frame, before your network code:
steam.RunCallbacks();
```

## Key concepts

- **Callbacks.** `RunCallbacks()` runs Steam's manual dispatch loop
  (`SteamAPI_ManualDispatch_RunFrame`/`GetNextCallback`/`FreeLastCallback`). Async results, such as
  `CreateItemResult_t` and `SubmitItemUpdateResult_t`, arrive through `SteamAPICallCompleted_t` and are fetched with
  `ManualDispatch_GetAPICallResult`. Tasks returned by the API complete inside `RunCallbacks()` on your game thread.
- **Struct packing.** Valve packs callback structs with 8-byte alignment on Windows and 4-byte alignment on Linux
  and macOS. Where that changes a field offset, such as `CreateItemResult_t.m_nPublishedFileId` (8 or 4), the
  binding picks the offset per OS. `CallbackMsg_t` is padded to the larger size. `SteamNetworkingIdentity` is
  `pack(1)`, 136 bytes.
- **Versioned interfaces.** Accessors are resolved at run time from a list of versions (newest first), so a slightly
  older or newer `steam_api` still works. If none matches, `TryInit` returns `IncompatibleLibrary`.
- **P2P sessions.** A user who messages us first triggers `SessionRequested`. `SteamRelayTransport` accepts users
  you sent to, users you `Allow`, or everyone when `AcceptAnyone` is set. Sends use unreliable, no-delay delivery
  plus auto-restart, because Blitz.Net's own layers handle reliability. A `NetAddress` is the SteamID itself.

## API overview

| Type | Purpose |
|---|---|
| `SteamPlatform` | `TryInit(appId, options)`, `Offline()`, `RequiredLibraryFileName`, `RestartRequested` |
| `ISteamPlatform` | `IsAvailable`, `InitResult`, `StatusMessage`, `AppId`, `RunCallbacks()`, `User`, `Stats`, `Workshop`, `P2P` |
| `ISteamUserInfo` | `SteamId`, `PersonaName`, `IsLoggedOn` |
| `ISteamStats` | `TryGetStat` (int/float), `SetStat`, `TryGetAchievement`, `UnlockAchievement`, `ClearAchievement`, `IndicateProgress`, `StoreStats` |
| `ISteamWorkshop` | `GetSubscribedItems`, `TryGetInstallInfo`, `GetItemState`, `SubmitItemAsync(draft, progress)` |
| `ISteamP2P` | `SendTo`, `TryReceive`, `AcceptSession`, `CloseSession`, event `SessionRequested` |
| `SteamRelayTransport` | `ITransport`; `AddressOf`, `SteamIdOf`, `Allow`, `AcceptAnyone`, `Channel`, `SendFlags`, counters |
| `FakeSteamPlatform`, `FakeSteamNetwork` | In-memory stats/achievements/Workshop/P2P with inspection properties and simulated loss |
| `SteamInitOptions` | `SetAppIdEnvironment`, `RestartThroughSteamIfNecessary`, `InitRelayNetworkAccess` |

## Performance notes

- `SteamRelayTransport.TryReceive` pulls messages in batches of up to 64 into a preallocated pointer array, copies
  each one into your buffer and releases it, so it does not allocate per packet. `SendTo` pins the span, with no copy.
- Stats and Workshop calls marshal UTF-8 strings and allocate a little. Don't call them every frame.

## Limitations

- Not verified against real Steam (see the status note above). Steam Datagram Relay works only between Steam users
  who own the app.
- Not covered: lobbies (`ISteamMatchmaking`), leaderboards, Workshop queries with titles and metadata
  (`CreateQueryUGCDetailsRequest`), cloud saves, overlay, game servers, and microtransactions.
- Before SDK 1.61, stats needed `RequestCurrentStats`. The binding calls it when that export exists, but it doesn't
  wait for `UserStatsReceived_t`, so the first reads may fail for a moment on old SDKs.
- The Workshop item type is fixed to Community (`k_EWorkshopFileTypeCommunity`).

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

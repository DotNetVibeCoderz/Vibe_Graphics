# Steam (`Blitz.Net.Steam`)

> **Status: jalur Steam sungguhan belum terverifikasi.** Binding ditulis berdasarkan header Steamworks SDK
> (`steam_api_flat.h`, SDK 1.6x). Offset struct sudah dicocokkan dengan aturan packing Valve dan dikunci oleh unit
> test, tetapi belum ada tes yang dijalankan terhadap client Steam yang hidup. Implementasi offline, fake, dan
> `SteamRelayTransport` di atas fake sudah teruji. Lakukan uji asap dengan app id 480 (Spacewar) sebelum rilis.

## Apa ini

- `ISteamPlatform` menyatukan semua integrasi dalam satu interface:
  - info pengguna;
  - stats dan achievement;
  - Workshop (UGC): item yang dilanggan, info instalasi, serta membuat dan mengirim item lengkap dengan progres;
  - pesan peer-to-peer.
- `SteamPlatform.TryInit(appId)` mengembalikan platform aktif bila Steam dan library-nya tersedia. Kalau tidak, yang
  dikembalikan adalah implementasi **offline** yang semua pemanggilannya aman (no-op). Fungsi ini tidak pernah
  melempar exception dan tidak pernah mengembalikan null.
- `SteamRelayTransport` adalah `ITransport` di atas `ISteamNetworkingMessages`, bagian dari library
  SteamNetworkingSockets. Lalu lintasnya lewat **Steam Datagram Relay**, jadi IP pemain tidak saling terlihat dan
  urusan NAT ditangani Steam. `RollbackSession`, `NetClient`, dan `NetServer` berjalan di atasnya tanpa perubahan.
- `FakeSteamPlatform` + `FakeSteamNetwork` adalah Steam tiruan di memori untuk tes dan pengembangan offline.
- Binding ditulis tangan dengan `LibraryImport` di atas C API flat, ditambah dispatch callback manual. Tanpa vtable
  C++ dan tanpa refleksi, jadi aman untuk Native AOT.

## Menyertakan library Steam (wajib)

Lisensi Steamworks SDK **tidak** mengizinkan binary-nya didistribusikan di paket NuGet. Unduh SDK dari
partner.steamgames.com, lalu salin file berikut ke samping executable game Anda:

| Platform | File (dari `sdk/redistributable_bin/`) |
|---|---|
| Windows x64 | `win64/steam_api64.dll` |
| Linux x64 | `linux64/libsteam_api.so` |
| macOS | `osx/libsteam_api.dylib` |

Saat pengembangan di luar client Steam, Steam perlu tahu app id. Di Windows, `TryInit` mengisi variabel `SteamAppId`
secara otomatis. Di Linux dan macOS, .NET tidak bisa mengubah environment native, jadi buat `steam_appid.txt` berisi
app id di samping executable. Jangan ikutkan file itu saat rilis.

## Mulai cepat

```csharp
using var steam = SteamPlatform.TryInit(480);
if (!steam.IsAvailable) Log($"Steam mati: {steam.InitResult} - {steam.StatusMessage}");

steam.Stats.UnlockAchievement("ACH_WIN_ONE_GAME");
steam.Stats.IndicateProgress("ACH_TRAVEL_FAR", 40, 100);
steam.Stats.StoreStats();

foreach (var item in steam.Workshop.GetSubscribedItems())
    if (item.Install is { } info) MuatMod(info.Folder);
var hasil = await steam.Workshop.SubmitItemAsync(new WorkshopItemDraft
{
    Title = "Canyon run", Description = "Level cepat", ContentFolder = "build/mod", PreviewFile = "build/preview.png",
}, new Progress<WorkshopUploadProgress>(p => bar.Value = p.Fraction));

var transport = new SteamRelayTransport(steam.P2P);
transport.Allow(steamIdTeman);
var session = new RollbackSession<Input>(game, transport, new RollbackOptions { LocalPlayer = 0 });
session.AddRemotePlayer(1, SteamRelayTransport.AddressOf(steamIdTeman));

steam.RunCallbacks();   // setiap frame
```

## Konsep utama

- **Callback.** `RunCallbacks()` menjalankan loop manual dispatch Steam. Hasil async seperti `CreateItemResult_t`
  datang lewat `SteamAPICallCompleted_t` dan diambil dengan `ManualDispatch_GetAPICallResult`. Task dari API ini
  selesai di dalam `RunCallbacks()`, di thread game.
- **Packing struct.** Valve memakai perataan 8 byte di Windows dan 4 byte di Linux/macOS. Bila perbedaan ini
  mengubah offset sebuah field, binding memilih offset sesuai OS.
- **Interface berversi.** Accessor dicari saat runtime dari daftar versi, dimulai dari yang terbaru.
- **Sesi P2P.** Pengguna yang mengirim pesan duluan memicu `SessionRequested`. `SteamRelayTransport` menerima
  pengguna yang pernah Anda kirimi pesan, yang Anda `Allow`, atau semua orang bila `AcceptAnyone` aktif.
  `NetAddress` berisi SteamID itu sendiri.

## Ringkasan API

| Tipe | Kegunaan |
|---|---|
| `SteamPlatform` | `TryInit`, `Offline`, `RequiredLibraryFileName`, `RestartRequested` |
| `ISteamPlatform` | `IsAvailable`, `InitResult`, `StatusMessage`, `RunCallbacks`, `User`, `Stats`, `Workshop`, `P2P` |
| `ISteamStats` | `TryGetStat`, `SetStat`, `TryGetAchievement`, `UnlockAchievement`, `ClearAchievement`, `IndicateProgress`, `StoreStats` |
| `ISteamWorkshop` | `GetSubscribedItems`, `TryGetInstallInfo`, `GetItemState`, `SubmitItemAsync` |
| `ISteamP2P`, `SteamRelayTransport` | Pesan P2P dan `ITransport` lewat Steam Datagram Relay |
| `FakeSteamPlatform`, `FakeSteamNetwork` | Steam tiruan di memori untuk tes |

## Catatan performa

- `SteamRelayTransport.TryReceive` mengambil pesan per batch (maksimal 64) ke array yang sudah dialokasikan di awal,
  jadi tidak ada alokasi per paket.
- Pemanggilan stats dan Workshop memarshal string UTF-8, jadi jangan dipanggil setiap frame.

## Keterbatasan

- Belum diverifikasi terhadap Steam sungguhan.
- Belum mencakup lobby Steam, leaderboard, query detail Workshop, cloud save, overlay, dan game server.
- Pada SDK sebelum 1.61, `RequestCurrentStats` dipanggil tetapi hasilnya tidak ditunggu.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

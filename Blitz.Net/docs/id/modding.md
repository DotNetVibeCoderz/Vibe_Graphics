# Modding

Game Blitz.Net bisa di-mod pada tiga tingkat kepercayaan:

- **Mod data** menambah atau mengganti file: sprite, suara, scene, prefab, dan tabel JSON. Virtual file system melapiskannya di atas file game, dan JSON merge patch membuat beberapa mod bisa mengubah tabel yang sama.
- **Mod skrip** membawa graph visual script (`.bvs.json`). Graph itu berjalan di dalam sandbox yang hanya membuka node yang diizinkan oleh permission mod, lengkap dengan batas instruksi, spawn, dan memori. Kalau sebuah mod bermasalah, mod itu dimatikan dan game tetap berjalan.
- **Mod plugin** membawa assembly .NET. Assembly itu adalah kode tepercaya yang dimuat ke `AssemblyLoadContext` yang bisa di-unload. Plugin butuh runtime JIT.

`ModManager` mencari mod dari folder lokal, Steam Workshop, dan mod.io. Ia menyelesaikan dependensi dan urutan muat, memeriksa tanda tangan dan permission, melaporkan konflik, menyimpan pilihan pemain, dan memuat ulang konten secara langsung (hot reload) selama pengembangan.

![Demo modding: empat mod tertanam yang dinyalakan dan dimatikan langsung di pengelola mod dalam game. Elite Goblins (data) dan Wisp Swarm (skrip) aktif, Turbo Gold dihentikan oleh batasnya, dan Player Spy ditolak saat dimuat](../images/demo-modding.png)

| Paket | Isi | AOT dan browser |
|---|---|---|
| `Blitz.Net.Modding` | Manifest, semver, resolver, paket `.blitzmod` dan tanda tangan, virtual file system, merge patch, sandbox skrip, `ModManager`, provider Steam Workshop dan mod.io, serta publikasi | Aman untuk Native AOT; jalan di browser |
| `Blitz.Net.Modding.Plugins` | `IGamePlugin`, load context yang bisa di-unload, `AssemblyPluginLoader`, `EditorExtensionLoader` | **Hanya JIT**: tidak untuk Native AOT dan browser |
| `blitz mod` (CLI) | `new`, `validate`, `pack`, `keygen`, `publish` | – |

## Mulai cepat

**Di dalam game:**

```csharp
using Blitz.Net.Modding;

var mods = new ModManager(new ModEnvironment { GameId = "dungeon", GameVersion = SemVersion.Parse("1.4.0") })
{
    SettingsStore = new FileModSettingsStore("user/mods.json"),   // urutan muat + status aktif
};
mods.AddFolder("mods")                                  // folder yang sudah diekstrak dan file *.blitzmod
    .AddSteamWorkshop(steam)                            // item yang di-subscribe dan sudah terpasang
    .AddModIo(modio, "cache/modio");                    // langganan, diunduh lalu diekstrak
mods.Attach(game);                                      // dipasang ke game.Assets, skrip jalan di game.Scene
await mods.DiscoverAsync();
mods.Apply();                                           // selesaikan, periksa, pasang, jalankan

// setiap frame
mods.Update(dt);

// semua yang dimuat game sekarang sudah melihat mod
var items = game.Assets.Load<string>("data/items.json");   // dengan merge patch dari setiap mod
var goblin = game.Assets.Load<Texture2D>("textures/goblin.png");
```

**Sebuah mod.** `blitz mod new goblin-rework --script` membuat struktur berikut:

```
goblin-rework/
  mod.json
  content/                      dipasang di root aset game
    textures/goblin.png         mengganti textures/goblin.png
    data/enemies.patch.json     merge patch RFC 7386 untuk data/enemies.json
  scripts/goblin.bvs.json       visual script ber-sandbox (entryPoints.scripts)
```

```json
{
  "id": "goblin-rework",
  "name": "Goblin Rework",
  "version": "1.2.0",
  "authors": ["Ana"],
  "description": "Goblin yang lebih pintar.",
  "game": "dungeon",
  "engine": ">=0.1.0 <1.0.0",
  "gameVersion": "^1.4.0",
  "dependencies": { "core-items": "^1.0.0", "music-pack": { "version": "*", "optional": true } },
  "loadAfter": ["hd-textures"],
  "loadBefore": [],
  "permissions": ["audio", "scene.spawn"],
  "entryPoints": { "scripts": ["scripts/goblin.bvs.json"] },
  "content": ["content"]
}
```

Lalu jalankan `blitz mod validate goblin-rework` dan `blitz mod pack goblin-rework --key key.pem`. Unggah dengan `blitz mod publish goblin-rework --modio 1234` atau `--workshop <appId>`.

## Konsep utama

### Manifest

`ModManifest.Parse(json, diagnostics)` tidak pernah melempar exception. Setiap masalah dilaporkan sebagai `ModDiagnostic` dengan kode yang tetap. Hanya `id`, `name`, dan `version` yang wajib.

| Field | Arti |
|---|---|
| `id` | 2-64 karakter: huruf kecil, angka, `.`, `-`, `_` |
| `version` | Semver ketat: `1.2.0`, `2.0.0-beta.1` |
| `game` | Id game. Mod ditolak oleh game lain |
| `engine`, `gameVersion` | Rentang versi yang dicek terhadap `ModEnvironment` |
| `dependencies` | `{ "id": "rentang" }` atau `{ "id": { "version": "rentang", "optional": true } }`. Array `{ "id", "version", "optional" }` juga bisa |
| `loadBefore`, `loadAfter` | Petunjuk urutan. Hanya berlaku untuk mod yang ada, dan diabaikan dengan peringatan kalau bertentangan dengan dependensi |
| `permissions` | Apa yang boleh dipakai skrip (lihat bagian sandbox) |
| `entryPoints` | `scripts` (graph), `plugin` + `pluginType` (assembly), `editorPlugin` |
| `content` | Folder yang dipasang di root virtual file system (bawaan `["content"]`; `"."` memasang seluruh mod) |

**Rentang versi** memakai sintaks npm/Cargo:

| Sintaks | Arti |
|---|---|
| `*` | Versi apa pun |
| `1.2.3` | Tepat versi itu |
| `^1.2.3` | Versi major yang sama (`^0.2.3` tetap di 0.2) |
| `~1.2.3` | Versi minor yang sama |
| `1.x`, `1.2.*` | Wildcard |
| `>=1.0.0 <2.0.0` | Komparator, semuanya wajib terpenuhi |
| `^1 \|\| ^3` | Alternatif |

Seperti di npm, versi prerelease hanya cocok dengan rentang yang menyebut prerelease dari versi yang sama.

### Urutan muat

`ModResolver.Resolve` bekerja berurutan:

1. Kalau ada id ganda, versi tertinggi yang dipakai dan duplikatnya dilaporkan.
2. Mod untuk game atau engine lain ditolak.
3. Mod yang dependensinya hilang atau di luar rentang digagalkan, lalu mod yang bergantung padanya ikut gagal.
4. Siklus dependensi dicari (Tarjan) dan dilaporkan sebagai `a -> b -> c -> a`.
5. Mod diurutkan secara topologis. Urutan prioritasnya: dependensi, lalu petunjuk, lalu urutan pemain (`ModManager.Move`/`SetOrder`), lalu id.

Hasilnya deterministik.

### Virtual file system

`ModFileSystem` adalah sebuah `IAssetSource`. `Mount(assets)` menaruhnya di depan source milik game (lewat `AssetManager.InsertSource` di core), jadi file mod yang menang, dan source sisanya dipakai sebagai dasar untuk patch. Path yang tidak disentuh mod mana pun langsung jatuh ke file game.

| File mod di | Efek |
|---|---|
| `content/x/y.png` | Mengganti `x/y.png`. Kalau dua mod mengganti file yang sama, mod yang lebih belakang dalam urutan muat yang menang, dan bentrokannya dilaporkan sebagai `ModFileConflict` |
| `content/data/items.patch.json` | Menerapkan merge patch RFC 7386 ke `data/items.json`, di atas file dasar atau penggantian terakhir. Beberapa mod bisa mem-patch file yang sama |

Aturan (`ModFileRule`, glob dengan `*`, `**`, dan `?`) mengubah perilaku bawaan per path:

- **`MergeJson`** menjadikan file JSON utuh sebagai patch. Contohnya, `data/*.json` menggabungkan salinan dari setiap mod, bukan menggantinya.
- **`Locked`** menutup sebuah path dari mod, misalnya data anti-cheat atau format save.

`ModManager` mengunci `**/*.bvs.json` secara bawaan, karena skrip game yang diganti lewat VFS akan berjalan dengan kepercayaan penuh milik game.

```json
// data/enemies.json (game)           // content/data/enemies.patch.json (mod)
{ "goblin": { "hp": 30, "speed": 34 },  { "goblin": { "hp": 80 },
  "bat":    { "hp": 10 } }                "bat": null }             // null = hapus
// hasil: { "goblin": { "hp": 80, "speed": 34 } }
```

`JsonMergePatch.Apply`/`Create` bersifat publik, jadi tool bisa membuat patch dari salinan yang sudah diedit.

### Mod skrip dan sandbox

Skrip di `entryPoints.scripts` berjalan sebagai `ModScriptNode`, yaitu visual script yang diinterpretasi, di bawah node `ModSandbox` milik masing-masing mod. Semua yang di-spawn mod juga berada di bawah sandbox itu. Sebelum sebuah skrip berjalan, `ModScriptValidator` memeriksa tiga hal:

- **Tipe node.** Setiap tipe node harus terbuka untuk mod dan diizinkan oleh permission yang diminta mod dan diberikan game (`Policy.GrantablePermissions`). Selain itu dilaporkan sebagai `MOD030 permission denied`.

  | Permission | Node |
  |---|---|
  | (selalu) | Event (ready, update, fixed update, timer, signal); node flow, math, logic, vector, string, color, list, variabel, dan fungsi; time; print; get dan set transform serta visibilitas; move; look at; emit signal; queue free |
  | `input` | `event.input`, `input.*` |
  | `audio` | `scene.play_sound` |
  | `animation` | `scene.play_animation` |
  | `scene.spawn` | `scene.spawn` (dibatasi) |
  | `scene.signals` | `scene.broadcast` |
  | `physics` | Event body masuk dan keluar |
  | `scene.query` | `scene.find_node`, `scene.find_in_group`, dan path node di luar mod. **Bawaannya tidak bisa diberikan** |
  | `file`, `network` | Dicadangkan untuk node buatan game. **Bawaannya tidak bisa diberikan** |

  Node kustom yang didaftarkan game untuk skripnya sendiri **tidak** terlihat oleh mod.
- **Literal node.** Kecuali mod punya `scene.query`, literal node hanya boleh menunjuk skrip itu sendiri, `$parent` (root mod), atau path di bawahnya. Ini berlaku untuk literal pin maupun variabel node, jadi mod hanya bisa menjangkau node game lewat apa yang diberikan API game.
- **File scene dan prefab.** File scene dan prefab dari mod tidak boleh berisi `VisualScriptNode`. Dengan begitu skrip tanpa sandbox tidak bisa diselundupkan lewat jalur itu.

Game membuka API pilihan lewat `ModApi.Register`. Node-node ini adalah node `VsNodeRegistry` biasa di namespace `game.` (`ModApi.Namespace`), masing-masing dijaga satu permission:

```csharp
ModPermissions.Define("economy", "Mengubah emas pemain.");
mods.Policy.GrantablePermissions.Add("economy");
ModApi.Register(new VsNodeDefinition(
    new VsNodeInfo("game.give_gold", "Give Gold", "Game", "Menambah emas.", VsNodeKind.Impure),
    s => s.ExecIn().In("amount", VsType.Int, "1").ExecOut(),
    static (ref VsContext c) => { Player.Gold += Math.Clamp(c.I(0), 0, 100); return 0; }),
    permission: "economy");

// di dalam implementasi node: siapa yang memanggil?
if (ModSandbox.Of(c) is { } sandbox && sandbox.Adopt(enemy)) { /* milik mod; jatah spawn terpakai */ }
```

**Batas** (`ModSandboxPolicy`, per mod):

| Batas | Bawaan | Yang dihitung |
|---|---|---|
| `MaxInstructionsPerEvent` | 5.000 | Setiap dispatch event atau coroutine yang dilanjutkan. Termasuk iterasi loop dan instruksi di badan fungsi |
| `MaxInstructionsPerFrame` | 20.000 | Semua skrip mod dalam satu frame |
| `MaxSpawnsPerFrame` | 16 | `scene.spawn` dan `ModSandbox.Adopt` |
| `MaxNodes` | 256 | Node di bawah root mod |
| `MaxVariableBytes` | 256 KB | Perkiraan ukuran variabel list dan string |

**Fault.** Pelanggaran batas atau exception dari node mana pun mematikan mod:

1. Sisa instruksi di frame itu dilewati, jadi loop dan stack langsung terurai.
2. Sandbox dan semua yang di-spawn mod dibebaskan.
3. `ModManager.ModFaulted` terpicu, dengan `MOD033` (batas) atau `MOD034` (exception).
4. Pada `Update` berikutnya, konten mod itu, dan konten mod yang bergantung padanya, keluar dari VFS.
5. Dengan `DisableFaultedMods` (bawaan), mod tetap mati. `ModInfo.LastFault` menyimpan alasannya sampai pemain menyalakan mod itu lagi.

**Hook interpreter.** Penghitungan memakai dua hook di interpreter. Yang pertama adalah `ExecuteOp` virtual yang sudah ada, yang melihat setiap instruksi event graph. Yang kedua adalah `VisualScriptNode.OnFunctionInstruction`, yang melihat setiap instruksi badan fungsi, sehingga rekursi pun ikut dibatasi.

### Tanda tangan

Tanda tangan berupa tanda tangan ECDSA P-256 atas *manifest hash konten*: SHA-256 setiap file, diurutkan menurut path. Tanda tangan disimpan di `signature.json` bersama kunci publik penandatangan, jadi menambah, menghapus, atau mengubah file apa pun akan merusaknya.

```csharp
using var key = ModSigningKey.Create();                  // atau ModSigningKey.FromPem(File.ReadAllText("key.pem"))
ModPackager.PackFolder("goblin-rework", "goblin-rework.blitzmod", key);
mods.Signatures.TrustedKeys.Add(key.Fingerprint);        // atau kunci publik base64
mods.Signatures.RequireSignatures = true;                // tanpa ini mod tanpa tanda tangan tetap dimuat dengan MOD020 (peringatan)
```

`ModSignatures.Verify` mengembalikan salah satu status berikut:

| Status | Arti |
|---|---|
| `Valid` | Tanda tangan benar dan kuncinya dipercaya |
| `Untrusted` | Tanda tangan benar, tetapi kuncinya tidak dipercaya |
| `Invalid` | Ada file yang diubah, ditambah, atau dihapus (selalu error) |
| `Unsigned` | Mod tidak punya tanda tangan |
| `Unavailable` | Platform tidak bisa memeriksa tanda tangan. Browser tidak punya ECDSA |

### Paket

File `.blitzmod` adalah zip dari folder mod. `ModPackager.Pack`:

- memvalidasi manifest lebih dulu;
- membuang file berawalan titik, `bin/`, `obj/`, dan tanda tangan lama;
- menulis entri secara berurutan dengan timestamp tetap, jadi input yang sama menghasilkan paket yang identik byte per byte.

`MemoryModSource.FromPackage` dan `ModInstall.ExtractSafely` menolak entri zip-slip.

### Source dan provider

| Tipe | Kegunaan |
|---|---|
| `FolderModSource` | Mod yang sudah diekstrak (pengembangan, instalasi Workshop). File dibaca utuh, jadi tidak pernah dibiarkan terkunci |
| `MemoryModSource` | Paket (`FromPackage`), mod tertanam (`FromEmbeddedResources`, jalan di browser), pengujian |
| `FolderModProvider` | Subfolder dengan `mod.json` dan file `*.blitzmod` |
| `SourceModProvider` | Source yang sudah ada (`FromEmbedded(assembly)`) |
| `SteamWorkshopModProvider` | Item yang di-subscribe dan sudah terpasang, lewat `ISteamPlatform`. Item bertanda `NeedsUpdate` melaporkan `UpdateAvailable` |
| `ModIoModProvider` | Langganan mod.io. Setiap file live diunduh (MD5 dicek oleh `ModIoClient`) dan diekstrak ke `{cache}/{modId}/{fileId}`. Dengan `AutoUpdate` (bawaan), file baru diunduh dan yang lama dihapus; kalau tidak, `UpdateAvailable` diset dan salinan cache tetap dimuat. `CheckForUpdatesAsync` memeriksa tanpa mengunduh |

Untuk menanam mod di dalam game (begitulah demo galeri berjalan di browser):

```xml
<EmbeddedResource Include="Mods\**\*" LogicalName="Mods/%(RecursiveDir)%(Filename)%(Extension)" />
```

```csharp
mods.AddEmbedded(typeof(MyGame).Assembly);   // satu mod per folder Mods/<folder>
```

### Pengelola mod

| Member | Fungsi |
|---|---|
| `Mods`, `Get(id)` | Semua mod yang ditemukan (`ModInfo`: manifest, asal, `State`, `Diagnostics`, `Signature`, `Granted`, `Sandbox`, `Plugin`, `LoadIndex`, `LastFault`) |
| `SetEnabled`, `Move`, `SetOrder` | Daftar milik pemain. Disimpan lewat `SettingsStore` (`FileModSettingsStore`, `MemoryModSettingsStore`) |
| `Apply()` | Menghentikan semuanya, lalu menyelesaikan, memeriksa, memasang, memuat plugin, dan menjalankan skrip. Mod yang gagal dilaporkan, tidak pernah dilempar sebagai exception |
| `LoadOrder`, `Conflicts`, `Diagnostics`, `Report()` | Yang ditampilkan UI dan log |
| `Update(dt)` | Menangani fault dan, dengan `HotReload`, memeriksa perubahan file |
| `CheckForChanges()` | Hot reload, dijelaskan di bawah |
| `StopAll()`, `Dispose()` | Melepas semuanya |

`CheckForChanges()` bereaksi sesuai yang berubah:

- **Konten:** konten yang berubah dilapis ulang dan cache aset dibersihkan.
- **Skrip:** skrip yang berubah divalidasi ulang dan dijalankan ulang.
- **Manifest dan mod yang gagal:** perubahan manifest, atau perubahan apa pun pada mod yang gagal, membuat semuanya diterapkan ulang.

### Plugin assembly (`Blitz.Net.Modding.Plugins`)

```csharp
mods.UseAssemblyPlugins();   // mengisi PluginLoader kalau runtime mendukung

public sealed class MyPlugin : IGamePlugin
{
    public void OnLoad(IPluginContext ctx) => ctx.RegisterModApiNode(myNode, "economy");   // dibatalkan saat unload
    public void OnEnable() { }
    public void OnDisable() { }
    public void OnUnload() { /* lepaskan semua referensi game ke objek-objekmu */ }
}
```

**Cara pemuatannya:**

- Setiap plugin dimuat dari memori ke `PluginLoadContext` collectible miliknya sendiri, jadi DLL-nya tidak pernah terkunci.
- Assembly engine dan framework (`Blitz.Net*`, `System*`, `Microsoft*`, `Avalonia*`, dan apa pun yang sudah dimuat) dipakai bersama dari context bawaan. Karena itu tipe plugin mengimplementasikan interface milik game itu sendiri.
- Dependensi lain dibaca dari sebelah plugin.
- Saat unload, `OnDisable` dan `OnUnload` dijalankan, lalu registrasi milik context dibatalkan (misalnya `RegisterModApiNode`), lalu `AssemblyLoadContext.Unload` dijalankan.
- Test memastikan context benar-benar dikoleksi GC, dengan `WeakReference` dan loop GC.

> **Plugin adalah kode tepercaya.** .NET tidak bisa men-sandbox assembly: plugin bisa membaca file, membuka socket, dan memakai reflection seperti game itu sendiri. Muat plugin hanya dari sumber yang dipercaya pemain, dan pertimbangkan `RequireSignatures`. Pakai mod skrip kalau butuh sandbox.
>
> **Plugin butuh runtime JIT.** Plugin tidak jalan di build Native AOT maupun di browser. Di sana `PluginLoader` tidak diisi atau tidak didukung, dan mod plugin gagal dengan rapi lewat `MOD050`. Mod skrip jalan di mana saja.

**Ekstensi editor** dikirim sebagai mod dengan `entryPoints.editorPlugin` dan memakai loader yang sama. Editor bisa memanggil:

```csharp
var loaded = EditorExtensionLoader.LoadFromFolder<IEditorPlugin>(Path.Combine(projectDir, "mods"), EditorPlugins.Register);
```

Loader-nya generik, jadi paket ini tidak bergantung pada editor.

### Publikasi

| API atau perintah | Fungsi |
|---|---|
| `blitz mod pack <folder> [--key key.pem]` | Memvalidasi dan menulis `id-versi.blitzmod` |
| `ModPublisher.PublishToWorkshopAsync(steam, folder, options)` | Memvalidasi, menyiapkan, dan (opsional) menandatangani mod, lalu mengirimnya dengan judul dan deskripsi dari `mod.json`. Panggil `RunCallbacks` selama menunggu |
| `ModPublisher.PublishToModIoAsync(client, modId, folder, changelog, key)` | Memaketkan mod ke zip dan mengunggahnya sebagai file baru, dengan versi dari manifest |
| `blitz mod publish <folder> --modio <modId>` | Butuh `MODIO_GAME_ID` dan `MODIO_ACCESS_TOKEN` |
| `blitz mod publish <folder> --workshop <appId> [--item <id>]` | Butuh Steam yang sedang berjalan |
| `blitz mod keygen -o key.pem` | Membuat kunci penanda tangan dan mencetak fingerprint-nya. Jangan simpan kunci di repositori |

## Kode diagnostik

| Kode | Arti | Kode | Arti |
|---|---|---|---|
| MOD001 | mod.json tidak ada atau bukan JSON | MOD020 | Tanpa tanda tangan (peringatan, atau error kalau tanda tangan diwajibkan) |
| MOD002 | Field wajib tidak ada | MOD021 | Tanda tangan atau hash file tidak cocok |
| MOD003 | Id tidak valid | MOD022 | Penandatangan tidak dipercaya |
| MOD004 | Versi tidak valid | MOD023 | Tanda tangan tidak bisa dicek di platform ini |
| MOD005 | Rentang versi tidak valid | MOD024 | Ditandatangani kunci tepercaya (info) |
| MOD006 | Tipe JSON salah | MOD030 | Permission ditolak (node, path node, atau skrip di dalam scene) |
| MOD007 | Permission tak dikenal (peringatan) | MOD031 | Permission tidak diberikan oleh game ini |
| MOD008 | Path keluar dari folder mod | MOD032 | Skrip tidak ada atau tidak valid |
| MOD009 | Field tak dikenal (peringatan) | MOD033 | Batas terlampaui; mod dimatikan |
| MOD010 | Id ganda | MOD034 | Exception di skrip; mod dimatikan |
| MOD011 | Game salah | MOD040 | Konflik file (peringatan) |
| MOD012 | Versi engine atau game di luar rentang | MOD041 | File terkunci (peringatan) |
| MOD013 | Dependensi tidak ada | MOD042 | Merge patch gagal |
| MOD014 | Versi dependensi di luar rentang | MOD050 | Plugin tidak didukung (AOT, browser, tanpa loader) |
| MOD015 | Dependensi gagal | MOD051 | Plugin gagal dimuat atau melempar exception |
| MOD016 | Siklus dependensi | MOD060 | Sumber Workshop atau mod.io gagal |
| MOD017 | Petunjuk urutan diabaikan (peringatan) | MOD061 | Ada pembaruan (info) |
| MOD018 | Bergantung pada diri sendiri | | |

## Ringkasan API

| API | Kegunaan |
|---|---|
| `ModManifest`, `ModDependency`, `ModEntryPoints` | `mod.json`: `Parse` (dengan diagnostik), `ToJson`, `IsValidId` |
| `SemVersion`, `VersionRange` | Semver 2.0 dan rentang gaya npm |
| `ModResolver`, `ModResolution`, `ModEnvironment` | Validasi, dependensi, siklus, urutan muat topologis |
| `ModDiagnostic`, `ModSeverity`, `ModCodes` | Temuan dengan kode tetap |
| `IModContentSource`, `FolderModSource`, `MemoryModSource`, `ModPath` | File mod |
| `ModFileSystem`, `ModLayer`, `ModFileRule`, `ModFileMode`, `ModFileConflict` | Virtual file system |
| `JsonMergePatch` | `Apply`/`Create` RFC 7386 |
| `ModPackager`, `ModSignatures`, `ModSigningKey`, `ModInstall` | Paket dan tanda tangan |
| `ModPermissions`, `ModApi`, `ModSandboxPolicy`, `ModSandbox`, `ModScriptNode`, `ModScriptValidator` | Sandbox skrip |
| `ModManager`, `ModInfo`, `ModState`, `ModSignaturePolicy`, `ModSettings`, `IModSettingsStore` | Pengelolaan mod |
| `IModProvider`, `ModCandidate`, `FolderModProvider`, `SourceModProvider`, `SteamWorkshopModProvider`, `ModIoModProvider` | Pencarian mod |
| `ModPublisher`, `WorkshopPublishOptions`, `ModPublishResult` | Publikasi |
| `IModPluginLoader`, `IModPluginHandle`, `ModHostContext` | Sambungan plugin (core yang aman AOT tidak memuat assembly) |
| `IGamePlugin`, `IPluginContext`, `AssemblyPluginLoader`, `PluginLoadContext`, `PluginHost`, `LoadedPlugin<T>`, `EditorExtensionLoader` | `Blitz.Net.Modding.Plugins` |

## Catatan performa

- **Sandbox.** Biaya per instruksi hanya satu penambahan penghitung dan dua perbandingan. Instruksi di badan fungsi juga membayar satu panggilan virtual. Skrip tetap bebas alokasi seperti interpreter biasa.
- **Pemeriksaan per frame.** Sekali per frame, setiap sandbox menghitung ulang subtree-nya dan memperkirakan ukuran variabel skripnya, keduanya tanpa alokasi. Jaga `MaxNodes` di kisaran ratusan.
- **VFS.** File hasil patch disusun sekali lalu di-cache sampai rebuild berikutnya, dan `AssetManager` meng-cache aset yang dimuat seperti biasa. `Apply` membersihkan cache aset supaya aset dimuat ulang dengan mod yang baru; menyalakan atau mematikan mod sebaiknya dilakukan di layar loading.
- **Pemeriksaan saat `Apply`.** Pengecekan tanda tangan meng-hash setiap file mod, dan pemindaian konten membaca setiap file `.json`. Keduanya hanya berjalan saat `Apply`.
- **Hot reload.** Hot reload memeriksa stempel file secara berkala. Nyalakan hanya saat pengembangan.

## Keterbatasan

- **Batas.** Batas mengukur jumlah instruksi dan spawn, bukan waktu. Node API game yang lambat adalah tanggung jawab game. Angka memori variabel hanya perkiraan (list dan string).
- **Plugin.** Plugin tidak di-sandbox dan butuh JIT (lihat di atas). Library native di dalam plugin tidak didukung.
- **Scene dari mod.** Scene dari mod tidak boleh berisi node skrip. Skrip hanya masuk lewat `entryPoints.scripts`.
- **Hot reload skrip.** Hot reload menjalankan ulang skrip mod, jadi variabelnya kembali ke awal.
- **Konflik.** Konflik dilaporkan per file. Merge patch tidak pernah dianggap konflik, bahkan kalau dua mod mengisi key yang sama; mod yang belakangan yang menang.
- **Tanda tangan.** Tanda tangan tidak bisa dicek di browser (`Unavailable`). Provider Steam dan mod.io butuh file system, jadi di browser pakai mod tertanam.
- **UI urutan muat.** Resolver hanya mengikuti urutan pemain selama dependensi dan petunjuk masih memberi pilihan. UI sebaiknya menampilkan `LoadOrder`, bukan daftar mentahnya.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

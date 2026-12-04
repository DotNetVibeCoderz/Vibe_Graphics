# Arsitektur

Blitz.Net adalah kumpulan library .NET 10 kecil yang berlapis. Core-nya tidak punya dependensi di luar base class library. Host, modul, dan tool dibangun di atasnya, dan setiap fitur yang dipercepat dengan Rust juga punya implementasi managed di balik interface yang sama.

```
 ┌─────────────────────────────── your game ───────────────────────────────┐
 │                                                                          │
 │  Hosts            Blitz.Net.Avalonia  ·  Blitz.Net.Blazor  ·  headless   │
 │                                                                          │
 │  Modules          Physics · Audio(+OpenAL) · Networking · AI             │
 │                        │                                                 │
 │                        └── optional ──► Blitz.Net.Native ──C ABI──► Rust │
 │                                                                          │
 │  Core             Blitz.Net: loop · rendering · lighting · scene · ECS   │
 │                   tilemaps · animation · particles · input · assets      │
 │                                                                          │
 │  Tools            blitz CLI · dotnet new templates · galleries           │
 └──────────────────────────────────────────────────────────────────────────┘
```

## Proyek

| Proyek | Bergantung pada | Peran |
|---|---|---|
| `src/Blitz.Net` | hanya BCL | Core engine |
| `src/Blitz.Net.Avalonia` | core, Avalonia 11 | Host jendela desktop (`BlitzView`, `BlitzDesktop`) |
| `src/Blitz.Net.Blazor` | core, ASP.NET Core Components | Host browser (`<BlitzCanvas>`) |
| `src/Blitz.Net.Physics` | core | Rigid body, collider, joint, character controller |
| `src/Blitz.Net.Native` | core, physics | Binding P/Invoke ke library Rust |
| `native/blitz_native` | Rust: rapier2d | Fisika, A*, kernel partikel di balik C ABI |
| `src/Blitz.Net.Audio` / `.OpenAL` | core | Software mixer dan efek; output OpenAL |
| `src/Blitz.Net.Networking` | core | Transport, client/server, rollback, lag compensation |
| `src/Blitz.Net.AI` | core | Behavior, navigasi, procedural generation, fitur LLM |
| `tools/Blitz.Net.Cli` | core, AI | Perintah `blitz` |
| `templates/Blitz.Net.Templates` | — | Template `dotnet new` |
| `samples/*` | semuanya | Library demo dan dua galeri |

## Frame

Host memegang jam dan memanggil `Game.Tick(elapsedSeconds)` sekali untuk setiap frame yang ditampilkan:

1. **Input:** `Input.BeginFrame()` mengunci (latch) semua yang diteruskan host sejak frame sebelumnya (tombol, mouse, sentuhan, gamepad, teks). Ketukan singkat yang mulai dan selesai di antara dua frame tidak akan hilang.
2. **Fixed step:** sebuah akumulator menjalankan `FixedUpdate` (beserta `FixedSystems` milik scene) pada `FixedUpdateHz`. Jumlahnya dibatasi oleh `MaxFixedStepsPerFrame` untuk menghindari "spiral of death" setelah terjadi hitch. `GameTime.Alpha` memberi tahu proses render seberapa jauh posisinya di antara dua step.
3. **Update:** `Update`, lalu scene tree (`OnUpdate` pada setiap node, kemudian `Systems` ECS).
4. **Draw:** `Draw` me-render ke `Framebuffer`. Jika ada scene, tree melakukan culling terhadap kamera, mengurutkan berdasarkan `ZIndex`, menggambar world node melalui kamera, menerapkan pencahayaan dan efek post, lalu menggambar node `CanvasLayer` (UI) di screen space.
5. **Present:** host menyalin `Framebuffer` ke layar. Di desktop ini berupa memcpy ke `WriteableBitmap`; di browser, berupa salinan `MemoryView` ke `ImageData`, tanpa serialisasi.

## Model rendering

Rendering memakai **software rasterizer multithread** di atas framebuffer RGBA premultiplied (`Texture2D.Pixels`, satu `uint` per piksel). Ini pilihan yang disengaja:

- **Sama di mana pun.** Output identik piksel demi piksel di Windows, Linux, macOS, WebAssembly, dan CI headless, sehingga screenshot bisa diuji dengan pendekatan golden test.
- **Bebas masalah driver GPU.** Tidak ada kompilasi shader dan tidak ada context loss, serta sangat ramah Native AOT.
- **Cepat untuk 2D.** `SpriteBatch.End()` membagi target menjadi band horizontal dan merasterisasinya secara paralel. Blending berupa struct generik (`IBlender` dengan `Blend` static abstract), sehingga inner loop dispesialisasi per blend mode tanpa panggilan virtual. Sprite yang hanya mengalami translasi memakai jalur cepat mirip memcpy.

Interface `IGridPathfinder`, `IParticleKernel`, dan backend fisika menunjukkan pola yang dipakai untuk akselerasi. Backend GPU (wgpu lewat lapisan Rust) ada di [roadmap](../../PLAN.md) dan akan dipasang di level `SpriteBatch` tanpa mengubah kode game.

## Scene tree + ECS

Engine ini adalah hibrida:

- **Scene tree** (`Node`, `Node2D`, `SceneTree`) untuk hal-hal yang punya identitas dan perilaku: pemain, pintu, panel UI. Node punya lifecycle (`OnEnterTree`, `OnReady`, `OnUpdate`, `OnFixedUpdate`, `OnExitTree`), group, path, dan transform global yang di-cache dengan propagasi dirty. Scene diserialisasi ke JSON lewat `NodeRegistry` (tanpa reflection), bisa dikemas menjadi prefab (`PackedScene`), dan bisa di-nest (`SceneInstance`).
- **ECS** (`World`, `Entity`, `SystemBase`, `SystemScheduler`) untuk banyak hal yang serupa. Komponen berupa struct dalam sparse set yang diindeks oleh type id generik statis. Sistem mendeklarasikan `Reads<T>()`/`Writes<T>()`, dan scheduler mengelompokkan sistem yang tidak saling konflik ke dalam stage yang berjalan paralel.

Keduanya hidup dalam `SceneTree` yang sama, sehingga sebuah node bisa memunculkan entity dan sebuah sistem bisa membaca state node.

## Job dan threading

`JobScheduler` menjalankan struct job (`IJobParallelFor`, `IJobRange`) di thread pool tanpa alokasi per panggilan. `JobScheduler.Enabled` bernilai `false` di WebAssembly, tempat setiap API paralel kembali ke loop biasa, sehingga kode yang sama bisa jalan di browser. Kode game sendiri berjalan di satu thread. Paralelisme dipakai di dalam engine (rasterisasi, stage ECS, kernel partikel) saat data dipartisi dan hasilnya deterministik.

## Lapisan native (Rust)

Modul Rust dikompilasi menjadi satu `cdylib` (`blitz_native`) yang mengekspos C ABI datar. Sisi .NET (`Blitz.Net.Native`) mengikatnya dengan P/Invoke `LibraryImport` hasil source generator, dan mengirim data sebagai span di atas buffer yang di-pin atau dibagi, bukan sebagai objek yang di-marshal. Setiap fitur native mengimplementasikan interface managed (`IGridPathfinder`, `IParticleKernel`, backend fisika), sehingga:

- game memilih backend dengan satu baris, dan
- saat library native tidak ada (WebAssembly, platform yang tidak didukung), implementasi managed yang dipakai.

Lihat [Modul native (Rust)](native-rust.md).

## Aturan desain

- **Aman untuk Native AOT dan trimming:** tidak ada reflection tak terbatas. JSON memakai `Utf8JsonWriter`/`JsonDocument` atau source generation, dan tipe node didaftarkan dengan factory.
- **Tanpa alokasi di hot path:** span, struct enumerator, buffer yang di-pool, dan query `ref`. Test memastikan nol alokasi untuk audio mixer, pencarian A*, dan tick behavior tree.
- **Deterministik di tempat yang penting:** `FastRandom` (xoshiro128**) adalah struct yang bisa di-seed, dan simulasi fixed-step serta rollback netcode bergantung padanya.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

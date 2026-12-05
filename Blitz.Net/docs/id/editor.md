# Editor

Blitz.Net Editor adalah editor scene desktop berbasis Avalonia. Editor ini membuka sebuah folder sebagai proyek, mengedit scene dan prefab `*.scene.json` lengkap dengan undo/redo, menjalankan scene di panel Game, dan dilengkapi profiler CPU, frame debugger, serta konsol C#. Semua bagian editor bisa diperluas oleh plugin lewat `Blitz.Net.Editor.Sdk`.

![Editor: pohon scene, viewport dengan gizmo geser pada sprite terpilih, inspector, dan konsol](../images/editor-main.png)

> **Bukan Native AOT.** Editor (`tools/Blitz.Net.Editor`) dan SDK-nya (`tools/Blitz.Net.Editor.Sdk`) adalah aplikasi JIT karena memakai Roslyn scripting dan memuat plugin saat runtime. Game tetap aman untuk AOT: scene hanyalah JSON yang dibaca oleh `PackedScene` di core, tanpa refleksi.

## Mulai cepat

```bash
dotnet run --project tools/Blitz.Net.Editor                               # membuka proyek contoh
dotnet run --project tools/Blitz.Net.Editor -- --project path/ke/game-anda
```

Proyek bisa berupa folder apa saja. Pengaturan tambahan ditulis di `blitz.project.json`, yang sifatnya opsional:

```json
{
  "name": "Game Saya",
  "mainScene": "scenes/main.scene.json",
  "width": 640, "height": 360,
  "clearColor": "#1B1838FF",
  "gameProject": "src/GameSaya/GameSaya.csproj"
}
```

Cara memuat scene buatan editor di dalam game:

```csharp
using Blitz.Net.Editor.Nodes;

// TileMapNode, LightNode2D, dan LightingEnvironment2D adalah node core dan dimuat tanpa SDK.
// EditorNodes.Register() hanya perlu untuk scene lama yang masih memakai nama tipe SDK yang sudah obsolete.
Assets.AddDirectory("content");
Scene = new SceneTree(Assets.Load<PackedScene>("scenes/main.scene.json").Instantiate(Assets));
```

## Jendela editor

| Area | Panel bawaan |
|---|---|
| Kiri | **Scene** (pohon node), **Assets** (penjelajah aset) |
| Tengah | **Scene** (viewport dengan tab dokumen), **Game** (mode main) |
| Kanan | **Inspector** |
| Bawah | **Console**, **Profiler**, **Frame debugger** |

- **Docking.** Seret tab ke area lain, atau klik kanan lalu pilih *Move to*.
  - Tombol panah di tiap area menciutkan area itu. Area samping menjadi rel dengan tab vertikal, sedangkan area bawah tinggal strip tabnya.
  - Ukuran area diatur dengan splitter.
  - Tata letak disimpan di `%APPDATA%/Blitz.Net/Editor/layout.json`. *View › Reset layout* mengembalikan susunan awal.
- **Bilah perintah.** Bilah ini berisi tombol alat (pilih, geser, putar, skala), sakelar snapping beserta ukuran grid, *+ Node*, tombol Play/Pause/Step/Stop, Undo/Redo, dan sakelar hot reload.
- **Bilah status.** Bilah ini menampilkan mode EDIT, PLAYING, atau PAUSED. Saat game berjalan, seluruh bilah berubah amber dan panel Game diberi bingkai "LIVE" berwarna amber. Dengan begitu mode main tidak mungkin tertukar dengan mode edit.
- **About.** Buka lewat tombol petir atau *Help › About*. Di sana tercantum kredit: *Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil · Made by Gravicode Studios, led by Kang Fadhil*.

### Pintasan keyboard

| Tombol | Fungsi |
|---|---|
| Ctrl+S / Ctrl+Shift+S | Simpan / Simpan sebagai |
| Ctrl+N / Ctrl+O | Scene baru / Buka scene |
| Ctrl+Z / Ctrl+Y (atau Ctrl+Shift+Z) | Undo / Redo |
| Q / W / E / R | Alat pilih / geser / putar / skala |
| F | Fokuskan kamera ke pilihan (atau seluruh scene) |
| Delete | Hapus pilihan |
| Ctrl+D | Duplikat |
| Ctrl+A | Pilih semua |
| F2 atau klik ganda | Ganti nama di pohon scene |
| F5 / F6 / F7 / Shift+F5 | Main / Jeda / Maju satu frame / Berhenti |
| Seret tombol tengah, atau Spasi + seret | Geser viewport |
| Roda mouse | Zoom ke arah kursor |

Pintasan satu tombol diabaikan selama Anda mengetik di kotak teks atau saat panel Game yang sedang berjalan memegang fokus. Dalam kondisi itu, tombolnya diteruskan ke game.

## Konsep utama

### Mengedit scene

- **Viewport.** Viewport adalah sebuah `BlitzView` yang menjalankan `Game` khusus editor dengan kamera editor.
  - Scene yang diedit hanya *digambar*, tidak pernah di-*update*, jadi kode gameplay tidak berjalan selama Anda mengedit.
  - Yang tampak di viewport: grid, sumbu dunia, kotak layar game, ikon lampu dan kamera, serta braket seleksi bergaya HUD.
- **Alat.**
  - **Memilih.** Klik untuk memilih. Shift atau Ctrl menambah atau melepas node dari pilihan. Seret di area kosong untuk memilih dengan kotak. Node yang sudah terpilih bisa langsung diseret untuk memindahkannya.
  - **Geser (W)** punya panah X, panah Y, dan pegangan bebas di tengah.
  - **Putar (E)** punya cincin di sekitar titik pusat pilihan.
  - **Skala (R)** punya pegangan X, pegangan Y, dan pegangan seragam di tengah.
  - **Snapping.** Bila aktif, posisi menempel ke grid, rotasi ke kelipatan 15°, dan skala ke kelipatan 0,1.
- **Pohon scene.**
  - Node bisa diganti namanya, dihapus, atau diduplikat. Visibilitas dan kunci bisa diatur per node.
  - Untuk memindahkan node ke induk lain, seret lalu lepas. Lepaskan di tepi atas atau bawah baris untuk menyisipkannya sebagai saudara, atau di tengah baris untuk menjadikannya anak.
  - Node baru ditambahkan dari menu yang berisi `NodeRegistry.RegisteredTypes`.
  - Node yang dikunci tidak bisa dipilih di viewport. Status kunci disimpan di `meta` dengan kunci `editor.locked`.
- **Grup** diedit di inspector.
- **Penjelajah aset.** Panel ini menampilkan PNG beserta thumbnail, file `*.scene.json`, JSON atlas (file `.json` yang punya pasangan `.png` dengan nama sama), dan file audio.
  - Melepas PNG ke viewport membuat `Sprite2D`.
  - Melepas scene membuat `SceneInstance`.
  - Melepas aset ke salah satu baris pohon scene menjadikannya anak dari node di baris itu.

### Inspector tanpa refleksi

1. Node terpilih diserialisasi lewat `Save(NodeWriter)` miliknya sendiri (`NodeState.SaveProps`).
2. Tiap field JSON diberi editor sesuai tipenya: angka, bool, string, warna (dengan pemilih HSV), `Vector2`, `RectI`, sudut (tampil dalam derajat, disimpan dalam radian), path aset, atau JSON mentah.
3. Setiap perubahan ditulis balik lewat `Load(NodeReader)`.

Label dan huruf sumbu bisa diseret ke kiri atau kanan untuk mengubah nilai (Shift ×10, Alt ×0,1).

Tipe node biasanya tidak menyimpan nilai default. Karena itu inspector memakai `FieldHint` untuk mengetahui jenis dan nilai default tiap field. Node bawaan sudah punya hint. Untuk tipe Anda sendiri, daftarkan seperti ini:

```csharp
InspectorSchema.Register<Spring2D>(
    new FieldHint("stiffness", FieldKind.Float, "40", Step: 0.5f),
    new FieldHint("anchor", FieldKind.Vector2, "[0,0]"));
```

### Undo dan redo

Setiap dokumen punya `UndoStack` sendiri. Perintah merujuk node lewat **path indeks** dari root scene, bukan lewat referensi objek. Dengan cara ini riwayat tetap valid walaupun node yang dihapus dibuat ulang oleh undo.

| Perintah | Dipakai untuk |
|---|---|
| `SetPropertyCommand` | Satu properti (granular). Seret angka dan warna digabung menjadi satu langkah lewat merge id. |
| `TransformCommand` | Satu seretan gizmo pada beberapa node sekaligus, dicatat sekali saat mouse dilepas |
| `AddNodeCommand`, `DeleteNodesCommand`, `ReparentCommand`, `RenameCommand`, `GroupCommand`, `MetaCommand` | Perubahan struktur |
| `ReplaceSubtreeCommand`, `SceneSnapshotCommand` | Perubahan struktur berbasis snapshot (konversi prefab, edit massal oleh plugin) |
| `CompositeCommand`, `DelegateCommand` | Menggabungkan beberapa perintah, dan state di luar scene |

Pengujian memastikan bahwa urutan undo/redo yang panjang menghasilkan JSON scene yang sama persis, byte demi byte, di setiap langkah.

### Prefab

Prefab adalah file `*.scene.json`, dan `SceneInstance` menyisipkannya ke dalam scene lain.

- **Save branch as prefab** (di menu konteks pohon scene) menulis cabang ke `prefabs/<nama>.scene.json` dengan transform root cabang di-reset. Cabang aslinya lalu diganti dengan instance pada transform yang sama.
- **Open prefab** membuka file prefab di tab dokumen tersendiri. Begitu disimpan, instance-nya di scene lain yang sedang terbuka ikut diperbarui.
- **Instance** diberi lencana **PREFAB**, dan isinya tampil redup.
  - Isi instance tidak ikut tersimpan bersama scene.
  - **Apply to prefab** menulis isi yang sudah diedit kembali ke file prefab, dan semua instance ikut diperbarui.
  - **Revert** memuat ulang isi instance dari file.
  - Kedua aksi ini bisa di-undo.

### Mode main

Saat Play ditekan, dokumen yang sedang diedit diserialisasi lalu dibangun ulang sebagai **salinan** di `PlayGame`, dan salinan itulah yang tampil di panel Game.

- Berhenti (Stop) cukup membuang salinan tersebut, sehingga kondisi edit sama persis seperti sebelum Play.
- Jeda (Pause) menghentikan tick game. Maju satu frame (Step) memajukan game tepat satu frame.
- Jika kode game melempar exception, sesi game ditandai *faulted*: pesannya masuk log dan game dijeda. Editor sendiri tetap berjalan.

### Diagnostik

![Profiler: riwayat frame, flame bar, dan scope teratas](../images/editor-profiler.png)

- **Profiler** (`Blitz.Net.Diagnostics.Profiler` di core):
  - **Scope.** `using var _ = Profiler.Scope("Physics");` membuka scope bertingkat.
  - **Yang dicatat.** `Game.Tick` mencatat fase *Input, Fixed, Update, Draw, Post*. Pohon scene mencatat node, sistem, penggambaran dunia, pencahayaan, efek pasca-proses, dan canvas layer.
  - **Waktu per node.** Bila diaktifkan, waktu `OnUpdate` milik tiap node (tanpa waktu anak-anaknya) dijumlahkan per tipe node. Sistem ECS melaporkan `LastMilliseconds` masing-masing.
  - **Panel.** Panel profiler menampilkan grafik riwayat 300 frame. Klik salah satu batang untuk memeriksa frame itu; perekaman otomatis dijeda. Di sampingnya ada flame bar serta tabel scope, tipe node, dan sistem teratas.
  - **Target.** `Profiler.Target` membatasi perekaman ke satu game saja. Editor mengarahkannya ke panel Game saat bermain, dan ke viewport di luar itu.
- **Frame debugger.**
  - *Capture frame* memasang `SpriteBatch.Observer`, menjalankan game target satu tick, lalu merekam semua batch dan perintah gambar.
  - Telusuri perintahnya dengan slider atau tombol panah.
  - Pratinjau menampilkan frame yang digambar sampai perintah terpilih, dengan batas perintah itu ditandai garis amber.

![Frame debugger menelusuri perintah gambar](../images/editor-framedebugger.png)

- **Konsol.**
  - Konsol menampilkan log engine (`Blitz.Net.Diagnostics.Log`, yang mendukung level, kategori, dan sink).
  - Ada juga prompt C# berbasis Roslyn scripting. Yang tersedia di prompt: `Game` (game yang sedang dimainkan, atau game viewport), `Scene`, `Selection`, `Editor`, dan `print(...)`.
  - State tetap tersimpan antar-snippet. Tombol ↑ dan ↓ menelusuri riwayat perintah.

![Konsol berisi hasil skrip dan sebuah error](../images/editor-console.png)

### Hot reload

- **Kode.**
  - Sakelar api menjalankan `dotnet watch run --project <game.csproj>` dan menampilkan output-nya di konsol dengan kategori `watch`. File proyeknya diambil dari `gameProject`, atau dari `.csproj` pertama yang ditemukan.
  - .NET Hot Reload menambal **isi method** di proses game yang sedang berjalan. Perubahan pada kode `OnUpdate`, `Draw`, dan sistem langsung berlaku, sementara scene, state node, dan game loop tetap hidup.
  - Perubahan yang tergolong "rude edit", misalnya field baru, signature yang berubah, atau tipe baru, membuat aplikasi di-restart. Editor sudah mengaktifkan `DOTNET_WATCH_RESTART_ON_RUDE_EDIT`.
  - Tempatkan logika per-frame di dalam method, bukan di constructor, agar perubahan Anda bisa langsung berlaku.
- **Scene.**
  - Bila file scene yang sedang terbuka berubah di disk (misalnya karena git atau alat lain), muncul banner dengan tombol *Reload from disk*.
  - *File › Reload scene from disk* melakukan hal yang sama kapan saja.

## Memperluas editor (`Blitz.Net.Editor.Sdk`)

```csharp
EditorPlugins.Register(new TilePalettePanel());   // IEditorPanel
EditorPlugins.Register(new TileBrushTool());      // IEditorTool
EditorPlugins.Register(new TileMapInspector());   // IInspectorExtension
```

| API | Kegunaan |
|---|---|
| `IEditorPanel` | Panel yang bisa di-dock: `Id`, `Title`, `DefaultDock`, `CreateControl(EditorContext)` |
| `IEditorTool` | Alat viewport: `Shortcut`, `IconPath`, `Activate`/`Deactivate`, event pointer (`ToolPointer` berisi posisi layar dan dunia), `DrawOverlay(ctx, SpriteBatch)` di ruang layar |
| `IInspectorExtension` | UI inspector tambahan per tipe node (`CanInspect`, `Order`, `ReplacesDefault`, `CreateEditor`) |
| `IEditorPlugin` | Paket plugin dengan `Initialize(EditorContext)` |
| `EditorPlugins` | `Register(...)`, `Unregister`, `Panels`/`Tools`/`Inspectors`, event `Changed`, `FindTool` |
| `EditorContext` | `Selection` (beserta event `Changed`), `Document`/`Documents`, `Undo`, `Execute(cmd)`, `Project`, `Viewport`, `Host`, `PlayGame`/`PlayState`, `ViewportGame`, `Log(...)`, serta event `SceneChanged`, `DocumentChanged`, `PlayStateChanged` |
| `IEditorViewport` | `Camera`, `ScreenToWorld`/`WorldToScreen`, `ActivateTool(id)`, `SnapEnabled`, `GridSize`, `Snap`, `Frame`, `Pick` |
| `IEditorHost` | `ShowPanel(id)`, `OpenScene(path)`, `SetStatus(text)` |
| `SceneDocument` | Pohon node yang sedang diedit, `Assets`, `Undo`, `Save`, `ReloadFromDisk`, `NotifyChanged` |
| `EditorOps` | Operasi yang bisa di-undo: `AddNode`, `AddSprite`, `AddInstance`, `Delete`, `Duplicate`, `Reparent`, `Rename`, `SetProperty`, `ToggleVisible`, `ToggleLocked`, `SaveBranchAsPrefab`, `ApplyToPrefab`, `RevertInstance`, `RegisterBounds<T>`, `Pick` |
| `NodeState`, `InspectorSchema`, `FieldHint` | Akses properti tanpa refleksi dan metadata field |
| `PlayGame` | Salinan scene untuk mode main (`FromDocument`, `EnsureStarted`, `Step`, `Tree`, `Fault`) |

- **Id panel bawaan:** `scene`, `assets`, `viewport`, `game`, `inspector`, `console`, `profiler`, `framedebugger`.
- **Id alat bawaan:** `select`, `move`, `rotate`, `scale`.

## Screenshot dari command line

```bash
Blitz.Net.Editor --screenshot out.png [--project DIR] [--panel main|profiler|framedebugger|console] [--select NODE]
```

Perintah ini membuka proyek, memilih sebuah node (bawaannya `Hero`), menyiapkan panel yang diminta, lalu merender jendela dengan `RenderTargetBitmap` sesuai skala layar dan menutup editor. Opsi `--no-layout` mengabaikan tata letak yang tersimpan. Semua gambar di halaman ini dibuat dengan cara tersebut dari `tools/Blitz.Net.Editor/SampleProject`.

## Catatan performa

- **Biaya profiler.**
  - `Profiler.Scope` mengembalikan struct.
  - Saat profiler mati, biayanya hanya satu pengecekan statis tanpa alokasi.
  - Saat aktif, data ditulis ke ring buffer 300 frame yang sudah dialokasikan sejak awal. Pengujian memastikan tidak ada alokasi sama sekali.
- **Waktu per node.** Untuk mengukur `OnUpdate` milik sebuah node saja, anak-anaknya dimatikan sebentar. Biayanya beberapa ratus nanodetik per node, dan hanya berlaku selama perekaman berjalan.
- **Rendering.** Viewport dan panel Game memakai rasterizer CPU seukuran kontrolnya. Viewport besar dengan pencahayaan bisa memakan beberapa milidetik per frame. Di mesin yang lambat, matikan *Preview lighting* (tombol matahari di viewport).
- **Biaya edit.** Edit lewat inspector hanya menyerialisasi satu node, bukan seluruh scene. Undo untuk perubahan struktur hanya menyimpan JSON subtree yang terdampak.

## Keterbatasan

- **Nama node lama.** Tilemap dan lampu kini diserialisasi di core (`TileMapNode`, `LightNode2D`, `LightingEnvironment2D`). Nama SDK lama `TileMapLayer2D` dan `PointLightNode2D` tetap ada sebagai alias `[Obsolete]` supaya scene lama masih bisa dimuat.
- **Override instance.** Edit di dalam instance prefab belum disimpan per instance karena fitur override belum ada. Terapkan perubahannya ke prefab, atau kembalikan.
- **Pilihan ganda.** Bila beberapa node dipilih, inspector hanya mengedit node utama. Transformasi lewat viewport tetap berlaku untuk semuanya.
- **Edit dari konsol.** Perubahan yang dibuat lewat konsol skrip tidak masuk ke riwayat undo.
- **Frame debugger.** Replay memperlihatkan batch seperti yang digambar oleh rasterizer CPU. Efek pencahayaan dan pasca-proses hanya terlihat lewat snapshot "sebelum" pada batch berikutnya.
- **Kamera mode main.** Mode main memakai resolusi proyek dan kamera bawaan, kecuali scene berisi `CameraFollow2D`.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

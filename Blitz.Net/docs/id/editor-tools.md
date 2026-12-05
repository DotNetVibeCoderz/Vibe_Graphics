# Alat konten editor

`Blitz.Net.Editor.Tools` menambahkan editor konten ke Blitz.Net Editor:

- **kuas tile** dan palet **Tiles** (layer, kuas, terrain autotile, flag dan properti tile);
- timeline **Animation** untuk klip `AnimationPlayer`;
- editor **Sprite Frames** untuk `AnimatedSprite2D`;
- graf **State Machine** untuk `AnimationStateMachine` milik sprite;
- alat **bone pose** untuk `Skeleton2D`, lengkap dengan IK dua tulang.

Semuanya plugin biasa di atas `Blitz.Net.Editor.Sdk`: hanya memakai `EditorPlugins`, `IEditorPanel`, `IEditorTool`, `EditorContext`, dan perintah undo. Pustaka ini juga menyertakan `GraphCanvas`, kontrol node-graph yang bisa dipakai ulang.

> **Bukan Native AOT.** Seperti editor dan SDK-nya, pustaka ini plugin Avalonia berbasis JIT. Hasil suntingannya disimpan lewat `Save`/`Load` di core yang bebas refleksi, jadi game yang memuat scene ini tetap aman untuk AOT.

![Palet tile dengan kuas tile aktif: layer, kuas, tile set, terrain autotile, dan flag tile](../images/editor-tilemap.png)

## Mulai cepat

Editor mendaftarkan plugin ini saat mulai:

```csharp
Blitz.Net.Editor.Tools.EditorTools.Register();
```

Buka proyek contoh (`dotnet run --project tools/Blitz.Net.Editor`), lalu:

| Untuk menyunting | Lakukan ini |
|---|---|
| Tile map | Pilih layer tile map, lalu tekan **T** |
| Klip | Pilih node `Animator`, lalu buka tab **Animation** |
| State machine | Pilih `Slime`, lalu buka **State Machine** |
| Pose | Pilih `Robot`, lalu tekan **B** |

Game memuat konten buatan editor tanpa kode editor sama sekali:

```csharp
Assets.AddDirectory("content");
Scene = new SceneTree(Assets.Load<PackedScene>("scenes/main.scene.json").Instantiate(Assets));
// TileMapNode, LightNode2D, LightingEnvironment2D, AnimationPlayer, AnimatedSprite2D, dan Skeleton2D adalah tipe node core.
```

## Konsep utama

### Node konten kini diserialisasi di core

Tipe node core berikut tersimpan bersama scene dan terdaftar di `NodeRegistry`. Dulu editor memerlukan tipe sementara di SDK untuk sebagian di antaranya.

| Node | Disimpan sebagai |
|---|---|
| `TileMapNode` | `tileset` (path aset), `tileSize`, `tileDefs` (flag, biaya navigasi, dan properti yang berbeda dari bawaan), `terrains`, dan `chunks` |
| `LightNode2D` | `light` (`point`, `spot`, atau `directional`), diikuti pengaturan lampu tersebut. Lampu yang dimuat dari scene membuat `LightingSystem` milik tree bila belum ada. |
| `LightingEnvironment2D` | warna ambient, intensitas, aktif |
| `AnimationPlayer` | `autoplay`, `speed`, `clips` (`PropertyTrack` berbasis data) |
| `AnimatedSprite2D` | `texture` (sheet), `frameSize`, `autoplay`, `animations` (kotak frame, `fps` atau `durations` per frame, `events` frame), `stateMachine` |
| `Skeleton2D` | `texture` (sheet), `bones` (induk, pose istirahat, pose saat ini, panjang, urutan gambar, warna, kotak dan pivot attachment) |

**Penyandian chunk.** Setiap entri `chunks` berbentuk `{"at":[cx,cy],"rle":"…"}`. Field `rle` berisi base64 dari pasangan `ushort` little-endian (panjang run, id tile). Satu chunk 32×32 yang berisi satu tile hanya 4 byte.

**Scene lama.**
- Nama tipe sementara lama, `TileMapLayer2D` dan `PointLightNode2D`, masih bisa dimuat. Keduanya kini subclass `[Obsolete]` dari tipe core dan didaftarkan oleh `EditorNodes.Register()`.
- `TileMapNode` di core juga membaca format lama `cells`/`tiles`.

Scene di proyek contoh kini memakai nama core.

### Editor tilemap

- **Panel Tiles.**
  - **Layers** menampilkan semua `TileMapNode` di scene, dengan tombol tampil/sembunyi, kunci, dan bilah opasitas (seret). Klik sebuah layer untuk memilihnya.
  - **Kuas:**

    | Kuas | Fungsinya |
    |---|---|
    | Pensil | Melukis stamp |
    | Persegi | Mengisi persegi yang diseret |
    | Garis | Melukis garis yang diseret |
    | Isi | Flood fill satu wilayah |
    | Terrain | Melukis lewat terrain autotile |
    | Penghapus | Menghapus |
    | Pengambil | Mengambil tile di bawah kursor |

  - **Palet.** Klik satu tile, atau seret untuk mengambil **stamp** beberapa tile. Persegi dan isi mengulang stamp sebagai pola.
- **Viewport.**
  - Tombol kiri melukis, tombol kanan menghapus dengan bentuk yang sama. Ctrl+klik mengambil tile dengan kuas apa pun.
  - Alat ini menggambar grid seukuran tile yang sejajar dengan layer, garis tepi area yang terpakai, dan pratinjau stamp di bawah kursor beserta koordinat selnya.
- **Terrain autotile** (`TileTerrain`): sebuah `AutoTileMode` (`Edges16`, `Blob47`, atau `WangCorners16`) ditambah id varian pertama, atau tabel mask eksplisit.
  - Untuk menambah terrain, pilih tile varian pertama, pilih aturannya, lalu tekan **From tile**.
  - Kuas terrain melukis lewat `AutoTiler` dan menata ulang delapan tetangganya, sehingga tepi dan sudut tersambung rapi.
  - Untuk `WangCorners16`, kuas melukis sudut tile (verteks grid terrain).
- **Properti tile.** Untuk tile yang dipilih di palet, Anda bisa mengatur flag (Solid, OneWay, Opaque, Hazard, Climbable), biaya navigasi, dan properti kunci/nilai bebas.
- **Undo.** Setiap sapuan menjadi satu `TileStrokeCommand` yang hanya menyimpan sel yang berubah (id lama dan baru), bukan salinan map. Suntingan layer dan properti tile memakai `SetPropertyCommand`.

### Timeline animasi

![Timeline animasi: track, segmen key dengan easing, playhead, dan pratinjau langsung lambaian robot](../images/editor-timeline.png)

- **Player mana.** Timeline menyunting `AnimationPlayer` yang dipilih. Jika yang dipilih node lain, timeline memakai player yang root-nya (induk player) memuat node itu.
- **Track** adalah `PropertyTrack`: path node relatif terhadap root player, ditambah nama properti.
  - **+ Track** menampilkan properti yang bisa dianimasikan dari node terpilih.
  - Key mengambil nilai node saat ini, jadi Anda bisa mengatur nilainya di inspector, lalu membuat key.
- **Key.**
  - Seret berlian untuk memindahkan key. Key menempel ke laju frame **Snap**.
  - Pilih beberapa key dengan kotak seleksi atau Shift-klik.
  - **Delete** menghapus key terpilih, atau track terpilih.
  - Klik ganda pada sebuah baris untuk membuat key track itu di waktu tersebut.
  - **Ease** mengatur easing key terpilih (semua nilai `Ease`). Segmennya lalu menampilkan nama kurva dan glif kurva kecil.
- **Pengaturan klip.** Mode loop (`Once`, `Loop`, `PingPong`), panjang, buat baru, ganti nama, dan hapus.
- **Pratinjau.** Seret di penggaris untuk scrub, atau tekan putar (Spasi). Klip dievaluasi pada scene yang disunting, jadi viewport dan inspector ikut berubah langsung; pratinjau loop mengulangnya.
- **Key pose** membuat key untuk rotasi semua tulang `Skeleton2D` terpilih, ditambah posisi root. Untuk `Node2D` lain yang dipilih, key dibuat untuk posisi, rotasi, dan skala.
- **Undo.** Setiap suntingan menyimpan JSON `clips` milik player sebelum dan sesudahnya sebagai satu langkah undo.

### Frame sprite

- **Toolbar.** Pilih animasi; tambah, ganti nama, atau hapus; dan atur mode loop serta FPS-nya. **Autoplay** memutarnya saat scene dimulai.
- **Menambah frame.** Klik sel di sheet (dipotong menurut `frameSize` node) untuk menambah frame setelah frame terpilih.
- **Strip frame.** Strip menampilkan thumbnail beserta durasi setiap frame dan chip event-nya. Untuk frame terpilih Anda bisa mengatur durasi (milidetik) dan nama event, menggesernya ke kiri atau kanan, atau menghapusnya.
- **Pratinjau.** Memilih frame menampilkannya di viewport. Putar mengulang animasi di sana.

### Graf state machine

![State machine: state dengan lencana ENTRY dan BLEND, transisi beserta kondisinya, dan state aktif yang disorot saat mode main](../images/editor-statemachine.png)

- **Grafnya.**
  - State digambar sebagai kotak. State awal berwarna hijau dengan lencana ENTRY, sedangkan state blend tree berwarna ungu dengan lencana BLEND.
  - Kotak putus-putus **Any state** memuat transisi yang berlaku dari semua state.
  - Transisi digambar sebagai panah berlabel kondisi dan exit time-nya.
- **Menyunting.**
  - Seret pegangan ⊕ di tepi kanan sebuah state ke state lain untuk menambah transisi.
  - Klik kanan kanvas untuk menambah state di situ atau menjadikannya state awal.
  - **From animations** membuat satu state per animasi. **Auto layout** menata posisi state.
- **Formulir samping.**
  - Untuk state: nama, klip, kecepatan dan parameter kecepatan, serta blend tree 1D (parameter plus entri ambang → klip).
  - Untuk transisi: exit time, sinkronisasi waktu, dan kondisi (parameter, `CompareOp`, nilai).
  - Selalu tampil: nilai awal parameter.
- **Penyimpanan.** Suntingan disimpan di key `stateMachine` milik node. Posisi kotak disimpan di `meta` node sebagai `editor.graph`. Setiap suntingan adalah satu langkah undo.
- **Mode main.** Graf menyorot state aktif milik klon dengan warna amber, beserta progresnya di tepi bawah kotak. Transisi yang baru saja diambil juga disorot, dan toolbar menampilkan `LIVE · <state>`.

### Pose tulang

![Alat pose tulang pada robot: overlay tulang, cincin rotasi lengan bawah yang terpilih, dan nilainya](../images/editor-bones.png)

- **Memilih.** Pilih sebuah `Skeleton2D` (atau induknya), lalu tekan **B**. Tulang digambar sebagai layang-layang dari sendi ke ujung; sendi root berwarna amber.
- **Memberi pose.**

  | Aksi | Hasil |
  |---|---|
  | Seret sebuah tulang | Memutarnya pada sendinya (langkah 5° saat snapping aktif; tahan Alt untuk rotasi bebas) |
  | Seret sendi root | Memindahkan tulang root |
  | Ctrl+seret sebuah tulang | **IK dua tulang**: tulang itu dan induknya berputar sehingga ujungnya mengikuti kursor, dengan arah tekukan yang dipertahankan |
  | Klik kanan sebuah tulang | Membuat key rotasinya (dan posisinya, untuk root) di playhead timeline |

- **Undo.** Setiap seretan adalah satu `BonePoseCommand`.

### GraphCanvas (bisa dipakai ulang)

`Blitz.Net.Editor.Tools.Graph.GraphCanvas` adalah kontrol node-graph di balik state machine. Kontrol ini disiapkan untuk editor graf lain, misalnya visual scripting.

- **Isi.** `GraphNode` (judul, subjudul, warna aksen, lencana, sorotan live, progres, garis putus-putus) bisa punya `GraphPort` bertipe yang opsional:
  - Input berada di kiri dan output di kanan.
  - Link antar-port digambar sebagai kurva bezier.
  - Node tanpa port tersambung dari tepi ke tepi dengan mata panah.
- **Interaksi.** Seleksi, seleksi kotak, seret dengan snap, geser kanvas (seret tombol tengah atau kanan, atau Spasi+seret), zoom di posisi kursor, minimap opsional, dan **F** untuk menampilkan semuanya.
- **Model milik host.** Kanvas memunculkan `LinkRequested` (disaring oleh `CanConnect`, yang bawaannya mensyaratkan output → input dengan tipe yang sama atau `any`), `NodesMoved`, `DeleteRequested`, `NodeDoubleClicked`, `LinkDoubleClicked`, dan `GraphContextRequested`. Host yang menerapkan perubahan, lengkap dengan undo.

```csharp
var canvas = new GraphCanvas { ShowMinimap = true };
var add = canvas.AddNode(new GraphNode("add", "Add") { Position = new Point(40, 40) });
add.Ports.Add(new GraphPort("a", "A", PortDirection.Input, "float"));
add.Ports.Add(new GraphPort("sum", "Sum", PortDirection.Output, "float"));
canvas.LinkRequested += r => { canvas.Links.Add(new GraphLink(r.From, r.To, r.FromPort?.Id, r.ToPort?.Id)); canvas.InvalidateVisual(); };
```

## Ringkasan API

| API | Fungsi |
|---|---|
| `EditorTools.Register()`, `EditorTools.Tiles`, `EditorTools.Animation` | Mendaftarkan plugin; state bersama untuk kuas tile dan timeline |
| `TilemapTool` (`"tilemap"`, T), `TilePalettePanel` (`"tilemap.palette"`) | Alat lukis tile dan paletnya |
| `TileBrush`, `TileStamp`, `TileStroke`, `TileStrokeCommand`, `TileCellChange` | Jenis kuas, stamp beberapa tile, perekam sapuan, undo berbasis selisih |
| `TileBrushes.Line/Rect/Stamp/Area/FloodRegion/PaintTerrain` | Algoritme kuas (murni; bisa dipakai dari tes dan skrip) |
| `TimelinePanel` (`"animation.timeline"`), `AnimationSession`, `TimelineOps` | UI timeline; player, klip, dan playhead yang sedang disunting; suntingan klip yang bisa di-undo (`Edit`, `KeyCurrentValue`, `MoveKeys`, `DeleteKeys`, `SetEase`, `RenameClip`) |
| `SpriteFramesPanel` (`"animation.frames"`), `SpriteFramesModel` | Editor strip frame dan modelnya |
| `StateMachinePanel` (`"animation.statemachine"`), `StateMachineModel` | Editor graf dan modelnya (dari/ke JSON core plus tata letak `editor.graph`) |
| `BonePoseTool` (`"bones"`, B), `BonePoseCommand`, `TwoBoneIK.Solve` | Alat pose, undo pose, IK dua tulang analitik |
| `GraphCanvas`, `GraphNode`, `GraphPort`, `GraphLink`, `LinkRequest` | Kontrol node-graph yang bisa dipakai ulang |
| `ScreenshotStaging.ApplyAsync(ctx, stage)` | Menyiapkan `tiles`, `timeline`, `statemachine`, atau `bones` untuk `--screenshot … --stage NAMA` |
| Core: `PropertyTrack`, `PropertyBindings`, `ClipSerializer`, `TrackValueKind`, `PropertyKey` | Track animasi yang bisa diserialisasi tanpa refleksi; daftarkan properti sendiri lewat `PropertyBindings.Register` |
| Core: `TileTerrain`, `TileMapNode.SetTileSet/Terrains/TileSetPath` | Definisi terrain dan penetapan tile set |
| Core: `AnimationStateMachine.Write/Read/States/Transitions/Parameters/EntryState` | Serialisasi dan inspeksi state machine |
| Core: `NodeWriter.WriteJson`, `NodeReader.TryReadJson`, `NodeRegistry.RegisterAlias` | Nilai JSON bersarang di properti node; memuat tipe node yang berganti nama |

Screenshot: `Blitz.Net.Editor --screenshot out.png --show-panel ID --tool ID --select NODE --sizes L,R,B --frame x,y,w,h --play DETIK --stage NAMA`.

## Catatan performa

- **Sapuan tile** menulis sel langsung ke map dan hanya mencatat nilai lama pertama tiap sel. Entri undo sebuah sapuan berupa selisih sel (16 byte per sel). Flood fill dibatasi area terpakai ditambah satu sel, dan berhenti pada 65.536 sel.
- **Serialisasi.** Chunk tile disandikan run-length, sehingga area seragam yang luas hanya memakan beberapa byte per chunk.
- **Runtime animasi.** `PropertyTrack.Bind` mencari node dan properti sekali per root; sesudahnya hanya pengecekan referensi. Evaluasi berupa pencarian key ditambah satu pemanggilan delegate, tanpa alokasi per frame. Binding memakai delegate, bukan refleksi, sehingga aman untuk AOT.
- **Pratinjau timeline** mengevaluasi klip pada scene yang disunting. **Undo** menyimpan JSON klip sebelum dan sesudah setiap suntingan, jauh lebih kecil daripada snapshot scene.
- **Sorotan state live** membaca klon main sepuluh kali per detik, dan hanya saat game berjalan.

## Keterbatasan

- **Pratinjau mengubah scene yang disunting.** Scrub dan pratinjau menulis nilai animasi ke scene yang sedang disunting, seperti di Godot, dan nilai itu ikut tersimpan bila Anda menyimpan saat sedang scrub. Scrub dulu ke pose yang diinginkan.
- **Isi klip.** Hanya `PropertyTrack` berbasis data yang disimpan; `KeyframeTrack` berbasis closure dan `AnimationClip.Calls` hanya ada di kode. Event frame sprite tersimpan, tetapi pemanggilan metode tingkat klip tidak.
- **Satu tile set per layer.** Tile set harus berupa satu grid tekstur. Tile animasi dan bentuk tabrakan per tile belum bisa disunting. Isi dibatasi area terpakai ditambah satu sel.
- **Terrain.** Varian sebuah terrain harus tersusun urut mask, atau berasal dari tabel eksplisit yang ditulis manual.
- **Sheet sprite.** Semua frame sebuah `AnimatedSprite2D` (dan semua attachment `Skeleton2D`) harus berasal dari satu tekstur sheet. Tanpa teksturnya, kotak frame tetap tersimpan dan termuat utuh di atas placeholder kosong.
- **Tulang.** Alat pose menyunting rotasi tulang dan posisi root. Membuat tulang, mengganti induk, dan menyunting attachment dilakukan lewat JSON di inspector atau lewat kode. IK hanya untuk dua tulang.
- **Callback state machine.** Callback `OnEnter`/`OnExit` hanya ada di kode dan tidak disimpan.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

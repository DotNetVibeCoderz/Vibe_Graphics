# Importer konten (Tiled, Aseprite, Spine, DragonBones)

`Blitz.Net.Importers` memuat file dari tool 2D yang biasa dipakai, lalu mengubahnya menjadi tipe engine: tile map, texture atlas, animasi sprite, dan skeleton cut-out. Paket ini hanya bergantung pada core. Parsing memakai `JsonDocument`/`XmlReader` tanpa reflection, jadi aman untuk Native AOT dan trimming. Paket ini juga berjalan di browser.

![Demo importer](../images/demo-importers.png)

| Tool | File | Menjadi |
|---|---|---|
| Tiled | `.tmj`/`.json`, `.tmx`, `.tsj`/`.tsx` eksternal | `TileSet` + satu `TileMap` per layer, `TileMapNode`, node objek |
| Aseprite | biner `.aseprite`/`.ase`, ekspor JSON sheet (`--sheet` + `--data`) | `TextureAtlas`, `SpriteAnimation` per tag, slice |
| Spine | JSON skeleton (4.x, kurva 3.8 juga diterima) + `.atlas` | `RigData` yang diputar oleh `RigSkeleton : Skeleton2D` |
| DragonBones | `*_ske.json` (5.x) + `*_tex.json` | runtime `RigData`/`RigSkeleton` yang sama |

## Mulai cepat

```csharp
using Blitz.Net.Assets;
using Blitz.Net.Importers;
using Blitz.Net.Importers.Aseprite;
using Blitz.Net.Importers.Skeletal;
using Blitz.Net.Importers.Tiled;

var assets = new AssetManager().AddDirectory("Content").RegisterImporters();

// Tiled: bangun seluruh level dan spawn objek berdasarkan class.
var level = assets.Load<TiledImport>("levels/level1.tmj").BuildScene(new TiledSceneOptions()
    .On("player", (obj, ctx) => new Player())                         // otomatis ditaruh di posisi objek
    .On("coin",   (obj, ctx) => new Coin { Value = obj.Properties.GetInt("value", 1) }));
Scene.Root.AddChild(level);
bool padat = level.Import.GetTileMap("Ground")!.IsSolid(10, 4);

// Aseprite: AnimatedSprite2D dengan satu animasi per tag.
var hero = assets.Load<AsepriteSprite>("sprites/hero.aseprite").CreateSprite("run");

// Spine / DragonBones: runtime rig yang sama.
var knight = new RigSkeleton(assets.Load<RigData>("rigs/knight.json"), skin: "gold");
var player = knight.CreatePlayer("walk");                                // AnimationPlayer berisi satu clip per animasi
knight.EventFired += e => { if (e.Name == "footstep") PutarLangkah(); };
```

Tanpa `AssetManager` pun setiap importer punya pintu masuk langsung: `TiledReader.Load(path)`, `TiledImport.Load(path)`, `AsepriteImporter.Load(path)`, `AsepriteImporter.LoadSheet(json)`, `SpineImporter.Load(json, atlas?)`, dan `DragonBonesImporter.Load(ske, tex?)`. File yang dirujuk (tileset, gambar, atlas) dicari relatif terhadap file yang merujuknya, lewat `ImportContext`: `FileSystem()`, `FromAssets(manager)`, atau `FromMemory(source)`.

## Tiled

- **Map:** hanya orthogonal. Orientasi lain akan melempar exception, kecuali `TiledReadOptions.AllowNonOrthogonal` diaktifkan. Dengan opsi itu datanya tetap dimuat, tetapi tidak dirender secara isometrik.
- **Tile layer:**
  - **Encoding:** CSV, elemen XML `<tile>` model lama, dan base64 (tanpa kompresi, zlib, atau gzip).
  - **zstd:** melempar `NotSupportedException`. Simpan ulang map seperti itu dengan zlib.
  - **Tileset:** banyak tileset (`firstgid`), tileset grid dengan spacing dan margin, tileset koleksi gambar, `tileoffset`, dan color key (`trans`) didukung.
- **Flag flip:** flag H, V, dan diagonal menjadi varian tile dengan piksel yang sudah dibalik. Varian dibuat saat pertama dipakai, jadi renderer tetap cukup melakukan blit biasa.
- **Data tile:**
  - Animasi menjadi `TileDefinition.AnimationFrames`. Durasi yang tidak seragam diwujudkan dengan mengulang frame pada FPB (faktor persekutuan terbesar) durasinya. Contohnya, 200/100/200/100 ms menjadi 6 frame pada 10 fps.
  - Properti disalin ke `TileDefinition.Properties`, dan class tile disimpan di `"class"`.
  - Yang berikut dipetakan ke `TileFlags`:
    - boolean `solid`/`collision`/`collides`/`blocked`, `oneway`/`platform`, `opaque`, `hazard`/`damage`, `climbable`/`ladder`
    - string `flags` seperti `"Solid, Opaque"`
    - class bernama `solid`/`wall`/`ground`, `platform`, `hazard`, atau `ladder`
    - bentuk collision dari editor collision tile (aktif secara default)

  Integer `navcost` mengisi `NavCost`. Aturan sendiri bisa ditambahkan lewat `TiledImportOptions.MapFlags`.
- **Layer:** opacity, tint, offset, parallax (relatif terhadap parallax origin map), visibilitas, dan group bersarang. Group menjadi `Node2D`, sehingga offset, opacity, dan tint-nya ikut berlaku ke anak-anaknya.
- **Image layer:** menjadi `TiledImageLayerNode`, lengkap dengan `repeatx`/`repeaty` dan parallax.
- **Map infinite:** chunk-nya ditulis ke chunk `TileMap` engine.
- **Objek:** rectangle, point, ellipse, polygon, polyline, text, dan tile object, semuanya beserta propertinya.
  - Builder memanggil factory yang terdaftar untuk class objek, lalu `FallbackFactory`, lalu default.
  - Default-nya membuat `Sprite2D` untuk tile object (berjangkar di kiri-bawah, diskalakan dan di-flip) atau `TiledObjectNode`. Node itu menggambar teks, dan menggambar bentuk jika `DebugDrawObjects` aktif.
  - Setiap node yang dibuat mendapat `Meta["tiled.id"]`, `Meta["tiled.class"]`, dan properti objeknya.
  - `TiledMapNode.FindObjects(class)` mengembalikan node-node untuk sebuah class.

## Aseprite

- **Pembaca biner:** `AsepriteFile.Read` mengikuti spesifikasi file yang dipublikasikan:
  - header dan frame beserta durasinya
  - layer, termasuk group, visibilitas, opacity, blend mode, serta flag reference/background
  - cel: raw, terkompresi zlib, dan linked, beserta z-index
  - warna RGBA, grayscale, dan indexed, lengkap dengan palet dan transparent index
  - tag (forward, reverse, ping-pong, ping-pong reverse, jumlah repeat)
  - slice dengan pusat 9-slice dan pivot
  - user data pada layer, cel, tag, slice, dan sprite
- **Compositing:** layer yang terlihat (ikut memperhitungkan group induk yang tersembunyi) digabung dengan opacity layer × cel ke dalam atlas grid bernama `frame_0..n`.
  - **Blend mode:** hanya **Normal** yang akurat. Multiply, Screen, dan mode lain jatuh ke Normal. Ekspor sheet yang sudah di-flatten bila sprite bergantung pada mode tersebut.
  - **Pemilihan layer:** `AsepriteImportOptions.LayerFilter` mengekspor satu layer saja, dan `IncludeHiddenLayers` ikut menyertakan layer tersembunyi.
- **Tag menjadi animasi:**
  - Setiap tag menjadi `SpriteAnimation`. Durasi per frame diisi lewat `WithFrameDuration`.
  - **Mode loop:** tag reverse membalik urutan frame. Ping-pong memakai `LoopMode.PingPong`.
  - **Jumlah repeat:** frame "dibentangkan" sesuai jumlah repeat lalu diputar `Once`. Pada ping-pong, tiap arah dihitung satu putaran.
  - **Tanpa tag:** file tanpa tag mendapat satu animasi `"default"`.
- **Slice:** ditambahkan ke atlas sesuai namanya. `AsepriteSliceInfo.NineSliceBorder` bisa langsung dipakai untuk `SpriteBatch.DrawNineSlice`.
- **JSON sheet:** format hash dan array, `frameTags` (termasuk repeat), dan `slices`. Frame yang di-trim atau diputar disusun ulang menjadi sel ukuran penuh, supaya animasinya tetap pas.

## Spine dan DragonBones di satu runtime rig

**Lisensi:** importer ini adalah pembaca independen untuk format JSON Spine yang terdokumentasi. Ini bukan Spine Runtime resmi dan tidak memakai kodenya sama sekali. Mengekspor skeleton dari Spine membutuhkan lisensi Spine Editor.

- **`RigData`:** data tetap (immutable) dalam ruang engine: y ke bawah, derajat searah jarum jam. Pembaca Spine mengonversinya dari ruang Spine yang y-nya ke atas.
- **`RigSkeleton : Skeleton2D`:** runtime per instance. Ia menambahkan hal-hal yang belum ada di `Skeleton2D` core:
  - slot dengan attachment yang bisa ditukar
  - skin (bernama, dengan fallback ke skin default)
  - shear
  - warna dan blend mode per slot (normal, additive, multiply)
  - draw order yang bisa dianimasikan
  - mode pewarisan tulang (normal, onlyTranslation, noRotationOrReflection, noScale, noScaleOrReflection)
- **Interop:** tulangnya adalah `Bone` core asli, sehingga `BoneTracks` dan kode yang memutar tulang tetap berfungsi.
- **Pemutaran:**
  - `CreateClip(name)` membungkus animasi menjadi `AnimationClip`, dan `CreatePlayer()` menambahkan `AnimationPlayer` berisi semua clip.
  - Track tiap clip mengembalikan pose ke setup pose, lalu menerapkan timeline-nya.
  - Event dikirim lewat `EventFired`.
- **Timeline:**
  - rotate, translate, scale, dan shear tulang, termasuk bentuk x/y terpisah dari Spine 4
  - attachment slot dan warna slot (rgba, rgb, alpha)
  - draw order
  - event
  - kurva: linear, stepped, dan bezier (titik kontrol absolut Spine 4 maupun yang ternormalisasi dari 3.8 sama-sama ditangani)
- **Atlas:** `RigAtlas` membaca `.atlas` Spine (kunci 4.x `bounds:`/`offsets:` maupun kunci lama `xy:`/`size:`/`orig:`/`offset:`), termasuk region yang diputar 90°. Region seperti itu diputar balik ke tekstur tersendiri saat dimuat. `RigAtlas` juga membaca `_tex.json` DragonBones, termasuk offset trim `frameX`/`frameY`.
- **Khusus DragonBones 5.x:**
  - **Armature:** yang dipakai armature pertama, atau yang Anda sebutkan namanya.
  - **Tulang:** `skX`/`skY` dipetakan ke rotasi + shear. Animasi bisa memakai `translateFrame`/`rotateFrame`/`scaleFrame` atau `frame` gabungan lama dengan `transform`.
  - **Slot:** `displayFrame` mengganti attachment berdasarkan indeks display, dan `colorFrame` mengatur warna (hanya multiplier).
  - **Draw order dan event:** `zOrder` menyusun ulang slot, dan event dari `frame` dikirim.
  - **Rotasi:** mengambil busur terpendek, kecuali `clockwise` meminta putaran tambahan.
  - **Easing:** `tweenEasing` 0 berarti linear, dan nilai yang tidak ada berarti stepped. Nilai lain dipetakan ke ease in/out kuadratik. Untuk array `curve`, yang dipakai titik kontrol pertama dan terakhir.

### Yang belum didukung (dicatat di `RigData.Warnings` bila ada)

- **Mesh:** attachment mesh dan linked mesh digambar sebagai region-nya. Untuk mesh Spine, region diletakkan dengan fit afin kuadrat terkecil dari vertex setup pose (termasuk mesh berbobot), sehingga mesh yang tidak dideformasi tetap pas. Timeline deform/FFD diabaikan.
- **Constraint:** IK, transform, path, dan physics constraint tidak didukung.
- **Jenis attachment:** attachment path, clipping, point, dan bounding-box, serta display armature DragonBones, dilewati.
- **Warna:** tint dua warna (dark color) dan offset warna diabaikan. Blend screen jatuh ke normal.
- **Mixing:** belum ada pencampuran antaranimasi. `AnimationPlayer.Play` langsung berpindah.

## Ringkasan API

| Tipe | Kegunaan |
|---|---|
| `ImporterAssets.RegisterImporters(AssetManager)` | Loader untuk `TiledMap`, `TiledImport`, `AsepriteSprite`, `RigData` |
| `ImportContext` | Cara membuka file dan tekstur yang dirujuk; `Resolve(base, relative)` |
| `TiledReader` / `TiledMap` | Parsing `.tmj`/`.tmx` menjadi model data (layer, tileset, objek, properti) |
| `TiledImport` | `TileSet`, `TileMap` per layer, `GetTileId(gid)`, `GetRegion(gid)`, `BuildScene(options)` |
| `TiledSceneOptions` / `TiledObjectFactory` | Spawn node per class objek |
| `TiledMapNode`, `TiledObjectNode`, `TiledImageLayerNode` | Node scene yang dibuat builder |
| `AsepriteFile` / `AsepriteImporter` / `AsepriteSprite` | Model biner, compositor, dan pembaca JSON sheet; hasilnya punya `Animations`, `Slices`, `CreateSprite()` |
| `RigData`, `RigAtlas`, `SpineImporter`, `DragonBonesImporter` | Data skeleton dan pembacanya |
| `RigSkeleton` | Node runtime: `SetSkin`, `SetAttachment`, `Apply`, `CreateClip`, `CreatePlayer`, `GetBonePosition`, `EventFired` |
| `RigCurve`, `RigBoneTimeline`, `RigSlotColorTimeline`, `RigSlotAttachmentTimeline`, `RigDrawOrderTimeline` | Timeline, jadi rig juga bisa dibangun lewat kode |

## Catatan performa

- **Waktu muat:** proses impor memang mengalokasikan memori (DOM JSON/XML, tekstur). Lakukan saat loading, atau lewat `AssetManager.LoadAsync` di luar thread utama.
- **Tile map:** hasil impor adalah `TileMap` engine biasa. Chunk-nya di-bake dan tile yang di-flip sudah dibalik sejak awal, jadi menggambarnya tidak ada biaya tambahan.
- **Rig:** `RigSkeleton.Apply` dan `Draw` tidak mengalokasikan memori. Hal ini diuji untuk proses posing plus perekaman draw. Pencarian key memakai binary search per timeline, dan kurva bezier diselesaikan dengan bisection.
- **Atlas:** atlas Aseprite berupa satu tekstur, sehingga satu karakter hanya satu tekstur bagi rasterizer, dan bisa di-batch di backend GPU.

## Keterbatasan

- **Tiled:**
  - Hanya render orthogonal.
  - Template (`.tx`/`.tj`) tidak diekspansi. Objeknya menyimpan path `Template`.
  - Wang set dan terrain dibaca sebagai tile biasa.
  - Tile yang lebih besar dari sel map digambar dari kiri-atas sel, sedangkan Tiled menjangkarkannya di kiri-bawah.
- **Aseprite:** layer tilemap dan file eksternal dilewati.
- **Spine dan DragonBones:** lihat bagian "Yang belum didukung" di atas.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

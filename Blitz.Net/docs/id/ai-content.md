# Pembuatan aset dengan AI (Blitz.Net.AI.Content)

`Blitz.Net.AI.Content` mengubah deskripsi teks menjadi aset yang siap dipakai di game: sprite pixel art, ikon, set
terrain auto-tile, dan sprite sheet beranimasi. Model gambar (OpenAI images atau deployment gambar Azure OpenAI) yang
menggambar, lalu pipeline pascaproses mengolah hasilnya menjadi sesuatu yang bisa dipakai engine: latarnya dihapus,
gambarnya dipotong dan diperkecil menjadi pixel art, dipetakan ke palet dan diberi outline, sedangkan sheet dipotong per
frame, dikemas ke `TextureAtlas`, dan dijadikan `SpriteAnimation`.

Semuanya juga jalan **offline**. Tanpa kunci API, `ProceduralImageGenerator` menggambar placeholder deterministik
yang mirip hasil model (besar, tepinya halus, latarnya polos), sehingga seluruh pipeline bisa dijalankan di test, di
CI, dan di browser.

![Demo pipeline aset AI](../images/demo-aicontent.png)

## Mulai cepat

```csharp
using Blitz.Net.AI.Content;
using Blitz.Net.AI.Llm;          // AssetStyle

var gen = new AiAssetGenerator();   // memakai BLITZ_IMAGE_* bila diatur, kalau tidak generator offline

// Sprite pixel art 32 px: latar dihapus, diperkecil dengan filter majority, 16 warna, outline 1 px
var slime = await gen.GenerateSpriteAsync("green slime", AssetStyle.PixelArt16, new SpriteOptions { Size = 32 });
slime.Sprite.SavePng("slime.png");

// Set terrain Blob47 (47 tile) yang dibangun dari satu tile material seamless
var grass = await gen.GenerateTilesetAsync("grassy meadow");
var tiler = grass.CreateAutoTiler();                 // AutoTiler.CreateSequential(Blob47, 1)
var map = new TileMap(grass.TileSet);

// Sheet beranimasi: satu baris per animasi, dipotong berdasarkan celah alpha, satu palet bersama
var knight = await gen.GenerateSpriteSheetAsync("blue knight", ["idle", "walk", "attack"]);
var animator = new SpriteAnimator();
foreach (var anim in knight.Animations.Values) animator.Add(anim);
AssetExport.SaveSpriteSheet(knight, "assets/ai", "knight");   // knight.png + .atlas.json + .anims.json
```

Dari command line:

```bash
blitz ai image "red potion" --count 3 -o assets/ai
blitz ai image "mossy cobblestone" --kind tileset --palette pico8 -o assets/tiles
blitz ai image "blue knight" --kind sheet --animations idle,walk,attack --size 32 -o assets/sheets --raw
```

Di editor, buka panel **AI Assets** (lihat [editor](editor.md)).

![Panel AI Assets di editor](../images/editor-aiassets.png)

## Konfigurasi

Variabel berikut mengikuti pola `BLITZ_LLM_*`:

| Variabel | Arti |
|---|---|
| `BLITZ_IMAGE_PROVIDER` | `openai`, `azure`, `procedural` (offline), atau `none` |
| `BLITZ_IMAGE_ENDPOINT` | URL dasar. Wajib untuk Azure (`https://RES.openai.azure.com`, atau `…/openai/v1` untuk API v1). |
| `BLITZ_IMAGE_API_KEY` | Kunci API |
| `BLITZ_IMAGE_MODEL` | Nama model atau deployment Azure (bawaannya `gpt-image-1`) |
| `BLITZ_IMAGE_API_VERSION` | `api-version` Azure untuk URL deployment (bawaannya `2025-04-01-preview`) |

`ImageGeneratorFactory.FromEnvironment()` mengembalikan null bila tidak ada pengaturan yang bisa dipakai.
`FromEnvironmentOrOffline()` beralih ke generator prosedural.

## Konsep utama

- **`IImageGenerator`** adalah layanan teks-ke-gambar. `GenerateAsync(ImageRequest)` mengembalikan `GeneratedImage`
  berisi `Texture2D` dengan piksel premultiplied.
  - `OpenAIImageGenerator.ForOpenAI` / `ForAzure` mengirim ke `/images/generations` lalu mendekode PNG `b64_json`
    (atau mengunduh dari `url`).
  - Untuk model gpt-image, ia mengirim `background: "transparent"`. Untuk DALL-E, ia mengirim
    `response_format: b64_json`.
  - Ukuran yang diminta dipetakan ke ukuran yang didukung dengan rasio aspek terdekat (1024², 1536×1024,
    1024×1536); pipeline kemudian memperkecil hasilnya.
  - JSON ditulis dengan `Utf8JsonWriter` dan dibaca dengan `JsonDocument`, sehingga aman untuk AOT.
- **Prompt** dibuat oleh `AiAssetPrompts` (Blitz.Net.AI). Cukup satu `AssetStyle` agar satu set aset tetap seragam.
- **`AssetPostProcessor.Process(raw, PostProcessOptions)`** menjalankan langkah-langkah ini berurutan: latar →
  pembersihan alpha → perbaikan seamless → crop → perkecil → palet → outline → kanvas. Setiap gambar antara disimpan
  di `ProcessedImage.Stages`, untuk pratinjau dan debugging. Preset: `PixelArtSprite(size, colors)`,
  `IllustrationSprite(size)`, dan `Tile(size, colors)`.
- **Penghapusan latar.**
  - `FloodFromCorners` menumbuhkan area latar dari tepi gambar ke dalam sambil mengikuti gradasi yang landai,
    sehingga bagian putih subjek yang dikelilingi subjek itu sendiri tetap utuh.
  - Tepi yang halus mendapat alpha parsial dan warnanya *dilepas* dari warna latar, jadi tidak ada lingkaran terang
    yang tertinggal.
  - `ColorKey` dipakai untuk chroma key sungguhan.
  - `CleanupAlpha` memberi ambang atau membuat alpha biner dan membuang bintik (atau menyisakan pulau terbesar saja).
- **Pixel art.**
  - `PixelArt.Downscale` mendukung `Nearest`, `Average` (box), dan `Majority`. Majority memakai warna terbanyak di
    setiap blok, sehingga outline tetap tajam.
  - `PixelArt.Outline` dan `InnerOutline` menggambar outline.
- **Palet.**
  - Dibangun dari gambar: `Palette.MedianCut` atau `KMeans` (dimulai dari hasil median cut, sehingga hasilnya
    deterministik).
  - Palet tetap: `Pico8`, `Sweetie16`, `GameBoy`.
  - `Apply` memetakan piksel ke palet, bisa dengan dithering Bayer.
  - Satu palet bisa dibangun dari banyak gambar, sehingga semua frame dalam satu sheet tetap seragam.
- **Tile seamless.**
  - `Seamless.Measure` membandingkan sambungan di tepi dengan variasi piksel ke piksel tekstur itu sendiri, lalu
    melaporkan rasionya.
  - `MakeTileable` memadukan tekstur dengan salinannya yang digeser setengah ukuran.
- **Pemotongan.**
  - `SheetSlicer.DetectFrames` mencari baris, lalu frame, berdasarkan celah transparan di antaranya. Model jarang
    mematuhi grid piksel.
  - `Grid` adalah cadangannya. `ExtractAligned` meletakkan frame di kanvas yang sama besar dengan garis dasar yang
    sama.
  - `SpriteSheetPacker.Pack` membangun atlas (region bernama `{anim}_{i}`) dan satu `SpriteAnimation` per baris.
    Animasi mati diputar sekali saja.
- **Set terrain.**
  - Model gambar pandai melukis material, tetapi tidak bisa menghasilkan 47 varian tepi dan sudut yang persis
    seperti kebutuhan auto-tiler. Jadi model melukis isian seamless, lalu `TerrainComposer` memotong variannya dari
    isian itu.
  - Variannya punya inset, pinggiran berbayang dengan bibir atas yang lebih terang, sudut luar yang membulat, dan
    tepi bergelombang yang berulang sesuai ukuran tile sehingga menyambung antar-tile.
  - Urutan hasilnya sama dengan `AutoTiler.CreateSequential`: Blob47 mengikuti urutan `AutoTiler.BlobCanonical`,
    Edges16 mengikuti mask 0..15. WangCorners16 tidak dibuat.

## Ringkasan API

| Tipe | Fungsi |
|---|---|
| `AiAssetGenerator` | `GenerateSpriteAsync`, `GenerateTilesetAsync`, `GenerateSpriteSheetAsync`; `ComposeTileset` / `ProcessSpriteSheet` statis untuk gambar yang sudah ada |
| `IImageGenerator`, `ImageRequest`, `GeneratedImage` | Kontrak pembuatan gambar (`ImageKind`, `SheetLayout`, seed, jumlah, kualitas) |
| `OpenAIImageGenerator`, `OpenAIImageOptions` | OpenAI dan Azure OpenAI images |
| `ProceduralImageGenerator` | Offline dan deterministik. `SimulateRawOutput` dan `RawScale` mengatur hasilnya; `ArchetypeFor(text)` menunjukkan apa yang akan digambar |
| `ImageGeneratorFactory` | Membuat generator dari `BLITZ_IMAGE_*` |
| `AssetPostProcessor`, `PostProcessOptions`, `ProcessedImage` | Pipeline beserta tahapannya |
| `BackgroundRemoval`, `ImageOps`, `PixelArt`, `Palette`, `Seamless` | Langkah-langkah satuan |
| `SheetSlicer`, `SpriteSheetPacker` | Frame → atlas → animasi |
| `TerrainComposer` | Set Blob47 dan Edges16 dari satu isian |
| `AssetExport` | PNG, `.atlas.json`, `.anims.json`, dan `.tileset.json` |

## Catatan performa

- Pemrosesan adalah kerja CPU pada `Texture2D` dan dijalankan di luar loop frame (editor memakai `Task.Run`). Untuk
  sprite biasa, waktunya hitungan milidetik.
  - Sprite 128 px melewati seluruh pipeline: sekitar 5–15 ms.
  - Sheet 6×3 yang dirender pada 768×384: sekitar 70–150 ms di CPU desktop.
- Generator offline bersifat sinkron. Ia mengembalikan task yang sudah selesai, jadi aman dipanggil di dalam frame
  (demo galeri melakukannya).
- Pembuatan lewat jaringan butuh 10–60 detik per gambar dengan gpt-image-1. Jangan pernah menunggunya di thread
  game. Timeout `HttpClient` adalah 5 menit.
- Library ini `IsAotCompatible` dan tidak memakai reflection.

## Keterbatasan

- Generator offline hanya menggambar sekumpulan arketipe tetap (humanoid, ksatria, penyihir, robot, slime, hantu,
  makhluk, dan properti umum) serta tile material. Hasilnya placeholder, bukan art final.
- Deteksi frame butuh celah transparan di antara frame. Bila model menggambar frame yang saling menempel, grid
  cadangan dipakai, dan hasilnya hanya sebaik grid buatan model.
- Set terrain dibuat dari satu material. Transisi antara dua material dan WangCorners16 tidak dibuat.
- Penghapusan latar mengasumsikan latar yang cukup polos. Latar berupa pemandangan yang ramai butuh permintaan latar
  transparan, yang didukung langsung oleh gpt-image-1.
- Belum ada penyedia live yang diuji. Resource Azure untuk pengujian tidak punya deployment gambar, jadi test live
  hanya berjalan bila `BLITZ_IMAGE_*` diatur.

---
Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

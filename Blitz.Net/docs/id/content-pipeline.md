# Pipeline konten (Blitz.Net.Content + blitz_assets)

`Blitz.Net.Content` mengubah aset mentah (gambar dan audio) menjadi berkas yang siap dipakai game: atlas sprite, tekstur yang sudah diubah ukurannya lengkap dengan kompresi blok GPU (BC1, BC3, atau BC7 dalam `.dds`), audio WAV dengan sample rate pilihan Anda, dan berkas data yang disalin. Semuanya diatur oleh satu `content.json` dan bersifat **inkremental**: sebuah item hanya dibangun ulang jika input atau pengaturannya berubah. Pipeline bisa dijalankan dari MSBuild (otomatis sebelum `Build`), dari CLI (`blitz assets build|clean|watch`), atau dari kode.

Jalur cepatnya ada di pustaka Rust **`native/blitz_assets`**:
- decode PNG, ubah ukuran, dan premultiply, dengan `image` dan `rayon`;
- kompresi BC1, BC3, dan BC7, dengan Intel ISPC Texture Compressor lewat `intel_tex_2`;
- decode audio, resampling, dan penulisan WAV, dengan `symphonia`.

Semua fitur kecuali kompresi punya fallback managed.

## Mulai cepat

`content.json` di sebelah proyek game Anda:

```json
{
  "output": "bin/Content",
  "atlases": [{ "name": "sprites", "inputs": ["art/sprites/**/*.png"], "padding": 1, "maxSize": 2048, "compression": "bc7" }],
  "textures": [{ "inputs": ["art/backgrounds/*.png"], "maxSize": 1024, "compression": "bc7" }],
  "audio": [{ "inputs": ["sfx/*.ogg", "music/*.mp3"], "sampleRate": 48000 }],
  "copy": [{ "inputs": ["data/**/*.json"], "to": "data" }]
}
```

**MSBuild.** Cukup referensikan paketnya; konten akan dibangun sebelum setiap build, lalu disalin ke `$(OutDir)Content/`:

```xml
<PackageReference Include="Blitz.Net.Content" Version="0.1.0" />
<!-- opsional -->
<PropertyGroup>
  <BlitzContentManifest>art/content.json</BlitzContentManifest>  <!-- bawaan: content.json -->
  <BlitzContentFolder>Assets</BlitzContentFolder>                 <!-- bawaan: Content -->
  <BlitzContentEnabled>false</BlitzContentEnabled>                <!-- mematikannya -->
</PropertyGroup>
```

**CLI:**

```bash
blitz assets build                     # content.json di folder saat ini
blitz assets build art/content.json -o dist/Content --force
blitz assets watch                     # bangun ulang setiap ada perubahan (dengan debounce)
blitz assets clean
```

**Kode:**

```csharp
using Blitz.Net.Content;

var r = ContentBuilder.Build("content.json", new ContentBuildOptions { Log = Console.WriteLine });
Console.WriteLine($"{r.Built.Count} dibangun, {r.Skipped.Count} sudah terbaru dalam {r.Elapsed.TotalMilliseconds:0} ms");

// Tool satuan
Texture2D tex = TextureTools.DecodePng(File.ReadAllBytes("hero.png"));        // premultiplied
byte[] bc7 = TextureTools.CompressBc(tex, BcFormat.Bc7, quality: 2);
DecodedAudio music = AudioTools.Resample(AudioTools.Decode(File.ReadAllBytes("theme.ogg"), "ogg"), 48000);
File.WriteAllBytes("theme.wav", AudioTools.EncodeWav(music));
```

**Memakai tekstur terkompresi saat game berjalan** (dengan [Blitz.Net.Gpu](gpu.md)):

```csharp
var atlas = Texture2D.LoadPng("Content/sprites.png");                        // jalur CPU tetap memakai ini
gpu.UploadCompressed(atlas, CompressedTexture.LoadDds("Content/sprites.dds")); // true: tetap BC7 di VRAM
```

Jika adapter tidak mendukung `TEXTURE_COMPRESSION_BC`, `blitz_gpu` men-decode blok di CPU lalu mengunggah RGBA8, dan `UploadCompressed` mengembalikan false.

## Konsep utama

**Manifest.**
- Path dan glob relatif terhadap lokasi manifest.
- Glob mendukung `*`, `?`, dan `**`, memakai `/` di semua OS, dan awalan `!` untuk mengecualikan.
- Properti yang tidak dikenal dianggap error, jadi salah ketik langsung ketahuan. Komentar dan koma di akhir tetap diperbolehkan.

| Bagian | Setiap entri | Output |
|---|---|---|
| `atlases` | `name`, `inputs`, `padding` (1), `maxSize` (4096), `powerOfTwo` (true), `compression` (`none`/`bc1`/`bc3`/`bc7`), `quality` (0–3) | `name.png` + `name.json` (+ `name.dds`) |
| `textures` | `inputs`, `maxSize` (0 = tetap), `filter` (`lanczos3`, `catmullrom`, `bilinear`, `nearest`), `compression`, `quality`, `premultiply` (true) | `.png` dengan path relatif yang sama (+ `.dds`) |
| `audio` | `inputs` (`.ogg`, `.mp3`, `.wav`), `sampleRate` (0 = tetap), `channels` (0 tetap, 1, 2), `bits` (16 PCM atau 32 float) | `.wav` dengan path relatif yang sama |
| `copy` | `inputs`, `to` (folder) | berkas salinan |

**Atlas identik dengan `AtlasPacker`.**
- Atlas memakai packer skyline yang sama dengan `blitz atlas pack`.
- Nama region adalah path relatif tanpa ekstensi, dihitung dari folder bersama semua input (`enemies/bat`).
- Ada tes yang memastikan piksel dan JSON atlas sama persis dengan hasil `AtlasPacker` langsung.

**Build inkremental.** Setiap item punya hash SHA-256 yang dihitung dari bagian berikut:
- pengaturannya;
- path dan isi berkas inputnya;
- apakah item dibangun oleh kode native.

Cache-nya ada di `<output>/.blitzcontent-cache.json`. Builder melewati item yang hash-nya cocok dan output-nya masih ada. Item dibangun ulang bila input atau pengaturannya berubah, atau bila output-nya terhapus. Output milik input yang sudah hilang ikut dihapus. Item dibangun secara paralel, dan item yang gagal mempertahankan output lamanya lalu dicoba lagi di build berikutnya.

**Alpha premultiplied.**
- Decode PNG menghasilkan piksel premultiplied dengan pembulatan yang sama persis dengan `Texture2D.LoadPng`. Ada tes yang memastikan decoder native dan managed memberi hasil yang sama.
- Output PNG menyimpan alpha lurus, sesuai standar PNG.
- Output DDS menyimpan texel premultiplied (`premultiply: true`), yaitu tata letak yang digambar Blitz.Net.

**Fallback.**

| Fitur | Native (blitz_assets) | Fallback managed |
|---|---|---|
| Decode PNG | `image` | `PngCodec` (core) |
| Ubah ukuran | `image` (Lanczos3 dan lainnya) | rata-rata area / bilinear |
| Kompresi BC1/BC3/BC7 | `intel_tex_2` (ISPC) | **tidak tersedia**: `TextureTools.CanCompress` bernilai false dan manifest yang meminta kompresi gagal dengan pesan yang jelas |
| Dekompresi BC | `bcdec_rs` | tidak tersedia |
| Decode audio (OGG/MP3/WAV) | `symphonia` | `Blitz.Net.Audio.Codecs` (NVorbis, NLayer) |
| Resample | windowed sinc (Blackman, 16 tap) | `AudioClip.Resample` (mono atau stereo) |
| Encode WAV | Rust | C# |

`AssetsRuntime.IsAvailable` / `UnavailableReason` melaporkan status native, dan `AssetsRuntime.ForceManaged = true` memaksa pemakaian fallback.

**Lisensi.**
- `image`, `rayon`, dan `intel_tex_2` berlisensi MIT/Apache-2.0. `intel_tex_2` menyertakan kernel ISPC prebuilt untuk win, linux, dan mac di x64 maupun arm64, ditambah android-arm64 dan iOS.
- `bcdec_rs` berlisensi MIT.
- `symphonia` berlisensi **MPL-2.0**, copyleft tingkat berkas. Menautkannya tanpa modifikasi ke crate MIT ini aman dan tidak perlu tindakan apa pun. Perubahan pada berkas sumber symphonia sendiri wajib dipublikasikan di bawah MPL.

## Ringkasan API

| Tipe | Kegunaan |
|---|---|
| `ContentManifest`, `AtlasRule`, `TextureRule`, `AudioRule`, `CopyRule` | Model `content.json`: `Parse`, `Load`, `ToJson` (JSON source-generated) |
| `ContentBuilder` | `Build(manifest, options)` → `ContentBuildResult` (`Built`, `Skipped`, `Removed`, `Outputs`, `Warnings`, `Elapsed`); `Clean` |
| `ContentBuildOptions` | `OutputDirectory`, `Force`, `Log`, `Parallel` |
| `TextureTools` | `DecodePng`, `Resize`, `CompressBc`, `DecompressBc`, `CompressedSize`, `Psnr`, `WriteDds`, `CanCompress` |
| `AudioTools`, `DecodedAudio` | `Decode`, `Resample`, `ToChannels`, `EncodeWav` |
| `AssetsRuntime` | `IsAvailable`, `UnavailableReason`, `ForceManaged` |
| `Glob` | `Expand(root, patterns)`, `ToRegex` |
| `MSBuild.BlitzContentBuild` | Task MSBuild (berjalan di luar proses lewat `TaskHostFactory`) |
| `blitz assets build/clean/watch` | CLI (`tools/Blitz.Net.Cli/Assets.cs`) |
| Gpu: `CompressedTexture`, `BlockCompression`, `gpu.UploadCompressed`, `gpu.SupportsBlockCompression` | Memuat `.dds` dan menggambar tekstur BC |

## Catatan performa

Diukur di laptop 8 thread:
- **Build pertama.** Atlas dari 3 gambar, 2 tekstur, dan 1 salinan selesai dalam sekitar 60 ms. Build ulang yang sudah terbaru hanya melakukan hashing.
- **Rasio kompresi.** BC7 dan BC3 4:1 terhadap RGBA8, dan BC1 8:1.
- **Kualitas kompresi.** Hasil bolak-balik terukur sekitar 41 dB PSNR untuk BC7, 38 dB untuk BC3, dan 37,6 dB untuk BC1 pada gambar buram. Tes mensyaratkan lebih dari 38, 30, dan 30 dB.
- **Kecepatan kompresi.** Strip berisi 8 baris blok dikompresi secara paralel, dan kualitas 2 (basic) menjadi bawaan.
- **Audio.** Decode dan resampling berjalan per berkas, paralel antar-berkas.

## Build dan CI

- `dotnet build src/Blitz.Net.Content` menjalankan `cargo build --release` di `native/blitz_assets` jika cargo ada di PATH. Lewati langkah ini dengan `-p:SkipNativeBuild=true`.
- Untuk RID lain, letakkan pustaka prebuilt di `native/runtimes-assets/<rid>/native/`. Pustaka itu dikemas sebagai `runtimes/<rid>/native`.
- Paket NuGet juga berisi `build/Blitz.Net.Content.props` dan `.targets`, serta folder `tasks/net10.0/` dengan assembly task, dependensinya, dan pustaka native untuk RID host.

## Keterbatasan

- Belum ada encoder BC managed: kompresi butuh pustaka native.
- Mipmap belum dibuat (satu level per `.dds`).
- Untuk gambar, hanya input PNG yang ditangani. Pakai importer untuk Aseprite dan format lain.
- `watch` memakai `FileSystemWatcher`, sehingga drive jaringan bisa melewatkan event.
- Task MSBuild berjalan di .NET SDK (`dotnet build`). MSBuild .NET Framework milik Visual Studio tidak didukung.

---
Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

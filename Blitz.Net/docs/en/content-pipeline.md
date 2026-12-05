# Content pipeline (Blitz.Net.Content + blitz_assets)

`Blitz.Net.Content` turns source art and audio into game-ready files: sprite atlases, resized textures with GPU block compression (BC1, BC3 or BC7 in `.dds`), WAV audio at the sample rate you want, and copied data files. It is driven by one `content.json` and is **incremental**: an item is rebuilt only when its inputs or settings change. Run it from MSBuild (automatically before `Build`), from the CLI (`blitz assets build|clean|watch`) or from code.

Fast paths live in the Rust library **`native/blitz_assets`**:
- PNG decode, resize and premultiply, with `image` and `rayon`;
- BC1, BC3 and BC7 compression, with the Intel ISPC Texture Compressor through `intel_tex_2`;
- audio decode, resampling and WAV writing, with `symphonia`.

Everything except compression has a managed fallback.

## Quick start

`content.json` next to your game project:

```json
{
  "output": "bin/Content",
  "atlases": [{ "name": "sprites", "inputs": ["art/sprites/**/*.png"], "padding": 1, "maxSize": 2048, "compression": "bc7" }],
  "textures": [{ "inputs": ["art/backgrounds/*.png"], "maxSize": 1024, "compression": "bc7" }],
  "audio": [{ "inputs": ["sfx/*.ogg", "music/*.mp3"], "sampleRate": 48000 }],
  "copy": [{ "inputs": ["data/**/*.json"], "to": "data" }]
}
```

**MSBuild.** Reference the package and the content is built before every build, then copied to `$(OutDir)Content/`:

```xml
<PackageReference Include="Blitz.Net.Content" Version="0.1.0" />
<!-- optional -->
<PropertyGroup>
  <BlitzContentManifest>art/content.json</BlitzContentManifest>  <!-- default: content.json -->
  <BlitzContentFolder>Assets</BlitzContentFolder>                 <!-- default: Content -->
  <BlitzContentEnabled>false</BlitzContentEnabled>                <!-- turn it off -->
</PropertyGroup>
```

**CLI:**

```bash
blitz assets build                     # content.json in the current folder
blitz assets build art/content.json -o dist/Content --force
blitz assets watch                     # rebuild on every change (debounced)
blitz assets clean
```

**Code:**

```csharp
using Blitz.Net.Content;

var r = ContentBuilder.Build("content.json", new ContentBuildOptions { Log = Console.WriteLine });
Console.WriteLine($"{r.Built.Count} built, {r.Skipped.Count} up to date in {r.Elapsed.TotalMilliseconds:0} ms");

// Individual tools
Texture2D tex = TextureTools.DecodePng(File.ReadAllBytes("hero.png"));        // premultiplied
byte[] bc7 = TextureTools.CompressBc(tex, BcFormat.Bc7, quality: 2);
DecodedAudio music = AudioTools.Resample(AudioTools.Decode(File.ReadAllBytes("theme.ogg"), "ogg"), 48000);
File.WriteAllBytes("theme.wav", AudioTools.EncodeWav(music));
```

**Using compressed textures at run time** (with [Blitz.Net.Gpu](gpu.md)):

```csharp
var atlas = Texture2D.LoadPng("Content/sprites.png");                        // the CPU path keeps using this
gpu.UploadCompressed(atlas, CompressedTexture.LoadDds("Content/sprites.dds")); // true: stays BC7 in VRAM
```

If the adapter lacks `TEXTURE_COMPRESSION_BC`, `blitz_gpu` decodes the blocks on the CPU and uploads RGBA8, and `UploadCompressed` returns false.

## Key concepts

**Manifest.**
- Paths and globs are relative to the manifest.
- Globs support `*`, `?` and `**`, use `/` on every OS, and a leading `!` excludes.
- Unknown properties are errors, so typos are caught. Comments and trailing commas are allowed.

| Section | Each entry | Outputs |
|---|---|---|
| `atlases` | `name`, `inputs`, `padding` (1), `maxSize` (4096), `powerOfTwo` (true), `compression` (`none`/`bc1`/`bc3`/`bc7`), `quality` (0–3) | `name.png` + `name.json` (+ `name.dds`) |
| `textures` | `inputs`, `maxSize` (0 = keep), `filter` (`lanczos3`, `catmullrom`, `bilinear`, `nearest`), `compression`, `quality`, `premultiply` (true) | the same relative path `.png` (+ `.dds`) |
| `audio` | `inputs` (`.ogg`, `.mp3`, `.wav`), `sampleRate` (0 = keep), `channels` (0 keep, 1, 2), `bits` (16 PCM or 32 float) | the same relative path `.wav` |
| `copy` | `inputs`, `to` (folder) | copied files |

**Atlases are identical to `AtlasPacker`.**
- They use the same skyline packer as `blitz atlas pack`.
- Region names are relative paths without extension, starting below the inputs' common folder (`enemies/bat`).
- A test checks that the atlas pixels and JSON equal a direct `AtlasPacker` run.

**Incremental builds.** Each item has a SHA-256 hash computed from these parts:
- its settings;
- its input paths and bytes;
- whether native code built it.

The cache lives in `<output>/.blitzcontent-cache.json`. The builder skips an item whose hash matches and whose outputs still exist. It rebuilds an item when an input or a setting changes, or when an output was deleted. It removes the outputs of inputs that disappeared. Items build in parallel, and a failed item keeps its previous outputs and retries next time.

**Premultiplied alpha.**
- PNG decode returns premultiplied pixels, rounded exactly like `Texture2D.LoadPng`. A test checks that the native and managed decoders agree.
- PNG outputs store straight alpha, as PNG requires.
- DDS outputs store premultiplied texels (`premultiply: true`), which is the layout Blitz.Net draws.

**Fallbacks.**

| Feature | Native (blitz_assets) | Managed fallback |
|---|---|---|
| PNG decode | `image` | `PngCodec` (core) |
| Resize | `image` (Lanczos3 and others) | area average / bilinear |
| BC1/BC3/BC7 compress | `intel_tex_2` (ISPC) | **unavailable**: `TextureTools.CanCompress` is false and a manifest asking for compression fails with a clear message |
| BC decompress | `bcdec_rs` | unavailable |
| Audio decode (OGG/MP3/WAV) | `symphonia` | `Blitz.Net.Audio.Codecs` (NVorbis, NLayer) |
| Resample | windowed sinc (Blackman, 16 taps) | `AudioClip.Resample` (mono or stereo) |
| WAV encode | Rust | C# |

`AssetsRuntime.IsAvailable` / `UnavailableReason` report the native state, and `AssetsRuntime.ForceManaged = true` forces the fallbacks.

**Licenses.**
- `image`, `rayon` and `intel_tex_2` are MIT/Apache-2.0. `intel_tex_2` ships prebuilt ISPC kernels for win, linux and mac on x64 and arm64, plus android-arm64 and iOS.
- `bcdec_rs` is MIT.
- `symphonia` is **MPL-2.0**, a file-level copyleft. Linking it unmodified into this MIT crate is fine and needs no action. Changes to symphonia's own source files would have to be published under the MPL.

## API overview

| Type | Purpose |
|---|---|
| `ContentManifest`, `AtlasRule`, `TextureRule`, `AudioRule`, `CopyRule` | `content.json` model: `Parse`, `Load`, `ToJson` (source-generated JSON) |
| `ContentBuilder` | `Build(manifest, options)` → `ContentBuildResult` (`Built`, `Skipped`, `Removed`, `Outputs`, `Warnings`, `Elapsed`); `Clean` |
| `ContentBuildOptions` | `OutputDirectory`, `Force`, `Log`, `Parallel` |
| `TextureTools` | `DecodePng`, `Resize`, `CompressBc`, `DecompressBc`, `CompressedSize`, `Psnr`, `WriteDds`, `CanCompress` |
| `AudioTools`, `DecodedAudio` | `Decode`, `Resample`, `ToChannels`, `EncodeWav` |
| `AssetsRuntime` | `IsAvailable`, `UnavailableReason`, `ForceManaged` |
| `Glob` | `Expand(root, patterns)`, `ToRegex` |
| `MSBuild.BlitzContentBuild` | The MSBuild task (runs out of process through `TaskHostFactory`) |
| `blitz assets build/clean/watch` | CLI (`tools/Blitz.Net.Cli/Assets.cs`) |
| Gpu: `CompressedTexture`, `BlockCompression`, `gpu.UploadCompressed`, `gpu.SupportsBlockCompression` | Loading `.dds` and drawing BC textures |

## Performance notes

Measured on an 8-thread laptop:
- **First build.** A 3-image atlas, 2 textures and 1 copy build in about 60 ms. An up-to-date rebuild is hashing only.
- **Compression ratio.** BC7 and BC3 are 4:1 against RGBA8, and BC1 is 8:1.
- **Compression quality.** The round trip measures about 41 dB PSNR for BC7, 38 dB for BC3 and 37.6 dB for BC1 on opaque art. The tests require more than 38, 30 and 30 dB.
- **Compression speed.** Strips of 8 block rows compress in parallel, and quality 2 (basic) is the default.
- **Audio.** Decoding and resampling run per file, in parallel across files.

## Building and CI

- `dotnet build src/Blitz.Net.Content` runs `cargo build --release` in `native/blitz_assets` when cargo is on PATH. Pass `-p:SkipNativeBuild=true` to skip it.
- For other RIDs, put prebuilt libraries in `native/runtimes-assets/<rid>/native/`. They are packed as `runtimes/<rid>/native`.
- The NuGet package also contains `build/Blitz.Net.Content.props` and `.targets`, and a `tasks/net10.0/` folder with the task assembly, its dependencies and the host-RID native library.

## Limitations

- There is no managed BC encoder: compression needs the native library.
- Mipmaps are not generated (one level per `.dds`).
- Only PNG inputs are handled for images. Use the importers for Aseprite and other formats.
- `watch` uses `FileSystemWatcher`, so network drives may miss events.
- The MSBuild task runs on the .NET SDK (`dotnet build`). Visual Studio's .NET Framework MSBuild is not supported.

---
Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

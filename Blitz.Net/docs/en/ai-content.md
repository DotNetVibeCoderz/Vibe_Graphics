# AI asset generation (Blitz.Net.AI.Content)

`Blitz.Net.AI.Content` turns a text description into game-ready assets: pixel-art sprites, icons, auto-tile terrain
sets and animated sprite sheets. An image model (OpenAI images or an Azure OpenAI image deployment) paints
the picture, and a post-processing pipeline turns it into something the engine can use: the backdrop is removed, the
image is cropped and downscaled to pixel art, mapped to a palette and outlined, and sheets are sliced, packed into a
`TextureAtlas` and turned into `SpriteAnimation`s.

Everything also works **offline**. Without keys, `ProceduralImageGenerator` paints deterministic placeholders that
behave like model output (large, soft edges, plain backdrop), so the whole pipeline runs in tests, in CI and in the
browser.

![The AI asset pipeline demo](../images/demo-aicontent.png)

## Quick start

```csharp
using Blitz.Net.AI.Content;
using Blitz.Net.AI.Llm;          // AssetStyle

var gen = new AiAssetGenerator();   // BLITZ_IMAGE_* if set, otherwise the offline generator

// A 32 px pixel-art sprite: background removed, majority-downscaled, 16 colours, 1 px outline
var slime = await gen.GenerateSpriteAsync("green slime", AssetStyle.PixelArt16, new SpriteOptions { Size = 32 });
slime.Sprite.SavePng("slime.png");

// A Blob47 terrain set (47 tiles) built from one seamless material tile
var grass = await gen.GenerateTilesetAsync("grassy meadow");
var tiler = grass.CreateAutoTiler();                 // AutoTiler.CreateSequential(Blob47, 1)
var map = new TileMap(grass.TileSet);

// An animated sheet: one row per animation, sliced by alpha gaps, one shared palette
var knight = await gen.GenerateSpriteSheetAsync("blue knight", ["idle", "walk", "attack"]);
var animator = new SpriteAnimator();
foreach (var anim in knight.Animations.Values) animator.Add(anim);
AssetExport.SaveSpriteSheet(knight, "assets/ai", "knight");   // knight.png + .atlas.json + .anims.json
```

From the command line:

```bash
blitz ai image "red potion" --count 3 -o assets/ai
blitz ai image "mossy cobblestone" --kind tileset --palette pico8 -o assets/tiles
blitz ai image "blue knight" --kind sheet --animations idle,walk,attack --size 32 -o assets/sheets --raw
```

In the editor, open the **AI Assets** panel (see [editor](editor.md)).

![The AI Assets editor panel](../images/editor-aiassets.png)

## Configuration

These variables follow the `BLITZ_LLM_*` pattern:

| Variable | Meaning |
|---|---|
| `BLITZ_IMAGE_PROVIDER` | `openai`, `azure`, `procedural` (offline) or `none` |
| `BLITZ_IMAGE_ENDPOINT` | Base URL. Required for Azure (`https://RES.openai.azure.com`, or `…/openai/v1` for the v1 API). |
| `BLITZ_IMAGE_API_KEY` | The key |
| `BLITZ_IMAGE_MODEL` | Model or Azure deployment name (default `gpt-image-1`) |
| `BLITZ_IMAGE_API_VERSION` | Azure `api-version` for deployment URLs (default `2025-04-01-preview`) |

`ImageGeneratorFactory.FromEnvironment()` returns null when nothing usable is set. `FromEnvironmentOrOffline()`
falls back to the procedural generator.

## Key concepts

- **`IImageGenerator`** is the text-to-image service. `GenerateAsync(ImageRequest)` returns `GeneratedImage`s
  with premultiplied `Texture2D` pixels.
  - `OpenAIImageGenerator.ForOpenAI` / `ForAzure` post to `/images/generations` and decode the `b64_json` PNG
    (or download the `url`).
  - For gpt-image models it sends `background: "transparent"`. For DALL-E it sends `response_format: b64_json`.
  - Request sizes map to the closest supported size by aspect ratio (1024², 1536×1024, 1024×1536); the pipeline
    scales the result down.
  - JSON is written with `Utf8JsonWriter` and read with `JsonDocument`, so it is AOT-safe.
- **Prompts** come from `AiAssetPrompts` (Blitz.Net.AI). A single `AssetStyle` keeps a whole set consistent.
- **`AssetPostProcessor.Process(raw, PostProcessOptions)`** runs these steps in order: background → alpha cleanup
  → seamless fix → crop → downscale → palette → outline → canvas. Every intermediate image is kept in
  `ProcessedImage.Stages`, for previews and debugging. Presets: `PixelArtSprite(size, colors)`,
  `IllustrationSprite(size)` and `Tile(size, colors)`.
- **Background removal.**
  - `FloodFromCorners` grows the backdrop inwards from the border, following gentle gradients, so white parts of
    the subject that are enclosed by it survive.
  - Soft edges get partial alpha and are *unblended* from the backdrop, so no halo is left.
  - `ColorKey` is for true chroma keys.
  - `CleanupAlpha` thresholds or binarises alpha and removes specks (or keeps only the largest island).
- **Pixel art.**
  - `PixelArt.Downscale` takes `Nearest`, `Average` (box) or `Majority`. Majority uses the most common colour per
    block, which keeps outlines crisp.
  - `PixelArt.Outline` and `InnerOutline` draw outlines.
- **Palettes.**
  - Built from the image: `Palette.MedianCut` or `KMeans` (seeded from median cut, so the result is deterministic).
  - Fixed: `Pico8`, `Sweetie16`, `GameBoy`.
  - `Apply` maps pixels to the palette, optionally with Bayer ordered dithering.
  - One palette can be built from many images, which keeps every frame of a sheet consistent.
- **Seamless tiles.**
  - `Seamless.Measure` compares the wrap-around seams with the texture's own pixel-to-pixel variation and reports a
    ratio.
  - `MakeTileable` cross-fades the texture with a copy shifted by half its size.
- **Slicing.**
  - `SheetSlicer.DetectFrames` finds rows and then frames by the transparent gaps between them. Models rarely
    respect a pixel grid.
  - `Grid` is the fallback. `ExtractAligned` puts frames on equal canvases with a shared baseline.
  - `SpriteSheetPacker.Pack` builds the atlas (regions named `{anim}_{i}`) and one `SpriteAnimation` per row.
    Death animations play once.
- **Terrain sets.**
  - Image models paint materials well but not the 47 exact edge and corner variants an auto-tiler needs. So the
    model paints a seamless fill, and `TerrainComposer` cuts the variants out of it.
  - The variants have an inset, a shaded rim with a lighter top lip, rounded outer corners, and an edge wobble that
    repeats with the tile size so it continues across tiles.
  - The output order matches `AutoTiler.CreateSequential`: Blob47 in `AutoTiler.BlobCanonical` order, Edges16 by
    mask 0..15. WangCorners16 is not generated.

## API overview

| Type | Purpose |
|---|---|
| `AiAssetGenerator` | `GenerateSpriteAsync`, `GenerateTilesetAsync`, `GenerateSpriteSheetAsync`; static `ComposeTileset` / `ProcessSpriteSheet` for existing images |
| `IImageGenerator`, `ImageRequest`, `GeneratedImage` | The generation contract (`ImageKind`, `SheetLayout`, seed, count, quality) |
| `OpenAIImageGenerator`, `OpenAIImageOptions` | OpenAI and Azure OpenAI images |
| `ProceduralImageGenerator` | Offline, deterministic. `SimulateRawOutput` and `RawScale` control the output; `ArchetypeFor(text)` shows what it will draw |
| `ImageGeneratorFactory` | Builds a generator from `BLITZ_IMAGE_*` |
| `AssetPostProcessor`, `PostProcessOptions`, `ProcessedImage` | The pipeline and its stages |
| `BackgroundRemoval`, `ImageOps`, `PixelArt`, `Palette`, `Seamless` | Individual steps |
| `SheetSlicer`, `SpriteSheetPacker` | Frames → atlas → animations |
| `TerrainComposer` | Blob47 and Edges16 sets from a fill |
| `AssetExport` | PNG, `.atlas.json`, `.anims.json` and `.tileset.json` |

## Performance notes

- Processing is CPU work on `Texture2D`s and runs off the frame loop (the editor uses `Task.Run`). For a typical
  sprite it takes milliseconds.
  - A 128 px sprite through the full pipeline: about 5–15 ms.
  - A 6×3 sheet rendered at 768×384: about 70–150 ms on a desktop CPU.
- The offline generator is synchronous. It returns a completed task, so it is safe to call from a frame (the gallery
  demo does).
- Network generation takes 10–60 s per image with gpt-image-1. Never await it on the game thread. The
  `HttpClient` timeout is 5 minutes.
- The library is `IsAotCompatible` and does not use reflection.

## Limitations

- The offline generator draws a fixed set of archetypes (humanoids, knight, wizard, robot, slime, ghost, creature
  and common props) and material tiles. It makes placeholders, not final art.
- Frame detection needs transparent gaps between frames. If the model draws frames touching each other, the grid
  fallback is used, and the result is only as good as the model's grid.
- Terrain sets are composed from one material. Transitions between two materials and WangCorners16 are not
  generated.
- Background removal assumes a fairly plain backdrop. Busy scene backgrounds need a transparent-background request,
  which gpt-image-1 supports natively.
- No live provider has been tested yet. The test Azure resource has no image deployment, so the live test only
  runs when `BLITZ_IMAGE_*` is set.

---
Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

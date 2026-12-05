# Content importers (Tiled, Aseprite, Spine, DragonBones)

`Blitz.Net.Importers` loads files from the usual 2D tools into engine types: tile maps, texture atlases, sprite animations and cut-out skeletons. It depends only on the core, uses `JsonDocument`/`XmlReader` and no reflection, and is Native AOT and trimming safe. It runs in the browser too.

![Importers demo](../images/demo-importers.png)

| Tool | Files | Becomes |
|---|---|---|
| Tiled | `.tmj`/`.json`, `.tmx`, external `.tsj`/`.tsx` | `TileSet` + one `TileMap` per layer, `TileMapNode`s, object nodes |
| Aseprite | `.aseprite`/`.ase` binary, JSON sheet export (`--sheet` + `--data`) | `TextureAtlas`, `SpriteAnimation` per tag, slices |
| Spine | skeleton JSON (4.x, 3.8 curves accepted) + `.atlas` | `RigData` played by `RigSkeleton : Skeleton2D` |
| DragonBones | `*_ske.json` (5.x) + `*_tex.json` | the same `RigData`/`RigSkeleton` runtime |

## Quick start

```csharp
using Blitz.Net.Assets;
using Blitz.Net.Importers;
using Blitz.Net.Importers.Aseprite;
using Blitz.Net.Importers.Skeletal;
using Blitz.Net.Importers.Tiled;

var assets = new AssetManager().AddDirectory("Content").RegisterImporters();

// Tiled: build the whole level and spawn objects by class.
var level = assets.Load<TiledImport>("levels/level1.tmj").BuildScene(new TiledSceneOptions()
    .On("player", (obj, ctx) => new Player())                         // placed at the object automatically
    .On("coin",   (obj, ctx) => new Coin { Value = obj.Properties.GetInt("value", 1) }));
Scene.Root.AddChild(level);
bool solid = level.Import.GetTileMap("Ground")!.IsSolid(10, 4);

// Aseprite: an AnimatedSprite2D with one animation per tag.
var hero = assets.Load<AsepriteSprite>("sprites/hero.aseprite").CreateSprite("run");

// Spine / DragonBones: the same rig runtime.
var knight = new RigSkeleton(assets.Load<RigData>("rigs/knight.json"), skin: "gold");
var player = knight.CreatePlayer("walk");                                // AnimationPlayer with a clip per animation
knight.EventFired += e => { if (e.Name == "footstep") PlayStep(); };
```

Without an `AssetManager`, every importer also has a direct entry point: `TiledReader.Load(path)`, `TiledImport.Load(path)`, `AsepriteImporter.Load(path)`, `AsepriteImporter.LoadSheet(json)`, `SpineImporter.Load(json, atlas?)` and `DragonBonesImporter.Load(ske, tex?)`. Referenced files (tilesets, images, atlases) resolve relative to the referencing file through an `ImportContext`: `FileSystem()`, `FromAssets(manager)` or `FromMemory(source)`.

## Tiled

- **Maps:** orthogonal only. Other orientations throw unless `TiledReadOptions.AllowNonOrthogonal` is set, which loads their data without converting it to isometric rendering.
- **Tile layers:** CSV, legacy XML `<tile>` elements, and base64 (uncompressed, zlib or gzip). zstd throws `NotSupportedException`, so re-save those maps with zlib. Multiple tilesets (`firstgid`), grid tilesets with spacing and margin, image-collection tilesets, `tileoffset` and colour keys (`trans`) are supported.
- **Flip flags:** H, V and diagonal flags become extra tile variants with pre-flipped pixels, created on first use, so the renderer stays a plain blit.
- **Tile data:**
  - Animations become `TileDefinition.AnimationFrames`. Uneven durations are expressed by repeating frames at the greatest common divisor, e.g. 200/100/200/100 ms becomes 6 frames at 10 fps.
  - Properties are copied to `TileDefinition.Properties`, and the tile class goes into `"class"`.
  - These map to `TileFlags`:
    - booleans `solid`/`collision`/`collides`/`blocked`, `oneway`/`platform`, `opaque`, `hazard`/`damage`, `climbable`/`ladder`
    - a `flags` string such as `"Solid, Opaque"`
    - a class named `solid`/`wall`/`ground`, `platform`, `hazard` or `ladder`
    - collision shapes from the tile collision editor (on by default)

  An integer `navcost` sets `NavCost`. `TiledImportOptions.MapFlags` adds your own rules.
- **Layers:** opacity, tint, offset, parallax (relative to the map's parallax origin), visibility and nested groups. Groups become `Node2D`s, so their offset, opacity and tint flow to their children.
- **Image layers:** `TiledImageLayerNode`, with `repeatx`/`repeaty` and parallax.
- **Infinite maps:** chunks are written into the engine `TileMap` chunks.
- **Objects:** rectangle, point, ellipse, polygon, polyline, text and tile objects, all with properties.
  - The builder calls the factory registered for an object's class, then `FallbackFactory`, then the default.
  - The default creates a `Sprite2D` for tile objects (anchored bottom-left, scaled and flipped) or a `TiledObjectNode`. That node draws text, and draws shapes when `DebugDrawObjects` is set.
  - Every created node gets `Meta["tiled.id"]`, `Meta["tiled.class"]` and the object's properties.
  - `TiledMapNode.FindObjects(class)` returns the nodes for a class.

## Aseprite

- **Binary reader:** `AsepriteFile.Read` implements the public file spec:
  - header and frames with durations
  - layers, including groups, visibility, opacity, blend mode and the reference/background flags
  - cels: raw, zlib-compressed and linked, with z-index
  - RGBA, grayscale and indexed colour with the palette and transparent index
  - tags (forward, reverse, ping-pong, ping-pong reverse, repeat count)
  - slices with 9-slice centre and pivot
  - user data on layers, cels, tags, slices and the sprite
- **Compositing:** visible layers (including hidden parent groups) are composited with layer × cel opacity into a grid atlas named `frame_0..n`.
  - **Blend modes:** only **Normal** is exact. Multiply, Screen and the other modes fall back to Normal. Export a flattened sheet if a sprite depends on them.
  - **Layer selection:** `AsepriteImportOptions.LayerFilter` exports a single layer, and `IncludeHiddenLayers` adds hidden ones.
- **Tags become animations:**
  - Each tag becomes a `SpriteAnimation`, with per-frame durations set through `WithFrameDuration`.
  - **Loop modes:** reverse tags reverse the frame list. Ping-pong uses `LoopMode.PingPong`.
  - **Repeat counts:** a repeat count unrolls the frames and plays them `Once`. Ping-pong repeats count each direction as one pass.
  - **No tags:** a file without tags gets a single `"default"` animation.
- **Slices:** added to the atlas by name. `AsepriteSliceInfo.NineSliceBorder` feeds `SpriteBatch.DrawNineSlice`.
- **JSON sheets:** hash and array formats, `frameTags` (repeat included) and `slices`. Trimmed or rotated frames are rebuilt into full-size cells, so animations line up.

## Spine and DragonBones on one rig runtime

**Licensing:** this is an independent reader of the documented Spine JSON format, not the official Spine Runtime, and it shares no code with it. Exporting skeletons from Spine requires a Spine Editor license.

- **`RigData`:** immutable data in engine space (y down, degrees clockwise). The Spine reader converts from Spine's y-up space.
- **`RigSkeleton : Skeleton2D`:** the per-instance runtime. It adds what core `Skeleton2D` lacks:
  - slots with switchable attachments
  - skins (named, falling back to the default skin)
  - shear
  - per-slot colour and blend mode (normal, additive, multiply)
  - animated draw order
  - bone inherit modes (normal, onlyTranslation, noRotationOrReflection, noScale, noScaleOrReflection)
- **Interop:** bones are real core `Bone`s, so `BoneTracks` and code that rotates bones keep working.
- **Playback:**
  - `CreateClip(name)` wraps an animation as an `AnimationClip`, and `CreatePlayer()` adds an `AnimationPlayer` holding every clip.
  - Each clip's track resets to the setup pose, then applies its timelines.
  - Events arrive through `EventFired`.
- **Timelines:**
  - bone rotate, translate, scale and shear, including Spine 4's split x/y forms
  - slot attachment and slot colour (rgba, rgb, alpha)
  - draw order
  - events
  - curves: linear, stepped and bezier (Spine 4's absolute control points and 3.8's normalised ones are both handled)
- **Atlas:** `RigAtlas` reads Spine `.atlas` files (4.x `bounds:`/`offsets:` and the older `xy:`/`size:`/`orig:`/`offset:` keys), including 90° rotated regions, which are un-rotated into their own textures at load time. It also reads DragonBones `_tex.json` files, including trimmed `frameX`/`frameY` offsets.
- **DragonBones 5.x specifics:**
  - **Armature:** the first armature is used, or the one you name.
  - **Bones:** `skX`/`skY` map to rotation + shear. Animations can use `translateFrame`/`rotateFrame`/`scaleFrame` or the older combined `frame` with `transform`.
  - **Slots:** `displayFrame` switches attachments by display index and `colorFrame` sets colour (multipliers only).
  - **Draw order and events:** `zOrder` reorders slots, and `frame` events are raised.
  - **Rotation:** rotations take the shortest arc unless `clockwise` asks for extra turns.
  - **Easing:** `tweenEasing` 0 is linear and an absent value is stepped. Other values map to quadratic ease in/out. For `curve` arrays the first and last control points are used.

### Not supported (listed in `RigData.Warnings` when present)

- **Meshes:** mesh and linked-mesh attachments are drawn as their region. For Spine meshes the region is placed by a least-squares affine fit of the setup-pose vertices (weighted meshes included), so undeformed meshes line up well. Deform/FFD timelines are ignored.
- **Constraints:** IK, transform, path and physics constraints are not supported.
- **Attachment types:** path, clipping, point and bounding-box attachments, and DragonBones armature displays, are skipped.
- **Colour:** two-colour tinting (dark colour) and colour offsets are ignored. Screen blending falls back to normal.
- **Mixing:** there is no blending between animations. `AnimationPlayer.Play` switches immediately.

## API overview

| Type | Purpose |
|---|---|
| `ImporterAssets.RegisterImporters(AssetManager)` | Loaders for `TiledMap`, `TiledImport`, `AsepriteSprite`, `RigData` |
| `ImportContext` | How referenced files and textures are opened; `Resolve(base, relative)` |
| `TiledReader` / `TiledMap` | Parse `.tmj`/`.tmx` into a data model (layers, tilesets, objects, properties) |
| `TiledImport` | `TileSet`, `TileMap` per layer, `GetTileId(gid)`, `GetRegion(gid)`, `BuildScene(options)` |
| `TiledSceneOptions` / `TiledObjectFactory` | Spawn nodes per object class |
| `TiledMapNode`, `TiledObjectNode`, `TiledImageLayerNode` | Scene nodes created by the builder |
| `AsepriteFile` / `AsepriteImporter` / `AsepriteSprite` | Binary model, compositor and JSON sheet reader, result with `Animations`, `Slices`, `CreateSprite()` |
| `RigData`, `RigAtlas`, `SpineImporter`, `DragonBonesImporter` | Skeleton data and readers |
| `RigSkeleton` | Runtime node: `SetSkin`, `SetAttachment`, `Apply`, `CreateClip`, `CreatePlayer`, `GetBonePosition`, `EventFired` |
| `RigCurve`, `RigBoneTimeline`, `RigSlotColorTimeline`, `RigSlotAttachmentTimeline`, `RigDrawOrderTimeline` | Timelines, so you can also build rigs in code |

## Performance notes

- **Load time:** importing allocates (JSON/XML DOMs, textures). Do it at load time, or with `AssetManager.LoadAsync` off the main thread.
- **Tile maps:** imported tile maps are ordinary engine `TileMap`s. Chunks are baked, and flipped tiles are pre-flipped, so drawing costs nothing extra.
- **Rigs:** `RigSkeleton.Apply` and `Draw` do not allocate. Tests check this for posing plus recording draws. Timeline lookup is a binary search per timeline, and bezier curves are solved by bisection.
- **Atlases:** an Aseprite atlas is one texture, so a character is one texture for the rasterizer, and batchable for GPU backends.

## Limitations

- **Tiled:**
  - Orthogonal rendering only.
  - Templates (`.tx`/`.tj`) are not expanded. The object keeps a `Template` path.
  - Wang sets and terrains are read as plain tiles.
  - Tiles larger than the map cell draw from the cell's top-left, where Tiled anchors them bottom-left.
- **Aseprite:** tilemap layers and external files are skipped.
- **Spine and DragonBones:** see "Not supported" above.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

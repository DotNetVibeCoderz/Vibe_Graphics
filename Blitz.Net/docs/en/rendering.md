# Rendering

Blitz.Net renders 2D frames with a multithreaded software rasterizer into a premultiplied RGBA framebuffer. This page covers textures, the sprite batch, cameras, atlases, 2D lighting and post effects.

![2D lighting and shadows](../images/demo-lighting.png)

## Textures and colors

- **`Color`** is a packed `uint` (`R | G<<8 | B<<16 | A<<24`). Create one with `new Color(r, g, b, a)`, `Color.FromHex("#FFC400")` or `Color.FromHsv(h, s, v)`. `Color.Blitz` is the brand amber.
- **`Texture2D`** holds premultiplied pixels in `Pixels` (`uint[]`). Call `MarkDirty()` after editing pixels so cached copies (baked tile chunks, hosts) refresh.

```csharp
var tex = Texture2D.LoadPng("hero.png");          // dependency-free PNG decoder
var dot = TextureFactory.SoftCircle(32);          // also Solid, Circle, RoundedRect, Checkerboard, VerticalGradient, FromAscii
var region = new TextureRegion(tex, new RectI(0, 0, 16, 16));
game.SaveScreenshot("frame.png");                 // the framebuffer as PNG
```

`TextureFactory.FromAscii` turns rows of characters plus a palette into pixel art, which is handy for prototypes and tests.

## SpriteBatch

```csharp
Batch.Begin(Framebuffer, Camera.GetViewMatrix(), BlendMode.Alpha, SpriteSortMode.Deferred, scissor: null);
Batch.Draw(region, position, Color.White);
Batch.Draw(region, position, Color.White, rotation, origin: region.Center, scale: 2f, SpriteEffects.FlipHorizontally, depth: 0);
Batch.DrawNineSlice(panel, new Rect(10, 10, 200, 80), border: 6, Color.White);
Batch.FillRect(rect, color);   Batch.DrawRect(rect, color);   Batch.DrawLine(a, b, color);
Batch.FillCircle(c, r, color); Batch.DrawCircle(c, r, color); Batch.FillTriangle(a, b, c, color);
Batch.DrawString("Score 10", new Vector2(8, 8), Color.White, scale: 2);
Batch.End();                   // rasterizes everything, in parallel bands
```

| Option | Values | Notes |
|---|---|---|
| `BlendMode` | `Alpha`, `Additive`, `Multiply`, `Opaque` | Additive is ideal for glows and particles |
| `SpriteSortMode` | `Deferred`, `BackToFront`, `FrontToBack` | Sorting is stable: ties keep call order |
| `transform` | any `Matrix3x2` | usually `Camera.GetViewMatrix()`; omit for screen space |
| `scissor` | `RectI?` | clips everything in the batch |

Shapes are anti-aliased. Text uses `BitmapFont.Default`, a crisp monospace font covering ASCII 32–126 that is embedded in the core. Load your own with `BitmapFont` and a glyph sheet.

**How it is fast.** Draw calls only record commands. `End()` sorts if needed, then splits the target into horizontal bands rasterized in parallel by `JobScheduler`. Each band processes only the commands that overlap it, so output is deterministic. Blending is a generic struct parameter, which the JIT/AOT compiler specializes into a tight loop per mode. Untransformed sprites take a row-copy fast path.

## Camera2D

```csharp
Camera.Position = player.Position;
Camera.Zoom = 2f;
Camera.Follow(player.Position, time.Delta, smoothing: 8f, deadZone: new Vector2(24, 16));
Camera.Limits = new Rect(0, 0, levelWidth, levelHeight);
Camera.Shake(strength: 4, duration: 0.2f);
Vector2 world = Camera.ScreenToWorld(Input.MousePosition);
Rect visible = Camera.VisibleBounds;              // for your own culling
```

`PixelSnap` (on by default) rounds the view to whole pixels so pixel art never shimmers.

## Atlases

Pack many small images into one texture, at build time with the CLI or at runtime:

```bash
blitz atlas pack art/characters -o Content/characters.png    # writes characters.png + characters.json
blitz atlas grid hero_sheet.png 16 16 --prefix run             # slices a uniform sheet
```

```csharp
var atlas = TextureAtlas.LoadJson(Texture2D.LoadPng("characters.png"), File.ReadAllText("characters.json"));
TextureRegion idle = atlas["hero/idle"];
TextureRegion[] run = atlas.GetSequence("run", start: 0, count: 6);

var packer = new AtlasPacker { Padding = 1, MaxSize = 2048 };    // skyline packer
packer.Add("coin", coinTexture);
TextureAtlas packed = packer.Pack();
```

## 2D lighting

A `LightingSystem` multiplies the lit scene by a light map built from point, spot and directional lights. Shadows come from occluder segments.

```csharp
Scene.Lighting = new LightingSystem { Ambient = new Color(30, 32, 52), Downscale = 2, ShadowSoftness = 3 };
Scene.Lighting.Lights.Add(new PointLight2D { Position = torch, Color = Color.Orange, Radius = 180, Flicker = 0.15f });
Scene.Lighting.Lights.Add(new SpotLight2D { Position = lamp, Direction = MathF.PI / 2, ConeAngle = 0.8f, Radius = 260 });
Scene.Lighting.AddRectOccluder(new Rect(100, 80, 32, 32));
// Tilemaps can contribute merged collision rectangles as occluders:
foreach (var r in map.GetMergedRects(TileFlags.Solid)) Scene.Lighting.AddRectOccluder(r);
```

How it works:
- **Light map.** It is computed at `1/Downscale` resolution in float HDR, then bilinearly upsampled.
- **Shadows.** Each shadow-casting light builds a 1D angular shadow map (`ShadowBins` angles) by casting rays against the occluder segments. Pixels compare their distance with the map, and `ShadowSoftness` blurs it angularly for soft edges.
- **Light nodes.** Use `LightNode2D` to attach a light to a node so it follows it.

## Post effects

```csharp
Scene.PostProcess = new PostProcessor();
Scene.PostProcess.Add(new BloomEffect { Threshold = 0.6f, Intensity = 1.1f });
Scene.PostProcess.Add(new VignetteEffect { Strength = 0.4f });
Scene.PostProcess.Add(new ColorGradeEffect { Contrast = 1.1f, Saturation = 1.2f });
Scene.PostProcess.Add(new ScanlineEffect { Strength = 0.2f });
```

Implement `IPostEffect.Apply(Texture2D frame)` for your own effects. The frame is yours to modify in place.

## Performance notes

| Scene (640×360, Release, 16 threads) | Frame time |
|---|---|
| 6,000 rotated, tinted sprites | ~7.7 ms |
| Lighting demo (8 lights, 140 occluder segments, bloom, vignette) | ~18 ms |
| Particles (rain, fire, smoke, magic, fireworks) | ~3.5 ms |
| Infinite tilemap with baked chunks | ~1.8 ms |

- **Bake static content.** Tilemap chunks bake automatically, and redraws are cheap blits.
- **Choose the resolution.** Use a lower logical resolution (for example 480×270) for heavy lighting; hosts scale it up (`IntegerScaling` keeps pixels crisp).
- **Prefer additive blending** for many overlapping glows, since it needs no sorting.

## Limitations

- **CPU rendering:** no programmable shaders yet. Effects are C# post passes over the framebuffer, and a GPU backend is on the roadmap.
- **Text:** bitmap fonts only; there is no TTF rasterization in the core.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

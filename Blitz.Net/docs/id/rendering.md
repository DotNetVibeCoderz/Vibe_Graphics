# Rendering

Blitz.Net me-render frame 2D dengan software rasterizer multithread ke framebuffer RGBA premultiplied. Halaman ini membahas tekstur, sprite batch, kamera, atlas, pencahayaan 2D, dan efek post.

![Pencahayaan dan bayangan 2D](../images/demo-lighting.png)

## Tekstur dan warna

- **`Color`** adalah `uint` yang dipak (`R | G<<8 | B<<16 | A<<24`). Buat dengan `new Color(r, g, b, a)`, `Color.FromHex("#FFC400")`, atau `Color.FromHsv(h, s, v)`. `Color.Blitz` adalah warna amber khas merek.
- **`Texture2D`** menyimpan piksel premultiplied di `Pixels` (`uint[]`). Panggil `MarkDirty()` setelah mengubah piksel agar salinan yang di-cache (chunk tile hasil bake, host) ikut diperbarui.

```csharp
var tex = Texture2D.LoadPng("hero.png");          // dependency-free PNG decoder
var dot = TextureFactory.SoftCircle(32);          // also Solid, Circle, RoundedRect, Checkerboard, VerticalGradient, FromAscii
var region = new TextureRegion(tex, new RectI(0, 0, 16, 16));
game.SaveScreenshot("frame.png");                 // the framebuffer as PNG
```

`TextureFactory.FromAscii` mengubah baris karakter beserta palet menjadi pixel art, berguna untuk prototipe dan test.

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

| Opsi | Nilai | Catatan |
|---|---|---|
| `BlendMode` | `Alpha`, `Additive`, `Multiply`, `Opaque` | Additive ideal untuk glow dan partikel |
| `SpriteSortMode` | `Deferred`, `BackToFront`, `FrontToBack` | Pengurutan stabil: jika nilainya sama, urutan pemanggilan dipertahankan |
| `transform` | `Matrix3x2` apa pun | biasanya `Camera.GetViewMatrix()`; kosongkan untuk screen space |
| `scissor` | `RectI?` | memotong (clip) semua yang ada di batch |

Bentuk digambar dengan anti-aliasing. Teks memakai `BitmapFont.Default`, font monospace tajam yang mencakup ASCII 32–126 dan tertanam di core. Muat font Anda sendiri dengan `BitmapFont` dan glyph sheet.

**Kenapa cepat.** Pemanggilan draw hanya merekam perintah. `End()` mengurutkan jika perlu, lalu membagi target menjadi band horizontal yang dirasterisasi paralel oleh `JobScheduler`. Setiap band hanya memproses perintah yang beririsan dengannya, sehingga hasilnya deterministik. Blending adalah parameter struct generik yang dispesialisasi oleh compiler JIT/AOT menjadi loop ketat untuk tiap mode. Sprite tanpa transformasi memakai jalur cepat salin-per-baris.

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

`PixelSnap` (aktif secara default) membulatkan view ke piksel utuh agar pixel art tidak berkedip.

## Atlas

Gabungkan banyak gambar kecil ke dalam satu tekstur, saat build dengan CLI atau saat runtime:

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

## Pencahayaan 2D

`LightingSystem` mengalikan scene yang diterangi dengan light map yang dibangun dari point light, spot light, dan directional light. Bayangan berasal dari segmen occluder.

```csharp
Scene.Lighting = new LightingSystem { Ambient = new Color(30, 32, 52), Downscale = 2, ShadowSoftness = 3 };
Scene.Lighting.Lights.Add(new PointLight2D { Position = torch, Color = Color.Orange, Radius = 180, Flicker = 0.15f });
Scene.Lighting.Lights.Add(new SpotLight2D { Position = lamp, Direction = MathF.PI / 2, ConeAngle = 0.8f, Radius = 260 });
Scene.Lighting.AddRectOccluder(new Rect(100, 80, 32, 32));
// Tilemaps can contribute merged collision rectangles as occluders:
foreach (var r in map.GetMergedRects(TileFlags.Solid)) Scene.Lighting.AddRectOccluder(r);
```

Cara kerjanya:
- **Light map.** Dihitung pada resolusi `1/Downscale` dalam float HDR, lalu di-upsample secara bilinear.
- **Bayangan.** Setiap light yang menghasilkan bayangan membangun shadow map angular 1D (sebanyak `ShadowBins` sudut) dengan menembakkan ray ke segmen occluder. Piksel membandingkan jaraknya dengan map tersebut, dan `ShadowSoftness` mem-blur-nya secara angular untuk tepi yang lembut.
- **Light node.** Gunakan `LightNode2D` untuk menempelkan light ke sebuah node agar ikut bergerak bersamanya.

## Efek post

```csharp
Scene.PostProcess = new PostProcessor();
Scene.PostProcess.Add(new BloomEffect { Threshold = 0.6f, Intensity = 1.1f });
Scene.PostProcess.Add(new VignetteEffect { Strength = 0.4f });
Scene.PostProcess.Add(new ColorGradeEffect { Contrast = 1.1f, Saturation = 1.2f });
Scene.PostProcess.Add(new ScanlineEffect { Strength = 0.2f });
```

Implementasikan `IPostEffect.Apply(Texture2D frame)` untuk efek buatan Anda sendiri. Frame boleh Anda ubah langsung (in place).

## Catatan performa

| Scene (640×360, Release, 16 thread) | Waktu frame |
|---|---|
| 6.000 sprite berotasi dan bertint | ~7,7 ms |
| Demo pencahayaan (8 light, 140 segmen occluder, bloom, vignette) | ~18 ms |
| Partikel (hujan, api, asap, sihir, kembang api) | ~3,5 ms |
| Tilemap tak terbatas dengan chunk hasil bake | ~1,8 ms |

- **Bake konten statis.** Chunk tilemap di-bake otomatis, dan penggambaran ulang hanya berupa blit yang murah.
- **Pilih resolusi.** Gunakan resolusi logis yang lebih rendah (misalnya 480×270) untuk pencahayaan berat; host akan men-scale-up-nya (`IntegerScaling` menjaga piksel tetap tajam).
- **Pilih additive blending** untuk banyak glow yang saling tumpang tindih, karena tidak perlu pengurutan.

## Keterbatasan

- **Rendering CPU:** belum ada shader yang bisa diprogram. Efek berupa post pass C# di atas framebuffer, dan backend GPU ada di roadmap.
- **Teks:** hanya bitmap font; belum ada rasterisasi TTF di core.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

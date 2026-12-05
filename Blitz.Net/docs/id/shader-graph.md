# Shader graph (Blitz.Net.ShaderGraph)

Dengan `Blitz.Net.ShaderGraph`, material sprite dibuat dari graf node bertipe, tidak perlu menulis WGSL sendiri. Graf dikompilasi menjadi WGSL yang mudah dibaca dan sesuai kontrak `Material` di [Blitz.Net.Gpu](gpu.md): `fn material(input: MaterialInput) -> vec4<f32>`. Evaluator CPU menjalankan graf yang sama per piksel, sehingga pratinjau, thumbnail, dan tes tetap jalan tanpa GPU. Pustaka ini aman untuk Native AOT: tanpa reflection, dan JSON-nya memakai source generation System.Text.Json.

![Demo shader graph](../images/demo-shadergraph.png)

*Demo galeri `shadergraph`: lima material hasil graf pada sebuah sprite, dengan `fn material` hasil kompilasi di sampingnya. G beralih ke evaluator CPU.*

![Panel Shader Graph di editor](../images/editor-shadergraph.png)

*Panel Shader Graph di editor: palet node, kanvas, pratinjau langsung node yang dipilih, properti, diagnostik, dan WGSL.*

## Mulai cepat

```csharp
using Blitz.Net.Gpu;
using Blitz.Net.ShaderGraph;

var g = new ShaderGraph("pulse");
var uv    = g.Add("input.uv");
var noise = g.Add("noise.value");
g.SetInput(noise, "Scale", 8);
g.Connect(uv, "UV", noise, "UV");
var tint  = g.Add("param.color", ("Name", "tint"), ("Default", "#5EE6D0FF"));
var glow  = g.Add("math.multiply");
g.Connect(noise, "Out", glow, "A");
g.Connect(tint, "Value", glow, "B");
var output = g.Add("output");
g.Connect(glow, "Out", output, "Emission");     // Color dan Alpha bawaannya memakai sprite

CompiledShader compiled = g.Compile();
if (!compiled.Success) foreach (var d in compiled.Diagnostics) Console.WriteLine(d); // "Error [node 3.Noise]: ..."
Console.WriteLine(compiled.Source);             // WGSL yang mudah dibaca

using var gpu = GpuRenderBackend.CreateOrNull();
Material? material = gpu?.CreateMaterial(compiled); // kompilasi, buat material, isi nilai default parameter
material?.SetColor("tint", Color.Red);
batch.Draw(region, position, Color.White, material!);

// Simpan dan muat (.shadergraph.json)
File.WriteAllText("pulse.shadergraph.json", g.ToJson());
var back = ShaderGraph.FromJson(File.ReadAllText("pulse.shadergraph.json"));

// Pratinjau CPU (tanpa GPU)
var eval = ShaderGraphEvaluator.Create(g);
eval.BaseTexture = sprite;
var thumb = new Texture2D(sprite.Width, sprite.Height);
eval.Render(thumb, thumb.Bounds, time: 1.5f);
```

Graf siap pakai tersedia di `SampleGraphs`: `Dissolve()`, `Hologram()`, `Water()`, `Lava()`, dan `ToonOutline()`.

> Jika kode Anda sendiri berada di namespace `Blitz.Net.*`, nama `ShaderGraph` akan merujuk ke namespace. Tambahkan `using Graph = Blitz.Net.ShaderGraph.ShaderGraph;`.

## Konsep utama

**Port dan tipe.** Port membawa `float`, `vec2`, `vec3`, `vec4`, `bool`, `texture`, atau `sampler`. Node matematika memakai port `Dynamic` yang menyesuaikan diri ke tipe numerik terlebar di antara inputnya, jadi `Add(vec3, float)` menjadi penjumlahan vec3. Aturan konversinya sama di WGSL maupun di CPU:

| Dari → ke | Hasil |
|---|---|
| float → vecN | disebar: `vec3(x)` |
| vecN → float | `.x` |
| vec2 → vec3 / vec4 | `(x, y, 0)` / `(x, y, 0, 1)` |
| vec3 → vec4 | `(x, y, z, 1)` |
| vec4 → vec3, vec3/vec4 → vec2 | `.xyz`, `.xy` |
| bool ↔ angka | `select(0, 1, b)`; `x > 0.5` |
| texture, sampler | hanya ke tipe yang sama |

**Validasi.** `graph.Validate()` dan `Compile()` melaporkan error lengkap dengan id node dan port:
- jenis node atau nama port yang tidak dikenal;
- tautan yang tipenya tidak bisa dikonversi, misalnya tekstur ke node matematika;
- siklus, yang dilaporkan pada setiap node di dalamnya;
- Material Output yang tidak ada atau lebih dari satu;
- input wajib yang belum tersambung. Ini menjadi error jika node-nya dipakai dan peringatan jika tidak;
- nama parameter yang salah atau bentrok.

Lalu `compiled.ValidateWgsl()` menjalankan **naga**, yang butuh pustaka blitz_gpu tetapi tidak butuh GPU. Pesan naga "line N of the material source" dipetakan kembali ke node yang menulis baris tersebut.

**Pembuatan kode.**
- **Variabel:** setiap output yang dipakai menjadi satu `let <nama>_<id>`, dengan komentar `// [id] Judul` di atasnya.
- **Deduplikasi:** ekspresi yang identik hanya ditulis sekali.
- **Inline:** literal, swizzle, dan input biasa disisipkan langsung, tanpa `let` sendiri.
- **Helper:** fungsi bantu (`sg_*`) ditulis sekali saja, dan hanya bila dipakai.
- **Literal:** literal skalar diberi akhiran `f` (`8.0f`), karena naga tidak bisa mengevaluasi konstanta seperti `mix(0.0, 1.0, 0.5)` pada float abstrak.

**Kontrak output.** Node Material Output menerima input berikut:
- **Color** (RGB lurus);
- **Alpha**;
- **Emission** (RGB HDR, boleh melebihi 1).

Material mengembalikan `vec4(color * alpha + emission, alpha)`, yang sudah premultiplied. Jika Color dan Alpha tidak tersambung, keduanya memakai sprite yang sudah diberi tint, sehingga graf kosong menggambar sprite apa adanya. Emission tetap ditambahkan meski alpha 0; beri mask sendiri bila perlu.

**Matematika yang sama di CPU.**
- Setiap node punya generator WGSL dan evaluator CPU yang ditulis berdampingan (`NodeDefinition.Emit` / `Eval`), dan setiap helper WGSL punya kembaran di `ShaderMath`.
- Hash noise memakai PCG integer (`sg_pcg`), sehingga value noise, gradient noise, dan Voronoi identik bit per bit sampai tahap matematika float terakhir.
- `GpuParityTests` merender setiap graf contoh di GPU dan di CPU, dan mensyaratkan paling banyak 2% piksel yang berbeda lebih dari 6/255.

### Pustaka node

| Kategori | Node (jenis) |
|---|---|
| Input | UV `input.uv`, Time `input.time`, Vertex Color `input.vertexColor`, Screen Position `input.screen`, Sprite Texture `texture.base`, Texture Slot `input.texture`, Sampler `input.sampler`, Sample Texture `texture.sample`, parameter `param.float` / `param.color` / `param.vec2`, konstanta `const.float` / `const.vec2` / `const.vec3` / `const.color` |
| Math | add, subtract, multiply, divide, min, max, pow, lerp, smoothstep, step, clamp, saturate, sin, cos, fract, floor, abs, one-minus, negate, dot, length, normalize, remap, split, combine, compare, branch |
| Noise | `noise.value`, `noise.gradient`, `noise.voronoi` (jarak dan nilai sel) |
| Color | `color.hsv` (geser HSV), `color.saturation`, `color.contrast`, `color.posterize`, `color.ramp` (gradien, hingga 8 titik) |
| UV | `uv.tilingOffset`, `uv.rotate`, `uv.polar`, `uv.twirl`, `uv.flipbook` |
| Effect | `effect.dissolve` (tepi bercahaya), `effect.outline` (dari alpha), `effect.distortion` |
| Output | `output` (Color, Alpha, Emission) |

Tambahkan jenis node sendiri dengan `NodeLibrary.Register(new NodeDefinition { Kind, Title, Category, Inputs, Outputs, Emit, Eval })`.

### Panel editor

`tools/Blitz.Net.Editor.ShaderGraph` mendaftarkan panel **Shader Graph** (`ShaderGraphEditor.Register()`, id `shadergraph`). Isinya:
- palet node yang bisa dicari;
- `GraphCanvas` bersama. Klik kanan untuk menambah atau menghapus node, tautan diperiksa tipenya, dan tombol Delete menghapus pilihan;
- pratinjau CPU langsung untuk material, atau untuk output pertama node yang dipilih;
- editor properti dan nilai input inline;
- diagnostik: klik salah satunya untuk memilih node terkait, dan node yang error juga diberi badge;
- WGSL hasil kompilasi;
- graf contoh, New, Open, Save (`.shadergraph.json`), dan Auto layout;
- undo dan redo (Ctrl+Z / Ctrl+Y).

Plugin editor ini hanya berjalan di JIT (Avalonia). Tangkapan layar: `Blitz.Net.Editor --screenshot out.png --panel shadergraph`.

## Ringkasan API

| Tipe | Kegunaan |
|---|---|
| `ShaderGraph` | Node, tautan, `Add`, `Connect`, `Disconnect`, `Remove`, `SetInput`, `SetProperty`, `Validate`, `Compile`, `ToJson`/`FromJson`, `Clone`, `Changed` |
| `GraphNode`, `GraphLink` | Node (id, jenis, posisi, properti, nilai input inline) dan tautan |
| `NodeLibrary`, `NodeDefinition`, `PortDef`, `PropertyDef` | Jenis-jenis node; bisa didaftarkan sendiri |
| `PortType`, `PortTypes` | Tipe, aturan konversi (WGSL dan CPU), literal |
| `CompiledShader` | `Source`, `MaterialFunction`, `Descriptor` (`MaterialDescriptor`), `Parameters`, `LineToNode`, `Diagnostics`, `ValidateWgsl()` |
| `WgslCompiler`, `WgslLibrary`, `ShaderMath` | Generator kode, helper WGSL, dan kembarannya di CPU |
| `ShaderGraphEvaluator` | Pratinjau CPU: `Create(graph, previewNode?)`, `Evaluate`, `Render`, `BaseTexture`, `Textures`, `Parameters` |
| `ShaderGraphMaterials` | `gpu.CreateMaterial(graph atau compiled)`, `material.SetParameter(...)` |
| `ShaderGraphJson` | `Serialize`, `Deserialize`, `Load`, `Save` (format versi 1) |
| `SampleGraphs` | Dissolve, Hologram, Water, Lava, Toon Outline, `Layout(graph)` |

## Catatan performa

- **Kompilasi** graf contoh memakan beberapa ratus mikrodetik. Validasi naga sekitar 1 ms. Kompilasi sekali saja dan simpan `Material`-nya.
- **Di GPU**, kode yang dihasilkan berupa aritmetika biasa ditambah satu pengambilan tekstur per node sampel. Node outline melakukan 9 pengambilan tekstur dasar.
- **Evaluator CPU** tidak mengalokasi apa pun per piksel. Ia menjalankan daftar instruksi datar di atas slot `Vector4`, cukup cepat untuk pratinjau 128×128 pada 15 fps. Evaluator ini single-thread; buat satu evaluator per thread.

## Keterbatasan

- Material hanya berlaku untuk sprite, tidak untuk bentuk atau teks (lihat [gpu.md](gpu.md)).
- `sample_base` (Sprite Texture, Outline, Distortion) membungkus di dalam region sprite, jadi beri padding transparan pada sprite yang diberi outline.
- Potongan tajam (step, posterize, dissolve) bisa berbeda tepat di batasnya antara float GPU dan CPU. Sin, cos, dan atan2 berbeda di bit terakhir. Pratinjau CPU sangat mirip, tetapi tidak identik bit per bit.
- Belum ada node kode kustom maupun sub-graf. Editor belum menampilkan thumbnail per node: pilih node untuk melihat pratinjaunya.
- Browser tidak punya jalur GPU, jadi hanya pratinjau CPU yang tersedia.

---
Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

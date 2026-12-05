# Backend GPU (Blitz.Net.Gpu + native/blitz_gpu)

`Blitz.Net.Gpu` merender Blitz.Net di GPU memakai **wgpu** (Vulkan, DX12, Metal, atau GL) lewat `cdylib` Rust bernama `blitz_gpu`. Paket ini terpasang pada hook yang sudah ada di engine, jadi game cukup menambah satu baris dan kode lainnya tetap berjalan seperti biasa:

- **`SpriteBatch.Backend`**: sprite ter-instance, bentuk konveks, dan lingkaran SDF.
- **`LightingSystem.Backend`**: light map 2D beserta bayangannya digambar di GPU.
- **`PostProcessor.Backend`**: bloom, vignette, color grade, dan scanline di GPU.

Paket ini juga menambahkan **material WGSL** kustom dan **jendela native** opsional (winit) yang menampilkan frame langsung dari VRAM.

Kalau library native atau adapter GPU tidak tersedia (browser, server tanpa GPU, atau platform yang belum di-build), `CreateOrNull` mengembalikan `null` dan rasterizer CPU tetap menggambar.

![Demo GPU](../images/demo-gpu.png)

*Demo galeri `gpu`: 50.000 sprite aditif HDR, pencahayaan GPU dengan bayangan pilar, bloom, dan material plasma WGSL. Tekan G untuk membandingkan dengan jalur CPU ([tangkapan mode CPU](../images/demo-gpu-cpu-mode.png)).*

## Mulai cepat

```csharp
using Blitz.Net.Gpu;

public sealed class GameSaya : Game
{
    private GpuRenderBackend? _gpu;

    protected override void Initialize()
    {
        _gpu = GpuRenderBackend.CreateOrNull();   // null: tidak ada GPU, tetap di CPU
        // ... susun scene ...
        _gpu?.Attach(this);                       // Batch + Scene.Lighting + Scene.PostProcess
    }

    public override void Dispose() { _gpu?.Dispose(); base.Dispose(); }
}
```

Bisa juga dipasang satu per satu:

```csharp
batch.Backend       = gpu;                 // IRenderBackend
lighting.Backend    = gpu.Lighting;        // ILightingBackend
postProcess.Backend = gpu.PostProcessing;  // IPostProcessBackend
Console.WriteLine(gpu.Info);               // "Intel(R) UHD Graphics 620 (DX12)"
```

### Material kustom (WGSL)

```csharp
var plasma = gpu.CreateMaterial(new MaterialDescriptor("plasma", """
    fn material(input: MaterialInput) -> vec4<f32> {
        let v = sin(input.uv.x * 10.0 + input.time * params.speed) * 0.5 + 0.5;
        return vec4<f32>(v, 0.3, 1.0 - v, 1.0) * input.color.a;   // premultiplied
    }
    """) { Uniforms = [new("speed", MaterialUniformType.Float)] });
plasma.SetFloat("speed", 2f);

batch.Draw(region, new Vector2(100, 80), Color.White, plasma);   // GpuBatchExtensions
```

Rasterizer CPU mengabaikan material dan menggambar sprite apa adanya, jadi kode yang sama tetap jalan di mana saja.

### Jendela native (tanpa Avalonia, tanpa readback)

```csharp
BlitzGpuWindow.Run(new GameSaya(), new GpuWindowOptions { Fullscreen = true, Gpu = new GpuOptions { Hdr = true } });
```

## Konsep utama

**Residensi dan readback.** Setiap `Texture2D` yang dipakai sebagai target punya salinan di GPU. Piksel CPU hanya diunggah ulang kalau `Texture2D.Version` sudah berubah sejak sinkronisasi terakhir, jadi batch, pencahayaan, dan post effect bisa berantai di GPU. `Texture2D.MarkDirty(RectI)` mencatat wilayah yang kotor, dan hanya wilayah itu yang diunggah. Kapan piksel kembali ke CPU ditentukan oleh `GpuOptions.Readback`:

| Mode | Perilaku | Dipakai untuk |
|---|---|---|
| `Synchronous` (bawaan) | Membaca balik setelah setiap operasi GPU dan menunggu GPU. | Pengganti langsung yang selalu benar; tes. |
| `Deferred` | Panggil `gpu.EndFrame(Framebuffer)` di akhir `Draw`. Metode ini menyalin frame *sebelumnya* lewat dua staging buffer (latensi satu frame), sehingga CPU tidak pernah menunggu frame yang baru saja dikirim. Setiap frame harus diawali clear penuh atau digambar ulang seluruhnya. | Host gaya Avalonia/Blazor yang menampilkan `Framebuffer`. |
| `None` | Tidak pernah membaca balik. | `GpuPresenter` / `BlitzGpuWindow`. |

**Batching.** Setiap perintah menjadi satu instance 48 byte: transform 2×3, rect sumber, tint premultiplied, dan jenis (sprite, konveks, atau lingkaran). Perintah berurutan dengan tekstur, mode blend, dan material yang sama digabung jadi satu draw call (bentuk ikut bergabung ke run mana pun), dan setiap tekstur punya bind group sendiri. Satu uber-pipeline per mode blend menangani ketiga jenis primitif, jadi teks, bentuk, dan sprite yang berselang-seling tidak memutus batch. Pada uji 5.000 sprite hasilnya hanya 1 draw call.

**Kesamaan dengan CPU.**
- Sprite memakai `textureLoad` nearest dengan aturan texel yang sama seperti CPU.
- Lingkaran memakai rumus coverage CPU, dikuantisasi ke byte seperti CPU.
- Keempat mode blend memakai premultiplied alpha (Alpha, Additive, Multiply, Opaque).
- Scissor memakai scissor rect milik pass.
- Tes membandingkan keluaran CPU dan GPU per piksel; lihat di bawah.

**HDR.** Dengan `GpuOptions.Hdr = true`, render dilakukan ke Rgba16Float, sehingga glow aditif dan cahaya boleh melewati 1 dan menjadi masukan bloom. Pass resolve melakukan tone mapping (`Clamp`, `Reinhard`, atau `Aces`, ditambah `Exposure`) saat readback dan saat present. HDR mati secara bawaan karena target 8-bit jenuh per draw persis seperti CPU.

**Pencahayaan GPU.** `LightingSystem.GatherLights` / `ResolveAmbient` memberikan data lampu yang sudah di-resolve, sama persis dengan yang dipakai CPU. Alurnya:
1. Segmen occluder diubah menjadi atlas shadow map sudut 1D: satu baris Depth32Float per lampu yang membuat bayangan, dengan satu instance per rentang bin (lampu, segmen). Setiap fragmen memotongkan sinar bin-nya dengan segmen, lalu depth test menyimpan hit terdekat.
2. Lampu digambar secara aditif ke light map Rgba16Float setengah resolusi, dengan falloff, kerucut, dan sampling bayangan lembut (`ShadowSoftness`) yang sama dengan CPU.
3. Light map digabungkan dengan aturan bilinear yang sama dengan CPU.

**Post effect GPU.**
- Vignette, color grade, dan scanline mereproduksi rumus CPU, termasuk pemotongan ke byte.
- Bloom memakai blur dual-filter (Kawase): bright pass setengah resolusi, lalu `1 + Radius*Passes/4` level turun dan naik. Hasilnya mirip box blur CPU, tetapi tidak identik per bit.
- Effect yang tidak dikenal backend (`IPostEffect` kustom apa pun) dijalankan di CPU pada posisinya dalam rantai.

**Material.**
- Material adalah fungsi WGSL `fn material(input: MaterialInput) -> vec4<f32>` yang mengembalikan warna premultiplied.
- Material punya hingga N uniform. Setiap uniform memakai `@align(16)`, sehingga slot *i* berada di byte 16·*i*. Di WGSL, uniform dibaca sebagai `params.<nama>`.
- Material bisa mengikat 4 tekstur tambahan (`material_tex0..3` + `material_sampler`, linear repeat) dan memanggil helper `sample_base(input, uv)`.
- Seluruh modul divalidasi **naga** sebelum sampai ke device. Pesan galat menyebut nama material dan baris di kode *Anda*, misalnya: `material 'broken': WGSL validation error at line 2 of the material source: ... The return expression ... does not match the declared return type`.
- `MaterialDescriptor.Validate()` memeriksa material tanpa device, untuk editor. `GenerateUniformBlock()` menampilkan tata letak uniform, untuk compiler shader graph.

Field `MaterialInput`: `uv`, `local`, `size`, `origin`, `screen`, `color` (tint premultiplied), `texel` (texel sprite), `time` (`GpuRenderBackend.Time` atau detik sejak backend dibuat).

## Ringkasan API

| Tipe | Kegunaan |
|---|---|
| `GpuRenderBackend` | `IRenderBackend`. `CreateOrNull(GpuOptions?)`, `Info`, `Attach/Detach(Game)`, `Lighting`, `PostProcessing`, `Readback`, `EndFrame`, `ReadBack`, `CreateMaterial`, `SetToneMapping`, `Time`, `LastError`, `LastInstanceCount/LastBatchCount`, `LastCreateError` |
| `GpuOptions` | `Hdr`, `ToneMapping`, `Exposure`, `Readback`, `PowerPreference`, `ForceFallbackAdapter`, `Backends` |
| `GpuInfo` | `AdapterName`, `Api` (Vulkan/DX12/Metal/GL), `DeviceType`, `IsSoftware`, `VendorId`, `DeviceId` |
| `GpuRuntime` | `IsAvailable`, `UnavailableReason`, `Version` dari library native |
| `MaterialDescriptor`, `MaterialUniform`, `Material` | Material WGSL: `SetFloat/SetVector2..4/SetColor/SetTexture`, `Validate()`, `GenerateUniformBlock()` |
| `GpuBatchExtensions` | `batch.Draw(region, posisi, warna, material)` (+ overload transform penuh dan `Rect`) |
| `GpuPresenter`, `NativeWindowHandle` | Menampilkan target ke jendela milik Anda: Win32 HWND, Xlib, Wayland, atau NSView AppKit |
| `BlitzGpuWindow`, `GpuWindowOptions` | Menjalankan `Game` di jendela winit, bisa fullscreen, sepenuhnya di GPU |

Hook inti yang dipakai, semuanya tambahan di `Blitz.Net`:
- `SpriteBatch.Backend`, `SpriteBatch.MaterialId`, `DrawCommand.MaterialId`
- `LightingSystem.Backend` / `ILightingBackend` / `GatherLights` / `ResolveAmbient` / `ResolvedLight`
- `PostProcessor.Backend` / `IPostProcessBackend`
- `Texture2D.MarkDirty(RectI)` / `TryGetDirtyRegion`

## Catatan performa

Diukur di iGPU laptop Intel UHD Graphics 620 (DX12) dengan 8 core logis, pada framebuffer 640×360. Angkanya adalah rata-rata `Stats.DrawMs` selama 60 frame, termasuk waktu CPU untuk merekam perintah `SpriteBatch`.

| Scene | Rasterizer CPU | GPU, readback sinkron | GPU, readback tertunda |
|---|---|---|---|
| 10.000 sprite berputar | 12,5 ms | 3,8 ms | 2,2 ms |
| 50.000 sprite berputar | 60,7 ms | 16,3 ms | 9,6 ms |
| 100.000 sprite berputar | 149,0 ms | 32,0 ms | 20,0 ms |
| Scene demo `lighting` (6 obor + sorot + lentera, bayangan lembut, bloom, vignette) | 27,9 ms | 9,2 ms | 3,4 ms |
| Demo `gpu` (50rb sprite HDR, pencahayaan, bloom, material) | 31–38 ms | — | 11–26 ms |

- Pada jumlah sprite sebesar ini, sisa biaya mode GPU sebagian besar ada di sisi CPU: `SpriteBatch` membangun matriks untuk setiap sprite, lalu perintah dikonversi menjadi instance. Kerja GPU-nya sendiri kecil. GPU diskrit terutama memperpendek waktu tunggu readback.
- Mode sinkron membayar satu round trip GPU per operasi (batch, pencahayaan, post). Mode tertunda hanya membayar satu, terlambat satu frame, dan `None` tidak membayar sama sekali.
- Per frame, konverter tidak mengalokasikan memori begitu array-nya sudah membesar. Tekstur hanya diunggah ulang saat versinya berubah.

## Build dan platform

- `dotnet build src/Blitz.Net.Gpu` menjalankan `cargo build --release` di `native/blitz_gpu` jika cargo ada di PATH. Pakai `-p:SkipNativeBuild=true` untuk melewatinya.
- Library prebuilt untuk RID lain diletakkan di `native/runtimes-gpu/<rid>/native/` dan dikemas sebagai `runtimes/<rid>/native`.
- Nama library-nya `blitz_gpu.dll`, `libblitz_gpu.so`, atau `libblitz_gpu.dylib`.
- Windows memakai DX12 secara bawaan, karena enumerasi Vulkan pernah crash di beberapa mesin (temuan ThreeNet). Di platform lain bawaannya Vulkan/Metal ditambah GL. Pilihan ini bisa diganti lewat `WGPU_BACKEND` atau `GpuOptions.Backends`.
- `BLITZ_GPU_FALLBACK=1` atau `ForceFallbackAdapter` memaksa adapter software: WARP atau llvmpipe.
- Jika tidak ada adapter berperforma tinggi, adapter software otomatis dicoba.
- Tes dilewati dengan rapi jika tidak ada adapter. Runner Windows di CI hanya punya WARP, jadi set `BLITZ_GPU_SKIP_FRAGILE=1` di sana untuk melewati tes pencahayaan dan bloom. ThreeNet pernah melihat WARP crash di pass serupa.

## Batasan

- Backend tidak thread-safe. Pakai dari thread game loop.
- Bloom setara secara visual dengan versi CPU, tetapi tidak identik per bit. Tepi bin bayangan dan sampling nearest tepat di batas texel (misalnya skala 1,5×) bisa berbeda dari CPU pada sebagian kecil piksel (di bawah satu persen).
- Dalam mode HDR, UI alpha yang digambar di atas area sangat terang (> 1) tetap terang sampai tone mapping. Gambar HUD setelah konten yang sensitif tone, atau pakai `Aces`/`Reinhard`.
- Readback `Deferred` mengharuskan setiap frame diawali clear penuh atau gambar ulang penuh. Jika kode CPU mengubah target di antara operasi GPU, perlu readback/upload sinkron (`ReadBack`).
- Material hanya berlaku untuk sprite, tidak untuk bentuk konveks atau lingkaran.
- Belum mendukung browser: WebGPU dari Blazor belum disambungkan. `BlitzGpuWindow` tidak tersedia di Android atau iOS.
- Build Linux (Vulkan/GL) dan macOS (Metal) seharusnya berjalan, tetapi pada rilis ini baru diuji di Windows/DX12.
- Input gamepad belum diteruskan oleh `BlitzGpuWindow`.

---
Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

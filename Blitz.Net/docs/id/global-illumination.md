# Global illumination 2D (radiance cascades)

`GpuLightingMode.RadianceCascades` adalah mode pencahayaan opsional di [backend pencahayaan GPU](gpu.md). Mode ini mengganti light map klasik (falloff per lampu plus shadow map 1D) dengan **global illumination 2D** yang dihitung memakai *radiance cascades*:
- lampu dan sprite emisif memancarkan cahaya, sedangkan dinding menghalanginya;
- cahaya mengisi ruangan, warnanya merembes ke balik tikungan, dan bayangan melembut seiring jarak;
- pantulan (bounce) opsional membuat dinding memancarkan ulang cahaya dengan warna dinding itu sendiri.

Semuanya berjalan di `blitz_gpu` (Rust dan wgpu) dan memakai data `LightingSystem` yang sama dengan jalur klasik.

![Demo GI](../images/demo-gi.png)

*Demo galeri `gi`: tabung neon di labirin gelap yang diterangi radiance cascades. Tekan T untuk lampu klasik ([tangkapan mode klasik](../images/demo-gi-classic.png)).*

## Mulai cepat

```csharp
using Blitz.Net.Gpu;
using Blitz.Net.Graphics.Lighting;

var gpu = GpuRenderBackend.CreateOrNull(new GpuOptions { Hdr = true, ToneMapping = GpuToneMapping.Aces });
var lighting = new LightingSystem { Ambient = new Color(10, 9, 22) };
lighting.AddRectOccluder(new Rect(200, 80, 40, 120));                 // dinding menghalangi cahaya
lighting.Lights.Add(new PointLight2D { Position = new(100, 120), Radius = 180, Color = Color.Orange });

if (gpu != null)
{
    lighting.Backend = gpu.Lighting;
    gpu.LightingMode = GpuLightingMode.RadianceCascades;               // bawaannya Classic
    var gi = gpu.GlobalIllumination;
    gi.EmissiveMap = neonLayer;     // opsional: tekstur seukuran layar berisi sprite yang menyala
    gi.EmissiveScale = 6f;
    gi.Bounce = 0.4f;               // opsional: cahaya tidak langsung satu pantulan
}

// Setiap frame, setelah menggambar adegan tanpa pencahayaan:
lighting.Apply(Framebuffer, Camera);
```

Jika GI gagal (tidak ada adapter, device hilang, atau error pipeline), backend kembali ke light map GPU klasik, lalu ke pencahayaan CPU. `gpu.LastError` menjelaskan penyebabnya.

## Konsep utama

**Tekstur adegan.** Setiap frame, tekstur adegan dibangun pada resolusi GI (target / `Downscale`):
- **Occluder:** segmen dari `LightingSystem.Occluders` digambar sebagai garis buram selebar `OccluderWidth` piksel.
- **Pemancar dari lampu:** setiap lampu titik atau sorot menjadi cakram buram kecil (`SourceRadius`). Radiansnya dipilih agar fluence 2D kira-kira sama dengan warna lampu pada setengah `Radius`, jadi `Radius` tetap berarti "jangkauan".
- **Emissive map:** opsional. Pikselnya yang alpha-nya > 0,1 menjadi pemancar (RGB premultiplied × `EmissiveScale`).
- **Occlusion mask:** opsional. Pikselnya yang alpha-nya > 0,5 menghalangi cahaya.
- **Pantulan:** opsional. Piksel buram memancarkan ulang cahaya frame sebelumnya di sebelahnya, dikalikan warna target di titik itu.

**Medan jarak.** Jump flood (log₂ lintasan) mencari piksel buram terdekat untuk setiap piksel, sehingga sinar bisa melakukan sphere tracing alih-alih maju satu piksel demi satu piksel.

**Cascade.** Cascade *n* punya sifat berikut:
- **Jarak antar-probe:** 2ⁿ piksel.
- **Sinar per probe:** `BaseRayCount`·4ⁿ.
- **Interval sinar:** setiap sinar ditelusuri pada [L(4ⁿ−1)/3, L(4ⁿ⁺¹−1)/3], dengan L = `IntervalLength`.

Setiap cascade menyimpan jumlah texel yang sama, dengan tata letak arah-dulu (direction-first). Cascade ditelusuri dari atas ke bawah. Sinar yang tidak mengenai apa pun dalam intervalnya dilanjutkan dengan empat arah anak di cascade di atasnya, diinterpolasi bilinear antar-probe. Rata-rata cascade 0 atas semua arahnya menghasilkan **fluence**, yang mengalikan target seperti light map klasik: `target.rgb *= ambient + fluence × Intensity`. Cahaya langsung, bayangan lembut, dan rembesan warna semuanya keluar dari lintasan yang sama. Secara bawaan jumlah cascade cukup untuk menyeberangi diagonal layar (6 pada 320×180).

**Fallback dan referensi CPU.** Tidak ada implementasi radiance cascades di CPU:
- tanpa GPU, atau ketika GI gagal, **pencahayaan klasik tetap berjalan** (light map GPU, lalu `LightingSystem` di CPU), sehingga game tidak pernah gelap total;
- demo `gi` bisa berganti antara kedua mode (T) agar keduanya bisa dibandingkan;
- tes GI berupa pemeriksaan energi dan kewajaran: tes membaca kembali peta fluence (`ReadGlobalIllumination`), bukan membandingkannya dengan gambar dari CPU.

## Pengaturan (`gpu.GlobalIllumination`)

| Properti | Bawaan | Arti |
|---|---|---|
| `Cascades` | 0 (otomatis) | Jumlah cascade; mode otomatis menutup diagonal layar |
| `BaseRayCount` | 4 | Sinar per probe di cascade 0: 4 atau 16 (16 lebih halus, memori 4×) |
| `IntervalLength` | 1 | Panjang sinar cascade 0 dalam piksel GI (setiap cascade di atasnya 4× lebih panjang) |
| `Downscale` | 2 | Pembagi resolusi GI (1..4) |
| `Intensity` | 1 | Pengali cahaya hasil hitungan |
| `Bounce` | 0 | Kekuatan satu pantulan (tertunda satu frame); 0 mematikannya |
| `SourceRadius` | 5 | Jari-jari cakram pemancar setiap lampu, dalam piksel target |
| `OccluderWidth` | 3 | Lebar garis occluder, dalam piksel target |
| `EmissiveMap`, `EmissiveScale` | null, 4 | Tekstur pemancar seukuran layar dan skala HDR-nya |
| `OcclusionMask` | null | Mask seukuran layar (alpha > 0,5 menghalangi) |

## Ringkasan API

| API | Kegunaan |
|---|---|
| `GpuRenderBackend.LightingMode` | `Classic` (bawaan) atau `RadianceCascades` |
| `GpuRenderBackend.GlobalIllumination` | `RadianceCascadesSettings` (tabel di atas) |
| `GpuRenderBackend.ReadGlobalIllumination(target, out w, out h)` | Membaca kembali peta fluence terakhir (float RGBA linear) untuk tes dan tool |
| `GpuRenderBackend.Lighting` | `ILightingBackend` yang sama; mode menentukan jalur yang dijalankan |
| Native: `bg_gi_apply`, `bg_gi_read_fluence` | C ABI di `native/blitz_gpu/src/gi.rs`, shader `src/shaders/gi.wgsl` |

## Catatan performa

Diukur pada Intel UHD Graphics 620 (DX12) di 640×360, dengan `Downscale` 2, 4 sinar dasar, dan 6 cascade:
- demo `gi` menggambar dalam sekitar **8–10 ms** per frame, sudah termasuk adegan, GI, bloom, dan readback tertunda;
- adegan yang sama dengan lampu klasik menggambar dalam sekitar **4–5 ms**.

Ke mana biayanya pergi:
- Setiap lintasan cascade men-shade jumlah texel yang sama (2× resolusi GI per sumbu, dengan bawaan 4 sinar).
- Sphere tracing di atas medan jarak jump flood membatasi setiap interval hingga 64 langkah.
- Jump flood menambah log₂(sisi terpanjang) lintasan.
- Tekstur GPU dialokasikan per target lalu dipakai ulang. Sisi managed tidak mengalokasi apa pun per frame setelah array-nya cukup besar.
- Turunkan biaya dengan `Downscale = 3` atau `4`, atau dengan mempertahankan `BaseRayCount` di 4. Dengan GPU diskret, GI tergolong murah dibandingkan readback.

## Keterbatasan

- Lampu sorot diperlakukan sebagai pemancar titik (tanpa kerucut), dan lampu arah hanya menambah komponen ambient.
- Emissive map dan occlusion mask adalah tekstur ruang-layar yang Anda gambar sendiri, seukuran target. Keduanya tidak diambil otomatis dari sprite batch.
- Penggabungan bilinear bisa memunculkan riak samar di dekat pemancar kecil yang sangat terang. `SourceRadius` yang lebih lebar atau `BaseRayCount` yang lebih tinggi menguranginya.
- Pantulan adalah pendekatan satu pantulan yang murah, diambil dari frame sebelumnya. Lampu yang bergerak cepat meninggalkan jejak samar pada cahaya pantulnya.
- Di CI Windows, atur `BLITZ_GPU_SKIP_FRAGILE=1` bila hanya WARP yang tersedia: tes GI tergolong rapuh, sama seperti tes pencahayaan lainnya.
- GI tidak berjalan di browser (belum ada jalur WebGPU); di sana pencahayaan CPU klasik yang dipakai.

---
Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

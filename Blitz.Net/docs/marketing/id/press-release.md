# Siaran pers

**UNTUK SEGERA DITERBITKAN**

## Gravicode Studios merilis Blitz.Net 1.0, game engine 2D open source untuk .NET dengan inti Rust opsional

*Versi 1.0 sudah dilengkapi editor, backend GPU opsional, visual scripting, modding, tool AI, dan dukungan mobile, dan tersedia gratis di NuGet dengan lisensi MIT.*

**[Kota], [Tanggal]:** Gravicode Studios, yang dipimpin Kang Fadhil, merilis **Blitz.Net 1.0**, game engine 2D open source untuk .NET 10. Blitz.Net memadukan struktur engine berbasis editor dengan kebebasan framework yang mengutamakan kode. Developer menulis game dengan C# modern, mengirimkannya sebagai binary Native AOT, dan bisa menyalakan modul bertenaga Rust di bagian yang menuntut performa.

![Blitz.Net 1.0](../images/launch-banner-id.jpg)

### Isi Blitz.Net 1.0

- **Editor lengkap**:
  - panel yang bisa di-dock, scene tree dan inspector, gizmo untuk geser/putar/skala, undo dan redo, serta prefab;
  - play mode yang menjalankan scene tanpa mengubah hasil edit;
  - profiler CPU dan frame debugger untuk menelusuri setiap draw call;
  - tool bawaan: pengecatan tilemap dengan brush terrain, timeline keyframe, graph state machine, dan bone posing.
- **CPU atau GPU, kode game tetap sama.** Setiap frame bisa digambar oleh rasterizer software multithread yang deterministik, atau oleh backend **wgpu** opsional yang ditulis dengan Rust. Di GPU terintegrasi Intel UHD 620, menggambar 50.000 sprite turun dari 60,7 ms di CPU menjadi 9,6 ms di GPU.
- **Pencahayaan 2D modern**: lampu point, spot, dan directional dengan bayangan lembut, HDR, bloom, **global illumination radiance cascades**, serta **shader graph** yang mengompilasi node graph menjadi WGSL.
- **Visual scripting.** Graph bergaya blueprint dengan breakpoint dan debugging langkah demi langkah. Hasilnya bisa dikirim dalam mode interpreter, atau dikompilasi ke C# oleh source generator untuk Native AOT.
- **Modding.** Paket mod bertanda tangan digital, override data dengan JSON merge patch, dan mod skrip yang di-sandbox dengan batas eksekusi. Manajer mod-nya terhubung ke Steam Workshop dan mod.io.
- **Konten.** Importer untuk Tiled, Aseprite, Spine, dan DragonBones; streaming OGG dan MP3; serta pipeline aset dengan kompresi tekstur BC.
- **Tool AI**:
  - dialog NPC berbasis LLM, generator level, dan asisten kode, yang mendukung model dari Anthropic, Azure OpenAI, OpenAI, dan DeepSeek;
  - pipeline pembuatan sprite dan tileset dengan AI, dengan fallback offline;
  - agen reinforcement learning berbasis RLNet.
- **Di mana pun .NET berjalan.** Host desktop untuk Windows, Linux, dan macOS; host browser lewat WebAssembly; host Android dengan kontrol sentuh; dukungan host iOS yang dibangun di macOS; serta mode headless untuk test dan server.
- **Main online.** Rollback netcode, sesi terenkripsi, NAT punch-through dengan fallback relay, lobby dan matchmaking, serta master server berbasis Native AOT.

Blitz.Net 1.0 juga menyertakan:
- **Galeri Game & Animasi** berisi 23 demo langsung, masing-masing ditampilkan berdampingan dengan kode sumbernya;
- lima template `dotnet new` (desktop, web, ECS, dedicated server, mobile);
- tool command line `blitz`;
- dokumentasi dalam Bahasa Indonesia dan Inggris.

Sebelum dirilis, engine ini lolos 880 test otomatis.

### Kutipan

> **[DRAF, menunggu persetujuan Kang Fadhil; jangan dipublikasikan apa adanya]**
> "Kami ingin game engine 2D yang terasa seperti di rumah sendiri bagi developer .NET: C# sungguhan, tooling sungguhan, Native AOT, dan Rust di tempat yang memang membutuhkannya. Blitz.Net 1.0 menyatukan editor, jalur GPU, dan tool konten, dan semuanya open source untuk semua orang."
> — Kang Fadhil, Gravicode Studios

### Ketersediaan

Blitz.Net 1.0 sudah tersedia dengan lisensi MIT.

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-desktop -n GameSaya
cd GameSaya && dotnet run
```

- Kode sumber dan dokumentasi: https://github.com/DotNetVibeCoderz/Vibe_Graphics/tree/main/Blitz.Net
- NuGet: https://www.nuget.org/packages/Blitz.Net

### Tentang Gravicode Studios

Gravicode Studios, yang dipimpin Kang Fadhil, membangun library dan tool open source untuk developer .NET, mulai dari grafis dan game sampai AI dan machine learning.

### Kontak media

[Nama] · [Email] · [Telepon]

Press kit (logo, key art, screenshot): https://github.com/DotNetVibeCoderz/Vibe_Graphics/tree/main/Blitz.Net/docs/marketing

---

*Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*

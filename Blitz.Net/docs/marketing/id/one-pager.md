# Blitz.Net 1.0: lembar fakta

![Blitz.Net](../images/og-card-id.jpg)

**Game engine 2D modern untuk .NET, ditenagai Rust.**
Game engine 2D open source (MIT) untuk .NET 10, lengkap dengan editor, backend GPU opsional, dan modul native Rust opsional.

## Sekilas

| | |
|---|---|
| Bahasa / runtime | C# di .NET 10, inti kompatibel dengan Native AOT |
| Akselerasi native | Modul Rust opsional: fisika Rapier, A*, partikel, renderer GPU wgpu, dan pemrosesan aset. Semuanya punya fallback managed |
| Platform | Windows, Linux, macOS, web (WebAssembly), Android; host iOS dibangun di macOS |
| Lisensi | MIT, gratis untuk penggunaan komersial |
| Distribusi | NuGet (`Blitz.Net` dan paket `Blitz.Net.*`), template `dotnet new`, CLI `blitz` |
| Kualitas | 880 test otomatis; pemeriksaan nol alokasi di jalur kritis: dispatch rendering, mixer audio, pathfinding, behavior tree, dan paket jaringan |
| Dokumentasi | 32 panduan dalam Bahasa Indonesia dan Inggris |

## Fitur

**Engine**
- **Rendering:** rasterizer multithread yang deterministik, atau backend GPU wgpu (HDR, instancing).
- **Pencahayaan 2D:** bayangan lembut, global illumination radiance cascades, bloom, color grading, dan shader graph yang dikompilasi ke WGSL.
- **Model dunia:** scene tree (prefab, nested scene) yang berjalan bersama ECS paralel.
- **Tilemap:** tanpa batas, dimuat per chunk, dengan autotiling.
- **Animasi:** animasi sprite, state machine, tween, keyframe, dan skeleton.
- **Partikel:** simulasi partikel dengan SIMD.
- **Fisika:** solver managed atau Rapier, plus character controller.
- **Audio:** mixer, efek, audio spasial, efek suara prosedural, OGG dan MP3.
- **Jaringan:** rollback netcode, lag compensation, enkripsi, NAT punch-through, lobby, dan matchmaking.

**Tool**
- **Editor:** docking, inspector, gizmo, undo, prefab, play mode, profiler, frame debugger, tool tilemap dan animasi, serta panel visual script dan shader graph.
- **Visual scripting:** interpreter dengan debugger, atau dikompilasi ke C# lewat source generator.
- **Modding:** paket bertanda tangan digital, override data, sandbox skrip, Steam Workshop, dan mod.io.
- **Konten:** importer Tiled, Aseprite, Spine, dan DragonBones; pipeline aset dengan kompresi BC.
- **AI:** dialog NPC berbasis LLM, pembuatan level, asisten kode, pembuatan sprite dan tileset dengan AI, serta reinforcement learning (RLNet).

## Performa (hasil ukur di GPU terintegrasi Intel UHD 620, resolusi 640×360)

| Beban | Renderer CPU | Renderer GPU |
|---|---|---|
| 10.000 sprite | 12,5 ms | 2,2 ms |
| 50.000 sprite | 60,7 ms | 9,6 ms |
| 100.000 sprite | 149,0 ms | 20,0 ms |
| Scene demo pencahayaan | 27,9 ms | 3,4 ms |

| Beban fisika | Solver managed | Rapier (Rust) |
|---|---|---|
| 323 benda diam | ~0,7 ms per langkah | 0,03 ms per langkah |

## Mulai

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-desktop -n GameSaya      # atau blitz-web, blitz-ecs, blitz-server, blitz-mobile
cd GameSaya && dotnet run
```

Repository dan dokumentasi: https://github.com/DotNetVibeCoderz/Vibe_Graphics/tree/main/Blitz.Net

---

*Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*

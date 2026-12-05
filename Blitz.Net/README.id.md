<p align="center">
  <img src="assets/icon/icon.png" width="112" alt="Ikon Blitz.Net" />
</p>

<h1 align="center">Blitz.Net</h1>

<p align="center"><b>Game engine 2D modern untuk .NET, ditenagai Rust.</b><br/>
<a href="README.md">Read in English</a></p>

<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4" />
  <img alt="Native AOT" src="https://img.shields.io/badge/Native%20AOT-siap-FFC400" />
  <img alt="Rust" src="https://img.shields.io/badge/Rust-opsional-5EE6D0" />
  <img alt="Lisensi" src="https://img.shields.io/badge/lisensi-MIT-ECEAF7" />
</p>

Blitz.Net menggabungkan **struktur engine berbasis editor** dengan **kebebasan framework code-first**:
- Dari engine berbasis editor: scene tree, prefab, nested scene, dan lifecycle node.
- Dari framework code-first: game loop, rendering, dan tata letak data sepenuhnya di tangan Anda.

Engine ini ditulis dengan C# modern untuk .NET 10 dan kompatibel dengan Native AOT. Bagian yang kritis performanya bisa memakai modul **Rust** opsional (fisika Rapier, A*, kernel partikel). Setiap modul Rust punya pengganti managed, sehingga game yang sama tetap berjalan di desktop, browser, dan CI headless.

![Galeri Game & Animasi Blitz.Net](docs/images/gallery-sprites-id.png)

## Fitur utama

| | |
|---|---|
| **Rendering** | Rasterizer software multithread yang deterministik: sprite batching, blend mode, bentuk anti-aliasing, teks, atlas |
| **Pencahayaan 2D** | Lampu point, spot, dan directional; bayangan dinamis yang lembut; light map HDR; bloom, vignette, color grading |
| **Scene + ECS** | Node tree untuk objek gameplay dan ECS paralel untuk kerumunan dalam satu `SceneTree`; scene JSON, prefab, nested scene |
| **Dunia** | Tilemap tak terbatas yang di-stream per chunk, autotiling (Edges16 / Blob47 / Wang), ekstraksi tabrakan dan navigasi |
| **Animasi** | Animasi sprite, state machine dengan blend tree, tween, klip keyframe, skeleton cut-out |
| **Fisika** | Solver managed atau **Rapier (Rust)**, `CharacterBody2D`, rigid body, area, joint, query ray/shape |
| **Audio** | Mixer software, bus, EQ/reverb/delay/compressor, audio spasial, efek suara prosedural, sequencer chiptune |
| **Jaringan** | Client/server UDP, kanal reliable, dedicated server, **rollback netcode**, lag compensation |
| **AI** | Behavior tree, utility AI, steering, A*/flow field/navmesh, generasi prosedural, **dialog NPC dengan LLM**, generator level, asisten kode |
| **Editor** | Editor Avalonia dengan docking: scene tree, inspector, gizmo, undo/redo, prefab, play mode, profiler, frame debugger, tool tilemap / animasi / state machine / tulang |
| **GPU** | Backend **wgpu** (Rust) opsional: instancing, HDR, pencahayaan GPU, material WGSL, **shader graph**, **GI radiance cascades** |
| **Konten** | Importer Tiled, Aseprite, Spine, DragonBones; streaming OGG/MP3; pipeline aset dengan kompresi BC |
| **Skrip & mod** | **Visual scripting** gaya blueprint (diinterpretasi atau dikompilasi ke C#), **mod** yang di-sandbox, Steam Workshop, mod.io |
| **Konten AI & RL** | Pembuatan sprite/tileset dengan AI plus pipeline pixel-art; agen **reinforcement learning** lewat RLNet |
| **Online** | Sesi terenkripsi, NAT punch-through, lobby dan matchmaking, master server, Steamworks |
| **Host** | Avalonia (Windows/Linux/macOS), Android, iOS, Blazor WebAssembly, headless |
| **Tooling** | CLI `blitz`, template `dotnet new`, paket NuGet |

## Mulai cepat

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-desktop -n GameSaya          # atau blitz-web, blitz-ecs, blitz-server
cd GameSaya && dotnet run
```

```csharp
using Blitz.Net;
using Blitz.Net.Avalonia;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

BlitzDesktop.Run(() => new Halo());

sealed class Halo : Game
{
    protected override void Draw(in GameTime time)
    {
        base.Draw(time);
        Batch.Begin(Framebuffer);
        Batch.FillCircle(Input.MousePosition, 12, Color.Blitz);
        Batch.DrawString("Halo, Blitz.Net!", new(12, 12), Color.White);
        Batch.End();
    }
}
```

## Galeri Game & Animasi

Galeri ini berisi demo langsung, masing-masing ditampilkan bersebelahan dengan kode sumber yang sedang berjalan. Tersedia dua versi:

```bash
dotnet run --project samples/Blitz.Net.Gallery.Avalonia     # desktop (Windows, Linux, macOS)
dotnet run --project samples/Blitz.Net.Gallery.Blazor       # web (WebAssembly)
```

| Desktop (Avalonia) | Web (Blazor WebAssembly) |
|---|---|
| ![Galeri desktop](docs/images/gallery-particles.png) | ![Galeri web](docs/images/gallery-web.png) |

<table>
<tr>
<td><img src="docs/images/demo-sprites.png" alt="Uji beban sprite"/><br/><sub>Uji beban sprite</sub></td>
<td><img src="docs/images/demo-lighting.png" alt="Pencahayaan"/><br/><sub>Pencahayaan &amp; bayangan 2D</sub></td>
<td><img src="docs/images/demo-particles.png" alt="Partikel"/><br/><sub>Sistem partikel</sub></td>
</tr>
<tr>
<td><img src="docs/images/demo-world.png" alt="Dunia tak terbatas"/><br/><sub>Dunia tilemap tak terbatas</sub></td>
<td><img src="docs/images/demo-animation.png" alt="Animasi"/><br/><sub>Etalase animasi</sub></td>
<td><img src="docs/images/demo-ecs.png" alt="ECS"/><br/><sub>Kawanan boid ECS</sub></td>
</tr>
<tr>
<td><img src="docs/images/demo-platformer.png" alt="Platformer"/><br/><sub>Platformer (fisika)</sub></td>
<td><img src="docs/images/demo-physics.png" alt="Fisika"/><br/><sub>Taman bermain fisika (managed / Rust)</sub></td>
<td><img src="docs/images/demo-audio.png" alt="Audio"/><br/><sub>Lab audio</sub></td>
</tr>
<tr>
<td><img src="docs/images/demo-netcode.png" alt="Rollback netcode"/><br/><sub>Rollback netcode</sub></td>
<td><img src="docs/images/demo-ai-agents.png" alt="Agen AI"/><br/><sub>Agen AI</sub></td>
<td><img src="docs/images/demo-procgen.png" alt="Prosedural"/><br/><sub>Generasi prosedural</sub></td>
</tr>
<tr>
<td><img src="docs/images/demo-npc-dialogue.png" alt="NPC"/><br/><sub>Dialog NPC AI (LLM)</sub></td>
<td><img src="docs/images/template-desktop.png" alt="Template"/><br/><sub>blitz-desktop template</sub></td>
<td><img src="docs/images/template-ecs.png" alt="ECS template"/><br/><sub>blitz-ecs template</sub></td>
</tr>
<tr>
<td><img src="docs/images/demo-gpu.png" alt="GPU"/><br/><sub>Backend GPU (wgpu)</sub></td>
<td><img src="docs/images/demo-gi.png" alt="GI"/><br/><sub>Global illumination</sub></td>
<td><img src="docs/images/vscript-demo.png" alt="Visual scripting"/><br/><sub>Visual scripting</sub></td>
</tr>
<tr>
<td><img src="docs/images/mobile-android-platformer.png" alt="Android"/><br/><sub>Android (emulator)</sub></td>
<td><img src="docs/images/demo-modding.png" alt="Modding"/><br/><sub>Modding</sub></td>
<td><img src="docs/images/demo-rl.png" alt="RL"/><br/><sub>Reinforcement learning</sub></td>
</tr>
</table>

## Editor

Editor lengkap yang dibangun di atas engine yang sama: panel bisa di-dock di mana saja, scene diedit dengan gizmo dan undo, tilemap dilukis dengan brush terrain, animasi diberi key di timeline, state machine dan visual script dirangkai, shader didesain sebagai graph, dan setiap frame bisa diprofil.

```bash
dotnet run --project tools/Blitz.Net.Editor
```

| | |
|---|---|
| ![Editor](docs/images/editor-main.png) | ![Tilemap](docs/images/editor-tilemap.png) |
| ![Visual scripting](docs/images/editor-visualscript.png) | ![Shader graph](docs/images/editor-shadergraph.png) |

## Dokumentasi

| Panduan | Bahasa Indonesia | English |
|---|---|---|
| Memulai | [id](docs/id/getting-started.md) | [en](docs/en/getting-started.md) |
| Arsitektur | [id](docs/id/architecture.md) | [en](docs/en/architecture.md) |
| Rendering, pencahayaan, efek pasca-proses | [id](docs/id/rendering.md) | [en](docs/en/rendering.md) |
| Backend GPU (wgpu) | [id](docs/id/gpu.md) | [en](docs/en/gpu.md) |
| Shader graph | [id](docs/id/shader-graph.md) | [en](docs/en/shader-graph.md) |
| Global illumination | [id](docs/id/global-illumination.md) | [en](docs/en/global-illumination.md) |
| Scene tree dan ECS | [id](docs/id/scene-and-ecs.md) | [en](docs/en/scene-and-ecs.md) |
| Tilemap | [id](docs/id/tilemaps.md) | [en](docs/en/tilemaps.md) |
| Animasi | [id](docs/id/animation.md) | [en](docs/en/animation.md) |
| Partikel | [id](docs/id/particles.md) | [en](docs/en/particles.md) |
| Fisika | [id](docs/id/physics.md) | [en](docs/en/physics.md) |
| Modul native (Rust) | [id](docs/id/native-rust.md) | [en](docs/en/native-rust.md) |
| Audio | [id](docs/id/audio.md) | [en](docs/en/audio.md) |
| Codec audio (OGG, MP3) | [id](docs/id/audio-codecs.md) | [en](docs/en/audio-codecs.md) |
| Importer (Tiled, Aseprite, Spine, DragonBones) | [id](docs/id/importers.md) | [en](docs/en/importers.md) |
| Pipeline konten | [id](docs/id/content-pipeline.md) | [en](docs/en/content-pipeline.md) |
| Jaringan | [id](docs/id/networking.md) | [en](docs/en/networking.md) |
| Online: NAT, lobby, matchmaking | [id](docs/id/online.md) | [en](docs/en/online.md) |
| Steam | [id](docs/id/steam.md) | [en](docs/en/steam.md) |
| mod.io | [id](docs/id/modio.md) | [en](docs/en/modio.md) |
| AI | [id](docs/id/ai.md) | [en](docs/en/ai.md) |
| Generasi prosedural | [id](docs/id/procedural.md) | [en](docs/en/procedural.md) |
| Pembuatan aset dengan AI | [id](docs/id/ai-content.md) | [en](docs/en/ai-content.md) |
| Reinforcement learning | [id](docs/id/reinforcement-learning.md) | [en](docs/en/reinforcement-learning.md) |
| Visual scripting | [id](docs/id/visual-scripting.md) | [en](docs/en/visual-scripting.md) |
| Modding | [id](docs/id/modding.md) | [en](docs/en/modding.md) |
| Editor | [id](docs/id/editor.md) | [en](docs/en/editor.md) |
| Tool editor (tilemap, timeline, state machine, tulang) | [id](docs/id/editor-tools.md) | [en](docs/en/editor-tools.md) |
| Host (desktop, web, headless) | [id](docs/id/hosting.md) | [en](docs/en/hosting.md) |
| Mobile (Android, iOS) | [id](docs/id/mobile.md) | [en](docs/en/mobile.md) |
| CLI, template, paket | [id](docs/id/tooling.md) | [en](docs/en/tooling.md) |
| Galeri | [id](docs/id/gallery.md) | [en](docs/en/gallery.md) |

Lihat juga [roadmap](PLAN.md), [catatan progres](Progress.md), dan [kit marketing dan pers](docs/marketing/README.md).

## Paket

| Paket | |
|---|---|
| `Blitz.Net` | engine inti |
| `Blitz.Net.Avalonia` / `Blitz.Net.Blazor` | host desktop / web |
| `Blitz.Net.Mobile` / `Blitz.Net.Android` / `Blitz.Net.iOS` | kontrol sentuh dan host mobile |
| `Blitz.Net.Gpu` / `Blitz.Net.ShaderGraph` | backend wgpu, material, GI / shader graph |
| `Blitz.Net.Physics` / `Blitz.Net.Native` | fisika / modul native Rust |
| `Blitz.Net.Audio` / `.Audio.OpenAL` / `.Audio.Codecs` | audio, output OpenAL, OGG/MP3 |
| `Blitz.Net.Importers` / `Blitz.Net.Content` | Tiled, Aseprite, Spine, DragonBones / pipeline aset |
| `Blitz.Net.Networking` / `.Online` / `.Steam` / `.ModIo` | jaringan, lobby dan NAT, Steamworks, mod.io |
| `Blitz.Net.AI` / `.AI.Content` / `.RL` | AI dan LLM, pembuatan aset AI, reinforcement learning |
| `Blitz.Net.VisualScripting` / `Blitz.Net.Modding` | visual scripting (+ source generator) / modding |
| `Blitz.Net.Templates` / `Blitz.Net.Cli` | template `dotnet new` / tool `blitz` |

## Build dari kode sumber

Butuh .NET 10 SDK. Rust bersifat opsional: hanya dipakai untuk membangun modul native. Tanpa Rust, pengganti managed yang dipakai.

```bash
dotnet build Blitz.Net.slnx
dotnet test Blitz.Net.slnx
```

## Kredit

**Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.**
*Made by Gravicode Studios, led by Kang Fadhil.*

Font di galeri: Chakra Petch, Inter, dan JetBrains Mono, semuanya berlisensi SIL Open Font License. Font bitmap diturunkan dari DejaVu Sans Mono. Backend fisika: [Rapier](https://rapier.rs). Berlisensi MIT.

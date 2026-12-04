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
| **Host** | Avalonia (Windows/Linux/macOS), Blazor WebAssembly, headless |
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
</table>

## Dokumentasi

| Panduan | Bahasa Indonesia | English |
|---|---|---|
| Memulai | [id](docs/id/getting-started.md) | [en](docs/en/getting-started.md) |
| Arsitektur | [id](docs/id/architecture.md) | [en](docs/en/architecture.md) |
| Rendering, pencahayaan, efek pasca-proses | [id](docs/id/rendering.md) | [en](docs/en/rendering.md) |
| Scene tree dan ECS | [id](docs/id/scene-and-ecs.md) | [en](docs/en/scene-and-ecs.md) |
| Tilemap | [id](docs/id/tilemaps.md) | [en](docs/en/tilemaps.md) |
| Animasi | [id](docs/id/animation.md) | [en](docs/en/animation.md) |
| Partikel | [id](docs/id/particles.md) | [en](docs/en/particles.md) |
| Fisika | [id](docs/id/physics.md) | [en](docs/en/physics.md) |
| Modul native (Rust) | [id](docs/id/native-rust.md) | [en](docs/en/native-rust.md) |
| Audio | [id](docs/id/audio.md) | [en](docs/en/audio.md) |
| Jaringan | [id](docs/id/networking.md) | [en](docs/en/networking.md) |
| AI | [id](docs/id/ai.md) | [en](docs/en/ai.md) |
| Generasi prosedural | [id](docs/id/procedural.md) | [en](docs/en/procedural.md) |
| Host (desktop, web, headless) | [id](docs/id/hosting.md) | [en](docs/en/hosting.md) |
| CLI, template, paket | [id](docs/id/tooling.md) | [en](docs/en/tooling.md) |
| Galeri | [id](docs/id/gallery.md) | [en](docs/en/gallery.md) |

Lihat juga [roadmap](PLAN.md) dan [catatan progres](Progress.md).

## Paket

| Paket | |
|---|---|
| `Blitz.Net` | engine inti |
| `Blitz.Net.Avalonia` / `Blitz.Net.Blazor` | host desktop / web |
| `Blitz.Net.Physics` / `Blitz.Net.Native` | fisika / modul native Rust |
| `Blitz.Net.Audio` / `Blitz.Net.Audio.OpenAL` | audio |
| `Blitz.Net.Networking` | jaringan |
| `Blitz.Net.AI` | AI, navigasi, generasi prosedural, LLM |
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

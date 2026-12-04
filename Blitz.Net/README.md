<p align="center">
  <img src="assets/icon/icon.png" width="112" alt="Blitz.Net icon" />
</p>

<h1 align="center">Blitz.Net</h1>

<p align="center"><b>Modern 2D Game Engine for .NET, Supercharged by Rust.</b><br/>
<a href="README.id.md">Baca dalam Bahasa Indonesia</a></p>

<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4" />
  <img alt="Native AOT" src="https://img.shields.io/badge/Native%20AOT-ready-FFC400" />
  <img alt="Rust" src="https://img.shields.io/badge/Rust-optional-5EE6D0" />
  <img alt="License" src="https://img.shields.io/badge/license-MIT-ECEAF7" />
</p>

Blitz.Net combines the **structure of an editor-driven engine** with the **freedom of a code-first framework**:
- From the editor-driven side: a scene tree, prefabs, nested scenes and a node lifecycle.
- From the code-first side: you own the loop, the rendering and the data layout.

It is written in modern C# for .NET 10 and is Native AOT compatible. Hot paths can use optional **Rust** modules (Rapier physics, A*, a particle kernel), and every one of them has a managed fallback, so the same game runs on the desktop, in the browser and in headless CI.

![Blitz.Net Game & Animation Gallery](docs/images/gallery-lighting.png)

## Highlights

| | |
|---|---|
| **Rendering** | Multithreaded, deterministic software rasterizer: sprite batching, blend modes, anti-aliased shapes, text, atlases |
| **2D lighting** | Point, spot and directional lights, soft dynamic shadows, HDR light map, bloom, vignette, color grading |
| **Scene + ECS** | A node tree for gameplay objects and a parallel ECS for crowds in one `SceneTree`, with JSON scenes, prefabs and nested scenes |
| **Worlds** | Infinite chunk-streamed tilemaps, autotiling (Edges16 / Blob47 / Wang), collision and navigation extraction |
| **Animation** | Sprite animation, state machines with blend trees, tweens, keyframe clips, cut-out skeletons |
| **Physics** | Managed solver or **Rust Rapier**, `CharacterBody2D`, rigid bodies, areas, joints, ray/shape queries |
| **Audio** | Software mixer, buses, EQ/reverb/delay/compressor, spatial audio, procedural SFX and a chiptune sequencer |
| **Networking** | UDP client/server, reliable channels, dedicated servers, **rollback netcode**, lag compensation |
| **AI** | Behavior trees, utility AI, steering, A*/flow fields/navmesh, procedural generation, **LLM NPC dialogue**, level generator, code assistant |
| **Hosts** | Avalonia (Windows/Linux/macOS), Blazor WebAssembly, headless |
| **Tooling** | `blitz` CLI, `dotnet new` templates, NuGet packages |

## Quick start

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-desktop -n MyGame          # or blitz-web, blitz-ecs, blitz-server
cd MyGame && dotnet run
```

```csharp
using Blitz.Net;
using Blitz.Net.Avalonia;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

BlitzDesktop.Run(() => new Hello());

sealed class Hello : Game
{
    protected override void Draw(in GameTime time)
    {
        base.Draw(time);
        Batch.Begin(Framebuffer);
        Batch.FillCircle(Input.MousePosition, 12, Color.Blitz);
        Batch.DrawString("Hello, Blitz.Net!", new(12, 12), Color.White);
        Batch.End();
    }
}
```

## Game & Animation Gallery

Live demos with the exact source code that is running, side by side. The gallery comes in two versions:

```bash
dotnet run --project samples/Blitz.Net.Gallery.Avalonia     # desktop (Windows, Linux, macOS)
dotnet run --project samples/Blitz.Net.Gallery.Blazor       # web (WebAssembly)
```

| Desktop (Avalonia) | Web (Blazor WebAssembly) |
|---|---|
| ![Desktop gallery](docs/images/gallery-particles.png) | ![Web gallery](docs/images/gallery-web.png) |

<table>
<tr>
<td><img src="docs/images/demo-sprites.png" alt="Sprite stress test"/><br/><sub>Sprite stress test</sub></td>
<td><img src="docs/images/demo-lighting.png" alt="Lighting"/><br/><sub>2D lighting &amp; shadows</sub></td>
<td><img src="docs/images/demo-particles.png" alt="Particles"/><br/><sub>Particles</sub></td>
</tr>
<tr>
<td><img src="docs/images/demo-world.png" alt="Infinite world"/><br/><sub>Infinite tilemap world</sub></td>
<td><img src="docs/images/demo-animation.png" alt="Animation"/><br/><sub>Animation showcase</sub></td>
<td><img src="docs/images/demo-ecs.png" alt="ECS"/><br/><sub>ECS boid swarm</sub></td>
</tr>
<tr>
<td><img src="docs/images/demo-platformer.png" alt="Platformer"/><br/><sub>Platformer (physics)</sub></td>
<td><img src="docs/images/demo-physics.png" alt="Physics"/><br/><sub>Physics playground (managed / Rust)</sub></td>
<td><img src="docs/images/demo-audio.png" alt="Audio"/><br/><sub>Audio lab</sub></td>
</tr>
<tr>
<td><img src="docs/images/demo-netcode.png" alt="Rollback netcode"/><br/><sub>Rollback netcode</sub></td>
<td><img src="docs/images/demo-ai-agents.png" alt="AI agents"/><br/><sub>AI agents</sub></td>
<td><img src="docs/images/demo-procgen.png" alt="Procedural"/><br/><sub>Procedural generation</sub></td>
</tr>
<tr>
<td><img src="docs/images/demo-npc-dialogue.png" alt="NPC"/><br/><sub>AI NPC dialogue (LLM)</sub></td>
<td><img src="docs/images/template-desktop.png" alt="Template"/><br/><sub>blitz-desktop template</sub></td>
<td><img src="docs/images/template-ecs.png" alt="ECS template"/><br/><sub>blitz-ecs template</sub></td>
</tr>
</table>

## Documentation

| Guide | English | Bahasa Indonesia |
|---|---|---|
| Getting started | [en](docs/en/getting-started.md) | [id](docs/id/getting-started.md) |
| Architecture | [en](docs/en/architecture.md) | [id](docs/id/architecture.md) |
| Rendering, lighting, post effects | [en](docs/en/rendering.md) | [id](docs/id/rendering.md) |
| Scene tree and ECS | [en](docs/en/scene-and-ecs.md) | [id](docs/id/scene-and-ecs.md) |
| Tilemaps | [en](docs/en/tilemaps.md) | [id](docs/id/tilemaps.md) |
| Animation | [en](docs/en/animation.md) | [id](docs/id/animation.md) |
| Particles | [en](docs/en/particles.md) | [id](docs/id/particles.md) |
| Physics | [en](docs/en/physics.md) | [id](docs/id/physics.md) |
| Native (Rust) modules | [en](docs/en/native-rust.md) | [id](docs/id/native-rust.md) |
| Audio | [en](docs/en/audio.md) | [id](docs/id/audio.md) |
| Networking | [en](docs/en/networking.md) | [id](docs/id/networking.md) |
| AI | [en](docs/en/ai.md) | [id](docs/id/ai.md) |
| Procedural generation | [en](docs/en/procedural.md) | [id](docs/id/procedural.md) |
| Hosts (desktop, web, headless) | [en](docs/en/hosting.md) | [id](docs/id/hosting.md) |
| CLI, templates, packages | [en](docs/en/tooling.md) | [id](docs/id/tooling.md) |
| The gallery | [en](docs/en/gallery.md) | [id](docs/id/gallery.md) |

See also the [roadmap](PLAN.md) and the [progress log](Progress.md).

## Packages

| Package | |
|---|---|
| `Blitz.Net` | core engine |
| `Blitz.Net.Avalonia` / `Blitz.Net.Blazor` | desktop / web hosts |
| `Blitz.Net.Physics` / `Blitz.Net.Native` | physics / Rust native module |
| `Blitz.Net.Audio` / `Blitz.Net.Audio.OpenAL` | audio |
| `Blitz.Net.Networking` | networking |
| `Blitz.Net.AI` | AI, navigation, procedural generation, LLM |
| `Blitz.Net.Templates` / `Blitz.Net.Cli` | `dotnet new` templates / `blitz` tool |

## Building from source

Requires the .NET 10 SDK. Rust is optional: it is used to build the native module, and without it the managed fallbacks are used.

```bash
dotnet build Blitz.Net.slnx
dotnet test Blitz.Net.slnx
```

## Credits

**Made by Gravicode Studios, led by Kang Fadhil.**
*Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*

Fonts in the galleries: Chakra Petch, Inter and JetBrains Mono, all under the SIL Open Font License. The bitmap font is derived from DejaVu Sans Mono. Physics backend: [Rapier](https://rapier.rs). Licensed under MIT.

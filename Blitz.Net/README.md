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
| **Editor** | Dockable Avalonia editor: scene tree, inspector, gizmos, undo/redo, prefabs, play mode, profiler, frame debugger, tilemap / animation / state machine / bone tools |
| **GPU** | Optional **wgpu** backend (Rust): instancing, HDR, GPU lighting, WGSL materials, **shader graph**, **radiance-cascades GI** |
| **Content** | Importers for Tiled, Aseprite, Spine, DragonBones; OGG/MP3 streaming; asset pipeline with BC compression |
| **Scripting & mods** | Blueprint-style **visual scripting** (interpreted or compiled to C#), sandboxed **mods**, Steam Workshop, mod.io |
| **AI content & RL** | AI sprite/tileset generation with a pixel-art pipeline; **reinforcement learning** agents via RLNet |
| **Online** | Encrypted sessions, NAT punch-through, lobbies and matchmaking, master server, Steamworks |
| **Hosts** | Avalonia (Windows/Linux/macOS), Android, iOS, Blazor WebAssembly, headless |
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
<tr>
<td><img src="docs/images/demo-gpu.png" alt="GPU"/><br/><sub>GPU backend (wgpu)</sub></td>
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

A full editor built on the same engine: dock panels anywhere, edit scenes with gizmos and undo, paint tilemaps with terrain brushes, key animations on a timeline, wire state machines and visual scripts, design shaders as graphs, and profile every frame.

```bash
dotnet run --project tools/Blitz.Net.Editor
```

| | |
|---|---|
| ![Editor](docs/images/editor-main.png) | ![Tilemap](docs/images/editor-tilemap.png) |
| ![Visual scripting](docs/images/editor-visualscript.png) | ![Shader graph](docs/images/editor-shadergraph.png) |

## Documentation

| Guide | English | Bahasa Indonesia |
|---|---|---|
| Getting started | [en](docs/en/getting-started.md) | [id](docs/id/getting-started.md) |
| Architecture | [en](docs/en/architecture.md) | [id](docs/id/architecture.md) |
| Rendering, lighting, post effects | [en](docs/en/rendering.md) | [id](docs/id/rendering.md) |
| GPU backend (wgpu) | [en](docs/en/gpu.md) | [id](docs/id/gpu.md) |
| Shader graph | [en](docs/en/shader-graph.md) | [id](docs/id/shader-graph.md) |
| Global illumination | [en](docs/en/global-illumination.md) | [id](docs/id/global-illumination.md) |
| Scene tree and ECS | [en](docs/en/scene-and-ecs.md) | [id](docs/id/scene-and-ecs.md) |
| Tilemaps | [en](docs/en/tilemaps.md) | [id](docs/id/tilemaps.md) |
| Animation | [en](docs/en/animation.md) | [id](docs/id/animation.md) |
| Particles | [en](docs/en/particles.md) | [id](docs/id/particles.md) |
| Physics | [en](docs/en/physics.md) | [id](docs/id/physics.md) |
| Native (Rust) modules | [en](docs/en/native-rust.md) | [id](docs/id/native-rust.md) |
| Audio | [en](docs/en/audio.md) | [id](docs/id/audio.md) |
| Audio codecs (OGG, MP3) | [en](docs/en/audio-codecs.md) | [id](docs/id/audio-codecs.md) |
| Importers (Tiled, Aseprite, Spine, DragonBones) | [en](docs/en/importers.md) | [id](docs/id/importers.md) |
| Content pipeline | [en](docs/en/content-pipeline.md) | [id](docs/id/content-pipeline.md) |
| Networking | [en](docs/en/networking.md) | [id](docs/id/networking.md) |
| Online: NAT, lobbies, matchmaking | [en](docs/en/online.md) | [id](docs/id/online.md) |
| Steam | [en](docs/en/steam.md) | [id](docs/id/steam.md) |
| mod.io | [en](docs/en/modio.md) | [id](docs/id/modio.md) |
| AI | [en](docs/en/ai.md) | [id](docs/id/ai.md) |
| Procedural generation | [en](docs/en/procedural.md) | [id](docs/id/procedural.md) |
| AI asset generation | [en](docs/en/ai-content.md) | [id](docs/id/ai-content.md) |
| Reinforcement learning | [en](docs/en/reinforcement-learning.md) | [id](docs/id/reinforcement-learning.md) |
| Visual scripting | [en](docs/en/visual-scripting.md) | [id](docs/id/visual-scripting.md) |
| Modding | [en](docs/en/modding.md) | [id](docs/id/modding.md) |
| Editor | [en](docs/en/editor.md) | [id](docs/id/editor.md) |
| Editor tools (tilemap, timeline, state machine, bones) | [en](docs/en/editor-tools.md) | [id](docs/id/editor-tools.md) |
| Hosts (desktop, web, headless) | [en](docs/en/hosting.md) | [id](docs/id/hosting.md) |
| Mobile (Android, iOS) | [en](docs/en/mobile.md) | [id](docs/id/mobile.md) |
| CLI, templates, packages | [en](docs/en/tooling.md) | [id](docs/id/tooling.md) |
| The gallery | [en](docs/en/gallery.md) | [id](docs/id/gallery.md) |

See also the [roadmap](PLAN.md), the [progress log](Progress.md) and the [marketing and press kit](docs/marketing/README.md).

## Packages

| Package | |
|---|---|
| `Blitz.Net` | core engine |
| `Blitz.Net.Avalonia` / `Blitz.Net.Blazor` | desktop / web hosts |
| `Blitz.Net.Mobile` / `Blitz.Net.Android` / `Blitz.Net.iOS` | touch controls and mobile hosts |
| `Blitz.Net.Gpu` / `Blitz.Net.ShaderGraph` | wgpu backend, materials, GI / shader graph |
| `Blitz.Net.Physics` / `Blitz.Net.Native` | physics / Rust native module |
| `Blitz.Net.Audio` / `.Audio.OpenAL` / `.Audio.Codecs` | audio, OpenAL output, OGG/MP3 |
| `Blitz.Net.Importers` / `Blitz.Net.Content` | Tiled, Aseprite, Spine, DragonBones / asset pipeline |
| `Blitz.Net.Networking` / `.Online` / `.Steam` / `.ModIo` | networking, lobbies and NAT, Steamworks, mod.io |
| `Blitz.Net.AI` / `.AI.Content` / `.RL` | AI and LLM, AI asset generation, reinforcement learning |
| `Blitz.Net.VisualScripting` / `Blitz.Net.Modding` | visual scripting (+ source generator) / modding |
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

# Blitz.Net 1.0: fact sheet

![Blitz.Net](../images/og-card-en.jpg)

**Modern 2D Game Engine for .NET, Supercharged by Rust.**
An open-source (MIT) 2D game engine for .NET 10, with a full editor, an optional GPU backend and optional Rust native modules.

## At a glance

| | |
|---|---|
| Language / runtime | C# on .NET 10, Native AOT compatible core |
| Native acceleration | Optional Rust modules: Rapier physics, A*, particles, a wgpu GPU renderer, asset processing; each has a managed fallback |
| Platforms | Windows, Linux, macOS, web (WebAssembly), Android; iOS host built on macOS |
| License | MIT, free for commercial use |
| Distribution | NuGet (`Blitz.Net` and the `Blitz.Net.*` packages), `dotnet new` templates, the `blitz` CLI |
| Quality | 880 automated tests; zero-allocation checks on hot paths (rendering dispatch, audio mixer, pathfinding, behavior trees, network packets) |
| Docs | 32 guides in English and Bahasa Indonesia |

## Features

**Engine**
- **Rendering:** deterministic multithreaded rasterizer, or the wgpu GPU backend (HDR, instancing).
- **2D lighting:** soft shadows, radiance-cascades global illumination, bloom, colour grading, and a shader graph that compiles to WGSL.
- **World model:** a scene tree (prefabs, nested scenes) together with a parallel ECS.
- **Tilemaps:** infinite, chunk-streamed, with autotiling.
- **Animation:** sprite animation, state machines, tweens, keyframes and skeletons.
- **Particles:** SIMD particle simulation.
- **Physics:** a managed solver or Rapier, with a character controller.
- **Audio:** mixer, effects, spatial audio, procedural SFX, OGG and MP3.
- **Networking:** rollback netcode, lag compensation, encryption, NAT punch-through, lobbies and matchmaking.

**Tools**
- **Editor:** docking, inspector, gizmos, undo, prefabs, play mode, profiler, frame debugger, tilemap and animation tools, a visual script panel and a shader graph panel.
- **Visual scripting:** graphs run in an interpreter with a debugger, or compile to C# through a source generator.
- **Modding:** signed packages, data overrides, a script sandbox, Steam Workshop and mod.io.
- **Content:** importers for Tiled, Aseprite, Spine and DragonBones; an asset pipeline with BC compression.
- **AI:** LLM NPC dialogue, level generation, a code assistant, AI sprite and tileset generation, and reinforcement learning (RLNet).

## Performance (measured, Intel UHD 620 integrated GPU, 640×360)

| Workload | CPU renderer | GPU renderer |
|---|---|---|
| 10,000 sprites | 12.5 ms | 2.2 ms |
| 50,000 sprites | 60.7 ms | 9.6 ms |
| 100,000 sprites | 149.0 ms | 20.0 ms |
| Lighting demo scene | 27.9 ms | 3.4 ms |

| Physics workload | Managed solver | Rapier (Rust) |
|---|---|---|
| 323 resting bodies | ~0.7 ms per step | 0.03 ms per step |

## Get started

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-desktop -n MyGame      # or blitz-web, blitz-ecs, blitz-server, blitz-mobile
cd MyGame && dotnet run
```

Repository and docs: https://github.com/DotNetVibeCoderz/Vibe_Graphics/tree/main/Blitz.Net

---

*Made by Gravicode Studios, led by Kang Fadhil.*

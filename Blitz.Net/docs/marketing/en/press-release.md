# Press release

**FOR IMMEDIATE RELEASE**

## Gravicode Studios releases Blitz.Net 1.0, an open-source 2D game engine for .NET with an optional Rust core

*Version 1.0 ships a full editor, an optional GPU backend, visual scripting, modding, AI tools and mobile support, and is available free on NuGet under the MIT license.*

**[City], [Date]:** Gravicode Studios, led by Kang Fadhil, has released **Blitz.Net 1.0**, an open-source 2D game engine for .NET 10. Blitz.Net combines the structure of an editor-driven engine with the freedom of a code-first framework. Developers write their games in modern C#, ship them as Native AOT binaries, and can switch on Rust-powered modules where performance matters.

![Blitz.Net 1.0](../images/launch-banner-en.jpg)

### What's in Blitz.Net 1.0

- **A full editor.** It has dockable panels, a scene tree and inspector, move/rotate/scale gizmos, undo and redo, prefabs, and a play mode that runs the scene without touching the edit state. A CPU profiler and a frame debugger step through every draw call. Tilemap painting with terrain brushes, a keyframe timeline, a state machine graph and bone posing are built in.
- **CPU or GPU, same game code.** Every frame can be drawn by a deterministic, multithreaded software rasterizer or by an optional **wgpu** backend written in Rust. On a laptop's integrated Intel UHD 620, drawing 50,000 sprites drops from 60.7 ms on the CPU to 9.6 ms on the GPU.
- **Modern 2D lighting.** Point, spot and directional lights with soft shadows, HDR, bloom, **radiance-cascades global illumination**, and a **shader graph** that compiles node graphs to WGSL.
- **Visual scripting.** Blueprint-style graphs with breakpoints and step debugging, which ship either interpreted or compiled to C# by a source generator for Native AOT.
- **Modding.** Signed mod packages, data overrides with JSON merge patches, and sandboxed script mods with execution budgets. A mod manager connects to Steam Workshop and mod.io.
- **Content.** Importers for Tiled, Aseprite, Spine and DragonBones; OGG and MP3 streaming; an asset pipeline with BC texture compression.
- **AI tools.**
  - LLM-driven NPC dialogue, a level generator and a code assistant, working with Anthropic, Azure OpenAI, OpenAI and DeepSeek models.
  - An AI sprite and tileset pipeline with an offline fallback.
  - Reinforcement-learning agents built on RLNet.
- **Everywhere .NET runs.** Desktop hosts for Windows, Linux and macOS, a browser host on WebAssembly, an Android host with touch controls, and iOS host support built on macOS. Headless mode covers tests and servers.
- **Online play.** Rollback netcode, encrypted sessions, NAT punch-through with relay fallback, lobbies and matchmaking, and a Native AOT master server.

Blitz.Net 1.0 ships with a **Game & Animation Gallery** of 23 live demos, each shown next to its own source code. It also includes five `dotnet new` templates (desktop, web, ECS, dedicated server, mobile), the `blitz` command-line tool, and documentation in English and Bahasa Indonesia. Before release, the engine passes 880 automated tests.

### Quote

> **[DRAFT, pending approval by Kang Fadhil; do not publish as-is]**
> "We wanted a 2D engine that feels at home in .NET: real C#, real tooling, Native AOT, with Rust where it earns its place. Blitz.Net 1.0 brings the editor, the GPU path and the content tools together, and it is open source for everyone."
> — Kang Fadhil, Gravicode Studios

### Availability

Blitz.Net 1.0 is available now under the MIT license.

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-desktop -n MyGame
cd MyGame && dotnet run
```

- Source and docs: https://github.com/DotNetVibeCoderz/Vibe_Graphics/tree/main/Blitz.Net
- NuGet: https://www.nuget.org/packages/Blitz.Net

### About Gravicode Studios

Gravicode Studios, led by Kang Fadhil, builds open-source libraries and tools for .NET developers, across graphics, games, AI and machine learning.

### Media contact

[Name] · [Email] · [Phone]

Press kit (logo, key art, screenshots): https://github.com/DotNetVibeCoderz/Vibe_Graphics/tree/main/Blitz.Net/docs/marketing

---

*Made by Gravicode Studios, led by Kang Fadhil.*

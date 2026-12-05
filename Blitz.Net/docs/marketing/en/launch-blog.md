# Blitz.Net 1.0 is here

![Blitz.Net 1.0](../images/blog-header-en.jpg)

*Modern 2D Game Engine for .NET, Supercharged by Rust.*

Today we're releasing **Blitz.Net 1.0**, an open-source 2D game engine for .NET 10. It's free, MIT-licensed, and on NuGet now.

## Why another 2D engine?

.NET developers who make 2D games usually choose between two worlds:
- **An editor-driven engine,** with scenes, prefabs and tools, where C# is a guest.
- **A code-first framework,** which gives you total control but leaves you to build an editor, a scene format, lighting, physics and tooling yourself.

Blitz.Net is our attempt to have both. Games are plain C# classes, and you own the loop. Around that we built the structure you'd expect from a full engine: a scene tree with prefabs, a parallel ECS for crowds, tilemaps, animation, physics, audio and networking, and now a full editor.

Two design rules shaped everything:

1. **Native AOT first.** No unbounded reflection, so scenes serialize through registered factories. Games publish as small native executables.
2. **Rust where it earns its place.** Physics (Rapier), pathfinding, particles, GPU rendering and asset processing have Rust implementations, and **every one has a managed fallback**. The same game runs on desktop, in the browser and on a phone, and picks up the native speed where it's available.

## What 1.0 brings

### An editor

![Editor](../images/feature-01-editor-en.jpg)

The editor is built on Avalonia and on the engine itself. Its tools:
- dockable panels, a scene tree and an inspector;
- gizmos with snapping, undo and redo, and prefabs;
- a play mode that runs a clone of your scene, so pressing Stop always restores your edits exactly;
- a profiler that shows per-node and per-system timings, and a frame debugger that steps through each draw command;
- content tools: terrain brushes for tilemaps, a keyframe timeline, a state machine graph and bone posing with IK.

Everything is a plugin on a public SDK, so you can add your own panels and tools.

### CPU or GPU, same game code

![GPU and GI](../images/feature-02-gpu-en.jpg)

By default Blitz.Net draws with a deterministic, multithreaded software rasterizer. The output is pixel-identical everywhere, which is great for tests. Set one property and the same frames go through a **wgpu** backend instead. On an integrated Intel UHD 620, 50,000 sprites took 60.7 ms on the CPU and 9.6 ms on the GPU.

The GPU path adds:
- HDR rendering;
- GPU lighting and post effects;
- custom **WGSL materials**;
- a **shader graph** that turns node graphs into WGSL;
- **radiance-cascades global illumination**, which gives colored light bounce and soft shadows.

### Visual scripting that compiles

![Visual scripting](../images/feature-03-vscript-en.jpg)

Designers wire graphs, and programmers still get C#. Graphs run in an interpreter with breakpoints, stepping and pin inspection. A source generator turns the same graphs into C# classes for Native AOT builds. Our tests check that both paths produce identical traces.

### Mods, safely

Games can accept three kinds of mod:
- **Data mods** override files or patch JSON.
- **Script mods** run as visual-script graphs inside a sandbox, with per-mod permissions and instruction budgets.
- **Assembly plugins** load and unload for trusted extensions.

Mod packages can be signed. A mod manager discovers mods from local folders, Steam Workshop and mod.io.

### From desktop to phone

![Mobile](../images/feature-05-mobile-en.jpg)

The Android host runs the same games with multi-touch, virtual joysticks, buttons and gestures. The `blitz-mobile` template sets up Android, iOS and desktop heads around one shared game project.

### And more

- Importers for **Tiled, Aseprite, Spine and DragonBones**.
- **OGG and MP3** streaming.
- An **asset pipeline** with BC texture compression.
- **Rollback netcode**, plus encrypted sessions, NAT punch-through, lobbies and matchmaking.
- **AI**: LLM-driven NPC dialogue and level generation, an AI sprite and tileset pipeline, and reinforcement-learning agents built on RLNet.

## Try it in five minutes

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-desktop -n MyGame
cd MyGame && dotnet run
```

Want to see everything first? Clone the repository and run the Game & Animation Gallery. Its 23 live demos each sit next to the exact code that runs them.

```bash
dotnet run --project samples/Blitz.Net.Gallery.Avalonia
```

## Honest status

We'd rather tell you where the edges are:
- **iOS:** the host builds on macOS CI, but it hasn't been profiled on physical devices yet.
- **Steam and mod.io:** both integrations follow the official APIs and are covered by tests against fakes.
- **GPU backend:** it has been run on Windows (DX12); Linux and macOS builds come from CI.
- **Consoles:** console SDKs require licensed partner access, so console ports are not part of 1.0.

## Thank you

Blitz.Net is open source under the MIT license. Issues, ideas and pull requests are welcome at
https://github.com/DotNetVibeCoderz/Vibe_Graphics/tree/main/Blitz.Net.

*Made by Gravicode Studios, led by Kang Fadhil.*

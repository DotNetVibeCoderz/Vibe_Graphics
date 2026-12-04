# Blitz.Net roadmap

*Modern 2D Game Engine for .NET, Supercharged by Rust.*
Status keys: ✅ done · 🚧 in progress · 📋 planned. Progress details are in [Progress.md](Progress.md).

## Milestone 1: Foundation (v0.1) ✅

| Area | Scope | Status |
|---|---|---|
| Core loop | fixed-step + variable update, headless runner, frame stats | ✅ |
| Rendering | software rasterizer, parallel `SpriteBatch`, blend modes, shapes, text, nine-slice, atlases + packer, PNG codec | ✅ |
| Lighting | point / spot / directional lights, 1D shadow maps, soft shadows, HDR light map | ✅ |
| Post effects | bloom, vignette, color grade, scanlines | ✅ |
| Scene | node tree, lifecycle, groups, z-order, culling, canvas layers, JSON scenes, prefabs, nested scenes | ✅ |
| ECS | sparse-set world, ref queries, parallel queries, command buffer, scheduler with read/write stages | ✅ |
| Jobs | struct jobs on the thread pool, browser fallback | ✅ |
| Tilemaps | chunked infinite maps, streaming, baking, animated tiles, Edges16 / Blob47 / Wang autotiling, collision & nav extraction | ✅ |
| Animation | sprite animation, state machine + 1D blend tree, tweens, keyframe clips, cut-out skeletons | ✅ |
| Particles | SoA buffers, SIMD kernel, presets, pluggable kernels | ✅ |
| Input & assets | keyboard / mouse / touch / gamepad / text, action maps; file / embedded / memory / HTTP sources | ✅ |
| Hosts | Avalonia desktop, Blazor WebAssembly, headless | ✅ |
| Physics | managed solver + Rapier (Rust) backend, character controller, areas, joints, queries | ✅ |
| Native (Rust) | C ABI, `LibraryImport` bindings, physics, A*, particle kernel, managed fallbacks | ✅ |
| Audio | mixer, buses, EQ / reverb / delay / compressor / limiter, spatial audio, SFX synth, sequencer, OpenAL output, Web Audio | ✅ |
| Networking | UDP + loopback transports, reliable channels, client/server, dedicated server host, rollback netcode, lag compensation | ✅ |
| AI | behavior trees, FSM, utility AI, steering & flocking, A* / flow fields / navmesh, procedural generation, LLM clients, NPC dialogue, level generator, code assistant | ✅ |
| Tooling | `blitz` CLI, `dotnet new` templates, NuGet packages with icon | ✅ |
| Samples | Game & Animation Gallery for Avalonia and Blazor, 13+ live demos | ✅ |
| Docs | bilingual (EN / ID) guides for every module, screenshots | ✅ |

## Milestone 2: Editor (v0.2) 📋

- 📋 Avalonia editor shell with docking (scene tree, inspector, asset browser, console), reusing `BlitzView` as the viewport.
- 📋 Scene editor: gizmos, snapping, prefab editing, undo/redo.
- 📋 Tilemap editor: brushes, rule-tile painting, layers.
- 📋 Animation editor: timeline for `AnimationClip`, state machine graph, bone posing.
- 📋 CPU profiler (per system and node timings, which the engine already collects) and a frame debugger.
- 📋 Hot reload of C# gameplay code through `dotnet watch` and Roslyn scripting for in-editor snippets.

## Milestone 3: GPU and content pipeline (v0.3) 📋

- 📋 wgpu rendering backend in the Rust layer behind `SpriteBatch` (Vulkan, Metal, DX12, WebGPU), with GPU instancing and HDR.
- 📋 Shader graph and custom material system, so post effects move to the GPU.
- 📋 2D global illumination (radiance cascades) on the GPU path.
- 📋 Importers: Tiled (`.tmx`/`.tmj`), Aseprite, Spine and DragonBones runtimes on top of `Skeleton2D`, OGG/MP3 streaming audio.
- 📋 Asset pipeline in Rust: texture compression, atlas baking in builds, audio transcoding.

## Milestone 4: Visual scripting and modding (v0.4) 📋

- 📋 Blueprint-style visual scripting compiled to C# (AOT-safe), with live debugging.
- 📋 Plugin SDK, a mod loading sandbox, Steam Workshop and mod.io integration.
- 📋 AI asset generation pipeline (sprites, tiles) wired to the editor; reinforcement-learning agents (RLNet) for testing and NPCs.

## Milestone 5: Platforms (v1.0) 📋

- 📋 Android and iOS hosts (touch-first input, mobile audio).
- 📋 Steam integration (achievements, networking relay).
- 📋 Console ports through partners.
- 📋 Networking: NAT punch-through, matchmaking, encryption.

---

Made by Gravicode Studios, led by Kang Fadhil · *Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil*

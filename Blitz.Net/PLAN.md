# Blitz.Net roadmap

*Modern 2D Game Engine for .NET, Supercharged by Rust.*
Status keys: ✅ done · 🔶 done with caveats (see the note) · ⛔ blocked outside the project's control · 📋 planned. Progress details are in [Progress.md](Progress.md).

## Milestone 1: Foundation (v0.1) ✅

| Area | Scope | Status |
|---|---|---|
| Core loop | fixed-step + variable update, headless runner, frame stats | ✅ |
| Rendering | software rasterizer, parallel `SpriteBatch`, blend modes, shapes, text, nine-slice, atlases + packer, PNG codec | ✅ |
| Lighting | point / spot / directional lights, 1D shadow maps, soft shadows, HDR light map | ✅ |
| Post effects | bloom, vignette, color grade, scanlines | ✅ |
| Scene | node tree, lifecycle, groups, z-order, culling, canvas layers, JSON scenes, prefabs, nested scenes | ✅ |
| ECS | sparse-set world, ref queries, parallel queries, command buffer, scheduler with read/write stages | ✅ |
| Tilemaps, animation, particles | chunked infinite maps, autotiling; sprite animation, state machines, tweens, keyframes, skeletons; SIMD particles | ✅ |
| Hosts | Avalonia desktop, Blazor WebAssembly, headless | ✅ |
| Physics, native | managed solver + Rapier (Rust), C ABI with managed fallbacks | ✅ |
| Audio, networking, AI | mixer and effects; client/server, rollback, lag compensation; behavior, navigation, procedural, LLM features | ✅ |
| Tooling, samples, docs | `blitz` CLI, templates, NuGet; Game & Animation Gallery (Avalonia + Blazor); bilingual docs | ✅ |

## Milestone 2: Editor (v0.2) ✅

| Area | Scope | Status |
|---|---|---|
| Shell | Avalonia editor with docking (persisted layout), scene tree, inspector (reflection-free, via `Save`/`Load`), asset browser, console | ✅ |
| Scene editing | gizmos (move / rotate / scale), snapping, box and multi-select, drag-and-drop sprites and prefabs, undo/redo | ✅ |
| Prefabs | save branch as prefab, open, apply, revert | ✅ |
| Play mode | play a clone of the scene in the Game view, pause, frame step, exceptions contained | ✅ |
| Tilemap editor | palette, brushes (pencil, rect, fill, line, eraser, picker), terrain brush for Edges16 / Blob47 / Wang, layers, tile flags | ✅ |
| Animation editor | keyframe timeline with easing and live scrubbing, sprite frame editor, state machine graph with live state, bone posing with 2-bone IK | ✅ |
| Profiling | hierarchical CPU profiler (core `Diagnostics.Profiler`), per-node and per-system timings, frame debugger stepping through draw commands | ✅ |
| Scripting and reload | Roslyn C# script console, `dotnet watch` hot reload integration, scene reload on file change | 🔶 `dotnet watch` integration was not exercised against a live game project |
| Extensibility | `Blitz.Net.Editor.Sdk`: panels, viewport tools, inspector extensions, plugins | ✅ |

## Milestone 3: GPU and content pipeline (v0.3) ✅

| Area | Scope | Status |
|---|---|---|
| GPU backend | wgpu (Rust) behind `SpriteBatch.Backend`: instancing, HDR, all blend modes, async readback, native window presenter | 🔶 run on Windows/DX12 only; Linux/macOS built by CI |
| GPU lighting and post | light map, shadows, bloom, vignette, grade, scanlines on the GPU | ✅ |
| Materials and shader graph | WGSL materials validated with naga; node-based shader graph (60 nodes) compiling to WGSL, CPU preview, editor panel | ✅ |
| Global illumination | radiance cascades on the GPU with emissive maps and bounce | ✅ |
| Importers | Tiled (TMX/TMJ), Aseprite, Spine JSON, DragonBones | 🔶 validated against self-authored files, not exports from the real editors |
| Audio codecs | OGG Vorbis, MP3, streaming playback | ✅ |
| Asset pipeline | Rust `blitz_assets`: BC1/3/7 compression, fast PNG processing, audio transcoding; incremental `content.json` builds via MSBuild and `blitz assets` | ✅ |

## Milestone 4: Visual scripting, modding, AI content (v0.4) ✅

| Area | Scope | Status |
|---|---|---|
| Visual scripting | typed graphs, node library, interpreter with breakpoints and step debugging, C# source generator (AOT), editor panel with live debug | ✅ |
| Modding | mod manifests, dependency resolution, signing, VFS overrides + JSON merge patches, sandboxed scripted mods with budgets, assembly plugins with unload, mod manager, `blitz mod` | ✅ |
| Steam Workshop and mod.io | Workshop via `Blitz.Net.Steam`; mod.io REST client; both wired into the mod manager | 🔶 tested against fakes only (no Steam client or mod.io key here) |
| AI asset generation | image generators (OpenAI / Azure / offline procedural), background removal, pixel-art conversion, palettes, seamless tiles, sheet slicing, Blob47 tilesets, editor panel, `blitz ai image` | 🔶 no live image model was available for testing |
| Reinforcement learning | RLNet integration: Blitz environments, vectorised training, policy nodes, playtest bots | ✅ |

## Milestone 5: Platforms and online (v1.0) ✅

| Area | Scope | Status |
|---|---|---|
| Android | Avalonia.Android host, multi-touch, virtual joystick / buttons / d-pad / gestures, AudioTrack output, lifecycle, gallery app, `blitz-mobile` template | ✅ verified on an emulator |
| iOS | Avalonia.iOS host, AVAudioEngine output, gallery app | 🔶 compiles; built and packed on macOS CI only |
| Networking security | ECDH + AES-GCM encrypted sessions, pinned server keys, replay protection | ✅ |
| NAT and matchmaking | rendezvous + hole punching with relay fallback, lobbies, quick-match with ratings, master server (Native AOT + Docker) | 🔶 tested on simulated NATs and localhost |
| Steam integration | achievements, stats, Workshop, Steam Datagram Relay transport | 🔶 bindings follow the SDK headers; not run against a real Steam client |
| Console ports | Switch, PlayStation, Xbox | ⛔ the console SDKs are only available to licensed developers under NDA. Blitz.Net's host contract (`Game.Tick`, `Framebuffer`, `InputState`, `IAudioOutput`) is the porting surface; see [docs/en/hosting.md](docs/en/hosting.md) |

## Next (post-1.0) 📋

- 📋 Real-device iOS and Android performance passes; Android 16 KB page support once SkiaSharp ships it.
- 📋 Zero-copy GPU presentation inside Avalonia (today the GPU path reads back into the framebuffer).
- 📋 WebGPU backend for the browser.
- 📋 Per-instance prefab overrides, multi-object inspector editing.
- 📋 Steam lobbies and leaderboards, mod.io mod creation, UPnP.
- 📋 Console ports when a licensed partner is available.

---

Made by Gravicode Studios, led by Kang Fadhil · *Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil*

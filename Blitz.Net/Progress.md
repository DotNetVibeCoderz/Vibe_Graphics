# Blitz.Net progress log

Development tracking for Blitz.Net. The roadmap is in [PLAN.md](PLAN.md).

## Snapshot: 2026-12-05, v1.0.0

| Measure | Value |
|---|---|
| Projects | 62 in `Blitz.Net.slnx`: 30 libraries, 6 editor/tool apps, 5 sample apps, 21 test projects |
| Rust | 3 crates: `blitz_native` (Rapier physics, A*, particles), `blitz_gpu` (wgpu backend, GI), `blitz_assets` (BC compression, image/audio processing) |
| Tests | **880 passed**, 0 failed, 5 skipped (the live LLM tests skip unless `BLITZ_LLM_*` is set) |
| Build | `dotnet build Blitz.Net.slnx -c Release --no-incremental`: 0 warnings, 0 errors |
| Docs | 32 guides × 2 languages (EN / ID) |
| Gallery demos | 23 |

### Tests per project

| Project | Passed |
|---|---|
| `Blitz.Net.Tests` (core) | 40 |
| `Blitz.Net.Physics.Tests` / `Blitz.Net.Native.Tests` | 39 / 46 |
| `Blitz.Net.Gpu.Tests` | 38 |
| `Blitz.Net.ShaderGraph.Tests` | 144 |
| `Blitz.Net.Content.Tests` | 23 |
| `Blitz.Net.Importers.Tests` / `Blitz.Net.Audio.Codecs.Tests` / `Blitz.Net.Audio.Tests` | 36 / 13 / 21 |
| `Blitz.Net.Networking.Tests` / `Blitz.Net.Online.Tests` / `Blitz.Net.Steam.Tests` / `Blitz.Net.ModIo.Tests` | 31 / 20 / 11 / 12 |
| `Blitz.Net.AI.Tests` / `Blitz.Net.AI.Content.Tests` / `Blitz.Net.RL.Tests` | 95 (+5 live) / 44 / 11 |
| `Blitz.Net.VisualScripting.Tests` | 39 |
| `Blitz.Net.Modding.Tests` | 134 |
| `Blitz.Net.Editor.Tests` / `Blitz.Net.Editor.Tools.Tests` | 18 / 23 |
| `Blitz.Net.Mobile.Tests` | 42 |

### Performance highlights (Windows x64, Intel UHD 620 for GPU numbers)

| Workload | CPU | GPU (deferred readback) |
|---|---|---|
| 10k sprites | 12.5 ms | 2.2 ms |
| 50k sprites | 60.7 ms | 9.6 ms |
| 100k sprites | 149.0 ms | 20.0 ms |
| Lighting demo scene | 27.9 ms | 3.4 ms |
| Radiance-cascades GI | – | 8–10 ms |
| Physics, 323 settled bodies | managed 0.6–0.9 ms | Rapier 0.03 ms |

## Log

### 2026-12-05: v1.0.0, milestones 2–5

- **Editor (M2)**:
  - Dockable Avalonia editor: scene tree, reflection-free inspector, asset browser, gizmos with snapping, undo/redo, prefabs, play mode.
  - CPU profiler with per-node and per-system timings, and a frame debugger built on `SpriteBatch.Observer`.
  - Roslyn script console and `dotnet watch` integration.
  - Plugin SDK. Built on it: tilemap palette and brushes (terrain autotiling), keyframe timeline, sprite frames, state machine graph and bone posing with IK.
  - Tilemaps, lights, animation clips, state machines, animated sprites and skeletons now serialize in core.
- **GPU and content (M3)**:
  - wgpu backend (`Blitz.Net.Gpu`, Rust `blitz_gpu`): instanced sprites, HDR, GPU lighting and post effects, WGSL materials, native window presenter. 4–8× faster than the CPU path on integrated graphics.
  - Shader graph (60 nodes) compiling to WGSL, with a CPU preview and an editor panel.
  - Radiance-cascades GI.
  - Importers for Tiled, Aseprite, Spine and DragonBones. OGG and MP3 decoding with streaming.
  - Asset pipeline (`Blitz.Net.Content`, Rust `blitz_assets`): BC compression and incremental `content.json` builds through MSBuild and `blitz assets`.
- **Scripting, modding, AI content (M4)**:
  - Visual scripting: interpreter with breakpoints and stepping, a C# source generator with identical traces, and an editor panel with live debugging.
  - Modding: manifests and dependency resolution, signing, VFS overrides and JSON merge patches, sandboxed scripted mods with budgets, assembly plugins with unload, and a mod manager connected to Steam Workshop and mod.io.
  - AI asset generation: online image providers plus an offline generator, a pixel-art pipeline, Blob47 tilesets and an editor panel.
  - RLNet integration: environments, vectorised training, policy nodes and playtest bots.
- **Platforms and online (M5)**:
  - Android host verified on an emulator: multi-touch, virtual controls, gestures, AudioTrack output, lifecycle. iOS host builds on macOS CI.
  - `blitz-mobile` template.
  - Encrypted sessions (ECDH + AES-GCM), NAT punch-through with relay fallback, lobbies and quick-match, and a Native AOT master server.
  - Steamworks bindings: achievements, Workshop, Datagram Relay transport.
- **Core additions**:
  - `SpriteBatch.Backend` / `Observer` with public `DrawCommand`.
  - Lighting and post-processing backends.
  - `Diagnostics.Profiler` and `Log`.
  - Multi-touch `InputState`.
  - Dirty-region texture tracking.
  - `AssetManager.InsertSource` / `RemoveSource`.
- **CI**: Rust builds for 3 crates × 4 RIDs, Android build and pack with an informational emulator smoke test, iOS build and pack on macOS, and publishing of all packages.

### 2026-12-04: v0.1.0, foundation

The core engine, hosts, physics + Rust, audio, networking, AI, CLI, templates, galleries, docs and CI. Published to NuGet as 0.1.0.

## Verified vs unverified

| Feature | Status |
|---|---|
| Android | runs on an emulator (API 35); audio not heard (emulator ran with `-noaudio`) |
| iOS | compiles; built only on macOS CI |
| GPU backend | run on Windows / DX12; Linux / macOS built by CI |
| Steam, mod.io | tested against fakes and recorded-style fixtures; no live Steam client or mod.io key |
| NAT punch-through | simulated NATs and localhost only |
| AI image generation | no image model deployment was available; offline generator and HTTP clients tested with fakes |
| Importers | validated with self-authored files, not exports from Tiled / Aseprite / Spine / DragonBones |
| Console ports | not possible without licensed SDKs (NDA) |

---

Made by Gravicode Studios, led by Kang Fadhil · *Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil*

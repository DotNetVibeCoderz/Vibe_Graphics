# Blitz.Net progress log

Development tracking for Blitz.Net. The roadmap is in [PLAN.md](PLAN.md).

## Snapshot: 2026-12-04, v0.1.0

| Measure | Value |
|---|---|
| C# source | ~32,400 lines across 9 libraries, 1 CLI, 4 templates, 3 sample apps and 6 test projects |
| Rust source | ~1,400 lines (`native/blitz_native`: Rapier physics, A*, particle kernel) |
| Tests | **253 passed**, 0 failed, 5 skipped (the live LLM tests skip unless `BLITZ_LLM_*` is set) |
| Build | `dotnet build Blitz.Net.slnx -c Release`: 0 warnings, 0 errors |
| Docs | 16 guides × 2 languages (EN / ID), README in both languages, 30 screenshots |
| Gallery demos | 13, all running in both the desktop and the web gallery |

### Tests per project

| Project | Passed | Highlights |
|---|---|---|
| `Blitz.Net.Tests` | 32 | PNG round trip, blending math, parallel = single-threaded raster, zero-alloc parallel batch, ECS queries and scheduler stages, scene lifecycle and JSON round trip, tilemap streaming and autotiling, fixed-step cap |
| `Blitz.Net.Physics.Tests` | 39 | free fall vs the analytic result, stacking without drift, character controller (seams, walls, tunnelling at 20,000 u/s), sensors, joints, determinism, zero allocations |
| `Blitz.Net.Native.Tests` | 46 | the same world tests on Rapier, native A* = reference Dijkstra on ~400 queries, native particle kernel = managed kernel, ABI layout checks |
| `Blitz.Net.Audio.Tests` | 21 | mixer math, filters' frequency response, limiter, spatial attenuation, **0-byte `Render`**, thread safety, FFT |
| `Blitz.Net.Networking.Tests` | 20 | rollback convergence over 900 frames at 60 ms ± 30 ms with 15% loss, desync detection, reliable delivery at 25% loss, lag compensation |
| `Blitz.Net.AI.Tests` | 95 (+5 live) | A* = brute-force Dijkstra on 600 grids, 0-alloc A* and behavior tree ticks, generators always connected, LLM clients against fake HTTP; live runs verified against Azure OpenAI (gpt-5-mini) and Anthropic (claude-sonnet-5-5) |

### Performance (Release, 640×360, Windows x64)

| Workload | Result |
|---|---|
| Sprite stress (6,000 sprites) | ~7.7 ms / frame |
| Lighting demo (8 lights, soft shadows, bloom) | ~18 ms / frame |
| Particles demo | ~3.5 ms / frame |
| Infinite tilemap | ~1.8 ms / frame |
| Audio Lab / Rollback demos | 1.8 ms / 1.0 ms per frame |
| Physics, 323 settled bodies | managed 0.6–0.9 ms, Rapier 0.03 ms per step |
| Physics, 2,000 bodies in a pit | managed 6.9 ms, Rapier 3.5 ms per step |
| Particles, 1M with attractor | managed SIMD 7.0 ms, Rust (multithreaded) 4.2 ms |
| Flocking, 10k boids (AI module) | 4.2 ms / step |

## Log

### 2026-12-04: v0.1.0 feature-complete foundation

- **Core (`Blitz.Net`):**
  - Rendering and lighting: game loop, software rasterizer with parallel bands, sprite batch, lighting with shadow maps, post effects.
  - World model: scene tree, ECS with a parallel scheduler, chunked tilemaps with autotiling.
  - Animation and particles: sprite and keyframe animation with state machines, tweens and skeletons; SIMD particles.
  - Input and assets.
  - Added a persistent `WorkerPool` and `ParallelWork`, which make the per-frame raster dispatch allocation-free (it used to allocate ~2.2 KB per `End()`).
- **Hosts:**
  - Desktop host on Avalonia (`BlitzView`, `BlitzDesktop`).
  - Browser host on Blazor WebAssembly (`<BlitzCanvas>`) with `MemoryView` blits and Web Audio.
  - Fixed two browser bugs: an anonymous type sent through JS interop failed under trimming, and `MemoryView.copyTo` needs a `Uint8Array`, not a `Uint8ClampedArray`.
- **Modules:**
  - Physics: managed solver and Rapier backends.
  - Rust native module with a C ABI and managed fallbacks.
  - Audio: mixer, effects, SFX synth, OpenAL output.
  - Networking: client/server, rollback, lag compensation.
  - AI: behavior trees, navigation, procedural generation, LLM dialogue, level generator and code assistant.
- **Tooling:**
  - The `blitz` CLI: new, run, build `--aot`/`--web`, atlas pack/grid, doctor, ai.
  - Four `dotnet new` templates, each verified by building against locally packed packages.
  - NuGet metadata with an icon generated through the rodin MCP server.
- **Samples:** a Game & Animation Gallery for Avalonia and for Blazor with 13 demos, embedded source view, EN/ID UI and frame-time strip.
- **Docs:** bilingual guides, READMEs, PLAN, LICENSE, screenshots.
- **CI:** GitHub Actions workflow `blitznet.yml`.
  - Builds the native module for win-x64, linux-x64, osx-arm64 and osx-x64.
  - Tests on Windows (Linux run is informational).
  - Packs every package and pushes to NuGet with the `NUGET_API_KEY` secret.

## Known limitations (tracked in PLAN.md)

- **Rendering:** CPU rasterizer only, so there are no programmable shaders. The wgpu backend is milestone 3.
- **Editor:** no editor yet (milestone 2). The galleries and `BlitzView` are the building blocks.
- **Assets:**
  - WAV is the only audio format.
  - No Tiled, Aseprite or Spine importers yet.
  - Bitmap fonts only.
- **Web audio:** the browser host uses `ScriptProcessorNode`, which works but is deprecated. Moving to an `AudioWorklet` is planned.
- **Native binaries:** only win-x64 has been built locally. CI builds the other desktop RIDs; mobile and WebAssembly use the managed fallbacks.
- **Networking:** no encryption, NAT punch-through or matchmaking.

---

Made by Gravicode Studios, led by Kang Fadhil · *Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil*

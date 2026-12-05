# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Blitz.Net is a .NET 10 2D game engine with optional Rust native modules ("Modern 2D Game Engine for .NET, Supercharged by Rust").
- **Scope:** `Blitz.Net.txt` (the brief, in Indonesian) and `solution-design.md` (the spec, in Indonesian).
- **Roadmap and tracking:** `PLAN.md` is the roadmap and `Progress.md` tracks progress. Keep both up to date when finishing work.
- **Repository:** this folder is the `Blitz.Net/` subfolder of the `Vibe_Graphics` monorepo (github.com/DotNetVibeCoderz/Vibe_Graphics). Never stage or commit other projects' changes (e.g. `ThreeNet/`).
- **Releases:** `.github/workflows/blitznet.yml` (at the monorepo root) builds the Rust libraries for win/linux/osx, Android and iOS, tests, packs and pushes to NuGet with the `NUGET_API_KEY` secret. Nothing new publishes unless `<Version>` in `Directory.Build.props` is bumped (`--skip-duplicate`). Tag releases `blitznet-vX.Y.Z`.

## Commands

```bash
dotnet build Blitz.Net.slnx                       # everything; Blitz.Net.Native also runs `cargo build --release` if cargo is on PATH
dotnet build Blitz.Net.slnx -p:SkipNativeBuild=true
dotnet test Blitz.Net.slnx                        # all test projects (GPU tests skip without an adapter; BLITZ_GPU_SKIP_FRAGILE=1 on WARP)
dotnet test tests/Blitz.Net.Tests --filter "FullyQualifiedName~SceneTests"   # one class
dotnet test tests/Blitz.Net.Tests --filter "Name=ParallelRenderingMatchesSingleThreaded"     # one test
dotnet run --project samples/Blitz.Net.Gallery.Avalonia                     # desktop gallery
dotnet run --project samples/Blitz.Net.Gallery.Avalonia -- --demo lighting --capture <dir>   # write screenshots, then exit
dotnet run --project samples/Blitz.Net.Gallery.Blazor                       # web gallery (dev server)
dotnet pack Blitz.Net.slnx -c Release             # NuGet packages → artifacts/packages (icon + PACKAGE.md readme)
dotnet run --project tools/Blitz.Net.Cli -- doctor
dotnet run --project tools/Blitz.Net.Editor                                   # the editor (opens tools/Blitz.Net.Editor/SampleProject)
dotnet run --project tools/Blitz.Net.Editor -- --screenshot out.png --panel shadergraph   # editor screenshots
dotnet build src/Blitz.Net.Android -p:BlitzMobile=true                        # Android (needs the android workload); iOS builds on macOS only
```

- **Native modules:** three Rust crates, each built by its project's MSBuild targets when cargo is on PATH (skip with `-p:SkipNativeBuild=true`): `native/blitz_native` (physics, A*, particles → `src/Blitz.Net.Native`), `native/blitz_gpu` (wgpu backend → `src/Blitz.Net.Gpu`), `native/blitz_assets` (BC compression, image/audio processing → `src/Blitz.Net.Content`). Prebuilt binaries for other RIDs go in `native/runtimes*/<rid>/native/` and are packed as is.
- **Building in parallel:** when several builds run at once (for example from agents), pass `--artifacts-path <scratch dir>` to avoid file locks.

## Layout and architecture

| Path | What it is |
|---|---|
| `src/Blitz.Net` | Core, with dependencies on the BCL only (also `Diagnostics`: profiler + log) |
| `src/Blitz.Net.Avalonia`, `src/Blitz.Net.Blazor`, `src/Blitz.Net.Mobile`, `src/Blitz.Net.Android`, `src/Blitz.Net.iOS` | Hosts (Android/iOS build as empty placeholders without their workloads) |
| `src/Blitz.Net.Gpu`, `src/Blitz.Net.ShaderGraph` | wgpu backend, WGSL materials, GI; node-based shader graph |
| `src/Blitz.Net.Physics`, `src/Blitz.Net.Native` | Physics and the Rust native layer |
| `src/Blitz.Net.Audio(.OpenAL/.Codecs)`, `src/Blitz.Net.Importers`, `src/Blitz.Net.Content` | Audio, content importers (Tiled, Aseprite, Spine, DragonBones), asset pipeline |
| `src/Blitz.Net.Networking`, `src/Blitz.Net.Online`, `src/Blitz.Net.Steam`, `src/Blitz.Net.ModIo` | Networking (+ encryption), lobbies/NAT, Steamworks, mod.io |
| `src/Blitz.Net.AI`, `src/Blitz.Net.AI.Content`, `src/Blitz.Net.RL` | AI, AI asset generation, RLNet integration |
| `src/Blitz.Net.VisualScripting(.Generator/.Physics)`, `src/Blitz.Net.Modding(.Plugins)` | Visual scripting runtime + source generator; modding |
| `tools/Blitz.Net.Editor`, `tools/Blitz.Net.Editor.Sdk`, `tools/Blitz.Net.Editor.*` | The editor, its plugin SDK, and plugin libraries (tools, shader graph, visual scripting, AI assets) |
| `tools/Blitz.Net.Cli`, `tools/Blitz.Net.MasterServer` | The `blitz` dotnet tool; rendezvous/lobby server |
| `templates/Blitz.Net.Templates` | `dotnet new` templates: blitz-desktop, blitz-web, blitz-ecs, blitz-server, blitz-mobile |
| `samples/Blitz.Net.Samples` | Demo library shared by all galleries |
| `samples/Blitz.Net.Gallery.Avalonia`, `samples/Blitz.Net.Gallery.Blazor`, `samples/Blitz.Net.Mobile.*` | The galleries |
| `docs/en`, `docs/id` | Bilingual docs, plus `docs/images` for screenshots |

**Host and game:**
- `Game` never touches a window. A host calls `Game.Tick(seconds)`, forwards input to the thread-safe `InputState`, and presents `Framebuffer`.
- `Framebuffer` is premultiplied RGBA packed into a `uint` as `R | G<<8 | B<<16 | A<<24`.
- `Game.RunHeadless` + `SaveScreenshot` is how tests and screenshot tools render.

**Rendering:**
- `SpriteBatch.Backend` (`IRenderBackend`) can hand recorded `DrawCommand`s to the GPU backend; `LightingSystem.Backend` and `PostProcessor.Backend` do the same for lighting and post. `SpriteBatch.Observer` feeds the editor's frame debugger.
- The default is a CPU rasterizer. `SpriteBatch` records commands, then `End()` rasterizes horizontal bands in parallel via `JobScheduler`.
- Blending is a generic `IBlender` struct with a static abstract `Blend`, so do not add virtual calls inside raster loops.
- Output must stay deterministic.

**Scene tree and ECS:**
- `SceneTree` holds nodes (`Node`/`Node2D`) and also an ECS `World` with `Systems`/`FixedSystems` schedulers.
- Systems declare `Reads<T>()`/`Writes<T>()`. The scheduler groups non-conflicting systems into parallel stages.

**Native AOT rules:**
- No unbounded reflection. Scenes serialize through `NodeRegistry` factories plus `Save`/`Load` overrides.
- JSON uses `Utf8JsonWriter`/`JsonDocument` or source generation.

**Rust pattern:**
- Every native feature implements a managed interface (`IPhysicsWorld`, `IGridPathfinder`, `IParticleKernel`).
- Each has a `CreateOrManaged`/`CreateOrFallback` factory, so the browser and unsupported platforms fall back to managed code.
- Bindings are `LibraryImport` over a flat C ABI.

**Browser:**
- `JobScheduler.Enabled` is false, so parallel APIs degrade to plain loops.
- `[JSImport]` with `MemoryView` passes framebuffer and audio bytes. `Span<float>` is not marshallable, so audio is sent as bytes.
- Never pass anonymous types through `IJSRuntime`: they break under trimming.

**Editor:** not AOT. Panels and tools are plugins registered through `Blitz.Net.Editor.Sdk` (`EditorPlugins.Register`); the node inspector is reflection-free and goes through `Node.Save`/`Load`.

**Galleries:**
- Demos are `DemoGame` subclasses in `samples/Blitz.Net.Samples/Demos`. Those files are embedded as resources so the galleries can show the code that is running.
- They are registered via `DemoCatalog.Register`: `CoreDemos` plus the `ModuleDemos` partials, one `*Registration.cs` per module group.
- A demo that makes sound implements `IAudioDemo`. The hosts wire its mixer to OpenAL (desktop) or Web Audio (`BlitzCanvas.AudioRender`).
- The default `BitmapFont` covers ASCII 32–126 only.

## Conventions and requirements

- **Credit:** docs and apps must credit "Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil" (Made by Gravicode Studios, led by Kang Fadhil).
- **Docs:**
  - Every doc exists in both `docs/en` and `docs/id`, with the footer credit line.
  - Screenshots go in `docs/images`.
- **Gallery UI:**
  - Design tokens: ink `#16132E`, panel `#221E44`, amber `#FFC400` (live/engine), cyan `#5EE6D0` (code/data).
  - Fonts: Chakra Petch, Inter and JetBrains Mono.
  - Use the `frontend-design` skill for UI work.
- **Hot paths:** no allocations in per-frame code. Tests assert zero allocations for the mixer, A* and behavior trees.
- **Shared package metadata** lives in `Directory.Build.props`: version, icon `assets/icon/icon.png` and readme `PACKAGE.md`.
- **Secrets:** never copy these into the repo, and never print or commit their values.
  - The NuGet key lives in `C:\Users\mifma\Documents\CodeSandbox\PackageCredentials.txt`. Read it only when publishing.
  - LLM test keys live in `C:\Users\mifma\Documents\CodeSandbox\testkey.txt`. Live AI tests read the `BLITZ_LLM_*` env vars and are skipped without them.
- **Backslashes in shell edits:** shell heredocs and sed in this environment have mangled backslashes. Use the Write/Edit tools for content that contains backslashes.
- **2D art:** use the `rodin` MCP server (`GenerateImageWithGptImageFlare`).

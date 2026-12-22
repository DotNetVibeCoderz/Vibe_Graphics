# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Three.Net: a native multiplatform 3D library for .NET 10 with a Rust (wgpu 30) rendering core behind a C ABI,
plus two Avalonia 12 apps. `requirements.md` (Indonesian) is the original spec; `PLAN.md` is the roadmap with
status and `Progress.md` the dated development log — update both when you finish meaningful work.

## Commands

```bash
dotnet build ThreeNet.slnx                                   # builds everything; ThreeNet.Native runs cargo build --release
dotnet build <proj> -p:SkipRustBuild=true                    # skip cargo when the native lib is already built
cargo build --release --manifest-path rust/threenet-core/Cargo.toml
cargo test  --manifest-path rust/threenet-core/Cargo.toml    # includes offscreen GPU render tests
cargo run   --manifest-path rust/threenet-core/Cargo.toml --example offscreen   # writes offscreen.png
cargo run --release --manifest-path rust/threenet-core/Cargo.toml --example shadows -- docs/images/gallery-shadows.png

dotnet test tests/ThreeNet.Tests                             # binding + renderer tests (GPU tests self-skip)
dotnet test tests/ThreeNet.Tests --filter "FullyQualifiedName~RendersALitSphereOffscreen"   # single test
dotnet test tests/ThreeAppGen.Tests --filter "Category!=LLM&Category!=Slow"   # fast converter tests
dotnet test tests/ThreeAppGen.Tests --filter "Category=Slow"  # real dotnet builds of converted desktop/web/android projects (minutes)
THREENET_LLM_KEYFILE=<key file> dotnet test tests/ThreeAppGen.Tests --filter "Category=LLM"   # real LLM conversion

dotnet run --project samples/ThreeNet.Samples.HelloCube
dotnet run --project apps/ThreeGallery
dotnet run --project apps/ThreeEditor         # scene editor (plugins load from its plugins/ folder)
dotnet run --project apps/ThreeAppGen            # add `-- --convert <folder>` to open the Three.js converter page
dotnet run --project samples/DemoGraphics                 # graphics bench: gallery / lab / benchmark / inspect / sandbox
dotnet run --project samples/DemoGraphics -- --check      # builds and renders every scene offscreen (smoke test)
dotnet run --project samples/ThreeNet.Samples.MotoCross
dotnet run --project apps/HomeComplexCad         # add `-- --location "Ruang Tamu" --group Dahlia --hour 20 --mode fp`
```

## Architecture (big picture)

- Phase 4-6 modules: `overlay.rs` + `renderer/overlay.rs` (HUD), `gamepad.rs`, `physics.rs` (Rapier), `audio.rs`
  (mixer + cpal), `xr.rs`; .NET: `Interaction.cs`, `Overlay.cs`, `Gamepads.cs`, `Physics.cs`, `Audio.cs`, `Xr.cs`,
  `Networking/` (pure C# UDP sessions).
- `rust/threenet-core`: scene graph as generational arenas (`scene.rs`), forward and deferred renderer
  (`RenderPath`, `renderer/deferred.rs`) with HDR target, shadow maps (`renderer/shadows.rs`, cascades + spot),
  SSAO (`renderer/ssao.rs`), DoF + motion blur (`renderer/effects.rs`), bloom + tone mapping, modular WGSL
  (`shaders/common|material|forward|deferred_gbuffer.wgsl`) with custom `user_vertex`/`user_surface` hooks
  (`shader.rs`, GLSL via naga), animation + CPU skinning (`animation.rs`), glTF/OBJ (`loaders.rs`) and FBX
  (`fbx.rs`) loaders, KTX2/Basis (`compressed.rs`), texture streaming + asset cache (`assets.rs`), raycast,
  winit host (`window.rs`), and `ffi.rs` — the only public surface. Ids are 1-based `u32` (0 = null); failures return a
  negative status and set a thread-local message.
- `src/ThreeNet`: `Interop/NativeMethods.cs` mirrors `ffi.rs` 1:1 with `LibraryImport`; `Interop/NativeTypes.cs`
  mirrors every `#[repr(C)]` struct (field order must match exactly). The assembly uses
  `DisableRuntimeMarshalling`, so only blittable types may cross. Public API wraps handles
  (`Node`, `Geometry`, `Material`, `Texture` are classes holding `(Scene, Id)`).
- **Changing the ABI**: edit `ffi.rs` + `NativeTypes.cs`/`NativeMethods.cs` together, bump `ABI_VERSION` (lib.rs)
  and `ThreeNetRuntime.ExpectedAbiVersion`, rebuild the Rust core (a stale DLL causes silent struct mismatches).
- `src/ThreeNet.Native`: MSBuild packaging; copies `rust/target/release/threenet_core.*` to
  `runtimes/<rid>/native`. `NativeLibraryResolver` also probes the repo's `rust/target`.
- `src/ThreeNet/Effects`: water, fire and particles on top of the public API - `WaterSimulation` (CPU wave
  equation height field published as an `Rgba32Float` texture), `WaterSurface` (mesh + material + caustics
  floor), `FireEffect` (ray marched volume), `ParticleEffect` (CPU sprites), and `EffectShaders` (the WGSL).
  See `docs/effects.md`.
  Open water (`OceanWaves`, `OceanSurface`, `BreakingWave`, `FlowSurface`) must give the same height in C# and in
  `EffectShaders.OpenWater.cs`; `OpenWaterTests` compares the two on the GPU. The ocean shader and the flat part of
  the breaking wave shader are twins: a change to one that misses the other shows as a seam in the sea.
- `src/ThreeNet.Avalonia`: `ThreeNetView` renders offscreen (BGRA) and blits to a `WriteableBitmap`;
  `OrbitController`.
- `samples/ThreeNet.Samples.MotoCross` and `apps/HomeComplexCad`: larger showcase apps; Rodin generated GLBs live
  in their `Assets/` folders and are instanced with `Node.Clone`. The renderer keeps at most 64 enabled lights.
- `apps/ThreeGallery`: each `Samples/*.cs` is embedded and shown as live source; register new samples in `SampleCatalog`.
- `samples/DemoGraphics`: the graphics bench. `Framework/DemoScene.cs` is the contract every scene follows
  (parameters declared as data, presets, camera path, metrics); `Framework/ShaderHooks.cs` holds the WGSL for
  Gerstner water, foliage, terrain and neon (the sky and the particle sprites come from the library now);
  `Diagnostics/` has the frame log, benchmark runner and
  capture. Register a scene in `SceneCatalog.All`, then verify with `--check`.
- `apps/ThreeEditor`: scene editor on `ThreeNet.Scenes.SceneDocument` (JSON scenes). `EditorSession` owns the
  document, the live scene, selection, undo (JSON snapshots) and plugins; `MainWindow` builds the inspector in
  code. Plugins (`ThreeNet.Plugins`) load from `plugins/` next to the executable; the example is
  `samples/ThreePlugin.Sample`. Capture editor screenshots headlessly with Avalonia.Headless + Skia, never by
  grabbing the desktop.
- `tools/blender`: headless Blender scripts for assets the repository cannot ship -
  `face-expressions.py` authors the blend shapes the facial expression demo needs
  (`blender --background --python tools/blender/face-expressions.py -- <in.glb> <out.glb>`).
- `apps/ThreeAppGen`: Semantic Kernel (`Services/KernelFactory.cs` picks OpenAI / Azure OpenAI / Claude via
  Anthropic.SDK / Gemini / Ollama and builds provider-specific execution settings), `ChatService` (Jack, tools in
  `Plugins/`), `ProjectService` (templates, dotnet CLI), settings in `app.config` via `AppSettings`.
- `apps/ThreeAppGen/Services/Conversion`: Three.js converter. Pipeline in `ThreeJsConverter`: analyzer →
  `SceneInventoryExtractor` (regex-based static IR) → `ConvertedProjectScaffolder` (Core + host projects) →
  `BaselineCodeGenerator` (always compiles) → `LlmCodeConverter` (strict contract prompt, `<file>` blocks) →
  `BuildValidator` + fix loop → fallback to baseline → `ConversionReport`. Hosts are fixed templates; only the
  `*.Core` project is LLM-editable; `Templates/*.template` files are embedded (`WithCulture=false`).

## Gotchas

- Windows defaults to the DX12 backend: enumerating Vulkan crashes on some machines. `WGPU_BACKEND` overrides.
- `THREENET_FALLBACK_ADAPTER=1` forces the software adapter (WARP). The GitHub Windows runner's WARP crashes in
  shadow/SSAO tests, so CI runs those as a non-blocking step there.
- `AppWindow.Run` hops to an STA thread and winit runs with `any_thread`; keep that when touching `window.rs`.
- The renderer passed to host callbacks must stay boxed (stable address) — .NET keeps the pointer.
- Struct defaults: never write `Default => new()` together with a parameterless ctor that reads `Default`
  (infinite recursion); put values in the ctor.
- Child `dotnet build` processes launched with redirected output must disable build servers / node reuse
  or they never report completion.
- Avalonia 12: no `GetVisualRoot()` (use `TopLevel.GetTopLevel`), `PlaceholderText` not `Watermark`, don't define
  your own `InitializeComponent`, Android uses `AvaloniaAndroidApplication<TApp>` + non-generic `AvaloniaMainActivity`.
- PowerShell `Set-Content -Encoding utf8` writes a BOM, which breaks WGSL; write files with the editor tools.
- WGSL: `smoothstep(a, b, x)` is undefined when `a >= b` (it returned 1 everywhere on Intel), and `patch` is a
  reserved keyword. Custom shader hooks are validated against both passes, so a typo surfaces as an exception.
- Cargo features `basis`, `audio-output`, `gamepad`, `xr` (default on) wrap platform dependencies; builds without
  them must keep the same FFI (stub implementations). winit is excluded on Android / Emscripten. Check portable
  code with `cargo check --target wasm32-unknown-emscripten --no-default-features --features gltf-lights`.
  Android: `cargo ndk -t arm64-v8a -t x86_64 --platform 26 build --release` (NDK in `~/android-sdk/ndk`).
- `basis-universal` compiles C++ in `build.rs`: the native build needs a C++ toolchain. Regenerate the
  compressed test files with `cargo test --test compressed -- --ignored`.
- Arena ids are reused after removal: anything keyed by a texture id (streaming, cache) must be forgotten in
  `Scene::remove_texture`. Ids also restart at 1 in every *new* scene, so anything the renderer caches by id
  across scenes must key on `Scene::id()` too - compute buffers and pipelines do, and without it a second
  scene silently inherits the first one's GPU contents.
- A compute kernel that reads or writes vertices must declare the struct as scalars (`px: f32, py: f32, ...`).
  A `Vertex` is 48 bytes packed, but WGSL aligns `vec3<f32>` to 16, so the obvious
  `vec3/vec3/vec2/vec4` struct has a stride of 64 and touches every vertex after the first at the wrong
  offset - with no error, just wrong geometry.
- `Rgba32Float` is not filterable on most adapters. The material's free texture slot (binding 7,
  `custom_texture`) is declared non-filterable for that reason: `textureLoad` it, never `textureSample`.
- The built-in plane geometry stands on XY facing +Z. Anything that wants a ground plane builds its own
  (`WaterSurface.BuildGrid`, `Procedural.Ground`), because the vertex hook reads object space x and z.
- The GitHub Windows runner only has WARP, and its driver crashes intermittently in the shadow, SSAO,
  debug view and sky GPU tests. CI skips those four in the blocking step and runs them again in a
  `continue-on-error` step, so a WARP crash reports without reddening main.
- The ThreeGallery `Assets/` folder (RiggedSimple.glb, KTX2/Basis checkers) is copied to the output dir.

## Conventions

- .NET 10, standard C# naming, file-scoped namespaces, nullable enabled; Rust edition 2024.
- README is bilingual (Indonesian + English); full docs live in `docs/`.
- Credit "Gravicode Studios, led by Kang Fadhil" in apps and docs.

## Credentials (external files, never copy them into the repo or commit them)

- NuGet publish API key: `C:\Users\mifma\Documents\CodeSandbox\PackageCredentials.txt`
- Real LLM test keys (Azure OpenAI, DeepSeek, Tavily): `C:\Users\mifma\Documents\CodeSandbox\testkey.txt`
  (read at runtime by the opt-in LLM test via `THREENET_LLM_KEYFILE`)

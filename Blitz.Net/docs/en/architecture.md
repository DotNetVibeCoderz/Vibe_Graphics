# Architecture

Blitz.Net is a set of small, layered .NET 10 libraries. The core has no dependencies outside the base class library. Hosts, modules and tools build on top of it, and every Rust-accelerated feature also has a managed implementation behind the same interface.

```
 ┌─────────────────────────────── your game ───────────────────────────────┐
 │                                                                          │
 │  Hosts            Blitz.Net.Avalonia  ·  Blitz.Net.Blazor  ·  headless   │
 │                                                                          │
 │  Modules          Physics · Audio(+OpenAL) · Networking · AI             │
 │                        │                                                 │
 │                        └── optional ──► Blitz.Net.Native ──C ABI──► Rust │
 │                                                                          │
 │  Core             Blitz.Net: loop · rendering · lighting · scene · ECS   │
 │                   tilemaps · animation · particles · input · assets      │
 │                                                                          │
 │  Tools            blitz CLI · dotnet new templates · galleries           │
 └──────────────────────────────────────────────────────────────────────────┘
```

## Projects

| Project | Depends on | Role |
|---|---|---|
| `src/Blitz.Net` | BCL only | The engine core |
| `src/Blitz.Net.Avalonia` | core, Avalonia 11 | Desktop window host (`BlitzView`, `BlitzDesktop`) |
| `src/Blitz.Net.Blazor` | core, ASP.NET Core Components | Browser host (`<BlitzCanvas>`) |
| `src/Blitz.Net.Physics` | core | Rigid bodies, colliders, joints, character controller |
| `src/Blitz.Net.Native` | core, physics | P/Invoke bindings to the Rust library |
| `native/blitz_native` | Rust: rapier2d | Physics, A*, particle kernel behind a C ABI |
| `src/Blitz.Net.Audio` / `.OpenAL` | core | Software mixer and effects; OpenAL output |
| `src/Blitz.Net.Networking` | core | Transports, client/server, rollback, lag compensation |
| `src/Blitz.Net.AI` | core | Behavior, navigation, procedural generation, LLM features |
| `tools/Blitz.Net.Cli` | core, AI | The `blitz` command |
| `templates/Blitz.Net.Templates` | — | `dotnet new` templates |
| `samples/*` | everything | Demo library and the two galleries |

## The frame

The host owns the clock and calls `Game.Tick(elapsedSeconds)` once per displayed frame:

1. **Input:** `Input.BeginFrame()` latches what the host forwarded since the last frame (keys, mouse, touch, gamepad, text). Short taps that start and end between two frames are never lost.
2. **Fixed steps:** an accumulator runs `FixedUpdate` (and the scene's `FixedSystems`) at `FixedUpdateHz`. It is capped by `MaxFixedStepsPerFrame` to avoid the "spiral of death" after a hitch. `GameTime.Alpha` tells rendering how far it is between two steps.
3. **Update:** `Update`, then the scene tree (`OnUpdate` on every node, then the ECS `Systems`).
4. **Draw:** `Draw` renders into `Framebuffer`. With a scene, the tree culls against the camera, sorts by `ZIndex`, draws world nodes through the camera, applies lighting and post effects, and then draws `CanvasLayer` nodes (UI) in screen space.
5. **Present:** the host copies `Framebuffer` to the screen. On desktop this is a `WriteableBitmap` memcpy; in the browser, a `MemoryView` copy into `ImageData`, with no serialization.

## Rendering model

Rendering is a **multithreaded software rasterizer** over a premultiplied RGBA framebuffer (`Texture2D.Pixels`, one `uint` per pixel). This is a deliberate choice:

- **Same everywhere.** Pixel-identical output on Windows, Linux, macOS, WebAssembly and headless CI, so screenshots can be golden-tested.
- **No GPU driver issues.** There is no shader compilation and no context loss, and it is trivially Native AOT friendly.
- **Fast for 2D.** `SpriteBatch.End()` splits the target into horizontal bands and rasterizes them in parallel. Blending is a generic struct (`IBlender` with static abstract `Blend`), so the inner loop is specialized per blend mode with no virtual calls. Pure-translation sprites take a memcpy-like fast path.

The `IGridPathfinder`, `IParticleKernel` and physics backend interfaces show the pattern used for acceleration. A GPU backend (wgpu through the Rust layer) is on the [roadmap](../../PLAN.md) and will plug in at the `SpriteBatch` level without changing game code.

## Scene tree + ECS

The engine is a hybrid:

- **Scene tree** (`Node`, `Node2D`, `SceneTree`) for things with identity and behaviour: the player, a door, a UI panel. Nodes have a lifecycle (`OnEnterTree`, `OnReady`, `OnUpdate`, `OnFixedUpdate`, `OnExitTree`), groups, paths and cached global transforms with dirty propagation. Scenes serialize to JSON through `NodeRegistry` (no reflection) and can be packed into prefabs (`PackedScene`) and nested (`SceneInstance`).
- **ECS** (`World`, `Entity`, `SystemBase`, `SystemScheduler`) for many similar things. Components are structs in sparse sets indexed by a static generic type id. Systems declare `Reads<T>()`/`Writes<T>()`, and the scheduler groups non-conflicting systems into stages that run in parallel.

Both live in the same `SceneTree`, so a node can spawn entities and a system can read node state.

## Jobs and threading

`JobScheduler` runs struct jobs (`IJobParallelFor`, `IJobRange`) on the thread pool with no per-call allocation. `JobScheduler.Enabled` is `false` on WebAssembly, where every parallel API falls back to a plain loop, so the same code runs in the browser. Game code itself runs on one thread. Parallelism is used inside the engine (rasterization, ECS stages, particle kernels) where data is partitioned and results are deterministic.

## Native (Rust) layer

Rust modules are compiled into one `cdylib` (`blitz_native`) that exposes a flat C ABI. The .NET side (`Blitz.Net.Native`) binds it with source-generated `LibraryImport` P/Invoke and passes data as spans over pinned or shared buffers, never as marshalled objects. Every native feature implements a managed interface (`IGridPathfinder`, `IParticleKernel`, the physics backend), so:

- games choose the backend with one line, and
- when the native library is missing (WebAssembly, an unsupported platform) the managed implementation is used.

See [Native (Rust) modules](native-rust.md).

## Design rules

- **Native AOT and trimming safe:** no unbounded reflection. JSON uses `Utf8JsonWriter`/`JsonDocument` or source generation, and node types are registered with factories.
- **No allocations in hot paths:** spans, struct enumerators, pooled buffers and `ref` queries. Tests assert zero allocations for the audio mixer, the A* search and behavior tree ticks.
- **Determinism where it matters:** `FastRandom` (xoshiro128**) is a seedable struct, and fixed-step simulation and rollback netcode rely on it.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

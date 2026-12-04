# Native Rust layer (Blitz.Net.Native + native/blitz_native)

Blitz.Net is .NET-first. Rust is used only for hot paths, and each Rust module has a managed equivalent behind the same interface:

| Rust module | .NET wrapper | Interface | Managed fallback |
|---|---|---|---|
| rapier2d physics world | `RapierPhysicsWorld` | `IPhysicsWorld` | `ManagedPhysicsWorld` |
| Grid A* | `NativeGridPathfinder` | `IGridPathfinder` | managed A* (`Blitz.Net.AI`) |
| Particle kernel (+ rayon) | `NativeParticleKernel` | `IParticleKernel` | `ManagedParticleKernel` |

All three live in one `cdylib` named `blitz_native`. The file is `blitz_native.dll`, `libblitz_native.so` or `libblitz_native.dylib`, depending on the platform.

## Quick start

```csharp
using Blitz.Net.Native;

if (BlitzNative.IsAvailable)                       // library found and the API major version matches
    Console.WriteLine($"blitz_native {BlitzNative.VersionString}");
else
    Console.WriteLine(BlitzNative.UnavailableReason);

IPhysicsWorld world = RapierPhysicsWorld.CreateOrManaged();                         // native, else managed
IParticleKernel kernel = NativeParticleKernel.CreateOrManaged();
IGridPathfinder finder = NativeGridPathfinder.CreateOrFallback(myManagedAStar);

PhysicsWorldNode.DefaultWorldFactory = () => RapierPhysicsWorld.CreateOrManaged(); // every scene uses Rapier
```

## FFI design

- **C ABI only.** Every export is `extern "C"` with `#[no_mangle]`. Data crosses the boundary as `#[repr(C)]` structs (`BnBodyDesc`, `BnShape`, `BnHit`, `BnContact`, `BnEvent`, `BnFilter`). A test checks that their sizes match the C# mirrors.
- **No panics across FFI.** Each function body runs inside `catch_unwind` (`ffi_guard`). Pointers are null-checked and lengths are validated. Errors come back as negative codes, `0` handles, or null pointers, never as unwinding.
- **Versioning.** `blitz_native_version()` returns `major << 16 | minor`, and the managed side refuses a different major version. `blitz_native_features()` returns a capability bit set.
- **Source-generated bindings.** `[LibraryImport]` produces the marshalling at compile time, so there are no runtime IL stubs and the bindings are Native AOT and trimming safe. The world pointer is owned by a `SafeHandle`, which destroys the Rust world even when `Dispose` is never called.
- **Library resolution.** A module initializer installs a `NativeLibrary` resolver. It tries the default search first (the app folder and deps.json `runtimes/`), then `runtimes/<rid>/native/` under the app and under the assembly folder, then the assembly folder itself. iOS uses `"__Internal"` for static linking.
- **Shared memory pools.**
  - *Physics:* after each step, one call (`blitz_physics_read_transforms`) writes x, y, rotation, vx, vy and ω for every body slot into an unmanaged, 64-byte aligned buffer owned by `RapierPhysicsWorld`. All getters read that buffer, so syncing N nodes costs one FFI call instead of N. Handles are `generation << 32 | slot`, which makes the slot index the buffer index.
  - *Particles:* the SoA arrays of `ParticleBuffers` are pinned and updated in place by Rust. There are no copies, and there is one call per update.
  - *Pathfinding:* `NavGrid.Costs` is pinned and read in place, and the path is written into a reusable buffer. If the buffer is too small, the call returns `-(needed)` and the wrapper grows the buffer and retries. Rust keeps its A* scratch in a thread-local, so warm queries allocate nothing.
- **Matching semantics.** Collider friction uses the geometric mean and restitution uses the maximum, as in the managed solver. Distance-joint springs are set by frequency and damping ratio, which is mass-independent in both backends. Shape casts ignore initial overlaps when moving apart. The same 26 behaviour tests run against both physics backends.

## Exported functions (overview)

| Area | Functions |
|---|---|
| Library | `blitz_native_version`, `blitz_native_features` |
| World | `blitz_physics_world_create/destroy/set_gravity/set_iterations/step`, `blitz_physics_drain_events`, `blitz_physics_read_transforms`, `blitz_physics_slot_count`, `blitz_physics_body_count`, `blitz_physics_read_contact_points` |
| Bodies | `blitz_physics_body_create/destroy/set_transform/set_velocity/apply/apply_torque/set_param/set_filter` |
| Joints | `blitz_physics_joint_create_distance`, `blitz_physics_joint_create_revolute`, `blitz_physics_joint_destroy` |
| Queries | `blitz_physics_raycast`, `_raycast_all`, `_shapecast`, `_overlap_shape`, `_overlap_aabb`, `_collide_shape` |
| Pathfinding | `blitz_astar_find_path(costs, w, h, sx, sy, gx, gy, connectivity, out_xy, capacity, out_cost)` |
| Particles | `blitz_particles_update(px, py, vx, vy, life, rot, angvel, count, forces, dt, parallel)` |

## Building

Requirements: Rust 1.80 or later (tested with 1.97) and cargo. The crate uses `rapier2d 0.36` with `enhanced-determinism` and `rayon 1`. The release profile uses `lto = "fat"`, `codegen-units = 1`, `opt-level = 3` and `strip`.

- **Automatic.** Building `Blitz.Net.Native.csproj`, or anything that references it, runs `cargo build --release` in `native/blitz_native` when cargo is on the PATH. The library is copied to the output folder and packed into the nupkg under `runtimes/<host-rid>/native/`. Pass `-p:SkipNativeBuild=true` to skip cargo, for example on CI legs without Rust. Without cargo the build only prints a message, and `BlitzNative.IsAvailable` returns false at run time.
- **Manual.** `native/build.ps1` (PowerShell) or `native/build.sh`. With no arguments they do a host release build.

### Cross-compiling other RIDs

`./build.ps1 -Targets <triple>[,...]` or `./build.sh <triple> ...` adds the rustup target, builds it, and copies the result to `native/runtimes/<rid>/native/`. Everything in that folder is packed into the nupkg next to the host binary.

| RID | Rust target | Notes |
|---|---|---|
| win-x64 / win-arm64 | `x86_64-pc-windows-msvc` / `aarch64-pc-windows-msvc` | MSVC build tools (ARM64 libraries for win-arm64) |
| linux-x64 / linux-arm64 | `x86_64-unknown-linux-gnu` / `aarch64-unknown-linux-gnu` | Build on Linux, or use `cargo zigbuild` or `cross` from other hosts |
| osx-x64 / osx-arm64 | `x86_64-apple-darwin` / `aarch64-apple-darwin` | Requires a macOS host (Apple SDK); `lipo` can merge them into a universal dylib |
| android-arm64 | `aarch64-linux-android` | Use `cargo ndk -t arm64-v8a build --release` (Android NDK) |
| ios-arm64 | `aarch64-apple-ios` | Produces the static library `libblitz_native.a` (the crate also builds `staticlib`); link it into the app and P/Invoke resolves through `__Internal` |

WebAssembly has no native library. Use the managed backends there; the `CreateOrManaged` helpers do this automatically.

## Benchmarks (measured)

Windows x64, 8 cores, .NET 10 Release, Rust 1.97 release with LTO:

| Workload | Managed | Native |
|---|---|---|
| Physics: 500 mixed bodies in a pit | 1.05 ms/step | 0.05 ms/step |
| Physics: 2000 mixed bodies in a pit | 6.9 ms/step | 3.5 ms/step |
| Physics: pyramid of 30 rows (465 boxes) | 1.7 ms/step | 0.09 ms/step |
| A* on 512×512 (20% blocked, costs 1–3), per query | 12.9 ms (simple `PriorityQueue` A*) | 11.6 ms |
| Particles 10k, with attractor | 0.056 ms (SIMD) | 0.017 ms (1 thread) |
| Particles 100k, with attractor | 0.46 ms | 0.21 ms (1 thread) / 0.088 ms (rayon) |
| Particles 1M, with attractor | 7.0 ms | 5.7 ms (1 thread) / 4.2 ms (rayon) |
| Particles 1M, no attractor | 3.5 ms | 3.5 ms (1 thread) / 3.8 ms (rayon) |

How to read these numbers:
- Physics gains the most, partly because Rapier sleeps resting bodies and has a stronger solver.
- The A* hot loop is memory-bound, so Rust only matches a well-written managed A*.
- The simple particle integration (gravity and drag) is already memory-bound in .NET SIMD. The attractor path, which uses a square root and a division, gains 2–5×.
- Rayon only helps above about 32k particles, which is why `NativeParallelism.Auto` uses that threshold.

## Limitations

- Prebuilt binaries in this repository: only win-x64, built from source by the MSBuild target. Other RIDs need the cross-compile step above.
- The particle kernel matches the managed one within float rounding, not guaranteed bit-for-bit. Rapier and managed physics give equivalent but not identical numbers.
- A `RapierPhysicsWorld` is not thread-safe; use one world per thread. Native A* and the particle kernel are thread-safe.
- `GetContactPoints` on Rapier reports manifold points from the narrow phase, which is meant for debug drawing only.

---
Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

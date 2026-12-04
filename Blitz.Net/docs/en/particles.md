# Particles

`Blitz.Net.Particles` simulates large numbers of short-lived sprites (fire, smoke, sparks, rain, magic) using structure-of-arrays buffers and a SIMD kernel. You can swap the kernel for the Rust implementation with one line.

![Particle systems](../images/demo-particles.png)

## Quick start

```csharp
var fire = Scene.Root.AddChild(new ParticleSystem2D(ParticleEmitterSettings.Fire(), capacity: 2048) { Position = new(120, 310) });
var sparks = Scene.Root.AddChild(new ParticleSystem2D(ParticleEmitterSettings.Sparks(), 20_000));
sparks.Burst(260, at: clickPosition);          // one-shot explosion
```

Presets: `Fire()`, `Smoke()`, `Sparks()` (burst-only), `Rain(width)`, `Magic()`. Each returns a fresh `ParticleEmitterSettings` that you can tweak.

## Emitter settings

| Property | Meaning |
|---|---|
| `Rate` | particles per second while `Emitting` (0 = burst only) |
| `Shape`, `ShapeSize` | `Point`, `Circle`, `Ring`, `Rectangle`, `Line` |
| `Direction`, `Spread` | emission angle and half-width, in radians |
| `Speed`, `Lifetime`, `StartSize`, `EndSize`, `AngularVelocity` | `Vector2(min, max)` ranges |
| `StartColor`, `StartColorAlt`, `EndColor` | each particle picks a start color between the two, then fades to `EndColor` |
| `Forces` | `GravityX/Y`, `Drag`, `AttractorX/Y/Strength` |
| `Blend` | `Additive` (default, glows) or `Alpha` |
| `WorldSpace` | true: particles stay where they were emitted when the node moves (trails); false: they move with it |

Set `ParticleSystem2D.Texture` to use your own sprite; the default is a soft circle.

## How it works

`ParticleBuffers` stores every attribute in its own float array (`PositionX`, `PositionY`, `VelocityX`, `VelocityY`, `Life`, …). The update kernel walks these arrays with `System.Numerics.Vector<float>`, processing 8 or 16 particles per instruction on AVX hardware. Dead particles are removed by swapping in the last live one, so the arrays stay dense and iteration never branches over holes.

The kernel is an interface:

```csharp
public interface IParticleKernel
{
    string Name { get; }
    void Update(ParticleBuffers buffers, in ParticleForces forces, float dt);
}
```

```csharp
using Blitz.Net.Native;
system.Kernel = NativeParticleKernel.CreateOrManaged();   // Rust (multithreaded) when available, else the managed SIMD kernel
```

| Workload | Managed SIMD | Rust |
|---|---|---|
| 100k particles with attractor | 0.46 ms | 0.088 ms (multithreaded) |
| 1M particles with attractor | 7.0 ms | 4.2 ms (multithreaded) |
| 1M particles, gravity + drag only | 3.5 ms | 3.5 ms (memory-bound) |

Set `AutoSimulate = false` and call `Simulate(dt)` yourself to drive particles from a fixed step or a replay.

## Performance notes

- **Draw cost:** drawing usually costs more than simulating. Keep particles small and use additive blending, which needs no sorting.
- **Capacity:** `capacity` is preallocated, and emission beyond it is dropped rather than reallocating.
- **Browser:** the managed kernel uses SIMD in the browser when the app is built with `WasmEnableSIMD` (on in the templates).

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

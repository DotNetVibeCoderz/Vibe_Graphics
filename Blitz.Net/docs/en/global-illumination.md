# 2D global illumination (radiance cascades)

`GpuLightingMode.RadianceCascades` is an optional lighting mode of the [GPU lighting backend](gpu.md). It replaces the classic light map (per-light falloff plus 1D shadow maps) with **2D global illumination** computed with *radiance cascades*:
- lights and emissive sprites emit light, and walls block it;
- light fills rooms, bleeds color around corners and softens shadows with distance;
- an optional bounce makes walls re-emit light tinted by their own color.

It runs entirely in `blitz_gpu` (Rust and wgpu) and uses the same `LightingSystem` data as the classic path.

![GI demo](../images/demo-gi.png)

*The `gi` gallery demo: neon tubes in a dark maze, lit by radiance cascades. Press T for the classic lights ([classic screenshot](../images/demo-gi-classic.png)).*

## Quick start

```csharp
using Blitz.Net.Gpu;
using Blitz.Net.Graphics.Lighting;

var gpu = GpuRenderBackend.CreateOrNull(new GpuOptions { Hdr = true, ToneMapping = GpuToneMapping.Aces });
var lighting = new LightingSystem { Ambient = new Color(10, 9, 22) };
lighting.AddRectOccluder(new Rect(200, 80, 40, 120));                 // walls block light
lighting.Lights.Add(new PointLight2D { Position = new(100, 120), Radius = 180, Color = Color.Orange });

if (gpu != null)
{
    lighting.Backend = gpu.Lighting;
    gpu.LightingMode = GpuLightingMode.RadianceCascades;               // Classic is the default
    var gi = gpu.GlobalIllumination;
    gi.EmissiveMap = neonLayer;     // optional: a screen-sized texture of glowing sprites
    gi.EmissiveScale = 6f;
    gi.Bounce = 0.4f;               // optional one-bounce indirect light
}

// Every frame, after drawing the unlit scene:
lighting.Apply(Framebuffer, Camera);
```

If GI fails (no adapter, a lost device or a pipeline error), the backend falls back to the classic GPU light map, and from there to the CPU lighting. `gpu.LastError` says why.

## Key concepts

**Scene texture.** Each frame builds a scene texture at GI resolution (target / `Downscale`):
- **Occluders:** `LightingSystem.Occluders` segments are drawn as opaque lines `OccluderWidth` pixels wide.
- **Light emitters:** each point or spot light becomes a small opaque disc (`SourceRadius`). Its radiance is chosen so the 2D fluence is roughly the light's color at half its `Radius`, so `Radius` keeps meaning "reach".
- **Emissive map:** optional. Its pixels with alpha > 0.1 become emitters (premultiplied RGB × `EmissiveScale`).
- **Occlusion mask:** optional. Its pixels with alpha > 0.5 block light.
- **Bounce:** optional. Opaque pixels re-emit last frame's light next to them, multiplied by the target's color there.

**Distance field.** A jump flood (log₂ passes) finds the nearest opaque pixel for every pixel, so rays sphere-trace instead of stepping one pixel at a time.

**Cascades.** Cascade *n* has these properties:
- **Probe spacing:** 2ⁿ pixels.
- **Rays per probe:** `BaseRayCount`·4ⁿ.
- **Ray interval:** each ray is traced over [L(4ⁿ−1)/3, L(4ⁿ⁺¹−1)/3], where L = `IntervalLength`.

Every cascade stores the same number of texels, laid out direction-first. Cascades are traced from the top down. A ray that hits nothing within its interval continues with the four child directions of the cascade above, interpolated bilinearly between probes. Averaging cascade 0 over its directions gives the **fluence**, which multiplies the target like the classic light map: `target.rgb *= ambient + fluence × Intensity`. Direct light, soft shadows and color bleeding all come out of the same pass. By default there are enough cascades to cross the screen diagonal (6 at 320×180).

**Fallback and CPU reference.** No CPU implementation of radiance cascades is shipped:
- without a GPU, or when GI fails, the **classic lighting keeps working** (GPU light map, then the CPU `LightingSystem`), so a game never goes dark;
- the `gi` demo toggles between both modes (T) so you can compare them;
- the GI tests are energy and sanity checks: they read the fluence map back (`ReadGlobalIllumination`) instead of comparing with a CPU image.

## Settings (`gpu.GlobalIllumination`)

| Property | Default | Meaning |
|---|---|---|
| `Cascades` | 0 (auto) | Cascade count; auto covers the screen diagonal |
| `BaseRayCount` | 4 | Rays per probe in cascade 0: 4 or 16 (16 is smoother and uses 4× the memory) |
| `IntervalLength` | 1 | Cascade 0 ray length in GI pixels (each cascade above is 4× longer) |
| `Downscale` | 2 | GI resolution divisor (1..4) |
| `Intensity` | 1 | Multiplier for the computed light |
| `Bounce` | 0 | One-bounce strength (one frame of latency); 0 turns it off |
| `SourceRadius` | 5 | Emitter disc radius of each light, in target pixels |
| `OccluderWidth` | 3 | Occluder line width, in target pixels |
| `EmissiveMap`, `EmissiveScale` | null, 4 | Screen-sized emitter texture and its HDR scale |
| `OcclusionMask` | null | Screen-sized mask (alpha > 0.5 blocks) |

## API overview

| API | Purpose |
|---|---|
| `GpuRenderBackend.LightingMode` | `Classic` (default) or `RadianceCascades` |
| `GpuRenderBackend.GlobalIllumination` | `RadianceCascadesSettings` (table above) |
| `GpuRenderBackend.ReadGlobalIllumination(target, out w, out h)` | Reads back the last fluence map (linear RGBA floats) for tests and tools |
| `GpuRenderBackend.Lighting` | The same `ILightingBackend`; the mode decides which path runs |
| Native: `bg_gi_apply`, `bg_gi_read_fluence` | C ABI in `native/blitz_gpu/src/gi.rs`, shader `src/shaders/gi.wgsl` |

## Performance notes

Measured on an Intel UHD Graphics 620 (DX12) at 640×360, `Downscale` 2, 4 base rays and 6 cascades:
- the `gi` demo draws in about **8–10 ms** per frame, including the scene, the GI, bloom and deferred readback;
- the same scene with classic lights draws in about **4–5 ms**.

Where the cost goes:
- Each cascade pass shades the same number of texels (2× the GI resolution in each axis, with the default 4 rays).
- Sphere tracing over the jump-flood distance field caps each interval at 64 steps.
- The jump flood adds log₂(max side) passes.
- GPU textures are allocated per target and reused. The managed side allocates nothing per frame once its arrays have grown.
- Lower the cost with `Downscale = 3` or `4`, or by keeping `BaseRayCount` at 4. A discrete GPU makes GI cheap compared with the readback.

## Limitations

- Spot lights are treated as point emitters (no cone), and directional lights only add to the ambient term.
- The emissive map and the occlusion mask are screen-space textures you draw yourself, the same size as the target. They are not taken from the sprite batch automatically.
- Bilinear merging can show faint ringing near very bright, small emitters. A wider `SourceRadius` or a higher `BaseRayCount` reduces it.
- Bounce is a cheap one-bounce approximation from the previous frame. Fast-moving lights leave a faint trail in the bounced light.
- On Windows CI, set `BLITZ_GPU_SKIP_FRAGILE=1` when only WARP is available: the GI tests count as fragile, like the other lighting tests.
- GI does not run in the browser (no WebGPU path), where the classic CPU lighting runs instead.

---
Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

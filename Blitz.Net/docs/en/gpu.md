# GPU backend (Blitz.Net.Gpu + native/blitz_gpu)

`Blitz.Net.Gpu` renders Blitz.Net on the GPU with **wgpu** (Vulkan, DX12, Metal or GL), through a Rust `cdylib` named `blitz_gpu`. It plugs into the engine's existing hooks, so a game opts in with one line and keeps working unchanged:

- **`SpriteBatch.Backend`**: instanced sprites, convex shapes and SDF circles.
- **`LightingSystem.Backend`**: the 2D light map, with shadows, drawn on the GPU.
- **`PostProcessor.Backend`**: bloom, vignette, color grade and scanlines on the GPU.

The package also adds custom **WGSL materials** and an optional **native window** (winit) that presents frames straight from VRAM.

When the native library or a GPU adapter is missing (the browser, a GPU-less server, a platform you did not build for), `CreateOrNull` returns `null` and the CPU rasterizer keeps drawing.

![GPU demo](../images/demo-gpu.png)

*The `gpu` gallery demo: 50,000 HDR additive sprites, GPU lighting with pillar shadows, bloom and a WGSL plasma material. Press G to compare with the CPU path ([CPU-mode screenshot](../images/demo-gpu-cpu-mode.png)).*

## Quick start

```csharp
using Blitz.Net.Gpu;

public sealed class MyGame : Game
{
    private GpuRenderBackend? _gpu;

    protected override void Initialize()
    {
        _gpu = GpuRenderBackend.CreateOrNull();   // null: no GPU, stay on the CPU
        // ... build the scene ...
        _gpu?.Attach(this);                       // Batch + Scene.Lighting + Scene.PostProcess
    }

    public override void Dispose() { _gpu?.Dispose(); base.Dispose(); }
}
```

Or wire each piece by hand:

```csharp
batch.Backend       = gpu;                 // IRenderBackend
lighting.Backend    = gpu.Lighting;        // ILightingBackend
postProcess.Backend = gpu.PostProcessing;  // IPostProcessBackend
Console.WriteLine(gpu.Info);               // "Intel(R) UHD Graphics 620 (DX12)"
```

### Custom material (WGSL)

```csharp
var plasma = gpu.CreateMaterial(new MaterialDescriptor("plasma", """
    fn material(input: MaterialInput) -> vec4<f32> {
        let v = sin(input.uv.x * 10.0 + input.time * params.speed) * 0.5 + 0.5;
        return vec4<f32>(v, 0.3, 1.0 - v, 1.0) * input.color.a;   // premultiplied
    }
    """) { Uniforms = [new("speed", MaterialUniformType.Float)] });
plasma.SetFloat("speed", 2f);

batch.Draw(region, new Vector2(100, 80), Color.White, plasma);   // GpuBatchExtensions
```

The CPU rasterizer ignores the material and draws the sprite plainly, so the same code runs everywhere.

### Native window (no Avalonia, no readback)

```csharp
BlitzGpuWindow.Run(new MyGame(), new GpuWindowOptions { Fullscreen = true, Gpu = new GpuOptions { Hdr = true } });
```

## Key concepts

**Residency and readback.** Every `Texture2D` used as a target has a GPU copy. CPU pixels are uploaded only when `Texture2D.Version` moved since the GPU last synchronised them, so batches, lighting and post effects chain on the GPU. `Texture2D.MarkDirty(RectI)` records a dirty region, and only that region is uploaded. When the pixels come back to the CPU depends on `GpuOptions.Readback`:

| Mode | Behaviour | Use |
|---|---|---|
| `Synchronous` (default) | Reads back after each GPU operation and waits for the GPU. | Drop-in correct; tests. |
| `Deferred` | Call `gpu.EndFrame(Framebuffer)` at the end of `Draw`. It copies the previous frame through two staging buffers (one frame of latency), so the CPU never waits for the frame it just submitted. Each frame must start with a full clear or a full redraw. | Avalonia/Blazor-style hosts that present `Framebuffer`. |
| `None` | Never reads back. | `GpuPresenter` / `BlitzGpuWindow`. |

**Batching.** Every command becomes one 48-byte instance: a 2×3 transform, the source rect, a premultiplied tint and a kind (sprite, convex or circle). Consecutive commands with the same texture, blend mode and material form one draw call (shapes join any run), and each texture has its own bind group. One uber-pipeline per blend mode covers all three primitive kinds, so interleaved text, shapes and sprites do not break batches. In a 5,000-sprite test this produced 1 draw call.

**Parity with the CPU.**
- Sprites use nearest `textureLoad` with the CPU's texel rule.
- Circles use the CPU's coverage formula, quantised to bytes like the CPU.
- The four blend modes are premultiplied (Alpha, Additive, Multiply, Opaque).
- The scissor is the pass scissor rect.
- The tests compare CPU and GPU output pixel by pixel; see below.

**HDR.** `GpuOptions.Hdr = true` renders into Rgba16Float, so additive glow and lights can exceed 1 and feed bloom. A resolve pass tone maps the result (`Clamp`, `Reinhard` or `Aces`, plus `Exposure`) on readback and on present. HDR is off by default because 8-bit targets saturate per draw exactly like the CPU does.

**GPU lighting.** `LightingSystem.GatherLights` / `ResolveAmbient` hand over the same resolved lights the CPU uses. The pipeline:
1. Occluder segments become a 1D angular shadow-map atlas: one Depth32Float row per shadowed light, with one instance per (light, segment) bin range. Each fragment intersects its bin's ray with the segment, and the depth test keeps the nearest hit.
2. Lights are drawn additively into a half-resolution Rgba16Float light map, with the CPU's falloff, cone, and soft-shadow sampling (`ShadowSoftness`).
3. The light map is composited with the CPU's bilinear rule.

**GPU post effects.**
- Vignette, color grade and scanlines reproduce the CPU math, including byte truncation.
- Bloom uses a dual-filter (Kawase) blur: a half-resolution bright pass, then `1 + Radius*Passes/4` down and up levels. It looks close to the CPU's box blur but is not bit-identical.
- An effect the backend does not know (any custom `IPostEffect`) runs on the CPU in its place in the chain.

**Materials.**
- A material is a WGSL function `fn material(input: MaterialInput) -> vec4<f32>` that returns a premultiplied color.
- It has up to N uniforms. Each uniform is `@align(16)`, so slot *i* sits at byte 16·*i*. Read them in WGSL as `params.<name>`.
- It can bind 4 extra textures (`material_tex0..3` + `material_sampler`, linear repeat) and call the helper `sample_base(input, uv)`.
- The whole module is validated with **naga** before it reaches the device. Errors name the material and the line in *your* source, for example: `material 'broken': WGSL validation error at line 2 of the material source: ... The return expression ... does not match the declared return type`.
- `MaterialDescriptor.Validate()` checks a material without a device, for editors. `GenerateUniformBlock()` shows the uniform layout, for the shader-graph compiler.

`MaterialInput` fields: `uv`, `local`, `size`, `origin`, `screen`, `color` (premultiplied tint), `texel` (sprite texel), `time` (`GpuRenderBackend.Time` or seconds since creation).

## API overview

| Type | Purpose |
|---|---|
| `GpuRenderBackend` | `IRenderBackend`. `CreateOrNull(GpuOptions?)`, `Info`, `Attach/Detach(Game)`, `Lighting`, `PostProcessing`, `Readback`, `EndFrame`, `ReadBack`, `CreateMaterial`, `SetToneMapping`, `Time`, `LastError`, `LastInstanceCount/LastBatchCount`, `LastCreateError` |
| `GpuOptions` | `Hdr`, `ToneMapping`, `Exposure`, `Readback`, `PowerPreference`, `ForceFallbackAdapter`, `Backends` |
| `GpuInfo` | `AdapterName`, `Api` (Vulkan/DX12/Metal/GL), `DeviceType`, `IsSoftware`, `VendorId`, `DeviceId` |
| `GpuRuntime` | `IsAvailable`, `UnavailableReason`, `Version` of the native library |
| `MaterialDescriptor`, `MaterialUniform`, `Material` | WGSL materials: `SetFloat/SetVector2..4/SetColor/SetTexture`, `Validate()`, `GenerateUniformBlock()` |
| `GpuBatchExtensions` | `batch.Draw(region, position, color, material)` (+ full-transform and `Rect` overloads) |
| `GpuPresenter`, `NativeWindowHandle` | Present a target into your own window: Win32 HWND, Xlib, Wayland, or AppKit NSView |
| `BlitzGpuWindow`, `GpuWindowOptions` | Run a `Game` in a winit window, optionally fullscreen, entirely on the GPU |

Core hooks it uses, all additive in `Blitz.Net`:
- `SpriteBatch.Backend`, `SpriteBatch.MaterialId`, `DrawCommand.MaterialId`
- `LightingSystem.Backend` / `ILightingBackend` / `GatherLights` / `ResolveAmbient` / `ResolvedLight`
- `PostProcessor.Backend` / `IPostProcessBackend`
- `Texture2D.MarkDirty(RectI)` / `TryGetDirtyRegion`

## Performance

Measured on an Intel UHD Graphics 620 (DX12) laptop iGPU with 8 logical cores, at a 640×360 framebuffer. The figures are the average `Stats.DrawMs` over 60 frames, which includes recording the `SpriteBatch` commands on the CPU.

| Scene | CPU rasterizer | GPU, synchronous readback | GPU, deferred readback |
|---|---|---|---|
| 10,000 rotated sprites | 12.5 ms | 3.8 ms | 2.2 ms |
| 50,000 rotated sprites | 60.7 ms | 16.3 ms | 9.6 ms |
| 100,000 rotated sprites | 149.0 ms | 32.0 ms | 20.0 ms |
| `lighting` demo scene (6 torches + spot + lantern, soft shadows, bloom, vignette) | 27.9 ms | 9.2 ms | 3.4 ms |
| `gpu` demo (50k HDR sprites, lighting, bloom, material) | 31–38 ms | — | 11–26 ms |

- At these sprite counts the remaining GPU-mode cost is mostly the CPU side: `SpriteBatch` builds a matrix per sprite, and commands are converted to instances. The GPU work itself is small. A discrete GPU mainly shortens the readback wait.
- Synchronous mode pays one GPU round trip per operation (batch, lighting, post). Deferred mode pays only one, a frame late, and `None` pays none.
- Per frame, the converter allocates nothing once its arrays have grown. Textures are re-uploaded only when their version changes.

## Building and platforms

- `dotnet build src/Blitz.Net.Gpu` runs `cargo build --release` in `native/blitz_gpu` when cargo is on PATH. Pass `-p:SkipNativeBuild=true` to skip that step.
- Prebuilt libraries for other RIDs go in `native/runtimes-gpu/<rid>/native/` and are packed as `runtimes/<rid>/native`.
- The library is `blitz_gpu.dll`, `libblitz_gpu.so` or `libblitz_gpu.dylib`.
- Windows defaults to DX12, because enumerating Vulkan crashed on some machines (the ThreeNet finding). Elsewhere the defaults are Vulkan/Metal plus GL. `WGPU_BACKEND` or `GpuOptions.Backends` overrides the choice.
- `BLITZ_GPU_FALLBACK=1` or `ForceFallbackAdapter` forces the software adapter: WARP or llvmpipe.
- If no high-performance adapter exists, the software adapter is tried automatically.
- Tests skip cleanly when no adapter is found. On CI Windows runners only WARP exists, so set `BLITZ_GPU_SKIP_FRAGILE=1` there to skip the lighting and bloom tests. ThreeNet saw WARP crash in similar passes.

## Limitations

- The backend is not thread-safe. Use it from the game-loop thread.
- Bloom is visually equivalent to the CPU version, not bit-identical. Shadow-bin edges and nearest sampling at exact texel ties (for example a 1.5× scale) can differ from the CPU on a fraction of a percent of pixels.
- In HDR mode, alpha-blended UI drawn over very bright (> 1) areas stays bright until tone mapping. Draw HUDs after tone-critical content, or use `Aces`/`Reinhard`.
- `Deferred` readback expects each frame to begin with a full clear or full redraw of the target. If CPU code edits a target between GPU operations, a synchronous readback/upload is needed (`ReadBack`).
- Materials apply to sprites only, not to convex shapes or circles.
- No browser support: WebGPU from Blazor is not wired up. `BlitzGpuWindow` is not available on Android or iOS.
- Linux (Vulkan/GL) and macOS (Metal) builds are expected to work but were only tested on Windows/DX12 for this release.
- Gamepad input is not forwarded by `BlitzGpuWindow`.

---
Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

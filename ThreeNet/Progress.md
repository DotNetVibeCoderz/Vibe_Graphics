# Progress / Catatan Progres

Development log for Three.Net. Newest first.
Catatan pengembangan Three.Net. Terbaru di atas.

## 2026-12-29 - 0.16.0: planar reflections & procedural instancing (ABI 39)

Added two high-impact world-building and reflection capabilities and wired both into `samples/ThreeNet.Samples.MotoCross`:

- **Real-time Planar Reflections** (`planar_reflection.rs`, `renderer/planar.rs`, `PlanarReflection.cs`, `Node.PlanarReflection`,
  `Scene.AddPlanarReflector`, `RendererOptions.PlanarReflections`):
  - Attaches a mirror / calm-water plane to any scene node (`PlanarReflection.Horizontal`, `.PlaneZ`, or custom local normal).
  - Re-renders the scene from the exact Householder-reflected camera matrix into a dedicated HDR `Rgba16Float` target
    (configurable `ResolutionScale` 0.25–1.0) with `FrontFace::Cw` winding inversion (`PipelineKey.invert_winding`),
    mirror clip plane (clipping geometry behind the mirror), and its own frame/object uniform buffers so both passes run
    in one command encoder without stalls.
  - Bound at `@group(0) @binding(13)` (`planar_reflection_texture`, total fragment textures = 15 <= 16 WebGPU limit) with
    plane-distance, normal-alignment, roughness and clearcoat Fresnel weighting plus normal-map ripple distortion.
  - Unlike SSR, reflects objects outside the main camera frustum (overhead sky, tall crowns, back faces); disabled by
    default in `RendererOptions.Mobile` due to the extra scene pass cost.
- **Procedural Instancing** (`ProceduralInstancing.cs`, `Scene.AddProceduralInstances`, instanced shadows & prepass):
  - Deterministic scatter engine (`ProceduralInstancer`) with `UniformRandom`, `StratifiedJitter`, Bridson `PoissonDisk`
    (guaranteed `MinSpacing`), and FBM `Clustered` distributions; supports terrain height/normal/density callbacks, slope
    and altitude filters, normal alignment, random yaw/tilt, non-uniform `VerticalScaleVariance`, and spatial chunk
    partitioning (`ChunkGridX × ChunkGridZ`) for frustum culling.
  - Upgraded GPU instancing in the Rust core: added `vs_shadow_instanced` (`shadow.wgsl` + `shadows.rs`),
    `vs_gbuffer_instanced` (`gbuffer.wgsl` + `ssao.rs`), and exact inverse-transpose normals for non-uniformly scaled
    instances (`material.wgsl`).
- **Motocross showcase (`samples/ThreeNet.Samples.MotoCross`)**:
  - Carved a calm trackside mirror pond beside the start straight (`TerrainField`, `WorldBuilder.BuildMirrorPond`) with
    `PlanarReflection.Horizontal`, organic multi-wave water ripples, a new **Mirror pond** camera (`--camera pond`), and
    a live **Planar Reflections (Pond)** toggle in the Graphics panel (`G`).
  - Scattered **7,071 procedurally instanced natural copies** (`103` spatial chunks: 4,800 7-blade grass tufts, 950
    golden meadow scrub tufts, 1,100 Poisson-spaced stones/pebbles, and 420 outer valley pines) masked cleanly away from
    the dirt track and pond interior.
- **ABI 39**: extended `TnRendererDesc` with `planar_reflections` and exported `TnPlanarReflectionDesc` +
  `tn_node_{set,get,clear}_planar_reflection`; bumped `ABI_VERSION` and `ExpectedAbiVersion` to `39`.
- **Verification**: portable Rust check passed; `129` Rust unit tests passed; full `.NET 10` build 0 errors; `ThreeNet.Tests`
  **269 passed / 0 failed** (including GPU tests verifying off-screen planar reflection + below-plane clipping, Poisson
  spacing, and 2,000-instance GPU chunked rendering with shadows); `ThreeAppGen.Tests` **11 passed / 0 failed**; visually
  verified Motocross Chase + Mirror Pond Sunset/Noon renders on Intel UHD Graphics 620 (DX12).

## 2026-12-28 - 0.15.0: full game graphics pipeline & Motocross showcase

Audited Three.Net against a full game-graphics feature checklist ("Istilah Grafik dalam Game"), implemented every
missing engine capability across Rust/WGSL/C ABI 38/.NET 10, and upgraded `samples/ThreeNet.Samples.MotoCross` as an
end-to-end showcase with Blender 5.2 3D assets and Image Flare PBR photo & decal textures.

- **Material & surface extensions** (`material.rs`, `shaders/material.wgsl`, `shaders/common.wgsl`, `Resources.cs`):
  - **Height / Displacement & Parallax Occlusion Mapping**: `MaterialOptions.HeightMap` drives both vertex displacement
    (`DisplacementScale`, `DisplacementBias`, changing mesh silhouette) and Steep Parallax Occlusion Mapping
    (`ParallaxScale`, `ParallaxSteps`). Bound as non-filterable `height_texture` (`@binding(8)`) with manual bilinear
    sampling to stay within WebGPU's 16-texture limit and support float maps without `FLOAT32_FILTERABLE`.
  - **Translucency & Subsurface Scattering (SSS)**: thin backlit `Translucency` + `TranslucencyColor` (distinct from
    alpha transparency) and wrapped chromatic `Subsurface` + `SubsurfaceColor` + `SubsurfaceRadius` for foliage, fabric,
    skin, and wax.
  - **Baked Lightmap slot**: `MaterialOptions.LightmapMap` (`@binding(9)`) + `LightmapIntensity` applied in both
    forward and deferred lighting.
  - **Photo Texture Helpers (`TextureTools.cs`)**: `MakeSeamless`, `Delight` (illumination flattening), `HeightToNormal`,
    and `PackMetallicRoughness`.
- **Screen-Space Projected Decals** (`decal.rs`, `renderer/decals.rs`, `shaders/decal.wgsl`, `Decal.cs`, `Scene.AddDecal`):
  oriented box volumes rendered over the HDR scene using prepass depth+normal reconstruction and full PBR lighting,
  normal blending, shadows, and fog in both forward and deferred paths.
- **Lighting, Soft Shadows & Reflections**:
  - **PCSS Contact-Hardening Soft Shadows** (`ShadowPcss`, `ShadowLightSize`): 16-tap Poisson blocker search via
    non-comparison `shadow_depth_sampler` (`@binding(12)`) driving variable penumbra width.
  - **Local Box-Projected Reflection Probes** (`reflection_probe.rs`, `ReflectionProbe.cs`, `Scene.AddReflectionProbe`,
    `Renderer.BakeReflectionProbe`): local cubemap bound at `@binding(11)` with parallax box projection; **SSR**
    (`renderer/ssr.rs`, `shaders/ssr.wgsl`) smoothly falls back to the active probe when screen-space rays miss or exit
    the viewport.
  - **Volumetric Lighting / Fog (God Rays)** (`renderer/volumetric.rs`, `shaders/volumetric.wgsl`): half-res
    shadow-marched Henyey-Greenstein Mie scattering with interleaved gradient noise jitter and 5-tap upsample composite.
  - **Real-Time SSGI** (`renderer/ssgi.rs`, `shaders/ssgi.wgsl`): half-res cosine-weighted hemisphere ray march with
    5x5 depth/normal bilateral denoise.
  - **CPU Raytraced Lightmap Baker & Shared BVH** (`bvh.rs`, `lightmap.rs`, `Lightmap.cs`, `Scene.BakeLightmap`):
    16-byte-aligned flat `SceneBvh` with LOD-aware triangle budgeting (`from_scene_with_budget`), UV rasterization,
    jittered soft shadows, multi-bounce diffuse GI, hemisphere AO, gutter dilation, and HDR `Rgba32Float` or sRGB output.
  - **GPU Compute BVH Ray Tracing** (`renderer/raytrace.rs`, `shaders/raytrace.wgsl`): `RayTracingMode` (`Off`,
    `Shadows`, `Reflections`, `Gi`, `Hybrid`, `PathTrace` with progressive accumulation), automatically budgeted to fit
    the GPU adapter's `max_storage_buffer_binding_size` and gracefully skipped when `!supports_compute`.
- **Camera, Post-Processing, Upscaling & Culling**:
  - **Chromatic Aberration** (`RendererOptions.ChromaticAberration`) in `shaders/post.wgsl`.
  - **Temporal Anti-Aliasing (TAA)** (`renderer/taa.rs`, `shaders/taa.wgsl`): Halton(2,3) 16-phase projection jitter,
    depth reprojection, 3x3 YCoCg variance clipping, and adaptive sharpening.
  - **Smart Resolution Upscaling** (`renderer/upscale.rs`, `shaders/upscale.wgsl`): `UpscalingMode` (`Off`, `Bilinear`,
    `Fsr1` [12-tap EASU + RCAS], `Temporal` [TAAU + RCAS]) with decoupled internal 3D `RenderScale` (0.25–1.0) while post
    and HUD stay at native resolution.
  - **Conservative Hi-Z Occlusion Culling** (`renderer/occlusion.rs`, `RendererOptions.OcclusionCulling`): 128×64
    inner-conservative software depth rasterizer + max-Z pyramid with zero GPU readback stalls or 1-frame pop-in.
  - **Quality Presets**: `RendererOptions.Mobile` (FSR 1.0 + FXAA + occlusion culling, skipping expensive passes),
    `.High` (PCSS + SSAO + SSR + volumetric god rays + TAA), and `.Ultra` (+ SSGI + hybrid GPU ray tracing).
- **Bug fixes caught during showcase testing**:
  - `MipmapGenerator::generate` (`resources.rs`): now iterates per array layer with explicit `D2` face views so 6-layer
    cubemaps support full GPU mipmap chains without wgpu validation errors.
  - `SceneBvh::from_scene_with_budget`: prevents mega-scenes (5M+ triangles) from exceeding integrated GPUs'
    `max_storage_buffer_binding_size` during GPU ray tracing and accelerates lightmap baking.
- **Motocross showcase upgrade (`samples/ThreeNet.Samples.MotoCross`)**:
  - Added reproducible headless Blender 5.2 asset script (`tools/blender/motocross-assets.py`) generating
    `start-arch.glb`, `pit-tent.glb`, and `feather-flag.glb` plus resized height maps from four **Image Flare**
    (`rodin` MCP) textures (`dirt-photo`, `grass-photo`, `decal-chevron`, `decal-skid`).
  - Wired POM dirt, displaced grass, translucent pit tents/flags, static + live drift projected decals, glossy wet
    puddles (SSR + local reflection probe), baked lightmap pit wall, HDR procedural sky, warm race LUT, live graphics
    control panel (`G`), quality presets, and `--capture` headless PNG export; refreshed README & docs screenshots.
- **ABI 38**: extended `TnMaterialDesc` and `TnRendererDesc`; added `TnDecalDesc`, `TnReflectionProbeDesc`,
  `TnLightmapDesc`, `tn_node_{set,get,clear}_decal`, `tn_node_{set,get,clear}_reflection_probe`,
  `tn_scene_bake_lightmap`, and `tn_renderer_bake_reflection_probe`.
- **Verification**: portable Rust check (`--no-default-features --features gltf-lights`) passed; Rust unit & release
  integration tests passed (`128` unit tests + integration suite); full `.NET 10` solution built cleanly; `ThreeNet.Tests`
  **267 passed / 0 failed** (including 16 new end-to-end tests in `GameGraphicsFeaturesTests`); `ThreeAppGen.Tests` fast
  suite **11 passed / 0 failed**; all three Motocross presets verified visually on Intel UHD Graphics 620 (DX12).

Honest notes: GPU ray tracing runs via a portable compute-shader BVH (budgeted to fit storage buffer limits) rather
than hardware DXR/`VK_KHR_ray_query`, so dense scenes subsample triangles for RT/lightmap BVHs; the local Blender MCP
socket (`localhost:9876`) was offline/outdated during asset authoring, so Blender 5.2 CLI ran the same script headlessly
while Image Flare MCP generated the source photo/decal textures directly; `RendererOptions.Mobile` is verified on desktop
DX12 and portable Rust check, not yet re-benchmarked on an Android phone.

## 2026-12-22 - 0.14.1: Linux before Ubuntu 26.04

- **Fixed: the Linux library only loaded on Ubuntu 26.04 and its like.** It was linked on `ubuntu-latest`, which had moved
  to glibc 2.43. It is now built on Ubuntu 24.04 and needs glibc 2.39; CI fails when that number rises. The packages from
  at least 0.12.3 up to 0.14.0 have the problem. Nothing else changed.

## 2026-12-22 - 0.14.0: open water, and cheaper crowds

Asked for by Indo Wild Water, a surfing and rafting game: water that can be ridden, not only looked at.

- **Open sea** (`OceanWaves`, `OceanSurface`). Peaked wave trains (`exp(s(sin θ - 1))`, mean removed) on a grid that
  follows the camera. Height, slope and normal come out the same in C# and WGSL.
- **Breaking wave** (`BreakingWave`, `BreakingWaveSurface`). A sixteen point profile swept along the crest and
  blended through its life from hill to barrel to whitewater, so it overhangs, which a height field cannot.
  The sea opens where the wave stands.
- **Rivers** (`FlowSurface`). A ribbon through cross sections with a flow map; patterns drift with the current and
  standing waves stay put.
- **`WaterInteraction`**: wake, splash and foam in a patch that scrolls with the player without dragging the foam along.
- **`SkyBaker`**: a painted sky for background, reflections and ambient light.
- **Skinning in one compute pass.** Every skinned mesh used to open a pass of its own, which cost a crowd more in the
  driver than the skinning. Hidden skinned meshes are skipped on both the GPU and the CPU path and catch up when shown.
- **`WaterDetail`**: ripples from a wind spectrum (FFT), caustics and foam in one tiling texture. The sea, the wave and
  the river read it instead of stacking noise, which looks far better and costs less on an integrated GPU.
- **`WaterFloor`**: reef, sand or river stones seen through the water (`OceanSurface.Floor`, `FlowSurface.Bed`).
- **`Renderer.ReadPixelsPipelined`** and **`ThreeNetView.PipelinedReadback`**: a frame is read while the next one is
  drawn. On an Intel UHD 620 a raft race went from 25.6 to 45.6 fps at the same resolution. Off by default: the picture
  is one frame older.
- **`Node.Visible`** can be read (`tn_node_get_visible`).
- **Fixed: a scene could be drawn with another scene's shader.** Pipelines were cached by shader id and version, ids
  restart in every scene and every new shader was version 1. Versions are now unique in the process, and pipelines are
  cached by source text (the 32 used last), so scenes that share a shader also share its pipelines.
- **Memory**: GPU memory is taken in blocks of 16 to 128 MB instead of 256 MB. A game level went from 512 to 235 MB.
- **Fixed: sound on Android.** Opening an `AudioEngine` in a .NET app ended the process, because nobody had given cpal the
  application context. `ThreeNetRuntime.UseAndroidContext` does; without it the constructor throws instead.
- **Faster on tiled GPUs (phones).** `discard` is compiled in only for materials with `AlphaMode.Mask`, so everything
  else keeps early depth testing, and a custom shader gets the extended lobes (clearcoat, sheen, anisotropy,
  transmission, iridescence) only if it mentions them. On a Mali-G51 an ocean scene went from 100 to 53 ms per frame.
- **`EffectShaders.Lean`**, and `lean: true` on `OceanSurface` and `FlowSurface`: the same waves with fewer layers of
  ripples and foam. `WaterDetail.Create` takes an `anisotropy`.
- **Fixed: `ThreeNetView` could starve input.** When a frame took longer than a refresh, touches and keys waited in the
  queue for ever. The next frame is now asked for at input priority.
- **ABI 37**: `tn_renderer_read_pixels_pipelined`, `tn_node_get_visible`, `tn_android_set_context`.
- Tests: `OpenWaterTests` (CPU against GPU for sea and river, slopes against finite differences, wake, barrel roof,
  the seam between wave and sea in height and in brightness).

Honest notes: one breaking wave per sea, no refraction of things under water, and the wave is a blend of poses rather than a fluid.
Checked on Windows with an Intel UHD 620 and on one Android tablet (Mali-G51), where a river scene still takes about
135 ms at 518x324: too slow to play well.

## 2026-12-10 - 0.13.1: complete runtimes

- 0.13.0 on NuGet shipped without the osx-x64 binary: the Intel-Mac CI job was cancelled before it started and the pack step only warned.
  0.13.1 is the same code with every runtime, and the pack step now fails a publish when any runtime is missing.
- Gate the D3D12 OpenXR extension on Windows so the XR session code builds on Linux.

## 2026-12-10 - OpenXR headset sessions (0.13.0)

Asked for by OilGas.Net's XR twin viewer: render a ThreeNet scene to a headset, not only probe for one.

- **`XrSession`** (`xr.rs` + `xr/session.rs`, .NET `Xr.cs`): `Create(scene, options)` / `TryCreate`,
  `PollEvents()` → `XrSessionState`, `TryRenderFrame(Node cameraRig)`, `IsRunning`, `ShouldExit`,
  `RequestExit()`, `Info`, `Dispose()`.
- **Graphics binding via wgpu-hal.** D3D12 (`XR_KHR_D3D12_enable`, preferred on Windows): the wgpu DX12
  adapter whose LUID the runtime requires is picked, and its device / queue go to `xrCreateSession`. Vulkan
  (`XR_KHR_vulkan_enable2`, Windows and Linux): the runtime creates the VkInstance and VkDevice with the
  extensions and features wgpu-hal asks for, and wgpu adopts them (`vulkan::Instance::from_raw`,
  `expose_adapter`, `device_from_raw`, `Instance::from_hal`, `create_device_from_hal`).
- **Swapchains.** One per eye at the recommended size, first 8 bit sRGB format in the runtime's order; every
  image wrapped once with `create_texture_from_hal` and rendered into through the new
  `Renderer::render_to_view` (the same path as render to texture). `Renderer::from_device` builds a renderer
  on a device somebody else created; `desired_features` is shared by both.
- **Frame loop.** wait → begin → locate views → per eye acquire / wait / render (pose + asymmetric FOV via
  `Camera::off_axis`) / release → end with a projection layer; skipped frames and lost tracking end with
  no layers. Lifecycle READY → begin, STOPPING → end, EXITING / LOSS_PENDING → exit.
- **ABI 36.** `tn_xr_session_create/destroy/poll_events/render_frame/request_exit/get_info`,
  `TnXrSessionDesc`, `TnXrSessionInfo`, and status `XR_UNAVAILABLE` (-6). XR entry points run under
  `catch_unwind` (which only matters in debug builds: release aborts on panic) and report statuses.
- Tests: Rust unit tests for FOV → projection, pose → view matrix, format / blend mode / graphics API /
  Vulkan version choice, swapchain size and the lifecycle rule, plus "no headset → Unavailable";
  .NET `XrSessionTests` for the no-runtime path (they step aside when a headset is present).

Honest notes: **nothing here has run against an OpenXR runtime** - the machine has no loader or runtime,
so the session code is compiled and reviewed but unexercised. No depth layer, no multiview (each eye is a
full render including shadows), no controller actions, motion blur forced off, no Android standalone.
The uncommitted `ThreeNetView.cs` change in this checkout is still unrelated and not part of this release.

## 2026-12-09 - Mobile GPU performance (0.12.3)

Found while porting Our Happy Home to Android, measured on a Huawei MatePad SE 11" (Kirin 710, Mali-G51 MP4,
Android 10).

- **GLES: depth textures.** The effects and deferred lighting passes sampled depth with `textureLoad` on a
  depth texture, which naga cannot write as GLSL, so pipeline creation failed on the GL backend. Depth is now
  bound as an unfilterable float texture and read with `textureLoad(...).r`.
- **Feature specialization.** The material shader carried every feature (shadows, IBL, SSAO, clip planes,
  probes, debug views, extended material terms) behind runtime branches, and the Mali paid for all of them.
  Those features are now `TN_*` constants in `common.wgsl` that
  `pipeline::features::apply` rewrites per pipeline, so each pipeline compiles only what it uses. (WGSL
  `override`s were tried first, but naga's override pass rejected the simplex noise in the effect shaders
  with `ExpressionAlreadyInScope`.)
- **Per-object light lists.** Every fragment looped over every light in the scene. Each object now gets up to
  16 lights (`ObjectLights::select`): directional, ambient and hemisphere lights always, local lights only
  when their range reaches the object's bounds, strongest first. In the game each light still costs about
  7 ms a frame on the Mali at 768 x 480, so hosts should keep local lights few.
  Objects without finite bounds, and scenes with more than 256 lights, keep the full loop.
- **Fewer per-frame allocations.** A material whose version changed rewrites its uniform and keeps its bind
  group; GPU skinning reuses bind groups while geometry, matrices and target are unchanged; `read_pixels`
  keeps its staging buffer between frames.
- **`examples/gpu_bench.rs`**: renders a test scene at a given size and light count and prints frame times,
  batched throughput and the mean colour (so an empty frame is obvious).
- No ABI change: `ABI_VERSION` stays 35.

Honest notes: the GL backend still renders all-zero frames on the Mali-G51 (also before this change), so
Android should stay on Vulkan, and early GL timings taken during this work were of empty frames. Most
before/after numbers here were measured while another app was loading the tablet's GPU, so they are left out; on that tablet a frame is still about 140 ms at 576 x 360 with a game scene,
mostly the per-light shading. The uncommitted `ThreeNetView.cs` change in this checkout is still unrelated and
not part of this release.

## 2026-11-13 - Volumetric clouds (0.12.2)

Asked for by Barudak Bogor, whose sky had only a painted cloud sheet and low-poly puffs.

- **`CloudLayer`** (`ThreeNet.Effects`) and **`EffectShaders.Clouds`**: a tessellated sheet at the cloud base
  whose fragments ray march the slab of air above it. Density is layered value noise cut by a coverage
  threshold and shaped by height (flat bases, heaped tops); at every sample inside cloud a three step march
  toward the sun gives Beer's law shadowing, plus a forward scattering term for the silver lining. Presets
  `CloudStyle.FairWeather`, `Overcast`, `Storm`. `Update(dt, cameraPosition)` keeps the sheet over the camera
  and slides the pattern with the wind.
- **Fog.** Distance fog tuned for the ground wipes out a deck kilometres away, so the shader computes the fog
  the forward pass is about to apply and hands over a colour that comes out of it carrying only
  `CloudStyle.Haze` of it. This reads `frame` directly and depends on `apply_fog` staying as it is.
- No ABI change: the native core is untouched, `ABI_VERSION` stays.
- Tests: the shader compiles against both passes, the layer follows the camera and drifts, and an overcast
  deck seen from below renders bright over a black background (GPU test, skips itself without an adapter).

Honest notes: meant to be seen from below only; the layer casts no shadow on the ground; it is lit by its own
two colours, not the scene lights; there is no DemoGraphics scene or gallery picture for it yet; the cost is
`Steps` noise lookups per sky pixel (measured in the game on an Intel UHD 620 at 768 x 432: 22.7 to 20.1 fps
with 12 steps). The uncommitted `ThreeNetView.cs` change in this checkout is unrelated and still untested.

## 2026-11-11 - Embedding fixes from Gravicode CAD Studio (0.12.1)

Found while embedding `ThreeNetView` in a CAD editor whose model is rebuilt after every edit.

- **Stale GPU buffers on recycled ids.** The renderer caches meshes, materials and textures by arena id and
  re-uploads when the version changes, but every new object started at version 1. After a destroy, a new
  object that reused the id matched the old cache entry and drew with the old buffers (wrong geometry, a grid
  turned into a wall, faces missing). Versions now come from one process wide counter
  (`next_resource_version`), so a recycled id can never match a stale entry.
- **First frame took ~17 s on Windows.** DX12 was compiling every pipeline with the legacy FXC compiler.
  wgpu's `static-dxc` feature is now enabled for Windows x64: renderer creation 9 s → 2 s, first frame
  16.6 s → 1.0 s on the test machine (the native DLL grows by ~22 MB).
- **`ThreeNetView`**: the render loop runs at `Background` priority instead of `Render` (a slow frame could keep
  the timer permanently due and starve Avalonia's layout/composition), frames are read into a back bitmap and
  swapped so the compositor never samples a bitmap being overwritten, and hidden views skip rendering.

## 2026-10-15 - Phase 8 finished (0.12.0)

Every row in `PLAN.md` is closed. Fourteen features and thirteen ABI versions,
19 to 35, and the part worth recording is how often the obstacle turned out not
to be there.

**Three things were blocked by nothing.** Light probes were filed behind compute
pipelines along with GPU particles and skinning; they never needed compute, because
the projection is an integral over six captured faces and a cube capture already
existed. Draco was filed behind a C++ toolchain next to `basis-universal`;
`draco-core` is pure Rust. Pointer lock was filed behind Avalonia, which is true
of `ThreeNetView` and only of it - the library also hosts a winit window, which
has `set_cursor_grab` and raw mouse motion. Each of those rows had a plausible
reason beside it that nobody had rechecked.

**The renderer.** CubeCamera bakes a reflection probe in six frames through a
camera it creates and removes itself. Iridescence is the Belcour-Barla thin film
model, where the optical path difference becomes a colour through a Gaussian fit
of the CIE matching curves. Screen space reflections march the normal and depth
prepass SSAO already writes, so they needed no new G-buffer and work in both
paths. Colour lookup tables land last in the chain. SMAA computes its coverage
area inline instead of reading the table the reference ships, which removes the
quantisation and leaves nothing that could be subtly wrong without a test
noticing - a mis-generated area table looks perfect in a still and shimmers in
motion.

**Compute.** The core had none, and three features were waiting on that. It has
kernels, storage buffers, dispatch and readback now, with pipelines cached by
kernel, edit and binding count - the first version compiled WGSL on every
dispatch, which would have made GPU particles slower than the CPU path they
exist to replace. On top of it: particles stepped and billboarded entirely on
the GPU, and `Node.GpuSkinning`, which sends joint matrices instead of a whole
vertex buffer per mesh per frame.

**Formats, from three to fourteen.** STL, PLY, VOX, 3DS, Collada, KMZ, 3MF,
VRML, SVG, USD and IFC, plus Draco decoding and meshoptimizer. Two needed new
dependencies and the rest did not; VRML in particular had been listed as needing
an XML parser and is not XML at all.

Several are honest subsets and say so where a caller will read it rather than in
a changelog. USD reads text layers and not the binary `.usdc` most AR exporters
write, so a USDZ holding only that reports it and points at `usdcat`. IFC reads
the tessellated half; the parametric half is a geometry kernel, and a file
written that way says to re-export with tessellation rather than importing
empty. SVG skips arcs instead of closing them with a straight line through where
the curve belongs.

**What the tests caught.** Three failed first where the code was right and the
fixture was wrong: a 3DS vertex at z = 1 is up because 3DS is Z up, two points
is a line and not an outline, and optimising a mesh drops vertices no index
refers to. Two were real bugs that a looser test would have missed entirely. A
`vec3<f32>` is aligned to 16 in WGSL, so a kernel declaring the vertex struct
the obvious way reads every vertex after the first from the wrong offset - found
only because the test was rewritten to read the plane's own corners back rather
than assert something trivially true. And two scenes on one renderer shared a
compute buffer, because arena ids restart at 1 in every scene; the directional
particle test caught it only because it checked both directions.

**Release 0.12.0** carries a package icon for the first time: a dragon breathing
a three colour flame. It was rendered with ThreeNet first, which was mush at the
32 pixels nuget.org uses, then drawn by hand with Skia paths, which read as a
bird. The third attempt is generated art, and `tools/PackageIcon` now does only
the part with rules attached - resize with Mitchell resampling, because a
cheaper filter aliases the rim light into a dashed line, and fail the build
rather than the push if it passes a megabyte.

One renderer bug fell out of making it: `MsaaSamples` documented itself as
silently clamped and then panicked at 8, because the clamp consulted only the
colour format and because `get_texture_format_features` reports counts that need
an adapter specific feature this renderer never requests.

## 2026-10-14 - Three.js parity, phase 8 (0.11.0 partway through)

`threejs_fitur_lengkap.md` was checked feature by feature against the codebase, and the gaps written into
`PLAN.md` as phase 8, grouped by what each costs to close rather than by the order the list happens to use.
Group A is finished and so is group B, apart from SMAA. 0.11.0 went out partway through, so everything from
the cube capture onwards is still unreleased.

**Group A - geometry, materials and the things around them.** Seven geometry generators (circle, capsule,
torus knot, tube, lathe, extrude, polyhedra and the four platonic solids). The tube is framed by parallel
transport rather than Frenet, because a Frenet frame flips wherever a curve stops bending and one straight
run would twist the tube inside out; extrude triangulates by ear clipping, so a concave outline comes out as
four cap triangles a side rather than a fan through the notch. A hemisphere light. Toon, depth and normal
shading models. Points and wide lines, expanded to quads in the vertex shader because WebGPU has no
`gl_PointSize` and no line width - the same answer Three.js reaches with `Line2`, and doing the expansion on
the GPU means a turning camera costs nothing. WebP, TIFF, DDS and EXR textures. `AnimationMixer` for cross
fades and additive clips measured against their own reference pose. Audio analysis - a Hann window and a
radix-2 transform tapped after the master gain, so it reports what a listener hears. Six helper objects and
three more camera controllers.

**Group B - the renderer.** Clipping planes, cut in the forward pass, the deferred G-buffer *and* the SSAO
prepass; without that third one, ambient occlusion goes on occluding against surfaces nothing draws. Levels
of detail, picked before the bounds are taken so culling and the shadow caster agree with what is drawn.
Colour grading, a vignette and film grain, folded into the composite after tone mapping because they are what
a lens and a film stock do. FXAA, which is the only antialiasing the deferred path can have, since MSAA needs
a multisampled target and the G-buffer is resolved before the lighting sees it. Instanced rendering, with
`vs_instanced` living beside `vs_main` in one module - an entry point nothing calls places no demand on the
pipeline layout. Clearcoat, sheen and anisotropy. Render targets. Cube map environment textures.

Instancing then needed two corrections it had shipped without. An instanced node culled and raycast against
the *node* bounds, which is fine only while the copies sit on the origin: a forest vanished the moment that
origin left the frustum, and every copy but the first was unpickable. Culling now unions the bounds of all
the instances and a raycast tests each transform, reporting which copy it hit through `RayHit.InstanceIndex`.

Transmission - glass - needed the forward pass split in two with the colour copied aside in between, since a
pass cannot sample the target it is drawing into. It replaces the diffuse rather than adding to it, because
light that passed through a surface did not also scatter back off it, and `Thickness` does double duty:
it scales the refraction offset and drives the Beer-Lambert tint, so thick green glass visibly eats the red
behind it. The split only happens when something in the frame actually refracts, and a test asserts an opaque
scene comes out bit identical to what it was before any of this existed.

And `CubeCamera`: six renders at ninety degrees into the layers of a cube render target, through a probe
camera the capture creates and removes itself, so a bake disturbs nothing in the scene and cannot leave a
stray camera behind if it fails halfway. That is a reflection probe, and with a spherical harmonic projection
on the CPU it is also the way to light probes without waiting for compute.

**What the tests caught.** Three times the first version of a test was wrong and the renderer was right, and
each correction left a sharper test than the one intended. A clearcoat *lowers* the total brightness of a
sphere, because it reflects by taking energy from the layer underneath rather than by inventing it - the test
now asserts the peak rises *and* the total falls, so a coat that only brightened would fail. Anisotropy
*holds* the peak rather than lowering it, because the remap widens one axis by exactly as much as it narrows
the other and the GGX normalisation is unchanged. And a test for a malformed cube map found a real memory
safety bug: the C ABI takes one `face_length` for all six faces, so it could not tell a short face from a full
one and would read past the end of the caller's array. The six lengths are only knowable in the managed
wrapper, so that is where they are checked now.

**CI.** The sky GPU test joined shadows, SSAO and the debug views in the non-blocking Windows step. The
runner's WARP driver crashes in it intermittently rather than every time, which is worse than a reliable
failure: it reddens main at random.

ABI 13 through 22 across the work: a hemisphere light's ground colour, seven geometry entry points,
instance transforms, the extended material lobes, render targets, cube maps, transmission, the cube capture,
the thin film and the reflection settings.

**Iridescence.** A film thin enough to interfere with itself - a soap bubble, an oil slick, anodised
titanium. The light off the top of the film and the light off the surface underneath have travelled different
distances, so some wavelengths cancel and others reinforce, and which ones do depends on the angle, which is
why the hue slides as the object turns and why no tint can stand in for it. The evaluation is the
Belcour-Barla model `KHR_materials_iridescence` specifies: the optical path difference goes through a
Gaussian fit of the CIE colour matching curves, which is where the rainbow actually comes from, and the
result replaces the Fresnel term for direct light and for the environment both. Thickness is in nanometres
and chooses the bands rather than their strength, which is what the test checks - two thicknesses have to
give two different hues, not two strengths of one.

**Screen space reflections, and the piece that was already built.** SSR had been waiting on "depth in the
post chain", but the SSAO prepass already writes full resolution view space normals and linear depth, which
is exactly what a reflection ray marches through. So SSR reuses that prepass instead of adding a G-buffer of
its own, and works in the forward path and the deferred one alike. Coarse steps along the reflected ray, each
projected back to the screen and tested against the depth the scene really has there, then four binary
refinement steps between the last step in front of a surface and the first behind it. It runs before the
camera effects, so a reflection is blurred by the same depth of field and blooms with everything else rather
than being pasted on at the end.

Two limits, both written into the API docs rather than left to be discovered. It reflects what is on screen
and nothing else, so a ray that leaves the frame or passes behind something nearer returns nothing and the
reflection fades at the edges rather than ending at a line - a cube probe is the answer when one object needs
a reflection that is actually correct. And roughness does not blur it, because the prepass carries geometry
rather than material parameters; the weighting is Fresnel and an intensity, which at least puts the effect
where it belongs, strongest at grazing angles, which is floors.

**Still open, with the reason in `PLAN.md` beside each.** SMAA, which is three passes to improve on an FXAA
that already works. Pointer lock, which Avalonia does not expose. And light probes, GPU particles and GPU
skinning, which all wait on compute pipelines the core does not have - that is the one real wall left, and it
is a foundation rather than a feature. A cube capture plus a spherical harmonic projection on the CPU would
reach light probes without it.

## 2026-10-08 - Morph targets, a sky pass, and water, fire and VFX in the library (0.9.0)

Four things that had been asked for, and the ABI moved 9 -> 12 to carry them.

**Morph targets / blend shapes.** `Geometry` carries dense per-vertex deltas, `Node` carries the weights, and
the glTF importer reads targets, the names in `mesh.extras.targetNames`, the starting weights and
`MorphTargetWeights` animation channels. Deformation happens on the CPU **into the skin bind pose**, before
skinning, so a face can be smiling while a skeleton moves its head; a pose whose weights have not changed is
skipped entirely. `Geometry.AddMorphTarget` builds them in code.
`grandma.glb` turned out to have **no blend shapes at all**, so eight were authored in Blender
(`tools/blender/face-expressions.py`): loose-part detection finds the face island, a Dijkstra distance to its
border feathers the deformation over 3 cm so the plate does not tear from the head, and the result exports as
real glTF morph targets - which means the import path is genuinely exercised rather than faked.

**The sky is now a renderer pass** (`renderer/sky.rs`, `shaders/sky.wgsl`): one triangle at the far plane with
the depth test on and depth writes off, so it fills exactly what no geometry covered. `SkyMode.Procedural`
gives a height gradient, horizon haze, forward scattering, a sun disc bright enough to bloom, a drifting cloud
sheet, and a moon and stars once the sun is down; `SkyMode.Texture` uses the environment map, with
`SkyRotation`. This replaced DemoGraphics' sky **dome**, and with it the two things a dome gets wrong: it was
fogged like any other surface, and it landed in the depth prepass that SSAO and depth of field read.
`procedural_sky` moved into `common.wgsl` as `sky_color(direction)`, so a material shader can ask for the sky
and get the one actually overhead - which is how the new water reflects it.

**`ThreeNet.Effects`: water, fire and particles**, from the references that were asked for.

- **Water** (`WaterSimulation`, `WaterSurface`) is the wave equation on a height field - height and vertical
  velocity per cell, a four neighbour Laplacian, damping - after Evan Wallace's WebGL Water by way of
  [jeantimex/threejs-water](https://github.com/jeantimex/threejs-water). A ripple spreads, reflects off the
  walls, interferes and dies away, which no sum of sine waves does. The field runs on the CPU at a fixed 60
  steps a second and is published as an `Rgba32Float` texture in the reference's own layout, which is also
  what makes `HeightAt` work, which is what makes the floating balls bob and lean. The surface shader adds
  Fresnel, a sky reflection through `sky_color`, Beer-Lambert absorption with depth, and foam on the crests
  and along the shore. **Caustics** are the reference's differential area method evaluated from the receiving
  side: the floor shader walks a sunbeam back up to the surface, bends it with Snell's law, follows it down
  and compares `dpdx`/`dpdy` of the landing point against the flat one.
- **Fire** (`FireEffect`) is a ray marched volume after
  [THREE.Fire](https://github.com/typeWolffo/THREE.Fire): 24 steps through a box, turbulent simplex noise
  tearing a tapered envelope, and a temperature ramp from white through yellow and orange to nearly smoke.
  The reference looks that ramp up in a texture; this builds it in code, so a fire ships with no asset at all.
  `Flicker` wanders the way a flame does, for a point light to follow.
- **Particles** (`ParticleEffect`) is DemoGraphics' old system promoted and given the vocabulary
  [Three VFX](https://github.com/mustache-dev/Three-VFX) settled on: six emitter shapes, radial launch, curl
  noise turbulence, up to four point or vortex attractors, a floor to bounce off, stretch by speed, bursts and
  colour over life. A vertex has no colour channel, so the age and a per particle random ride **in the uv** -
  the corner squeezed into the fraction 0.25..0.75, the two bytes added on as whole numbers.

**Core work the three needed.** `AlphaMode.Additive` (fire is light, not paint); `custom2` and `custom3`, so a
hook has sixteen free parameters rather than eight; a **free texture slot** (`MaterialOptions.CustomMap`,
`custom_texture` in WGSL) declared non-filterable so it can hold an `Rgba32Float` field - nothing may
`textureSample` it, the effect shaders `textureLoad` and interpolate themselves; and `tn_texture_update` /
`Texture.Update`, which writes an existing GPU texture **in place** instead of recreating it, with a
generation counter so a field that changes every frame no longer rebuilds a bind group every frame.

**DemoGraphics gained four scenes** and is now fifteen: `SKY` (the sky pass on sliders, with a roughness sweep
and still water to reflect it), `WAT` (the pool: click the water and a ripple goes out, with rain, caustics and
five styles), `FIR` (campfire, bonfire, torch, candle and witchfire, with embers, smoke and a guttering light)
and `FAC` (one slider per blend shape, read off the model, mixed into seven named expressions, with an idle
blink). `VFX` was rebuilt on the library `ParticleEffect` and gained explosion and vortex presets; the local
`ParticleSystem` and `SkyDome` helpers are gone, since the library does both now.

**Tests.** 5 Rust morph tests, 3 Rust sky tests, 14 .NET effect tests (every effect shader compiles against
both passes; a drop spreads, settles and never goes unstable; the capacity holds; water and fire render
together offscreen), and `--check` builds and renders all sixteen scenes.

## 2026-10-04 - Live rendering on Android, and macOS checked on an M1 (0.8.0)

- **`Renderer.CreateForAndroid`** (`tn_renderer_create_android`): the renderer can draw straight into an
  Android surface. The host passes the `ANativeWindow*` it gets from a `Surface` with
  `ANativeWindow_fromSurface`; ownership stays with the caller, so the window is released after the renderer
  is disposed. ABI 9.
- **`samples/ThreeNet.Samples.Android` gained a live viewport** (`LiveActivity`): a `SurfaceView` rendered on
  its own thread at display rate, with one finger to orbit and two to zoom, cascaded shadows, bloom, Rapier
  physics and the engine HUD showing frame rate, draw calls and triangles.
- **Verified on a real device** for the first time - a Xiaomi M2012K11AG (Snapdragon 870, Adreno 650,
  Android 11), where the core reports `Adreno (TM) 650 (IntegratedGpu, Vulkan)`:
  - offscreen smoke test: physics settles the ball at y=0.60, 3 draws, 5292 triangles, 667 ms including
    adapter start-up;
  - live viewport: 1080x1951 with 4x MSAA, shadows and bloom at about 48 fps, 19 draws, 8,092 triangles.
  Touch was not exercised by automation: this phone blocks `adb shell input` event injection.
- **macOS, on two machines.** On an Apple M1 (13.4) with no .NET SDK or Rust toolchain installed, the dylib
  CI publishes was driven by a small C harness against the C ABI: `Apple M1 (IntegratedGpu, Metal)` renders
  the PBR, shadow, SSAO and tone mapping path correctly. On a MacBook Pro 16" 2019 (15.2, Core i9) the whole
  thing was built from source: the Rust core in 2m09s, then **64 Rust tests, 55 binding tests, 11 converter
  tests and all 12 DemoGraphics scenes**, all passing on `AMD Radeon Pro 555X (DiscreteGpu, Metal)` - which
  also confirms the high performance preference picks the discrete GPU over the Intel one.
  Metal has **no timestamp queries** on either machine, so `GpuTimeMs` stays 0 there, and the MSAA ceiling is
  per adapter (8 on the Radeon, 4 on the M1) - both already reported by `Renderer.Capabilities`.
- **The macOS dylib was not relocatable**: rustc left the build path as its install name, so anything linking
  the shipped binary looked for it under `/Users/runner`. CI now runs `install_name_tool -id @rpath/...` on
  both macOS artifacts.

## 2026-09-30 - DemoGraphics, debug views and GPU timing (0.7.0)

- **DemoGraphics** (`samples/DemoGraphics`): a graphics bench rather than a slideshow. Eleven scenes
  (water and sky, a 24 hour clock, a forest, a neon city, a material museum, lighting, shadows, a physical
  camera, particles, physics and animation) behind five modes: Gallery, Laboratory, Benchmark, Inspect and
  Sandbox. Scenes declare their parameters as data, so the control sheet, the presets and the capture
  sidecar all read one list. One shared weather state drives every scene: raising the wind moves the water,
  the trees and the smoke together.
- **Benchmark and capture**: fixed camera paths per scene, warm-up then measurement, 1% lows, percentiles
  and stutter counts, exported as JSON and CSV with the adapter, driver and internal resolution in the
  header. A capture writes a PNG plus a sidecar holding the scene, preset, parameters, weather, render
  settings and frame stats.
- **`DemoGraphics --check`** builds and renders every scene offscreen, compiling every custom shader in both
  render paths, and exits non-zero on failure - a smoke test that needs no window.
- **Library: debug views** (`RendererOptions.DebugView`). Base colour, world normal, roughness, metallic,
  occlusion, emissive, depth, lighting only, shadow mask and UVs, in forward and deferred. Exposure, tone
  mapping, bloom and the camera effects are bypassed while a view is on so the values arrive unchanged.
  `RendererOptions.Wireframe` forces line polygons for any material.
- **Library: measurement.** `FrameStats.GpuTimeMs` from timestamp queries (read back without stalling, `0`
  where unsupported), plus `Renderer.Capabilities` and `Renderer.AdapterDriver`: backend, device type,
  vendor and device ids, limits, maximum MSAA, compressed texture families and float filtering. ABI 8.
- **UI** (`frontend-design`): an instrument, not a brochure. DIN panel labels, monospaced numerals, square
  corners, and colour used as a scale - cyan measured and in budget, amber live, violet inspection, crimson
  over budget. The signature is the frame time ribbon under the viewport: one column per frame, coloured by
  the budget it fits, with the 1% low and stutter count beside it.

## 2026-09-24 - Point light shadows and an editor redesign (0.6.0)

- **Point lights cast shadows**: six cube faces per light, selected per pixel from the major axis of the
  light to fragment vector. Shadow layers are now allocated on demand (8 by default, up to 16) so a cube
  map costs memory only in scenes that use one. GPU tests in Rust and .NET check that a cube shadows a
  floor and that the shadow disappears when `CastShadow` is off; the ThreeGallery shadows sample gained a
  circling lantern.
- **ThreeEditor redesign** (`frontend-design`): warm graphite chrome that does not tint the viewport,
  axis colour (X red, Y green, Z blue) wherever an axis is actually meant - transform fields, the origin
  marker in the scene and the viewport readout - and one amber for "selected" or "running". Numbers are
  monospaced. New in the UI: hierarchy filter, per row visibility toggles, right click menu, collapsible
  inspector sections, geometry fields named for the shape, snapping to 0.25 m while dragging, render
  toggles on the command bar, and a viewport readout drawn with the engine's own HUD overlay.

## 2026-09-21 - Phase 7: scene editor and plugins / Fase 7: editor scene dan plugin (0.5.0)

- **Scene documents** (`ThreeNet.Scenes.SceneDocument`): a serialisable description of a scene - geometries
  (primitives or model files), textures, materials, a node tree with lights, cameras and physics, and
  environment settings. `Build(scene)` creates everything and reports missing assets instead of throwing;
  JSON save / load keeps asset paths relative to the file.
- **ThreeEditor** (`apps/ThreeEditor`): scene tree, viewport (picking and ground-plane dragging through
  `InteractionManager`, orbit camera, editor grid), live inspector for transform, geometry, material,
  light, camera and physics, undo / redo (100 steps), duplicate, reparent, model import, screenshots,
  and a play mode that steps physics and restores the scene on stop.
- **Plugin system** (`ThreeNet.Plugins`): `IThreeNetPlugin` implementations are discovered in a folder and
  loaded into collectible `AssemblyLoadContext`s; they register commands (shown in the editor's Plugins
  menu) and importers for their own file formats. Example: `samples/ThreePlugin.Sample` (scatter boxes,
  ring of lights, `.points` importer), built into the editor's `plugins` folder.
- New doc: `docs/editor.md`. Phase 7 is complete; every roadmap phase now has working code.

## 2026-09-17 - 0.4.1 / 0.4.2: Android verified on an emulator

- The 0.4.0 Android binaries needed `libc++_shared.so`, so the CI emulator run failed with
  `DllNotFoundException`. `rust/.cargo/config.toml` now links libc++ and libc++abi statically for Android
  targets; the core only depends on system libraries (libc, libm, libdl, libandroid, libaaudio).
- The CI emulator then ran the sample end to end: `THREENET_OK adapter: SwiftShader Device (Subzero)
  (Cpu, Vulkan) ABI 7 ... ball rests at y=0.60, draws 3, triangles 5292` - rendering, physics and the HUD
  all work on Android.
- 0.4.1 published `ThreeNet`, `ThreeNet.Native` (win-x64, linux-x64, osx-arm64, osx-x64, android-arm64,
  android-x64, ios-arm64, iossimulator-arm64, browser-wasm) and `ThreeNet.Avalonia`.
- 0.4.2: the Rust crate version follows the packages, so `ThreeNetRuntime.NativeVersion` no longer reports 0.1.0.

## 2026-09-17 - Phase 5: multiplatform runtime / Fase 5: runtime multiplatform (0.4.0)

- Platform services became Cargo features (`basis`, `audio-output`, `gamepad`, `xr`) with stubs, so the C ABI
  is identical on every target; winit is left out on Android and Emscripten (hosts own the surface).
- **Android**: arm64 and x64 cores built with the NDK (API 26, AAudio) and packaged as
  `runtimes/android-*/native`; `samples/ThreeNet.Samples.Android` renders PBR + physics + HUD offscreen.
  Local emulator runs were blocked (the machine has no WHPX), so CI runs the sample on an emulator.
- **iOS**: `aarch64-apple-ios` / `-ios-sim` static libraries built on macOS CI, linked through
  `buildTransitive/ThreeNet.Native.targets` (`NativeReference`), P/Invokes bound to the main program.
- **Browser**: `wasm32-unknown-emscripten` static library (WebGL2 through wgpu's GLES backend), linked with
  `NativeFileReference` for `browser-wasm`.
- **macOS x64** cross build. `NativeRuntimeInfo` reports every RID. New doc: `docs/platforms.md`.
- Tests: Rust 33 unit + 29 integration, .NET 47, converter 11 - all passing locally.

## 2026-09-17 - Phase 6: extensions / Fase 6: ekstensi

- **Physics** (`Scene.Physics`, Rapier 0.35): dynamic / fixed / kinematic bodies on nodes, box / sphere / capsule /
  cylinder / triangle mesh / convex hull colliders with friction, restitution, density, sensors and collision
  groups; impulses, forces, velocities, teleport; raycasts; contact events; fixed / ball / hinge / slider
  joints; kinematic character controller (slide, slopes, auto-step, ground snap); fixed timestep sync.
- **Spatial audio** (`AudioEngine`): cpal output, software mixer with equal power panning, inverse distance
  attenuation, Doppler, air absorption and smoothed gains; WAV / OGG / MP3 / FLAC decoding (symphonia);
  node attached sounds and camera listener; offline rendering.
- **Networking** (`ThreeNet.Networking.NetworkSession`): UDP host / clients with relay, reliable ordered and
  unreliable messages, heartbeats and timeouts, node transform replication with snapshot interpolation.
- **XR**: OpenXR runtime / headset probe (dynamic loader), off-axis camera projection, `StereoRig` with
  side-by-side rendering. Headset sessions are not implemented yet.
- ThreeGallery: "Physics & spatial audio" sample. New doc: `docs/extensions.md`. **ABI 7.**

## 2026-09-17 - Phase 4: interactivity / Fase 4: interaktivitas

- **Node events** (`InteractionManager`): pointer enter/leave/down/up/move, click, double click and drag
  (camera plane, ground plane, events only) with bubbling to ancestors and `Handled`; built on raycasting,
  wired into `ThreeNetView` (drags suppress `OrbitController`) and usable with `AppWindow.Input`.
- **Native HUD** (`Scene.Overlay`): rounded panels with borders, images, text with the embedded Inter font
  (SIL OFL) or loaded TTF/OTF, anchors, parents, layers, scale; hit testing and buttons that block picking.
  Rendered by the Rust core after tone mapping (glyph atlas, one vertex buffer per frame).
- **Gamepads** (`Gamepads`): gilrs backend, stable slots, pressed/released edges, radial dead zone,
  triggers, rumble, connect/disconnect events, virtual pads.
- Motocross: gamepad controls; Rodin generated pine and oak trees, boulders and tyre stacks
  (`Node.SetShadowsRecursive` keeps distant trees out of the shadow maps).
- ThreeGallery: "Interaction & HUD" sample. New doc: `docs/interactivity.md`. **ABI 6.**

## 2026-09-17 - Phase 2 & 3 complete / Fase 2 & 3 selesai (0.3.0)

- **Custom shaders**: the uber shader is now modular (`common`, `material`, `forward`, `deferred_gbuffer`);
  `Scene.CreateShader` takes `user_vertex` / `user_surface` hooks in WGSL or GLSL (translated with naga),
  validates them on the CPU and supports hot reload (`Shader.Update`). Materials gained `Shader`, `Custom0`,
  `Custom1`.
- **Deferred renderer** (`RenderPath.Deferred`): G-buffer + fullscreen lighting pass, transparents forward,
  128 lights in both paths.
- **Depth of field** (bokeh) and **camera motion blur** on the HDR image, forward and deferred.
- **Animation**: clips with step / linear / cubic spline channels, players (speed, weight, loop), CPU
  skinning; imported from glTF and FBX or built in code (`AnimationClip`, `Scene.UpdateAnimations`).
- **FBX importer**: binary and ASCII, materials, textures, transform stack, skins, animation stacks;
  `Scene.LoadModel` picks the loader by extension.
- **KTX2 / Basis Universal**: raw, BC1-7, ETC2, ASTC and zstd/zlib supercompression; ETC1S and UASTC
  transcoded to BC7 / ETC2 / ASTC depending on the GPU, CPU decode fallback.
- **Texture streaming** (`LoadTextureAsync`, `Texture.State`, `SetStreamingBudget`, `FinishStreaming`) and
  **asset cache** (`LoadTextureCached`, `LoadModelCached`, `AssetStats`, `ClearAssetCache`).
- ThreeGallery: 5 new samples (custom shaders, deferred 100 lights, depth of field & motion blur, keyframe &
  skeletal animation, texture streaming & KTX2) - 18 in total. New doc: `docs/advanced-rendering.md`.
- **ABI 5.** The native build now compiles the Basis Universal C++ transcoder (needs a C++ toolchain).
- CI: 0.2.0 never reached NuGet because the Windows runner's WARP driver crashes in the shadow/SSAO GPU
  tests (they pass on real GPUs and on local WARP). Those tests now run as a non-blocking step on Windows;
  `THREENET_FALLBACK_ADAPTER=1` forces the software adapter to reproduce such issues.
- Tests: Rust 22 unit + 23 integration (deferred, effects, animation, FBX, KTX2/Basis incl. GPU render,
  streaming/cache), .NET 30.

## 2026-09-16 - Sample apps / Aplikasi contoh

- **Motocross** (`samples/ThreeNet.Samples.MotoCross`): procedural circuit with jumps, whoops and berms, analytic
  terrain, arcade suspension physics, dust particles, synthesised engine audio (winmm), lap timing, mini map,
  day/night presets with floodlights and headlight. Rider and bike are a Rodin (Hyper3D) GLB.
- **Home Complex CAD Viewer** (`apps/HomeComplexCad`): "Griya Nusantara Residence" with 12 houses (3 furnished show
  units with kitchen, bathrooms, bedrooms, playroom, family room, private pool), shops, clubhouse pool, park,
  sports court, street lamps and text signs; first person / third person / fly cameras with floor and wall
  collision; location menu; continuous time of day; land & building information for the building in view.
  Furniture, cars, trees and lamps generated with Rodin and instanced with `Node.Clone`.
- Library: `Node.Clone` (`tn_node_clone`), `Node.Light` getter (`tn_node_get_light`); **ABI 3**.
- Rodin MCP server registered for the project (`rodin.mcp.json` stays local and is git ignored).

## 2026-09-16 - Phase 2: shadows & SSAO / Bayangan & SSAO

- **Shadow maps**: cascaded shadow maps for directional lights (1-4 cascades, sphere fit with texel snapping
  so shadows do not shimmer), one perspective map per spot light, 8 layers per frame in a `Depth32Float`
  texture array. PCF filtering with a comparison sampler (`ShadowSoftness` 0-3), depth + normal offset bias
  per light (`ShadowBias`, `ShadowNormalBias`, `ShadowStrength`), off screen casters are collected before
  frustum culling, and every mesh node has `CastShadow` / `ReceiveShadow`.
- **SSAO**: view normal + linear depth prepass, half resolution hemisphere kernel (up to 32 samples, tiled
  4x4 noise), depth aware separable blur. Applied to ambient and IBL, and to direct light scaled by
  `SsaoDirectStrength`.
- `RendererOptions`: `Shadows`, `ShadowMapSize`, `ShadowDistance`, `ShadowCascades`, `ShadowSoftness`,
  `Ssao`, `SsaoRadius`, `SsaoIntensity`, `SsaoBias`, `SsaoSamples`, `SsaoDirectStrength`;
  `FrameStats` gained `ShadowLayers` and `ShadowDrawCalls`. **ABI bumped to 2.**
- ThreeGallery: new "Shadows & SSAO" sample (sweeping sun, spot light, pillars).
- ThreeAppGen converter: `renderer.shadowMap.enabled`, `light.castShadow`, `mesh.castShadow` /
  `receiveShadow` now convert instead of being reported as unsupported.
- Tests: 14 Rust (4 new GPU tests for cascade fitting, directional/spot shadows and SSAO), 19 .NET
  binding, 11 fast converter tests.

## 2026-09-16 - First release / Rilis pertama (0.1.0)

- Published to NuGet: `ThreeNet`, `ThreeNet.Native` (win-x64, linux-x64, osx-arm64) and `ThreeNet.Avalonia` 0.1.0,
  with symbol packages. Source moved into `DotNetVibeCoderz/Vibe_Graphics/ThreeNet`.
- GitHub Actions (`.github/workflows/threenet.yml`): native core built and tested on Windows, Linux and macOS,
  .NET tests, multi-RID pack, publish with the `NUGET_API_KEY` secret (`--skip-duplicate`; bump `VersionPrefix`
  to release again).
- Screenshots added to the README and docs.
- Fixed: ThreeAppGen crashed when sending a chat message (transcript is now an `ObservableCollection`);
  the last project reopens with its main file in the editor; dark syntax highlighting palette in both apps.

## 2026-09-15 - Three.js converter / Konverter Three.js

- ThreeAppGen: **Tools > Convert Three.js project...** page (source folder, target Desktop/Web/Mobile,
  destination defaulting to `Documents/ThreeNet/<Name>`, progress bar, live log, open in ThreeAppGen /
  open folder / view report).
- Conversion pipeline: analyser → static scene inventory → solution scaffold (Core + hosts) → asset copy →
  deterministic baseline → LLM translation → `dotnet build` → auto-fix rounds with compiler diagnostics →
  fallback to baseline → `CONVERSION_REPORT.md`.
- `ThreeJsCompat` helpers generated into converted projects: Euler XYZ, sRGB colours, safe asset loading and
  real Three.js geometries (TorusKnot, Tetra/Octa/Icosahedron, Circle, Ring, Capsule, Lathe).
- Azure OpenAI support and reasoning model settings (no temperature, `max_completion_tokens`) in the kernel factory.
- Sample input `samples/threejs/crystal-garden` and `tests/ThreeAppGen.Tests` (analyser, extractor, parsers,
  end-to-end baseline builds for all targets, opt-in real LLM conversion).
- Verified: real Azure `gpt-5-mini` conversion of the sample compiled on the first try.

## 2026-09-13 - Applications / Aplikasi

- **ThreeAppGen**: VSCode-like layout (explorer, AvaloniaEdit editor with highlighting and toggleable line
  numbers, resizable/hideable chat panel with model picker, image attachments, Ctrl+Enter, clear thread,
  logs panel, status bar), menu and toolbar (New Blank/Template, Open project/file, Close, Go to line,
  Roslyn Format, Build, Run, Deploy, Exit), Settings dialog persisted in `app.config`.
- Jack - The Code Bender on Semantic Kernel 1.80 with OpenAI, Claude (Anthropic SDK), Gemini and Ollama, plus
  kernel functions: project files, build, NuGet, Tavily search, web scraping, math, date/time, system info,
  Three.Net API reference and templates.
- 8 project templates: blank, spinning cube, solar system, procedural terrain, runner game, particle lab,
  bouncing ball simulator, Avalonia product viewer.
- **ThreeGallery**: 12 samples with embedded live source, stats HUD, orbit controls, picking, screenshots.
- `ThreeNet.Avalonia`: `ThreeNetView` (offscreen GPU + BGRA readback) and `OrbitController`.

## 2026-09-13 - Library / Library

- Rust core: wgpu 30 forward renderer (PBR/Phong/Lambert/Basic uber shader, up to 64 lights, MSAA, frustum
  culling), HDR + bloom + ACES/Reinhard/Filmic, textures with GPU mipmaps, scene graph arena, primitives,
  glTF/OBJ loaders, raycasting, winit window host, C ABI (`ffi.rs`).
- .NET binding: `Scene`, `Node`, `Geometry`, `Material`, `Texture`, `Light`, `Camera`, `Renderer`,
  `AppWindow`, input, raycasting; native library resolver; ABI version check.
- Fixed: Vulkan loader crash on Windows (DX12 default, `WGPU_BACKEND` override), WGSL reserved word,
  dangling renderer pointer handed to .NET, STA/any-thread event loop for .NET hosts, recursive struct defaults.
- Tests: 9 Rust (including offscreen GPU render), 17 .NET.

## Known limitations / Keterbatasan

- GPU rendering is verified on Windows hardware; Linux and macOS run the test suites in CI.
- Android, iOS and browser cores are built and packaged but not yet run on real devices / browsers
  (the Android emulator run happens in CI).
- OpenXR headset sessions are not implemented (runtime probe and stereo cameras are).
- Point lights do not cast shadows yet; skinning runs on the CPU (see PLAN.md).

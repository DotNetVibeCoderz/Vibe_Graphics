# Three.Net

**Native multiplatform 3D for .NET** - a Rust (wgpu) rendering core with a Three.js style C# API.
**3D native multiplatform untuk .NET** - inti rendering Rust (wgpu) dengan API C# bergaya Three.js.

Made by **Gravicode Studios**, led by **Kang Fadhil**.
Dibuat oleh **Gravicode Studios**, dipimpin **Kang Fadhil**.

![ThreeGallery - bloom and tone mapping](docs/images/gallery-bloom.png)

## Screenshots / Tangkapan layar

| ThreeGallery - primitives | ThreeGallery - PBR sweep |
|---|---|
| ![Primitives](docs/images/gallery-primitives.png) | ![PBR sweep](docs/images/gallery-pbr.png) |
| **ThreeAppGen - editor + Jack** | **ThreeAppGen - Three.js converter** |
| ![ThreeAppGen](docs/images/appgen-main.png) | ![Converter](docs/images/appgen-converter.png) |
| **Converted Three.js app (desktop)** | **Hello Cube sample** |
| ![Converted Crystal Garden](docs/images/converted-crystal-garden.png) | ![Hello Cube](docs/images/hello-cube.png) |
| **Shadow maps + SSAO** | **Motocross - High Sunset (PCSS, God Rays, POM, Decals)** |
| ![Shadows and SSAO](docs/images/gallery-shadows.png) | ![Motocross High Sunset](docs/images/moto-rodin.png) |
| **Motocross - Ultra (SSGI + Hybrid GPU Ray Tracing)** | **Motocross - Planar Reflection Pond & Procedural Instancing** |
| ![Motocross Ultra](docs/images/moto-graphics-ultra.png) | ![Motocross Planar Pond](docs/images/moto-planar-pond.png) |
| **Motocross - Mobile Preset (FSR 1.0 + FXAA)** | **ThreeEditor - scene editor** |
| ![Motocross Mobile FSR](docs/images/moto-mobile-fsr.png) | ![ThreeEditor](docs/images/editor.png) |
| **DemoGraphics - inspect bench** | **DemoGraphics - dawn coast** |
| ![DemoGraphics inspect](docs/images/demographics-inspect.png) | ![DemoGraphics](docs/images/demographics-coast.png) |
| **DemoGraphics - benchmark results** | **Interaction & HUD** |
| ![DemoGraphics benchmark](docs/images/demographics-benchmark.png) | ![Interaction and HUD](docs/images/gallery-interaction-hud.png) |
| **Physics & spatial audio** | **Custom WGSL / GLSL shaders** |
| ![Physics](docs/images/gallery-physics.png) | ![Custom shaders](docs/images/gallery-custom-shaders.png) |
| **Deferred renderer - 100 lights** | **Home Complex CAD - estate** |
| ![Deferred lights](docs/images/gallery-deferred-lights.png) | ![Estate](docs/images/cad-estate.png) |
| **Home Complex CAD - show unit interior** | |
| ![Interior](docs/images/cad-interior.png) | |

---

## English

### What is in this repository

| Part | Path | Status |
|---|---|---|
| Native core (Rust, wgpu 30): forward + deferred renderer, scene graph, PBR (clearcoat, sheen, transmission, iridescence, anisotropy, height/displacement + parallax occlusion mapping, translucency, subsurface scattering, baked lightmaps), screen-space projected decals, custom WGSL/GLSL shaders, cascaded/spot/point shadow maps with PCSS contact-hardening soft shadows, SSAO, real-time SSGI, volumetric lighting/fog (god rays), SSR + local box-projected reflection probes + real-time planar reflections, procedural GPU instancing (Poisson/clustered scatter with instanced shadows & prepass), CPU raytraced lightmap baker, GPU compute BVH ray tracing (shadows, reflections, GI, hybrid, path tracing), DoF + motion blur + chromatic aberration + LUT + bloom + tone mapping, MSAA / FXAA / SMAA / TAA, FSR 1.0 & temporal TAAU upscaling, Hi-Z occlusion culling, procedural sky, keyframe/skeletal animation with morph targets (CPU or GPU skinned), compute pipelines, light probes, thirteen model formats plus Draco and Meshopt, KTX2/Basis textures, texture streaming + asset cache, raycasting, windowing with pointer lock, native HUD overlay, gamepads, Rapier physics, spatial audio, OpenXR probe and headset sessions (D3D12 / Vulkan), C ABI | `rust/threenet-core` | working, tested |
| .NET 10 binding (`ThreeNet`): scene, node events, HUD, gamepads, physics, audio, UDP networking, stereo, water / fire / particle effects (`ThreeNet.Effects`) | `src/ThreeNet` | working, tested |
| Native packaging (`ThreeNet.Native`) | `src/ThreeNet.Native` | builds the Rust core automatically |
| Avalonia control + orbit controls (`ThreeNet.Avalonia`) | `src/ThreeNet.Avalonia` | working |
| **ThreeEditor** - scene editor with inspector, play mode and plugins | `apps/ThreeEditor` | working |
| **ThreeGallery** - sample gallery with live source | `apps/ThreeGallery` | 20 samples |
| **ThreeAppGen** - AI code editor (Jack - The Code Bender) + Three.js converter | `apps/ThreeAppGen` | working |
| **Home Complex CAD Viewer** - housing estate explorer (interiors, day/night, land & building info) | `apps/HomeComplexCad` | working |
| **DemoGraphics** - graphics bench: gallery, laboratory, benchmark, inspector and sandbox | `samples/DemoGraphics` | 15 scenes |
| Samples | `samples/` | Hello Cube, **Motocross** game, Android smoke test, example plugin, Three.js demo project |
| Tests | `tests/`, `rust/threenet-core/tests` | Rust, .NET and converter tests |

### Requirements

- .NET SDK 10
- Rust 1.88+ (`rustup`), used automatically by the build
- A GPU with DirectX 12 (Windows), Metal (macOS) or Vulkan (Linux)

### Quick start

```bash
# build everything (the Rust core is compiled by src/ThreeNet.Native)
dotnet build ThreeNet.slnx

# run a native window sample
dotnet run --project samples/ThreeNet.Samples.HelloCube

# run the sample gallery
dotnet run --project apps/ThreeGallery

# run the graphics bench (15 scenes, benchmark, debug views)
dotnet run --project samples/DemoGraphics

# run the scene editor
dotnet run --project apps/ThreeEditor

# run the app generator
dotnet run --project apps/ThreeAppGen
```

```csharp
using System.Numerics;
using ThreeNet;

using Scene scene = new();
Node cube = scene.AddMesh(scene.CreateBoxGeometry(), scene.CreateMaterial(MaterialOptions.Pbr(Colors.Orange, 0.1f, 0.4f)));
Node sun = scene.AddLight(Light.Directional(Vector3.One, 3f));
sun.Position = new Vector3(4, 6, 4);
sun.LookAt(Vector3.Zero);
Node camera = scene.AddCamera(Camera.Perspective(55f.ToRadians()), new Vector3(0, 2, 6));
camera.LookAt(Vector3.Zero);

AppWindow window = new(WindowOptions.Default with { Title = "Hello Three.Net" });
float t = 0;
window.Render += (renderer, dt) =>
{
    cube.EulerAngles = new Vector3(0, t += dt, 0);
    renderer.Render(scene, camera);
};
window.Run();
```

### Converting a Three.js project

ThreeAppGen can turn a Three.js web project into a Three.Net solution for **desktop**, **web** or **mobile**:
`Tools > Convert Three.js project...` (or the **Convert Three.js** toolbar button). A static pass maps the
scene deterministically, the LLM translates behaviour, and the result is compiled and auto-fixed. See
[docs/threejs-conversion.md](docs/threejs-conversion.md).

### Documentation

Everything is in [`docs/`](docs/README.md): getting started, architecture, API reference, advanced rendering
(custom shaders, deferred, animation, FBX, KTX2, streaming), interactivity (node events, HUD, gamepads),
extensions (physics, audio, networking, XR), platforms (Android, iOS, browser), the native core,
ThreeGallery, ThreeAppGen and the Three.js converter. Every model importer and what each one actually
reads - with the limits worth knowing before you hit them - is in
[docs/formats.md](docs/formats.md). The roadmap is in [PLAN.md](PLAN.md) and the development log in
[Progress.md](Progress.md).

---

## Bahasa Indonesia

### Isi repository

| Bagian | Lokasi | Status |
|---|---|---|
| Inti native (Rust, wgpu 30): renderer forward + deferred, scene graph, PBR (clearcoat, sheen, transmission, iridescence, anisotropy, height/displacement + parallax occlusion mapping, translucency, subsurface scattering, lightmap), decal proyeksi screen-space, shader kustom WGSL/GLSL, shadow map dengan PCSS soft shadow, SSAO, SSGI real-time, volumetric lighting/fog (god rays), SSR + local box-projected reflection probe + planar reflections real-time, procedural GPU instancing (scatter Poisson/clustered lengkap dengan instanced shadow & prepass), lightmap baker raytraced, GPU compute BVH ray tracing (shadows, reflections, GI, hybrid, path tracing), DoF + motion blur + chromatic aberration + LUT + bloom + tone mapping, MSAA / FXAA / SMAA / TAA, upscaling FSR 1.0 & temporal TAAU, Hi-Z occlusion culling, langit prosedural, animasi keyframe/skeletal dengan morph target (skinning CPU atau GPU), compute pipeline, light probe, tiga belas format model plus Draco dan Meshopt, tekstur KTX2/Basis, streaming tekstur + cache aset, raycasting, window dengan pointer lock, HUD overlay native, gamepad, fisika Rapier, audio spasial, probe OpenXR dan sesi headset (D3D12 / Vulkan), C ABI | `rust/threenet-core` | berjalan, teruji |
| Binding .NET 10 (`ThreeNet`): scene, event node, HUD, gamepad, fisika, audio, jaringan UDP, stereo | `src/ThreeNet` | berjalan, teruji |
| Paket native (`ThreeNet.Native`) | `src/ThreeNet.Native` | otomatis mem-build inti Rust |
| Control Avalonia + orbit controls (`ThreeNet.Avalonia`) | `src/ThreeNet.Avalonia` | berjalan |
| **ThreeEditor** - editor scene dengan inspector, mode play dan plugin | `apps/ThreeEditor` | berjalan |
| **ThreeGallery** - galeri contoh beserta kode sumbernya | `apps/ThreeGallery` | 20 contoh |
| **ThreeAppGen** - editor kode AI (Jack - The Code Bender) + konverter Three.js | `apps/ThreeAppGen` | berjalan |
| **Home Complex CAD Viewer** - penjelajah kompleks perumahan (interior, siang/malam, info tanah & bangunan) | `apps/HomeComplexCad` | berjalan |
| **DemoGraphics** - bengkel grafis: galeri, laboratorium, benchmark, inspektur dan sandbox | `samples/DemoGraphics` | 15 scene |
| Contoh | `samples/` | Hello Cube, game **Motocross**, uji Android, contoh plugin, project demo Three.js |
| Test | `tests/`, `rust/threenet-core/tests` | test Rust, .NET dan konverter |

### Kebutuhan

- .NET SDK 10
- Rust 1.88+ (`rustup`), dipakai otomatis saat build
- GPU dengan DirectX 12 (Windows), Metal (macOS) atau Vulkan (Linux)

### Mulai cepat

```bash
dotnet build ThreeNet.slnx                                  # build semua (inti Rust ikut di-build)
dotnet run --project samples/ThreeNet.Samples.HelloCube     # contoh jendela native
dotnet run --project apps/ThreeGallery                      # galeri contoh
dotnet run --project samples/DemoGraphics                   # bengkel grafis (15 scene, benchmark, debug view)
dotnet run --project apps/ThreeAppGen                       # app generator
```

### Konversi project Three.js

ThreeAppGen dapat mengubah project web Three.js menjadi solusi Three.Net untuk **desktop**, **web** atau
**mobile**: menu `Tools > Convert Three.js project...` (atau tombol **Convert Three.js** di toolbar). Tahap
statis memetakan scene secara deterministik, LLM menerjemahkan perilaku, lalu hasilnya di-compile dan
diperbaiki otomatis. Lihat [docs/threejs-conversion.md](docs/threejs-conversion.md).

### Dokumentasi

Semua ada di [`docs/`](docs/README.md), termasuk rendering lanjutan (shader kustom, deferred, animasi, FBX,
KTX2, streaming) di [docs/advanced-rendering.md](docs/advanced-rendering.md). Daftar semua importer model
beserta batasannya ada di [docs/formats.md](docs/formats.md). Roadmap ada di [PLAN.md](PLAN.md) dan catatan
progres di [Progress.md](Progress.md).

---

License: MIT. Three.Net - Gravicode Studios, led by Kang Fadhil.

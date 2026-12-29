# Sample apps / Aplikasi contoh

Two larger applications that show Three.Net in a realistic setting. Both are Avalonia 12 apps hosting a
`ThreeNetView`, and both use cascaded shadows, SSAO, bloom, PBR materials and procedurally generated textures.
Detailed 3D assets were generated with **Rodin (Hyper3D)** through the `rodin` MCP server and ship as GLB files.

Dua aplikasi yang lebih besar untuk menunjukkan Three.Net dalam skenario nyata. Keduanya aplikasi Avalonia 12
dengan `ThreeNetView`, memakai bayangan bertingkat (CSM), SSAO, bloom, material PBR dan tekstur prosedural.
Aset 3D detail dibuat dengan **Rodin (Hyper3D)** lewat MCP server `rodin` dan disertakan sebagai file GLB.

Made by Gravicode Studios, led by Kang Fadhil.

---

## Three.Net Motocross (`samples/ThreeNet.Samples.MotoCross`)

![Motocross - High Sunset](images/moto-rodin.png)
![Motocross - Planar Reflection Pond & Procedural Instancing](images/moto-planar-pond.png)
![Motocross - Ultra SSGI & Ray Tracing](images/moto-graphics-ultra.png)
![Motocross - Mobile FSR 1.0](images/moto-mobile-fsr.png)

```bash
dotnet run --project samples/ThreeNet.Samples.MotoCross
# headless screenshot capture / tangkapan layar headless
dotnet run --project samples/ThreeNet.Samples.MotoCross -- --capture out.png --preset high --time sunset --camera pond
```

| Feature | Implementation |
|---|---|
| Circuit | Closed Catmull-Rom loop resampled per metre; kickers, tables, a double, rollers and whoops; banked berms (`Game/Track.cs`) |
| Terrain & PBR | Analytic height field + carved trackside pond basin + coarse landscape mesh + fine track ribbon (`TerrainField`, `WorldBuilder`), **Image Flare** seamless dirt & grass photo textures with derived height maps (**Parallax Occlusion Mapping** on dirt ruts, **Vertex Displacement** on grass hills), `TextureTools.PackMetallicRoughness` PBR maps |
| Procedural Instancing | **7,071 GPU-instanced natural objects** across `103` frustum-culled spatial chunks (`Scene.AddProceduralInstances` / `ProceduralInstancer`): 4,800 clustered 7-blade grass tufts, 950 golden scrub clusters, 1,100 Poisson-disk shoreline/shoulder stones, and 420 outer valley pines with randomized yaw, tilt, non-uniform scale and instanced shadows |
| Planar Reflections & Decals | Calm trackside mirror pond with real-time **`Node.PlanarReflection`** (re-renders mirrored scene so off-screen trees, clouds, start arch and pit wall reflect vividly in the water), plus **Image Flare** chevron & tire-skid `Scene.AddDecal` projections and SSR + local `ReflectionProbe` puddles |
| Rider, bike & track props | Rodin GLBs (`rider-bike`, `pine-tree`, `oak-tree`, `boulder`, `tire-stack`) + **Blender 5.2** GLBs (`start-arch`, `pit-tent`, `feather-flag`, reproducible via `tools/blender/motocross-assets.py`) with **Translucency & Subsurface Scattering** on canopy roofs, flags and foliage, clearcoat + anisotropy on the bike |
| Lighting & Baking | HDR `SkyMode.Procedural`, **PCSS contact-hardening soft shadows**, **Volumetric god rays**, **SSGI**, **Hybrid GPU compute ray tracing**, **CPU raytraced lightmap** baked onto the paddock pit wall (`Scene.BakeLightmap`), and spherical-harmonic `LightProbe` |
| Presets & Post-FX | Live **Graphics panel (`G`)** + presets (`Mobile FSR 1.0`, `Balanced`, `High`, `Ultra`): Planar Reflections toggle, MSAA / FXAA / SMAA / TAA, **FSR 1.0 & Temporal TAAU upscaling**, **Hi-Z occlusion culling**, warm motorsport **Color LUT**, bloom, vignette, film grain, chromatic aberration, DoF, toggleable motion blur |
| Physics & Sound | Two contact points, suspension, surface dependent grip, slides, air control, landing impacts (`BikePhysics`), dust/roost particles, real-time `winmm` waveOut engine synth (Windows) |
| Race | Ordered checkpoints, 3 laps, best lap, air time, mini map, countdown, **Mirror pond** camera (`C`) |

Controls / kontrol: **W/↑** gas · **S/↓** rem · **A/D** belok · **←/→** kontrol di udara · **Space** hop ·
**C** kamera · **T** waktu · **G** panel grafis · **R** ulang · **Backspace** respawn · **H** bantuan.

## Griya Nusantara Residence – Home Complex CAD Viewer (`apps/HomeComplexCad`)

![Estate](images/cad-estate.png)
![Interior](images/cad-interior.png)

```bash
dotnet run --project apps/HomeComplexCad
# start at a place and time / mulai di lokasi dan jam tertentu
dotnet run --project apps/HomeComplexCad -- --location "Ruang Bermain" --group Edelweis --hour 20 --mode fp
```

| Area | Contents |
|---|---|
| Estate | Entrance gate with lit sign and guard post, tree lined boulevard, two streets with lane markings, sidewalks, kerbs, 24 street lamps, street and direction signs rendered from text |
| Houses | 12 lots: single and two storey, gable or flat roofs with solar panels, walls with real window/door openings, glazing, cladding, fence, carport with a car, garden, house numbers |
| Show units | Dahlia (type 90), Edelweis (type 165, 2 floors, stairs), Flamboyan (type 200 with private pool): living and family rooms, kitchen with island, bathrooms, master/guest bedrooms, kids' playroom, room lights |
| Facilities | Shop row (lit signage), clubhouse with 18 × 8 m pool and kids' pool, park with pond, bridge, gazebo and playground, sports court |
| Camera | First person (walks, follows floors and stairs, stops at walls), third person avatar, free fly; smooth flights to locations |
| Time of day | Sun path from sunrise to night, colour temperature, sky and ambient, fog; lamps, room lights, windows and signs switch on after dusk; auto cycle |
| Information | Land and building data for whatever you look at or click: type, block, status, price, land/building area, lot size, rooms, certificate, facing, power, water, construction and features |

Rodin assets: `sofa`, `bed`, `kitchen-island`, `car`, `tree`, `street-lamp`. Each GLB is imported once into a
hidden prototype and placed with `Node.Clone`, so instances share GPU buffers and textures.

Aset Rodin diimpor sekali ke prototipe tersembunyi lalu ditempatkan dengan `Node.Clone`, sehingga semua instance
berbagi buffer GPU dan tekstur yang sama.

## Library additions made for these apps / Tambahan library

- `Node.Clone(parent)` / `tn_node_clone`: deep copies a subtree sharing geometry, materials and textures.
- `Node.Light` getter / `tn_node_get_light`: read back a node's light to toggle it.
- ABI version 3.

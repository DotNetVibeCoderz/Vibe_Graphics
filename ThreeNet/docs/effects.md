# Water, fire and particles / Air, api dan partikel

`ThreeNet.Effects` holds the three effects that are more than a material: **water** that is actually
simulated, **fire** that is actually a volume, and a **particle system** with the knobs an effect needs. Each
one is a small class you drive from your own update loop, and the WGSL behind it is public, so you can copy a
shader, change the part you want and hand it back.

`ThreeNet.Effects` berisi tiga efek yang lebih dari sekadar material: **air** yang benar-benar disimulasikan,
**api** yang benar-benar volume, dan **sistem partikel** dengan kendali yang dibutuhkan sebuah efek. Semua
WGSL-nya publik, jadi bisa disalin dan diubah sesuai kebutuhan.

Made by Gravicode Studios, led by Kang Fadhil.

| Scene in DemoGraphics | What it shows |
|---|---|
| `WAT` Water simulation | Ripples, caustics, sky reflection, floating things |
| `FIR` Volumetric fire | A ray marched flame, embers, smoke, a guttering light |
| `VFX` Particle laboratory | Emitter shapes, curl noise, attractors, colour over life |

---

## Water

```csharp
using ThreeNet.Effects;

WaterSurface water = new(scene, center: Vector3.Zero, size: 12f, floorHeight: -1.6f)
{
    Style = WaterStyle.Pool,
    SunDirection = sunDirection,
};

// Anything under the water takes the floor shader, and so catches caustics.
Material tiles = water.AddFloor(MaterialOptions.Pbr(Colors.White, 0f, 0.55f) with { BaseColorMap = checker });

// Each frame:
water.Update(deltaSeconds);
boat.Position = boat.Position with { Y = water.HeightAt(boat.Position.X, boat.Position.Z) };
```

**What is simulated.** A height field, stepped with the 2D wave equation - two numbers per cell, height and
vertical velocity:

```text
velocity += c² ∇²h;   velocity *= damping;   height += velocity
```

This is the model from Evan Wallace's WebGL Water, by way of
[jeantimex/threejs-water](https://github.com/jeantimex/threejs-water). It buys the things a sum of sine waves
cannot do: a ripple **spreads** from where it started, **reflects** off the walls, **interferes** with
another ripple and **dies away**. A drop pushed in at one corner arrives at the far wall a moment later and
comes back.

The field runs on the CPU, at `WaterSimulation.StepRate` fixed steps a second, and is published as an
`Rgba32Float` texture - R height, G velocity, B and A the x and z of the normal, the same layout the
reference uses. A 128×128 field is ~16k cells and costs well under a millisecond. Keeping it on the CPU is
also what makes `HeightAt` and `NormalAt` possible, which is what makes a boat bob.

**What the surface shader does.** The mesh is lifted by the height field in `user_vertex`; the normal comes
from the same field in `user_surface`, with two scrolling noise fields adding chop the grid is too coarse to
hold. Then:

- **Fresnel** against water's own reflectance: nearly clear face on, nearly a mirror at a glancing angle.
- **Reflection** from `sky_color(reflect(...))`, the same function the sky pass uses, so a lake mirrors the
  sky actually overhead - including the sun, the clouds and, at night, the moon.
- **Absorption** by Beer-Lambert along the path to the bottom, so shallow water keeps its own colour and
  deep water loses everything but the blue. This is also what makes the water go clear at the edge.
- **Foam** where the surface is steep and along the shore, where the bottom comes up to meet it.

**Caustics.** The floor shader walks a sunbeam *backwards*: from the floor fragment up to where the ray
crossed the surface, bends it there with Snell's law, follows it back down, and compares the area one pixel
covers before and after with `dpdx`/`dpdy`. Where the waves act as a lens the patch shrinks and the same
light lands in a smaller place - the bright web on the bottom of a pool. That is the differential area method
the reference uses, evaluated from the receiving side.

| Type | What it is for |
|---|---|
| `WaterSimulation` | The field on its own: `AddDrop`, `Step`, `SampleHeight`, `SampleNormal`, `RainRate`, `Damping` |
| `WaterSurface` | Simulation + mesh + material + caustics, wired together |
| `WaterStyle` | `Pool`, `Lake`, `Ocean`, or your own colours, absorption, foam and caustics |
| `EffectShaders.Water`, `.WaterFloor`, `.HeightField` | The WGSL, to copy or to read |

```csharp
water.Splash(hit.Point, radius: 0.26f, strength: 0.11f);  // a stone goes in
water.Simulation.RainRate = 160f;                         // it starts raining
water.Simulation.Damping = 0.9985f;                       // the swell holds longer
```

---

## Open water: seas, breaking waves and rivers / Air terbuka: laut, ombak pecah, dan sungai

![A barrel and a rapid](images/open-water.jpg)

`WaterSurface` is a pool: a fixed square with one height per place. These types are for everything larger, and
they share one rule: **the CPU and the shader evaluate the same water from the same numbers**, so whatever
floats, floats on what the player sees. The tests compare the two on a real GPU.

`WaterSurface` adalah kolam: kotak tetap dengan satu ketinggian per titik. Tipe-tipe di bawah ini untuk air yang
lebih luas, dengan satu aturan: **CPU dan shader menghitung air yang sama dari angka yang sama**, sehingga benda
yang mengapung selalu berada di permukaan yang terlihat.

| Type | What it is for |
|---|---|
| `OceanWaves` | Up to 8 peaked wave trains. `FromWind` makes a swell plus wind chop; `HeightAt`, `NormalAt`, `Sample` answer on the CPU |
| `OceanSurface` | The sea: a grid that follows the camera, fine underfoot and coarse at the horizon |
| `BreakingWave`, `BreakingWaveSurface` | One wave that stands up, throws a lip and closes: a profile swept along the crest, so it **can** overhang |
| `FlowSurface` | A river: a ribbon through cross sections, with a flow map for speed, depth, roughness and foam |
| `WaterInteraction` | The patch around the player that wakes, splashes and foam live in; scrolls with them |
| `WaterDetail` | One tiling texture with everything too small for the mesh: ripple slopes, caustics, foam |
| `WaterFloor` | The sand and reef under the sea, or the stones of a river bed, seen through the water |
| `OpenWaterStyle` | `TropicalSea`, `MountainRiver`, `MuddyRiver`, `BlackWater`, or your own |
| `SkyBaker` | Paints an equirectangular sky (sun, clouds, stars) for reflections and ambient light in one go |

**The sea**

```csharp
OceanWaves waves = OceanWaves.FromWind(
    swellDirection: new Vector2(0.1f, 1f), swellHeight: 0.8f, swellLength: 62f,
    windDirection: new Vector2(0.7f, 0.6f), windSpeed: 5f);
OceanSurface sea = new(scene, waves) { Style = OpenWaterStyle.TropicalSea, BottomDepth = 8f };

// Each frame:
sea.Interaction.Push(boat.X, boat.Z, radius: 0.8f, strength: -1.2f);   // a wake
sea.Interaction.AddFoam(boat.X, boat.Z, radius: 0.6f, amount: 0.4f);
sea.Update(deltaSeconds, camera.Position, focus: boat);
float y = sea.HeightAt(boat.X, boat.Z);
```

**A wave to ride.** The profile has sixteen control points, from the flat water behind the wave over the crest
(`CrestIndex`) and the lip (`LipIndex`) to the roof of the barrel (`CeilingIndex`) and the trough
(`TroughIndex`). A place on the wave is therefore *(distance along the crest, index)* rather than (x, z), and
`Evaluate` gives the position and both tangents there, under the lip as well.

```csharp
BreakingWave wave = new() { Height = 3.2f, NominalHeight = 3.2f, Peel = 1f };
BreakingWaveSurface surface = new(scene, sea, wave);

// Each frame, before sea.Update:
wave.CrestZ += 6.6f * deltaSeconds;    // the wave comes in
wave.BreakX += 7.4f * deltaSeconds;    // and breaks along its crest
surface.Update();
WavePoint feet = wave.Evaluate(riderAlong, riderIndex);
board.Position = feet.Position;        // feet.Normal points into the barrel under the lip
```

`BreakingWaveSurface` cuts an opening into the sea and fills it with its own mesh. The flat parts of that mesh are
shaded with the sea's own code, so no edge shows; if you change one shader, change the other.

**A river.** `sections` are evenly spaced cross sections; the callback describes the water at a row and a place
across (-1 to 1).

```csharp
FlowSurface river = new(scene, sections, rowSpacing: 4f, (row, across) =>
{
    bool rapid = row is > 40 and < 60;
    float middle = 1f - (across * across);
    return new FlowCell(Foam: rapid ? 0.7f : 0f, Speed: (rapid ? 5f : 2f) * middle, Waves: rapid ? 0.5f : 0.06f, Depth: 2.4f * middle);
}) { Style = OpenWaterStyle.MountainRiver };

river.Update(deltaSeconds, focus: raft);
float lift = river.WaveHeight(along, across);    // on top of the channel's own height
```

**What is too small for the mesh.** Ripples, foam and caustics come from one RGBA texture that every open water
shader reads as its base colour map. Without one, each surface makes the standard texture. Make it once and share it,
with your own drawing of foam if you have one (a grey map: how long foam survives at each place):

```csharp
byte[] pixels = WaterDetail.Build(512, foam);           // slow enough to do once: a wind spectrum by FFT
Texture detail = WaterDetail.Create(scene, 512, pixels);
OceanSurface sea = new(scene, waves, detail: detail) { Floor = WaterFloor.Reef };
```

**The bottom.** `OceanSurface.Floor` and `FlowSurface.Bed` show sand with patches of reef or stone, lit by caustics,
bent by the ripples and losing red first with depth. It is painted by the water's shader: it hides nothing and
nothing stands on it.

**Limits.** One breaking wave per sea. The bottom is only that painted floor: a fish or a rock under the surface is
not refracted. The wave's shape is a set of poses, not a fluid simulation, and rivers do not find their own
way downhill: the flow map says what the water does.

**On phones** pass `lean: true` to `OceanSurface` or `FlowSurface`, and `anisotropy: 1` to `WaterDetail.Create`: the same
waves with about half the texture reads. / **Di ponsel**, beri `lean: true` pada `OceanSurface` atau `FlowSurface`, dan
`anisotropy: 1` pada `WaterDetail.Create`: ombaknya sama, pembacaan teksturnya kira-kira separuh.

**Detail kecil.** Riak, buih, dan kaustik berasal dari satu tekstur RGBA (`WaterDetail`). Buat sekali, lalu pakai
bersama; peta buih buatan sendiri bisa dimasukkan lewat `Build`. `OceanSurface.Floor` dan `FlowSurface.Bed`
menampilkan dasar air: pasir, terumbu, atau batu, dengan warna merah yang hilang lebih dulu di kedalaman.

**Batasan.** Satu ombak pecah per laut. Dasar air hanya dilukis oleh shader: ikan atau batu di bawah permukaan
tidak dibiaskan. Bentuk ombak adalah
rangkaian pose, bukan simulasi fluida, dan sungai mengikuti peta arus yang diberikan.

---

## Fire

```csharp
FireEffect fire = new(scene, position: Vector3.Zero, size: new Vector3(1.1f, 1.8f, 1.1f))
{
    Style = FireStyle.Campfire,   // Torch, Candle, Magic
};

fire.Update(deltaSeconds);
light.Intensity = 14f * fire.Flicker;   // the room gutters with the flame
```

**A flame is a volume, not a picture.** The box is drawn front faces only; each fragment marches 24 steps
into it and asks a flame function for colour and density at every step. Because it is a volume it has depth,
it reads correctly from any angle, it does not turn to face you, and it needs no texture at all.

The technique is [THREE.Fire](https://github.com/typeWolffo/THREE.Fire) and the "real-time procedural
volumetric fire" work behind it:

- **Turbulence** - octaves of `|simplex noise|`, whose creases are what read as torn flame edges.
- **The noise field falls as the fire rises**, which is what makes the flame climb rather than shimmer.
- **An envelope** broad at the base and drawn to a point at the top, torn by the turbulence.
- **A temperature ramp** from white through yellow and orange to the red that is nearly smoke. The reference
  looks this up in a texture; here it is built in code, so a fire ships with nothing beside it.

The material is `AlphaMode.Additive` with no depth writing: fire is light, not paint, so it never darkens
what is behind it and never needs sorting against other flames.

A flame is not a light source. Put a `Light.Point` inside one and multiply its intensity by `fire.Flicker`,
which wanders the way a flame does - it eases towards a new target several times a second rather than
strobing.

| Knob | What it does |
|---|---|
| `Magnitude` | How far the turbulence tears the flame apart: low is a candle, high is a bonfire |
| `Speed` | How fast the flame climbs |
| `NoiseScale` | Size of the turbulence; larger numbers make a finer, busier flame |
| `Brightness` | Over 1 the flame blooms |
| `Tint` | Multiplied over the flame's own ramp - `FireStyle.Magic` is this and nothing else |

---

## Clouds

```csharp
CloudLayer clouds = new(scene, altitude: 1_200f, radius: 8_000f)
{
    Style = CloudStyle.FairWeather,          // Overcast, Storm
    SunDirection = toSun,                    // the same sun the scene uses
    Wind = new Vector2(9f, 3f),              // metres per second
};

clouds.Update(deltaSeconds, camera.WorldPosition);   // every frame
```

**A cloud deck is a slab of air, not a picture on the sky.** The layer is a sheet at the cloud base; each of
its fragments marches the view ray up through the slab above and asks a density function how much cloud is
there. Where there is some, a short second march toward the sun finds how much cloud the light came through
(Beer's law), which is what gives a cloud a bright side and a dark belly, and a forward scattering term lights
its edges when the sun is behind it.

- **Density** is layered value noise, cut off by `Coverage` and shaped by height: bases come in sharply, crowns
  taper away.
- **The sheet is real geometry** at a real height, so mountains hide the cloud behind them. Keep `Radius`
  inside the camera's far plane; the cloud thins to nothing over the outer third.
- **Fog.** Distance fog set for streets would paint a far-off deck one colour. The shader takes only
  `Haze` (a fraction) of the scene's fog.
- **Lighting is its own**: `SunColor` and `AmbientColor` in the style, not the scene's lights. A volume has no
  surface for them to fall on.

Limits: it is meant to be seen from below (keep `Altitude` above the camera), it casts no shadow, and every
pixel of sky pays for `Steps` samples - twelve is plenty on integrated graphics.

| Knob | What it does |
|---|---|
| `Coverage` | 0 is a clear sky, 1 a solid deck |
| `Density` | Extinction per metre: higher is thicker and darker underneath |
| `Thickness` | Depth of the layer, base to top |
| `FeatureSize` | Size of the largest billows, in metres |
| `Steps` | Samples per ray, 4..64: the cost of the effect |
| `Haze` | How much of the scene's distance fog reaches the cloud |

---

## Particles

```csharp
ParticleEffect embers = new(capacity: 2400)
{
    Shape = EmitterShape.Disc,
    Origin = new Vector3(0f, 0.3f, 0f),
    Rate = 260f,
    Lifetime = 2.2f,
    Gravity = new Vector3(0f, 1.1f, 0f),   // embers float before they cool
    Turbulence = 2.2f,
    StretchBySpeed = 0.05f,
};

Shader sprite = scene.CreateShader(EffectShaders.Particle);
Material material = scene.CreateMaterial(
    ParticleEffect.GlowMaterial(sprite, birth: new Vector3(1f, 0.6f, 0.2f), death: new Vector3(0.5f, 0.05f, 0f)));
Geometry geometry = embers.CreateGeometry(scene);
scene.AddMesh(geometry, material);

// Each frame: simulate, then rebuild the quads facing the camera.
embers.Update(deltaSeconds, totalSeconds);
embers.Upload(geometry, camera.WorldMatrix);
```

One system is one draw call. The simulation is the familiar emit-age-integrate-retire loop, with the parts
that make an effect look deliberate rather than sprayed - the vocabulary
[Three VFX](https://github.com/mustache-dev/Three-VFX) settled on:

| Feature | Property |
|---|---|
| Emitter shapes | `Shape`: `Point`, `Box`, `Sphere`, `Disc`, `Cone`, `Ring`, with `SurfaceOnly` |
| Radial launch | `Radial` - fire along the spawn offset, which is what an explosion does |
| Curl noise turbulence | `Turbulence`, `TurbulenceScale`, `TurbulenceSpeed` - divergence free, so particles swirl through it instead of piling up |
| Attractors | `Attractors`, up to four, each a point or a vortex, with a radius |
| Collision | `FloorHeight`, `Bounce` |
| Stretch by speed | `StretchBySpeed` - a fast particle becomes a streak along where it is going |
| Colour over life | `custom0` at birth, `custom1` at death, mixed by the particle's own age |
| Bursts | `Burst(count)` for an impact or a puff |

**How colour over life works without a vertex colour channel.** A vertex carries a position, a normal, a uv
and a tangent and nothing else, so the age (0 at birth, 1 at death) and a per particle random ride *in the
uv*: the quad corner is squeezed into the fraction 0.25..0.75 and the two bytes are added on as whole
numbers, which `float32` holds exactly. `EffectShaders.Sprite` unpacks them, and `Particle` and `Smoke` both
build on it.

Use `AlphaMode.Additive` (`GlowMaterial`) for anything that glows and `AlphaMode.Blend` (`SmokeMaterial`) for
anything that does not.

**Where this caps out.** Everything runs on the CPU and the geometry is re-uploaded every frame, which is
honest and portable but tops out in the low thousands per system, because every particle crosses the bus
twice every frame.

### On the GPU

`GpuParticleEffect` is the other half of that trade. Particle state lives in a storage buffer and a compute
kernel steps it and writes the billboard quads straight into the geometry's vertex buffer, so nothing passes
through system memory at all and the count can go up by two orders of magnitude.

```csharp
GpuParticleEffect sparks = new(scene, renderer, capacity: 200_000)
{
    Origin = new Vector3(0f, 1f, 0f),
    Direction = Vector3.UnitY,
    Speed = 3f,
    Gravity = new Vector3(0f, -2f, 0f),
};
scene.AddMesh(sparks.Geometry, scene.CreateMaterial(GpuParticleEffect.DefaultMaterial(colour)));

// Each frame, with the camera transform so the quads face it:
sparks.Update(renderer, scene, deltaSeconds, camera.WorldMatrix);
```

What it gives up is visibility. The CPU never learns where a particle went, so there is no picking, no
collision against the scene, and the node bounds are whatever `BoundsRadius` says rather than something that
follows the plume. Use `ParticleEffect` when the particles have to interact with anything and
`GpuParticleEffect` when there are simply a lot of them. It needs `Renderer.SupportsCompute`.

One trap worth repeating from the API docs: a kernel writing vertices has to declare the struct as scalars.
A vertex is 48 bytes, but WGSL aligns `vec3<f32>` to 16, so the struct that looks right has a stride of 64
and writes every quad after the first into the wrong place.

---

## Both kinds of fire, side by side

`FIR` and `VFX` in DemoGraphics make fire two different ways on purpose. The ray marched volume has depth and
reads right from any angle, but it cannot throw a spark across the yard. The billboards can, but a flat quad
cannot look like the inside of a flame. Real fires in `FIR` use both: a `FireEffect` for the flame, a
`ParticleEffect` for the embers and another for the smoke.

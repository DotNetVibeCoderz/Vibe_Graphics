# Shader graph (Blitz.Net.ShaderGraph)

`Blitz.Net.ShaderGraph` builds sprite materials from typed node graphs instead of hand-written WGSL. A graph compiles to readable WGSL that matches the `Material` contract of [Blitz.Net.Gpu](gpu.md): `fn material(input: MaterialInput) -> vec4<f32>`. A CPU evaluator runs the same graph per pixel, so previews, thumbnails and tests work without a GPU. The library is Native AOT safe: no reflection, and JSON uses System.Text.Json source generation.

![Shader graph demo](../images/demo-shadergraph.png)

*The `shadergraph` gallery demo: five graph-made materials on a sprite, with the generated `fn material` beside it. G switches to the CPU evaluator.*

![Shader Graph panel in the editor](../images/editor-shadergraph.png)

*The Shader Graph panel in the editor: node palette, canvas, a live preview of the selected node, properties, diagnostics and the WGSL.*

## Quick start

```csharp
using Blitz.Net.Gpu;
using Blitz.Net.ShaderGraph;

var g = new ShaderGraph("pulse");
var uv    = g.Add("input.uv");
var noise = g.Add("noise.value");
g.SetInput(noise, "Scale", 8);
g.Connect(uv, "UV", noise, "UV");
var tint  = g.Add("param.color", ("Name", "tint"), ("Default", "#5EE6D0FF"));
var glow  = g.Add("math.multiply");
g.Connect(noise, "Out", glow, "A");
g.Connect(tint, "Value", glow, "B");
var output = g.Add("output");
g.Connect(glow, "Out", output, "Emission");     // Color and Alpha default to the sprite

CompiledShader compiled = g.Compile();
if (!compiled.Success) foreach (var d in compiled.Diagnostics) Console.WriteLine(d); // "Error [node 3.Noise]: ..."
Console.WriteLine(compiled.Source);             // readable WGSL

using var gpu = GpuRenderBackend.CreateOrNull();
Material? material = gpu?.CreateMaterial(compiled); // compiles, creates, sets parameter defaults
material?.SetColor("tint", Color.Red);
batch.Draw(region, position, Color.White, material!);

// Save and load (.shadergraph.json)
File.WriteAllText("pulse.shadergraph.json", g.ToJson());
var back = ShaderGraph.FromJson(File.ReadAllText("pulse.shadergraph.json"));

// CPU preview (no GPU needed)
var eval = ShaderGraphEvaluator.Create(g);
eval.BaseTexture = sprite;
var thumb = new Texture2D(sprite.Width, sprite.Height);
eval.Render(thumb, thumb.Bounds, time: 1.5f);
```

Ready-made graphs live in `SampleGraphs`: `Dissolve()`, `Hologram()`, `Water()`, `Lava()` and `ToonOutline()`.

> If your code is itself in a `Blitz.Net.*` namespace, `ShaderGraph` resolves to the namespace. Add `using Graph = Blitz.Net.ShaderGraph.ShaderGraph;`.

## Key concepts

**Ports and types.** Ports carry `float`, `vec2`, `vec3`, `vec4`, `bool`, `texture` or `sampler`. Math nodes use `Dynamic` ports, which resolve to the widest numeric type among their inputs, so `Add(vec3, float)` is a vec3 add. The conversion rules are the same in WGSL and on the CPU:

| From → to | Result |
|---|---|
| float → vecN | splat: `vec3(x)` |
| vecN → float | `.x` |
| vec2 → vec3 / vec4 | `(x, y, 0)` / `(x, y, 0, 1)` |
| vec3 → vec4 | `(x, y, z, 1)` |
| vec4 → vec3, vec3/vec4 → vec2 | `.xyz`, `.xy` |
| bool ↔ number | `select(0, 1, b)`; `x > 0.5` |
| texture, sampler | only to the same type |

**Validation.** `graph.Validate()` and `Compile()` report errors with a node id and port:
- unknown kinds and bad port names;
- links that cannot convert, such as a texture into a math node;
- cycles, reported on every node in the cycle;
- a missing or duplicate Material Output;
- unconnected required inputs. These are errors when the node is used and warnings when it is not;
- bad or conflicting parameter names.

`compiled.ValidateWgsl()` then runs **naga**, which needs the blitz_gpu library but no GPU. It maps naga's "line N of the material source" back to the node that emitted that line.

**Code generation.**
- **Variables:** each used output becomes one `let <name>_<id>`, with a `// [id] Title` comment above it.
- **Deduplication:** identical expressions are emitted once.
- **Inlining:** literals, swizzles and plain inputs are inlined instead of getting their own `let`.
- **Helpers:** helper functions (`sg_*`) are emitted once, and only when used.
- **Literals:** scalar literals carry an `f` suffix (`8.0f`), because naga cannot const-evaluate calls such as `mix(0.0, 1.0, 0.5)` on abstract floats.

**Output contract.** The Material Output node takes these inputs:
- **Color** (straight RGB);
- **Alpha**;
- **Emission** (HDR RGB, may exceed 1).

The material returns `vec4(color * alpha + emission, alpha)`, which is premultiplied. Unconnected Color and Alpha use the tinted sprite, so an empty graph draws the plain sprite. Emission is added even where alpha is 0; mask it if you need to.

**Same math on the CPU.**
- Every node has a WGSL generator and a CPU evaluator side by side (`NodeDefinition.Emit` / `Eval`), and each WGSL helper has a twin in `ShaderMath`.
- Noise hashes use integer PCG (`sg_pcg`), so value, gradient and Voronoi noise agree bit for bit up to the final float math.
- `GpuParityTests` render every sample graph on the GPU and on the CPU and require at most 2% of pixels to differ by more than 6 of 255.

### Node library

| Category | Nodes (kind) |
|---|---|
| Input | UV `input.uv`, Time `input.time`, Vertex Color `input.vertexColor`, Screen Position `input.screen`, Sprite Texture `texture.base`, Texture Slot `input.texture`, Sampler `input.sampler`, Sample Texture `texture.sample`, parameters `param.float` / `param.color` / `param.vec2`, constants `const.float` / `const.vec2` / `const.vec3` / `const.color` |
| Math | add, subtract, multiply, divide, min, max, pow, lerp, smoothstep, step, clamp, saturate, sin, cos, fract, floor, abs, one-minus, negate, dot, length, normalize, remap, split, combine, compare, branch |
| Noise | `noise.value`, `noise.gradient`, `noise.voronoi` (distance and cell value) |
| Color | `color.hsv` (HSV shift), `color.saturation`, `color.contrast`, `color.posterize`, `color.ramp` (gradient, up to 8 stops) |
| UV | `uv.tilingOffset`, `uv.rotate`, `uv.polar`, `uv.twirl`, `uv.flipbook` |
| Effect | `effect.dissolve` (edge emission), `effect.outline` (from alpha), `effect.distortion` |
| Output | `output` (Color, Alpha, Emission) |

Add your own kinds with `NodeLibrary.Register(new NodeDefinition { Kind, Title, Category, Inputs, Outputs, Emit, Eval })`.

### Editor panel

`tools/Blitz.Net.Editor.ShaderGraph` registers the **Shader Graph** panel (`ShaderGraphEditor.Register()`, id `shadergraph`). It has:
- a searchable node palette;
- the shared `GraphCanvas`. Right-click adds or deletes nodes, links are type-checked, and Delete removes the selection;
- a live CPU preview of the material, or of the selected node's first output;
- property and inline-value editors;
- diagnostics: click one to select its node, and errors also badge the node;
- the generated WGSL;
- sample graphs, New, Open, Save (`.shadergraph.json`) and Auto layout;
- undo and redo (Ctrl+Z / Ctrl+Y).

The editor plugin is JIT-only (Avalonia). Screenshot: `Blitz.Net.Editor --screenshot out.png --panel shadergraph`.

## API overview

| Type | Purpose |
|---|---|
| `ShaderGraph` | Nodes, links, `Add`, `Connect`, `Disconnect`, `Remove`, `SetInput`, `SetProperty`, `Validate`, `Compile`, `ToJson`/`FromJson`, `Clone`, `Changed` |
| `GraphNode`, `GraphLink` | A node (id, kind, position, properties, inline input values) and a link |
| `NodeLibrary`, `NodeDefinition`, `PortDef`, `PropertyDef` | The node kinds; register your own |
| `PortType`, `PortTypes` | Types, conversion rules (WGSL and CPU), literals |
| `CompiledShader` | `Source`, `MaterialFunction`, `Descriptor` (`MaterialDescriptor`), `Parameters`, `LineToNode`, `Diagnostics`, `ValidateWgsl()` |
| `WgslCompiler`, `WgslLibrary`, `ShaderMath` | Code generator, WGSL helpers, their CPU twins |
| `ShaderGraphEvaluator` | CPU preview: `Create(graph, previewNode?)`, `Evaluate`, `Render`, `BaseTexture`, `Textures`, `Parameters` |
| `ShaderGraphMaterials` | `gpu.CreateMaterial(graph or compiled)`, `material.SetParameter(...)` |
| `ShaderGraphJson` | `Serialize`, `Deserialize`, `Load`, `Save` (format version 1) |
| `SampleGraphs` | Dissolve, Hologram, Water, Lava, Toon Outline, `Layout(graph)` |

## Performance notes

- **Compiling** is a few hundred microseconds for the sample graphs. Validating with naga takes about 1 ms. Compile once and cache the `Material`.
- **On the GPU** the generated code is plain arithmetic plus one texture fetch per sample node. The outline node does 9 base fetches.
- **The CPU evaluator** allocates nothing per pixel. It walks a flat instruction list over `Vector4` slots, which is fast enough for 128×128 previews at 15 fps. It is single-threaded; create one evaluator per thread.

## Limitations

- Materials apply to sprites only, not to shapes or text (see [gpu.md](gpu.md)).
- `sample_base` (Sprite Texture, Outline, Distortion) wraps inside the sprite's region, so give outlined sprites transparent padding.
- Hard cuts (step, posterize, dissolve) can flip at exact ties between GPU and CPU float math. Sin, cos and atan2 differ in the last bits. The CPU preview is a close match, not a bit-exact one.
- There are no custom-code nodes and no sub-graphs yet. The editor has no per-node thumbnails: select a node to preview it.
- The browser has no GPU path, so it shows the CPU preview only.

---
Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

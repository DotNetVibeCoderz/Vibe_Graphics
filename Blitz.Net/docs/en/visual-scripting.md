# Visual scripting

Blitz.Net visual scripting is a blueprint-style node graph language for game logic. A graph lives in a `*.bvs.json` file and is made of event nodes that start flows, exec (flow) links that decide what runs next, and data links that carry typed values. The same file can run in two ways:

- **Interpreted** by `VisualScriptNode`, in the editor, in play mode and in shipped games. The graph is compiled once to a flat instruction list, and the steady state allocates nothing.
- **Compiled to C#** by a Roslyn source generator, which emits one `Node` subclass per graph. This path suits Native AOT builds.

Both paths run on the same machine and produce identical traces; the tests check this frame by frame.

![The gallery demo: a turret, a pressure plate and two doors, all driven by graphs. The panel lights up nodes and links as the interpreter runs them](../images/vscript-demo.png)

| Package | What it contains |
|---|---|
| `Blitz.Net.VisualScripting` | The runtime (AOT-safe), the graph model and validator, and the source generator in `analyzers/dotnet/cs`, plus the MSBuild glue in `buildTransitive` |
| `Blitz.Net.VisualScripting.Physics` | The optional *On Body Entered/Exited* events for `CollisionObject2D`/`Area2D`. The core runtime does not reference physics. |
| `Blitz.Net.Editor.VisualScripting` | The editor's **Visual Script** panel (JIT only, like the rest of the editor) |

## Quick start

**Interpret a file:**

```csharp
using Blitz.Net.VisualScripting;

var doc = VsRuntime.LoadFile("scripts/turret.bvs.json");
var turret = new VisualScriptNode(doc) { Position = new Vector2(200, 150) };
scene.Root.AddChild(turret);            // OnReady / OnUpdate events start when the node is ready
```

**Reference a graph by name.** Scenes save `VisualScriptNode` as its type name plus a graph path, with no reflection:

```csharp
VsRuntime.RegisterGraph("vs/bullet", VsRuntime.LoadFile("scripts/bullet.bvs.json"));
VsRuntime.RegisterScene("bullet", PackedScene.Pack(bulletPrefab)); // for Spawn Scene nodes
var node = new VisualScriptNode { GraphPath = "vs/bullet" };        // or an asset path resolved through Game.Assets
```

**Build a graph in code.** `VsBuilder` produces the same data as a file:

```csharp
var b = new VsBuilder("Spinner");
var update = b.Node("event.update", 0, 0);
var rotate = b.Node("scene.set_rotation", 220, 0);
var time = b.Node("time.total", 0, 120);
b.Exec(update, rotate).Link(time, "seconds", rotate, "rotation");
File.WriteAllText("spinner.bvs.json", VsRuntime.Serialize(b.Document));
```

**Compile to C# (AOT).** Reference the package. Every `**/*.bvs.json` in the project becomes an `AdditionalFile`, and `turret.bvs.json` turns into the class `$(RootNamespace).VisualScripts.TurretGraph`:

```csharp
var turret = new MyGame.VisualScripts.TurretGraph();   // a CompiledVisualScript : Node2D
turret.VarRange = 300;                                 // graph variables become typed properties
```

Generated classes also register themselves with `NodeRegistry` under their class name, so scenes can contain them. Set `<BlitzVisualScriptCompile>false</BlitzVisualScriptCompile>` to ship interpreted only, or `<BlitzVisualScriptNamespace>` to pick the namespace. Inside this repository, reference the generator project with `OutputItemType="Analyzer" ReferenceOutputAssembly="false"` and import `src/Blitz.Net.VisualScripting/buildTransitive/Blitz.Net.VisualScripting.props`, as `tests/Blitz.Net.VisualScripting.Tests` does.

## Key concepts

### The file format

```json
{
  "format": "blitz.visualscript", "version": 1, "name": "Turret", "seed": 1,
  "variables": [ { "name": "range", "type": "float", "value": "240" } ],
  "graph": {
    "nodes": [ { "id": "u", "type": "event.update", "x": 0, "y": 0 },
               { "id": "br", "type": "flow.branch", "x": 220, "y": 0, "inputs": { "cond": "true" } } ],
    "links": [ { "from": "u", "fromPin": "then", "to": "br", "toPin": "exec" } ],
    "comments": [ { "id": "c1", "text": "Aim and fire", "x": 0, "y": -60, "w": 300, "h": 40 } ],
    "groups": [ { "id": "g1", "title": "Fire control", "nodes": [ "br" ], "color": "#FFC400" } ]
  },
  "functions": [ { "name": "Fib", "inputs": [ { "name": "n", "type": "int" } ],
                   "outputs": [ { "name": "r", "type": "int" } ], "graph": { "nodes": [], "links": [] } } ]
}
```

- **Literals.** Literals (variable values, unconnected inputs in `inputs`, node settings in `props`) are invariant strings. Numbers and booleans are accepted too.
  - Scalars: `true`, `42`, `1.5`.
  - Vectors: `3,4`.
  - Colors: `#RRGGBB` or `#RRGGBBAA`.
  - Lists: `a;b;c`.
  - Node references: a path relative to Self, or `$self` / `$parent`.
- **Serialization.** JSON goes through System.Text.Json source generation (`VsRuntime.Parse/Serialize/LoadFile/SaveFile`).

### Types and conversions

Pins and variables are typed: `bool`, `int`, `float`, `string`, `vector2`, `color`, `node`, `entity`, `any`, and lists `list<T>`. Exec pins have type `exec`.

| From → To | Rule |
|---|---|
| Same type, `list<T>` → `list<any>` | Identity |
| `int` → `float`, anything → `string`, anything → `any` | Implicit (shown as a hint on the link) |
| `any` → `T`, `list<any>` → `list<T>` | Dynamic: checked at run time; a mismatch gives the default value |
| Anything else (for example `float` → `int`) | Validation error: use a node such as *To Int* |

### Validation

`VsRuntime.Compile(doc)` (or `GraphCompiler.Compile` with any `IVsSignatureProvider`) never throws for bad graphs. It returns diagnostics with a code, a severity, and the function, node id and pin they belong to.

| Code | Meaning |
|---|---|
| BVS001 | Unknown node type |
| BVS002 | Duplicate or empty node id |
| BVS003 | Link to a missing node or pin |
| BVS004 | Type mismatch, or an exec pin linked to a data pin |
| BVS005 | An exec output or a data input with more than one link |
| BVS006 | Required input not connected |
| BVS007 | Invalid literal |
| BVS008 | Data cycle between pure nodes |
| BVS009 | Node in the wrong place (an event or delay inside a function, an entry node outside one) |
| BVS010 | Unknown variable or function |
| BVS011 | Invalid variable declaration |
| BVS012 | Function without exactly one entry node |
| BVS100, BVS101 | Warnings: a node that never runs, or a signal without a name |

Running a graph with errors throws `VsCompileException`, which carries the compilation.

### Execution model

- **Instructions.** Event and impure nodes become *instructions* in file order. Each exec output stores its target as `pc << 8 | entryPin`.
- **Pure nodes.** Nodes without exec pins (math, getters) are evaluated *on demand*. Before an instruction runs, the pure nodes it depends on are evaluated in a fixed order: a depth-first walk of its inputs in pin order. As in Unreal blueprints, a pure node runs again for every instruction that reads it.
- **Return stack.** *Sequence* and the loops ask to be re-entered when the flow they started ends (`ReturnHere`). The machine keeps a fixed 256-entry return stack.
- **Coroutines.** *Delay* and *Wait Frames* suspend the current flow into a pooled *fiber*, which keeps its return stack, and resume it on a later frame.
  - Each activation is independent: a delay started every frame gives many concurrent fibers.
  - A fiber never resumes on the frame that created it.
- **Frame order.** In `OnUpdate`, due fibers resume first, then the update events (*On Update*, *On Input*, *On Timer*) run in file order. *On Fixed Update* runs in `OnFixedUpdate`.
- **Signals.** *Emit Signal* raises *On Signal* in the scripts on a node, both the node itself and its direct script children. *Broadcast Signal* does the same for every node of a group.
- **Engine events.** Engine modules raise named events through `VisualScriptBase.RaiseEvent(key, value)`.
- **Self.** `SelfPath` (default `"."`) chooses the node the script controls. `".."` lets a script child drive its parent.

### Functions

A function is a sub-graph with one *Function Entry* (whose outputs are the inputs) and any number of *Return* nodes. *Call Function* nodes call it from the event graph or from other functions, and recursion is allowed up to 64 levels.

Functions run to completion, so latent nodes are not allowed inside them. Each call gets fresh slots and node state, so a *Do Once* inside a function resets on every call.

### Live debugging

```csharp
var dbg = script.EnableDebugging();
dbg.SetBreakpoint("fire");            // node id (instructions only)
dbg.Paused += d => Console.WriteLine($"paused at {d.PausedNodeId}");
// … the game ticks; when paused, the script stops dispatching events …
foreach (var pin in dbg.CapturePins("fire")) Console.WriteLine($"{pin.Pin} = {pin.Value}");
dbg.StepOver();                       // or dbg.Continue(); both take effect on the next update
```

- **What it tracks.**
  - `CurrentNodeId` is the node being executed.
  - `NodeCounts` (per instruction) and `LinkCounts` (per exec link) only grow. The editor and the gallery compare them between frames to light up flowing links.
- **Pin values.** At a breakpoint, the paused node's inputs are evaluated for the inspector, unless a random node feeds them, so debugging never shifts the random sequence.

### Custom nodes

Register descriptors and delegates. Nothing uses reflection:

```csharp
VsNodeRegistry.Register(new VsNodeDefinition(
    new VsNodeInfo("game.heal", "Heal", "Game", "Adds health to the player.", VsNodeKind.Impure),
    s => s.ExecIn().In("amount", VsType.Int, "10").ExecOut(),
    static (ref VsContext c) => { Player.Health += c.I(0); return 0; }));   // return the exec output to fire
```

`VsContext` gives typed inputs (`B/I/F/V/C/S/N/L`), outputs (`OutF`…), per-node `State(k)`, `ReturnHere`, `WaitSeconds`, `Self`, `Input`, `Random` and `EventArg`.

Custom nodes are interpreted only. The source generator knows the built-in nodes, so a graph that uses custom nodes is skipped with warning **BVSG002** and still runs through `VisualScriptNode`.

### Physics events (optional)

```csharp
Blitz.Net.VisualScripting.Physics.VsPhysics.Register();
```

This adds *On Body Entered* and *On Body Exited* (output `other: node`). It also adds a binder that forwards `CollisionObject2D.BodyEntered/BodyExited` from the script's Self, or from its parent, to the script.

### The editor panel

![The Visual Script panel paused on a breakpoint: conversion hints on links, the pin inspector and the sandbox output](../images/editor-visualscript.png)

**View › Visual Script** (panel id `visualscript`) edits `.bvs.json` files.

- **Opening graphs.** The picker lists the project's graphs plus the bundled examples.
- **Canvas.**
  - The canvas is the reusable `GraphCanvas` from `Blitz.Net.Editor.Tools`, so it supports pan and zoom and has a minimap.
  - Right-click opens a searchable add-node menu by category. Variables and functions appear in it as *Get / Set / Call* entries.
  - Drag from a pin to connect. Links are type-coloured, and conversions show a hint such as `int → float`.
  - *Comment* adds a comment box, and *Group* frames the selection.
- **Side lists.** The left side lists the graphs (the event graph and the functions, with + to add one) and the variables (name, type, initial value).
- **Inspector.** The right-side inspector edits node settings and literal inputs.
- **Problems.** The problems list jumps to the node, and errors are also drawn under the nodes.
- **Undo.** Every edit is a snapshot command on the SDK's `UndoStack` (Ctrl+Z / Ctrl+Y). Ctrl+S saves.
- **Debugging.**
  - *Simulate* runs the graph in a sandbox scene with a moving "player" node in group `player`. While the editor is in play mode, the panel instead attaches to the play-mode script whose `GraphPath` or document name matches.
  - Click the dot in a node's top-left corner (or press F9) to toggle a breakpoint.
  - A hit pauses play mode and shows *PAUSED AT* with the pin values. *Continue* and *Step* (F10) resume.
  - Active nodes glow amber and flowing links light up.

Make a screenshot with `Blitz.Net.Editor --screenshot out.png --panel vscript`.

## Node reference

| Category | Nodes (type ids) |
|---|---|
| Events | `event.ready`, `event.update` (delta), `event.fixed_update`, `event.input` (action; pressed/released/down), `event.timer` (interval, repeat; count), `event.signal` (name; arg), `event.body_entered`/`event.body_exited` (physics adapter) |
| Flow | `flow.branch`, `flow.sequence` (count), `flow.for` (first..last inclusive), `flow.while` (max iterations, default 10000), `flow.foreach`, `flow.gate` (enter/open/close/toggle), `flow.do_once` (+reset), `flow.flip_flop`, `flow.delay`, `flow.wait_frames`, `flow.switch_int`, `flow.switch_string` (cases) |
| Math & logic | `math.add/sub/mul/div` (float, int, vector2), `math.mod`, `math.scale`, `math.compare` (lt, le, gt, ge, eq, ne over float, int, string, bool), `math.min/max/clamp/lerp`, `math.unary` (abs, sin, cos, sqrt, floor, ceil, round, sign, negate), `math.atan2`, `math.to_int`, `math.random_float/random_int` (seeded `FastRandom`), `logic.and/or/xor/not/select` |
| Vector, string, color, list | `vec.make/break/length/normalize/distance/dot/lerp/angle/from_angle`, `string.concat`, `color.make/lerp`, `list.get/count/add/clear` |
| Input & time | `input.axis`, `input.down`, `input.mouse`, `time.total` |
| Scene | `scene.self`, `scene.get_/set_position` (local/global), `get_/set_rotation`, `get_/set_scale`, `get_/set_visible`, `scene.move`, `scene.look_at`, `scene.find_node` (path, cached), `scene.find_in_group` (cached), `scene.is_valid`, `scene.spawn` (PackedScene), `scene.queue_free`, `scene.play_animation`, `scene.play_sound` (`IVsAudio`), `scene.emit_signal`, `scene.broadcast`, `debug.print` |
| Variables & functions | `var.get`, `var.set`, `function.entry`, `function.return`, `function.call` |

## API overview

| API | Purpose |
|---|---|
| `VsDocument`, `VsGraphDef`, `VsNodeDef`, `VsLinkDef`, `VsVariableDef`, `VsFunctionDef`, `VsCommentDef`, `VsGroupDef` | The file model |
| `VsRuntime` | `Parse`/`Serialize`/`LoadFile`/`SaveFile`/`Clone`, `Compile`/`Validate`, `GetProgram` (cached per document), `RegisterGraph`/`RegisterScene`, `Audio`, `AddBinder` |
| `VsBuilder` | Builds documents in code (`Var`, `Node`, `Lit`, `Link`, `Exec`, `Chain`, `Comment`, `Group`, `BeginFunction`) |
| `GraphCompiler`, `VsCompilation`, `VsDiagnostic`, `VsProgramIR`, `VsOp` | Validation and lowering (shared with the generator) |
| `VsType`, `VsKind`, `VsConversions`, `VsLiteral`, `VsValue`, `VsList` | Types, conversion rules, literals and boxing-free values |
| `VisualScriptBase` | Shared machine: `RaiseEvent`, `EmitSignal`, `SelfPath`, `InputOverride`, `Audio`, `Trace`, `Printed`, `TryGetVariable`/`TrySetVariable`, `EnableDebugging` |
| `VisualScriptNode` | The interpreter (`Document`, `GraphPath`, `Seed`, `Program`, `CapturePins`) |
| `CompiledVisualScript` | Base class of generated scripts |
| `VsDebugger` | Breakpoints, `StepOver`, `Continue`, `BreakNext`, `NodeCounts`, `LinkCounts`, `CurrentNodeId`, `CapturePins` |
| `INodeDefinition`, `VsNodeDefinition`, `VsNodeRegistry`, `VsContext`, `VsNodeSignature` | Custom nodes |
| `IVsAudio`, `IVsBinder` | Hooks the game wires up (sound, engine events) |

## Performance notes

- **Allocation-free steady state.** Each instance owns a `VsValue[]` slot frame, node state and variables; the program (bound delegates, flow tables) is shared. Flows use a fixed return stack, coroutine fibers are pooled, and node lookups (`find_node`, `find_in_group`) are cached. A test runs a graph with loops, branches, delays, vector math, `find_in_group`, `look_at` and variables for 600 frames and checks that the script adds zero bytes on top of the bare scene tree.
  - Exceptions: nodes that create strings (*Concat*, *Print* of non-strings), *Spawn*, and *Broadcast* (the tree returns a group array) allocate by nature.
- **Fast values.** `VsValue` stores numbers, vectors, colors and entities inline (no boxing). The interpreter calls one delegate per node, chosen when the graph is bound, so operators and types are resolved once, not per frame.
- **Compiled graphs.** Generated graphs use typed fields and a `switch` per instruction, with no delegates and no `VsValue` except for `any` pins. Function calls use stack-allocated frame structs.
- **Debugging cost.** Debug counters cost one array increment per node and per link, and only while a debugger is attached.

## Limitations

- **Generator coverage.** The generator compiles built-in nodes only. Graphs with custom nodes are skipped (BVSG002) and must be interpreted.
- **Function breakpoints.** Breakpoints work only in the event graph, not inside functions.
- **Events while paused.** Events raised while a script is paused at a breakpoint are dropped. A breakpoint inside a nested signal dispatch pauses only that nested flow.
- **Shared list literals.** List literals in pin inputs are shared by all instances of a graph. Use list *variables*, which are per instance, for mutable lists.
- **`$parent` in compiled graphs.** Compiled graphs read `$parent` live, while the interpreter resolves it when the script starts. They differ only if the script is reparented while running.
- **Asset browser.** The asset browser does not list `.bvs.json` files yet, because it has no extension point for new asset kinds. Open graphs from the panel's picker instead.
- **Platforms.** The editor panel is JIT only, like the editor. The runtime is AOT- and trimming-safe and runs in the browser.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

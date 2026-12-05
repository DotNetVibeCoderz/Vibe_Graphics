# Editor

The Blitz.Net Editor is a desktop scene editor built on Avalonia. It opens a folder as a project, edits `*.scene.json` scenes and prefabs with undo and redo, runs the scene in a Game view, and includes a CPU profiler, a frame debugger and a C# console. Everything it adds is reachable from plugins through `Blitz.Net.Editor.Sdk`.

![The editor: scene tree, viewport with the move gizmo on the selected sprite, inspector and console](../images/editor-main.png)

> **Not Native AOT.** The editor (`tools/Blitz.Net.Editor`) and its SDK (`tools/Blitz.Net.Editor.Sdk`) are JIT applications: they use Roslyn scripting and load plugins at runtime. Games stay AOT-safe. Scenes are plain JSON read by the core's reflection-free `PackedScene`.

## Quick start

```bash
dotnet run --project tools/Blitz.Net.Editor                               # opens the sample project
dotnet run --project tools/Blitz.Net.Editor -- --project path/to/my-game  # opens your folder
```

A project is any folder. An optional `blitz.project.json` adds settings:

```json
{
  "name": "My Game",
  "mainScene": "scenes/main.scene.json",
  "width": 640, "height": 360,
  "clearColor": "#1B1838FF",
  "gameProject": "src/MyGame/MyGame.csproj"
}
```

Load an editor-made scene in a game:

```csharp
using Blitz.Net.Editor.Nodes;

// TileMapNode, LightNode2D and LightingEnvironment2D are core nodes and load without the SDK.
// EditorNodes.Register() is only needed for old scenes that still use the obsolete SDK type names.
Assets.AddDirectory("content");
Scene = new SceneTree(Assets.Load<PackedScene>("scenes/main.scene.json").Instantiate(Assets));
```

## The window

| Area | Default panels |
|---|---|
| Left | **Scene** (node tree), **Assets** (asset browser) |
| Centre | **Scene** (the viewport, with document tabs), **Game** (play mode) |
| Right | **Inspector** |
| Bottom | **Console**, **Profiler**, **Frame debugger** |

- **Docking.** Drag a tab onto another area, or right-click it and choose *Move to*. The chevron on an area collapses it: side areas shrink to a rail with vertical tabs, the bottom area to its tab strip. Splitters resize areas. The layout is saved to `%APPDATA%/Blitz.Net/Editor/layout.json` (`~/.config/...` on Linux and macOS). *View › Reset layout* restores the defaults.
- **Command bar.** Tool buttons (select, move, rotate, scale), a snapping toggle with grid size, *+ Node*, the Play/Pause/Step/Stop transport, Undo/Redo, and the hot-reload toggle.
- **Status bar.** Shows the mode (EDIT, PLAYING or PAUSED). While the game runs, the whole bar turns amber and the Game view gets an amber "LIVE" frame, so play mode cannot be mistaken for editing.
- **About** (the bolt button, or *Help › About*) shows the credit: *Made by Gravicode Studios, led by Kang Fadhil · Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil*.

### Keyboard shortcuts

| Keys | Action |
|---|---|
| Ctrl+S / Ctrl+Shift+S | Save / Save as |
| Ctrl+N / Ctrl+O | New scene / Open scene |
| Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) | Undo / Redo |
| Q / W / E / R | Select / Move / Rotate / Scale tool |
| F | Frame the selection (or the whole scene) |
| Delete | Delete the selection |
| Ctrl+D | Duplicate |
| Ctrl+A | Select all |
| F2 or double-click | Rename in the scene tree |
| F5 / F6 / F7 / Shift+F5 | Play / Pause / Step one frame / Stop |
| Middle drag, or Space + drag | Pan the viewport |
| Mouse wheel | Zoom at the cursor |

Single-key shortcuts are ignored while you type in a text box, and while the running Game view has focus (the game receives those keys instead).

## Key concepts

### Scene editing

- **Viewport.** The viewport is a `BlitzView` hosting an editor `Game` whose camera is the editor camera. The edited scene is *drawn but never updated*, so gameplay code does not run while you edit. It shows a grid, the world axes, the game's screen rectangle, icons for lights and cameras, and HUD-style selection brackets.
- **Tools.** Click to select. Shift or Ctrl toggles a node in the selection. Dragging on empty space box-selects. Dragging a selected node moves it.
  - Move (W) has X and Y arrows plus a free centre handle.
  - Rotate (E) has a ring around the selection pivot.
  - Scale (R) has X and Y handles plus a uniform centre handle.
  - With snapping on, positions snap to the grid, rotation to 15° and scale to 0.1.
- **Scene tree.** You can rename nodes, reparent them by drag and drop (drop on the top or bottom edge of a row to insert as a sibling, or in the middle to make the node a child), and add nodes from a menu of `NodeRegistry.RegisteredTypes`. You can also delete, duplicate, toggle visibility, and lock nodes. Locked nodes cannot be picked in the viewport; the lock is stored in the node's `meta` as `editor.locked`.
- **Groups** are edited in the inspector.
- **Assets.** The asset browser lists PNGs (with thumbnails), `*.scene.json` files, atlas JSON (a `.json` next to a same-named `.png`) and audio files. Dropping a PNG on the viewport creates a `Sprite2D`. Dropping a scene creates a `SceneInstance`. Dropping onto a scene-tree row adds the new node as that row's child.

### The inspector (no reflection)

The inspector never reflects over properties:

1. It serializes the selected node through its own `Save(NodeWriter)` (`NodeState.SaveProps`).
2. It shows each JSON field with a typed editor: number, bool, string, colour (with an HSV picker), `Vector2`, `RectI`, angle (shown in degrees, stored in radians), asset path, or raw JSON.
3. It writes each change back through `Load(NodeReader)`.

Labels and axis letters are scrubbers: drag them horizontally to change a value (Shift ×10, Alt ×0.1). Because node types omit default values when saving, the inspector uses `FieldHint`s, which declare each field's kind and default. Built-in nodes ship with hints. Add hints for your own types:

```csharp
InspectorSchema.Register<Spring2D>(
    new FieldHint("stiffness", FieldKind.Float, "40", Step: 0.5f),
    new FieldHint("anchor", FieldKind.Vector2, "[0,0]"));
```

### Undo and redo

Each open document has an `UndoStack`. Commands refer to nodes by **index path** from the scene root, not by object reference, so history stays valid after deleted nodes are rebuilt by undo.

| Command | Used for |
|---|---|
| `SetPropertyCommand` | One property (fine-grained). Number scrubs and colour drags merge through a shared merge id. |
| `TransformCommand` | A whole gizmo drag on any number of nodes, recorded once on mouse-up |
| `AddNodeCommand`, `DeleteNodesCommand`, `ReparentCommand`, `RenameCommand`, `GroupCommand`, `MetaCommand` | Structural edits |
| `ReplaceSubtreeCommand`, `SceneSnapshotCommand` | Snapshot-based structural edits (prefab conversion, plugin bulk edits) |
| `CompositeCommand`, `DelegateCommand` | Grouping commands, and state outside the scene |

The tests check that a long undo/redo sequence reproduces the scene JSON byte for byte at every step.

### Prefabs

A prefab is a `*.scene.json` file. A `SceneInstance` nests one inside a scene.

- **Save branch as prefab** (in the scene tree's context menu) writes the branch to `prefabs/<name>.scene.json`, resetting the branch root's transform, and replaces the branch with an instance at the same transform.
- **Open prefab** edits the prefab file in its own document tab. Saving it refreshes the instances in the other open scenes.
- Instances show a **PREFAB** badge. Their content is dimmed and is not saved with the scene. Use **Apply to prefab** to write the edited content back to the file (all instances refresh) or **Revert** to reload it from the file. Both can be undone.

### Play mode

Play serializes the edited document and builds a **clone** in a `PlayGame` shown in the Game view. Stopping drops the clone, so the edit state is exactly what it was before you pressed Play.

- Pause stops ticking. Step advances exactly one frame.
- If game code throws, the session is *faulted*: the exception is logged and the game pauses. The editor itself keeps running.

### Diagnostics

![Profiler: frame history, flame bar and top scopes](../images/editor-profiler.png)

- **Profiler** (`Blitz.Net.Diagnostics.Profiler` in the core):
  - **Scopes.** `using var _ = Profiler.Scope("Physics");` opens a hierarchical scope. `Game.Tick` records the phases *Input, Fixed, Update, Draw, Post*. The scene tree records nodes, systems, world drawing, lighting, post effects and canvas layers.
  - **Node timing.** With node timing on, every node's `OnUpdate` self time is aggregated by node type. ECS systems report their `LastMilliseconds`.
  - **Panel.** It shows a 300-frame history graph (click a bar to inspect that frame; this pauses recording), a flame bar, and tables of the top scopes, node types and systems.
  - **Target.** `Profiler.Target` limits recording to one game. The editor points it at the Game view while playing, and at the viewport otherwise.
- **Frame debugger.** *Capture frame* installs a `SpriteBatch.Observer`, ticks the target game once and records every batch and draw command. Step through the commands with the slider or the arrows. The preview shows the frame drawn up to the selected command, with that command's bounds outlined in amber.

![Frame debugger stepping through draw commands](../images/editor-framedebugger.png)

- **Console.** The console shows the engine log (`Blitz.Net.Diagnostics.Log`: levels, categories and sinks) and has a C# prompt powered by Roslyn scripting. In scope are `Game` (the play game, or else the viewport game), `Scene`, `Selection`, `Editor` and `print(...)`. State carries over between snippets, and ↑ and ↓ walk the history.

![Console with script results and an error](../images/editor-console.png)

### Hot reload

- **Code.** The flame toggle runs `dotnet watch run --project <game.csproj>` (from `gameProject`, or else the first `.csproj` found) and streams its output to the console under the `watch` category.
  - .NET Hot Reload patches **method bodies** in the running game process, so `OnUpdate`, `Draw` and system code changes apply immediately. Scenes, node state and the game loop stay alive.
  - "Rude edits" such as new fields, changed signatures or new types restart the app; the editor sets `DOTNET_WATCH_RESTART_ON_RUDE_EDIT`.
  - Keep per-frame logic in methods, not in constructors, so your edits take effect without a restart.
- **Scenes.** When an open scene file changes on disk (for example from git or another tool), a banner offers *Reload from disk*. *File › Reload scene from disk* does the same at any time.

## Extending the editor (`Blitz.Net.Editor.Sdk`)

```csharp
public sealed class TilePalettePanel : IEditorPanel
{
    public string Id => "tilemap.palette";
    public string Title => "Tiles";
    public DockArea DefaultDock => DockArea.Right;
    public Control CreateControl(EditorContext ctx)
    {
        var text = new TextBlock();
        ctx.Selection.Changed += () => text.Text = ctx.Selection.Primary?.Name ?? "";
        return text;
    }
}

EditorPlugins.Register(new TilePalettePanel());
EditorPlugins.Register(new TileBrushTool());      // IEditorTool
EditorPlugins.Register(new TileMapInspector());   // IInspectorExtension
```

| API | Purpose |
|---|---|
| `IEditorPanel` | A dockable panel: `Id`, `Title`, `DefaultDock`, `CreateControl(EditorContext)` |
| `IEditorTool` | A viewport tool: `Shortcut`, `IconPath`, `Activate`/`Deactivate`, pointer events (`ToolPointer` carries screen and world positions), `DrawOverlay(ctx, SpriteBatch)` in screen space |
| `IInspectorExtension` | Extra inspector UI per node type (`CanInspect`, `Order`, `ReplacesDefault`, `CreateEditor`) |
| `IEditorPlugin` | A bundle with `Initialize(EditorContext)` |
| `EditorPlugins` | `Register(...)`, `Unregister`, `Panels`/`Tools`/`Inspectors`, `Changed`, `FindTool` |
| `EditorContext` | `Selection` (with a `Changed` event), `Document`/`Documents`, `Undo`, `Execute(cmd)`, `Project`, `Viewport`, `Host`, `PlayGame`/`PlayState`, `ViewportGame`, `Log(...)`, and the events `SceneChanged`, `DocumentChanged` and `PlayStateChanged` |
| `IEditorViewport` | `Camera`, `ScreenToWorld`/`WorldToScreen`, `ActivateTool(id)`, `SnapEnabled`, `GridSize`, `Snap`, `Frame`, `Pick` |
| `IEditorHost` | `ShowPanel(id)`, `OpenScene(path)`, `SetStatus(text)` |
| `SceneDocument` | The live tree, `Assets`, `Undo`, `Save`, `ReloadFromDisk`, `NotifyChanged` |
| `EditorOps` | Undoable operations: `AddNode`, `AddSprite`, `AddInstance`, `Delete`, `Duplicate`, `Reparent`, `Rename`, `SetProperty`, `ToggleVisible`, `ToggleLocked`, `SaveBranchAsPrefab`, `ApplyToPrefab`, `RevertInstance`, `RegisterBounds<T>`, `Pick` |
| `NodeState`, `InspectorSchema`, `FieldHint` | Reflection-free property access and field metadata |
| `PlayGame` | The play-mode clone (`FromDocument`, `EnsureStarted`, `Step`, `Tree`, `Fault`) |

**Built-in panel ids:** `scene`, `assets`, `viewport`, `game`, `inspector`, `console`, `profiler`, `framedebugger`. **Built-in tool ids:** `select`, `move`, `rotate`, `scale`.

## Screenshots from the command line

```bash
Blitz.Net.Editor --screenshot out.png [--project DIR] [--panel main|profiler|framedebugger|console] [--select NODE]
```

The command opens the project, selects a node (default `Hero`), stages the panel, renders the window with `RenderTargetBitmap` at the display's scale, and exits. `--no-layout` ignores the saved layout. The images on this page were made this way from `tools/Blitz.Net.Editor/SampleProject`.

## Performance notes

- **Profiler cost.** `Profiler.Scope` returns a struct. When the profiler is off, a scope costs one static check and allocates nothing. When it is on, it writes into a preallocated 300-frame ring buffer, and the tests assert zero allocations.
- **Node timing.** Per-node timing switches each node's children off briefly so it can time the node's own `OnUpdate`. It costs a few hundred nanoseconds per node and only runs while recording.
- **Rendering cost.** The viewport and Game view use the CPU rasterizer at the control's size. Large viewports with lighting cost several milliseconds per frame. Turn off *Preview lighting* (the sun button in the viewport) on slow machines.
- **Editing cost.** Inspector edits re-serialize one node, not the scene. Structural undo stores only the affected subtree's JSON.

## Limitations

- **Legacy node names.** Tilemaps and lights now serialize in core (`TileMapNode`, `LightNode2D`, `LightingEnvironment2D`). The early SDK names `TileMapLayer2D` and `PointLightNode2D` remain as `[Obsolete]` aliases so older scenes still load.
- **Prefab overrides.** Edits inside a prefab instance are not saved per instance; there are no overrides yet. Apply them to the prefab or revert them.
- **Multi-selection in the inspector.** With several nodes selected, the inspector edits only the primary node. Viewport transforms apply to all of them.
- **Console edits are not undoable.** Changes made from the script console bypass undo.
- **Frame debugger.** The replay shows batches as the CPU rasterizer draws them. Lighting and post effects appear only through the "before" snapshot of the next batch.
- **Play-mode camera.** Play mode uses the project resolution and the default camera unless the scene contains a `CameraFollow2D`.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

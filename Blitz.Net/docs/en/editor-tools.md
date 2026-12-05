# Editor content tools

`Blitz.Net.Editor.Tools` adds the content editors to the Blitz.Net Editor:

- a **tile brush** and **Tiles** palette (layers, brushes, autotile terrains, tile flags and properties);
- an **Animation** timeline for `AnimationPlayer` clips;
- a **Sprite Frames** editor for `AnimatedSprite2D`;
- a **State Machine** graph for the sprite's `AnimationStateMachine`;
- a **bone pose** tool for `Skeleton2D`, with two-bone IK.

They are ordinary plugins built on `Blitz.Net.Editor.Sdk`: they use only `EditorPlugins`, `IEditorPanel`, `IEditorTool`, `EditorContext` and undo commands. The library also ships `GraphCanvas`, a reusable node-graph control.

> **Not Native AOT.** Like the editor and the SDK, this library is a JIT Avalonia plugin. What it edits is saved by the core's reflection-free `Save`/`Load`, so games that load these scenes stay AOT-safe.

![Tile palette with the tile brush active: layers, brushes, the tile set, autotile terrains and tile flags](../images/editor-tilemap.png)

## Quick start

The editor registers the plugin at startup:

```csharp
Blitz.Net.Editor.Tools.EditorTools.Register();
```

Open the sample project (`dotnet run --project tools/Blitz.Net.Editor`), then:

| To edit | Do this |
|---|---|
| A tile map | Select a tile map layer and press **T** |
| Clips | Select the `Animator` node and open the **Animation** tab |
| A state machine | Select `Slime` and open **State Machine** |
| A pose | Select `Robot` and press **B** |

A game loads editor-made content without any editor code:

```csharp
Assets.AddDirectory("content");
Scene = new SceneTree(Assets.Load<PackedScene>("scenes/main.scene.json").Instantiate(Assets));
// TileMapNode, LightNode2D, LightingEnvironment2D, AnimationPlayer, AnimatedSprite2D and Skeleton2D are core node types.
```

## Key concepts

### Content nodes now serialize in the core

These core node types save with the scene and are registered in `NodeRegistry`. Before, the editor needed interim SDK types for some of them.

| Node | Saved as |
|---|---|
| `TileMapNode` | `tileset` (asset path), `tileSize`, `tileDefs` (flags, nav cost and properties that differ from the defaults), `terrains`, and `chunks` |
| `LightNode2D` | `light` (`point`, `spot` or `directional`) followed by that light's settings. Scene-loaded lights create the tree's `LightingSystem` when needed. |
| `LightingEnvironment2D` | ambient colour, intensity, enabled |
| `AnimationPlayer` | `autoplay`, `speed`, `clips` (data-driven `PropertyTrack`s) |
| `AnimatedSprite2D` | `texture` (sheet), `frameSize`, `autoplay`, `animations` (frame rectangles, `fps` or per-frame `durations`, frame `events`), `stateMachine` |
| `Skeleton2D` | `texture` (sheet), `bones` (parent, rest pose, current pose, length, draw order, tint, attachment rectangle and pivot) |

**Chunk encoding.** Each entry in `chunks` is `{"at":[cx,cy],"rle":"…"}`. The `rle` field is base64 of little-endian `ushort` pairs (run length, tile id). A full 32×32 chunk of one tile is 4 bytes.

**Old scenes.**
- The former interim names `TileMapLayer2D` and `PointLightNode2D` still load. They are now `[Obsolete]` subclasses of the core types, and `EditorNodes.Register()` registers them.
- The core `TileMapNode` also reads the old `cells`/`tiles` arrays.

The sample project's scenes now use the core names.

### Tilemap editor

- **Tiles panel.**
  - **Layers** lists every `TileMapNode` in the scene, with visibility, lock and an opacity bar (drag it). Click a layer to select it.
  - **Brushes:**

    | Brush | What it does |
    |---|---|
    | Pencil | Paints the stamp |
    | Rectangle | Fills a dragged rectangle |
    | Line | Paints a dragged line |
    | Fill | Flood fills a region |
    | Terrain | Paints through an autotile terrain |
    | Eraser | Erases |
    | Picker | Picks the tile under the cursor |

  - **Palette.** Click a tile, or drag to take a multi-tile **stamp**. Rectangle and fill repeat the stamp as a pattern.
- **Viewport.**
  - Left button paints and right button erases with the same shape. Ctrl+click picks a tile with any brush.
  - The tool draws a tile-sized grid aligned to the layer, an outline of the layer's used area, and a hover preview of the stamp with the cell coordinates.
- **Autotile terrains** (`TileTerrain`): an `AutoTileMode` (`Edges16`, `Blob47` or `WangCorners16`) plus the first variant id, or an explicit mask table.
  - To add one, select the first variant tile, choose the rule and press **From tile**.
  - The terrain brush paints cells through `AutoTiler` and re-tiles the eight neighbours, so edges and corners join up.
  - For `WangCorners16`, the brush paints tile corners (terrain-grid vertices).
- **Tile properties.** For the palette's selected tile you can set the flags (Solid, OneWay, Opaque, Hazard, Climbable), the nav cost and custom key/value properties.
- **Undo.** Each stroke is one `TileStrokeCommand` holding only the changed cells (old and new id), never a copy of the map. Layer and tile-property edits are `SetPropertyCommand`s.

### Animation timeline

![Animation timeline: tracks, eased key segments, the playhead and the live preview of the robot's wave](../images/editor-timeline.png)

- **Which player.** The timeline edits the selected `AnimationPlayer`. If you select a node instead, it uses the player whose root (the player's parent) contains that node.
- **Tracks** are `PropertyTrack`s: a node path relative to the player's root, plus a property name.
  - **+ Track** lists the animatable properties of the selected node.
  - Keys take the node's current value, so you can set a value in the inspector, then key it.
- **Keys.**
  - Drag the diamonds to move keys. Keys snap to the **Snap** frame rate.
  - Box-select or Shift-click to select several keys.
  - **Delete** removes the selected keys, or the selected track.
  - Double-click a row to key that track at that time.
  - **Ease** sets the selected keys' easing (any `Ease`). The segment then shows the curve name and a small curve glyph.
- **Clip settings.** Loop mode (`Once`, `Loop`, `PingPong`), length, new, rename and delete.
- **Preview.** Drag on the ruler to scrub, or press play (Space). The clip is evaluated on the edited scene, so the viewport and inspector update live; loop preview repeats it.
- **Key pose** keys every bone rotation of the selected `Skeleton2D`, plus the root position. For any other selected `Node2D`, it keys position, rotation and scale.
- **Undo.** Every edit records the before and after JSON of the player's `clips` as one undo step.

### Sprite frames

- **Toolbar.** Pick an animation, add, rename or delete it, and set its loop mode and FPS. **Autoplay** plays it when the scene starts.
- **Adding frames.** Click cells on the sheet (cut by the node's `frameSize`) to append frames after the selected one.
- **Frame strip.** The strip shows thumbnails with each frame's duration and its event chip. For the selected frame you can set the duration in milliseconds and the event name, move it left or right, or delete it.
- **Preview.** Selecting a frame shows it in the viewport. Play loops the animation there.

### State machine graph

![State machine: states with entry and blend badges, transitions with conditions, the live state highlighted in play mode](../images/editor-statemachine.png)

- **The graph.**
  - States are boxes. The entry state is green with an ENTRY badge, and blend-tree states are violet with a BLEND badge.
  - The dashed **Any state** box holds transitions that apply from every state.
  - Transitions are arrows labelled with their conditions and exit time.
- **Editing.**
  - Drag the ⊕ handle on a state's right edge onto another state to add a transition.
  - Right-click the canvas to add a state there or to set the entry state.
  - **From animations** creates one state per animation. **Auto layout** arranges the states.
- **Side form.**
  - For a state: its name, clip, speed and speed parameter, and a 1D blend tree (parameter plus threshold → clip entries).
  - For a transition: exit time, time sync, and conditions (parameter, `CompareOp`, value).
  - Always shown: the initial parameter values.
- **Storage.** Edits save into the node's `stateMachine` key. Box positions are stored in the node's `meta` as `editor.graph`. Each edit is one undo step.
- **Play mode.** The graph highlights the clone's active state in amber, with its progress along the bottom edge. It also highlights the transition just taken, and the toolbar shows `LIVE · <state>`.

### Bone posing

![Bone pose tool on the robot: bone overlay, the selected forearm's rotation ring and readout](../images/editor-bones.png)

- **Selecting.** Select a `Skeleton2D` (or a parent of one) and press **B**. Bones are drawn as kites from joint to tip; the root joint is amber.
- **Posing.**

  | Action | Effect |
  |---|---|
  | Drag a bone | Rotates it about its joint (5° steps while snapping is on; hold Alt for free rotation) |
  | Drag the root joint | Moves the root bone |
  | Ctrl+drag a bone | **Two-bone IK**: the bone and its parent rotate so the bone's tip follows the cursor, keeping the current bend direction |
  | Right-click a bone | Keys its rotation (and, for the root, its position) at the timeline's playhead |

- **Undo.** Each drag is one `BonePoseCommand`.

### GraphCanvas (reusable)

`Blitz.Net.Editor.Tools.Graph.GraphCanvas` is the node-graph control behind the state machine. It is meant for other graph editors, such as visual scripting.

- **Content.** `GraphNode`s (title, subtitle, accent, badge, live highlight, progress, dashed) can have optional typed `GraphPort`s:
  - Inputs sit on the left and outputs on the right.
  - Links between ports draw as beziers.
  - Nodes without ports link border to border with arrowheads.
- **Interaction.** Selection, box select, snapping drags, pan (middle or right drag, or Space+drag), zoom at the cursor, an optional minimap, and **F** to fit.
- **The host owns the model.** The canvas raises `LinkRequested` (filtered by `CanConnect`, which by default requires output → input with matching or `any` types), `NodesMoved`, `DeleteRequested`, `NodeDoubleClicked`, `LinkDoubleClicked` and `GraphContextRequested`. The host applies the changes with undo.

```csharp
var canvas = new GraphCanvas { ShowMinimap = true };
var add = canvas.AddNode(new GraphNode("add", "Add") { Position = new Point(40, 40) });
add.Ports.Add(new GraphPort("a", "A", PortDirection.Input, "float"));
add.Ports.Add(new GraphPort("sum", "Sum", PortDirection.Output, "float"));
canvas.LinkRequested += r => { canvas.Links.Add(new GraphLink(r.From, r.To, r.FromPort?.Id, r.ToPort?.Id)); canvas.InvalidateVisual(); };
```

## API overview

| API | Purpose |
|---|---|
| `EditorTools.Register()`, `EditorTools.Tiles`, `EditorTools.Animation` | Registers the plugin; shared tile-brush and timeline state |
| `TilemapTool` (`"tilemap"`, T), `TilePalettePanel` (`"tilemap.palette"`) | Tile painting tool and palette |
| `TileBrush`, `TileStamp`, `TileStroke`, `TileStrokeCommand`, `TileCellChange` | Brush kinds, multi-tile stamps, live stroke recorder, diff-based undo |
| `TileBrushes.Line/Rect/Stamp/Area/FloodRegion/PaintTerrain` | Brush algorithms (pure; usable from tests and scripts) |
| `TimelinePanel` (`"animation.timeline"`), `AnimationSession`, `TimelineOps` | Timeline UI, edited player/clip/playhead, undoable clip edits (`Edit`, `KeyCurrentValue`, `MoveKeys`, `DeleteKeys`, `SetEase`, `RenameClip`) |
| `SpriteFramesPanel` (`"animation.frames"`), `SpriteFramesModel` | Frame strip editor and its editable model |
| `StateMachinePanel` (`"animation.statemachine"`), `StateMachineModel` | Graph editor and its model (to and from the core JSON plus `editor.graph` layout) |
| `BonePoseTool` (`"bones"`, B), `BonePoseCommand`, `TwoBoneIK.Solve` | Posing tool, pose undo, analytic two-bone IK |
| `GraphCanvas`, `GraphNode`, `GraphPort`, `GraphLink`, `LinkRequest` | Reusable node-graph control |
| `ScreenshotStaging.ApplyAsync(ctx, stage)` | Stages `tiles`, `timeline`, `statemachine` or `bones` for `--screenshot … --stage NAME` |
| Core: `PropertyTrack`, `PropertyBindings`, `ClipSerializer`, `TrackValueKind`, `PropertyKey` | Serializable, reflection-free animation tracks; register custom properties with `PropertyBindings.Register` |
| Core: `TileTerrain`, `TileMapNode.SetTileSet/Terrains/TileSetPath` | Terrain definitions and tile set assignment |
| Core: `AnimationStateMachine.Write/Read/States/Transitions/Parameters/EntryState` | State machine serialization and inspection |
| Core: `NodeWriter.WriteJson`, `NodeReader.TryReadJson`, `NodeRegistry.RegisterAlias` | Nested JSON values in node props; loading renamed node types |

Screenshots: `Blitz.Net.Editor --screenshot out.png --show-panel ID --tool ID --select NODE --sizes L,R,B --frame x,y,w,h --play SECONDS --stage NAME`.

## Performance notes

- **Tile strokes** write cells straight into the map and record only the first old value per cell. A stroke's undo entry is the cell diff (16 bytes per cell). Flood fill is bounded by the used area plus one cell, and stops at 65,536 cells.
- **Serialization.** Tile chunks are run-length encoded, so large uniform areas cost a few bytes per chunk.
- **Animation runtime.** `PropertyTrack.Bind` resolves the node and property once per root and is a reference check afterwards. Evaluating is a key search plus one delegate call, and allocates nothing per frame. Bindings use delegates, not reflection, so they are AOT-safe.
- **Timeline preview** evaluates the clip on the edited scene. **Undo** stores the clips' JSON before and after each edit, which is small next to a scene snapshot.
- **Live state highlight** polls the play clone ten times a second, and only while playing.

## Limitations

- **Previews change the edited scene.** Scrubbing and previewing write the animated values into the edited scene, as Godot does, and those values are saved if you save while scrubbed. Scrub back to the pose you want first.
- **Clip content.** Only data-driven `PropertyTrack`s are saved; closure `KeyframeTrack`s and `AnimationClip.Calls` exist in code only. Sprite frame events save, but clip-level method calls do not.
- **One tile set per layer.** The tile set must be a single texture grid. Animated tiles and per-tile collision shapes are not edited yet. Fill is limited to the used area plus one cell.
- **Terrains.** A terrain's variants must be laid out in mask order, or come from an explicit table written by hand.
- **Sprite sheets.** All frames of an `AnimatedSprite2D` (and all `Skeleton2D` attachments) must come from one sheet texture. Without the texture, rectangles still round-trip on a blank placeholder.
- **Bones.** Posing edits bone rotation and the root position. Bone creation, re-parenting and attachment editing happen in the inspector's JSON or in code. IK covers two bones only.
- **State machine callbacks.** `OnEnter`/`OnExit` callbacks are code-only and not saved.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

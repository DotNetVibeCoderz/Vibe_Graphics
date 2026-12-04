# Tilemaps

`Blitz.Net.Tilemaps` stores worlds as **sparse chunks** of tile ids, so a map can be a 20×15 room or an infinite procedurally generated world with the same code. It also provides rule-based autotiling (edges, blob, Wang corners), animated tiles, collision and light-occluder extraction, and navigation grids.

![Infinite tilemap world](../images/demo-world.png)

## Quick start

```csharp
var tiles = TileSet.FromGrid(Texture2D.LoadPng("tiles.png"), 16, 16);   // ids start at 1; 0 = empty
tiles.SetFlags(TileFlags.Solid | TileFlags.Opaque, 1, 2, 3);

var map = new TileMap(tiles, chunkSize: 32);
map.SetFromStrings(0, 0,
[
    "..........",
    "...##.....",
    "##########",
], new Dictionary<char, ushort> { ['#'] = 1 });

Scene.Root.AddChild(new TileMapNode(map));          // draws only visible chunks
```

## Concepts

| Type | Role |
|---|---|
| `TileSet` | tile definitions: `TextureRegion`, `TileFlags`, `NavCost`, optional `AnimationFrames` + `AnimationFps`, custom `Properties` |
| `TileMap` | dictionary of `TileChunk`s (`ChunkSize²` `ushort` ids each), get/set in tile coordinates of any sign |
| `TileMapNode` | scene node that draws a map, optionally streams chunks around the camera, supports parallax |
| `AutoTiler` | picks the right tile variant from the neighbourhood |
| `IChunkGenerator` | fills chunks on demand, for infinite worlds |

**Flags:** `Solid` (collision), `OneWay` (jump-through), `Opaque` (blocks light), `Hazard` (spikes, lava), plus custom bits for your game.

## Infinite worlds

```csharp
sealed class NoiseTerrain : IChunkGenerator
{
    public void Generate(int cx, int cy, int size, Span<ushort> tiles)
    {
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int wx = cx * size + x, wy = cy * size + y;
            tiles[y * size + x] = wy > Height(wx) ? Tiles.Ground : (ushort)0;
        }
    }
}

map.Generator = new NoiseTerrain();
var node = Scene.Root.AddChild(new TileMapNode(map) { StreamAroundCamera = true, LoadRadius = 2, UnloadRadius = 4, MaxChunksPerFrame = 2 });
```

Streaming loads at most `MaxChunksPerFrame` new chunks per frame, so walking never stutters. It unloads chunks beyond `UnloadRadius` unless they were modified by `SetTile`, so player edits survive.

## Autotiling

```csharp
var ground = AutoTiler.CreateSequential(AutoTileMode.Blob47, firstTileId: 1);  // 47 tiles laid out in order
ground.Members.UnionWith(Enumerable.Range(1, 47).Select(i => (ushort)i));
ground.Apply(map, new RectI(0, 0, 200, 60), (x, y) => terrain[x, y]);   // choose variants from a terrain mask
ground.Refresh(map, new RectI(x - 1, y - 1, 3, 3));                       // after editing one cell
```

| Mode | Tiles | Use for |
|---|---|---|
| `Edges16` | 16 | walls, pipes, roads (N/E/S/W neighbours) |
| `Blob47` | 47 | terrain with inner and outer corners (8 neighbours, corners counted only when both edges match) |
| `WangCorners16` | 16 | smooth terrain transitions (2-corner Wang set on a half-tile-offset terrain grid) |

`FromTable` accepts your own mask→tile table when your art is laid out differently.

## Collision, light and navigation

```csharp
List<Rect> solids = map.GetMergedRects(new RectI(0, 0, 200, 60), TileFlags.Solid);  // greedy-merged rectangles
physics.AddStaticRects(solids);                                                       // Blitz.Net.Physics
foreach (var r in map.GetMergedRects(area, TileFlags.Opaque)) Scene.Lighting!.AddRectOccluder(r);

NavGrid grid = map.ToNavGrid(new RectI(0, 0, 200, 60));   // Solid → blocked, otherwise TileDefinition.NavCost
```

Merging turns hundreds of tiles into a handful of rectangles. That speeds up physics and shadows, and avoids rigid bodies catching on seams between tiles.

## Rendering

Each chunk is **baked** into its own texture the first time it is drawn (`BakeChunks = true`), and redrawn only when a tile in it changes. Drawing a screen of tiles is then a few blits. Animated tiles (water, lava) are drawn on top each frame from `AnimationFrames`, so baking still works for chunks that contain them.

`TileMapNode.Parallax` scrolls a layer at a different speed for backgrounds. Stack several `TileMapNode`s for layers.

## Performance notes

- **Streaming demo:** the infinite-world demo streams and draws a 640×360 view in about 1.8 ms at zoom 0.5, so roughly 1,800 visible tiles.
- **Memory:** 2 bytes per tile plus one baked texture per visible chunk. Unloaded chunks free both.

## Limitations

- **Grid shape:** orthogonal grids only; isometric and hexagonal layouts are on the roadmap.
- **Import formats:** there is no Tiled (`.tmx`/`.tmj`) importer yet. `SetFromStrings` and generators cover hand-made and procedural maps.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

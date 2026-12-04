# Procedural generation (`Blitz.Net.AI.Procedural`)

Seeded, deterministic generators for noise, caves, dungeons, organic maps, tile patterns and point scattering. Every generator takes a `seed`: the same seed and parameters always give the same output, on every platform, because they use the engine's `FastRandom` and integer math. Map generators also guarantee a playable result: one connected region with closed borders.

```csharp
using Blitz.Net.AI.Procedural;

TileGrid cave = CellularAutomataCaves.Generate(80, 50, seed: 42);
cave.PlaceSpawnAndExit();                       // spawn near the top-left, exit at the farthest walkable cell
NavGrid nav = cave.ToNavGrid(cellSize: 16);     // ready for A* / flow fields
Console.WriteLine(cave);                        // ASCII preview: # . S E ...
```

## Key concepts

- **`TileGrid`** is a row-major `int` grid indexed `grid[x, y]`. Tile ids come from `Tiles` (`Floor = 0`, `Wall = 1`, `Door`, `Spawn`, `Exit`, `Water`, `Treasure`, `Enemy`), but any ints work. Set `Walkable` to define what counts as walkable (by default anything except walls and water).
- **Helpers**: `FloodFill` (BFS distances), `LabelRegions` / `GetRegions`, `IsConnected`, `KeepLargestRegion`, `ConnectRegions` (carves L-shaped corridors until one region is left), `CarveL`, `FindSpawnAndExit` / `PlaceSpawnAndExit`, `ToNavGrid`, `ToArray()` / `FromArray(int[,])` (`[x, y]` order), and `ToAscii` / `FromAscii`.
- **Determinism**: the generators never use `System.Random` or the clock.

## Generators

### Noise

```csharp
var perlin  = new PerlinNoise(seed: 1);
var simplex = new SimplexNoise(seed: 1);   // OpenSimplex-style triangular lattice
var value   = new ValueNoise(seed: 1);

float h = FractalNoise.Fbm(simplex, x * 0.02f, y * 0.02f, octaves: 5);   // [-1, 1]
float r = FractalNoise.Ridged(perlin, x * 0.01f, y * 0.01f);              // [0, 1] mountain ridges
float t = FractalNoise.Turbulence(value, x * 0.05f, y * 0.05f);           // [0, 1]

var height = new float[256 * 256];
FractalNoise.FillFbm(simplex, height, 256, 256, scale: 64f);
```

The fractal functions are generic over `INoise2D`, so struct noise types you write yourself are inlined.

### Cellular automata caves

```csharp
var cave = CellularAutomataCaves.Generate(80, 50, seed: 7, new CellularAutomataCaves.Options
{
    FillChance = 0.47f, Iterations = 5, BirthLimit = 5, SurvivalLimit = 4,
    ConnectRegions = true,   // false = delete everything except the largest cave
    MinRegionSize = 12,
});
```

### BSP dungeon

```csharp
DungeonLayout d = BspDungeon.Generate(64, 48, seed: 3, new BspDungeon.Options { MinLeafSize = 10, MinRoomSize = 4, MaxDepth = 6 });
foreach (var room in d.Rooms) SpawnFurniture(room);   // RectI per room
foreach (var (a, b) in d.Connections) { /* corridor graph, e.g. for locked doors */ }
TileGrid map = d.Grid;
```

The map is split recursively, one room is placed per leaf, and sibling subtrees are joined with corridors, so the rooms are connected by construction.

### Drunkard walk

```csharp
TileGrid ruins = DrunkardWalk.Generate(60, 40, seed: 9, coverage: 0.4f, walkers: 4);
```

Walkers restart from cells that are already carved, which keeps the map connected.

### Wave Function Collapse (simple tiled)

```csharp
// Learn adjacency rules and frequencies from a small sample ([x, y] order)
int[,] sample = TileGrid.FromAscii(new[]
{
    "~~..TT",
    "~~..TT",
    "~...TT",
}, new Dictionary<char, int> { ['~'] = 5, ['.'] = 0, ['T'] = 6 }).ToArray();

var wfc = new WaveFunctionCollapse(sample);
int[,]? island = wfc.Run(48, 32, seed: 12);                                   // null if every attempt contradicted
int[,]? framed = wfc.Run(48, 32, seed: 12, (x, y) => x == 0 || y == 0 ? 5 : null); // pin tiles before solving
bool ok = wfc.IsAllowed(5, 6, 1, 0);   // may tile 6 appear to the right of tile 5?
```

Each output cell only has neighbours that appeared next to it in the sample. On a contradiction the solver restarts with a derived seed (up to `MaxAttempts`), so results stay deterministic.

### Poisson disk sampling

```csharp
List<Vector2> trees = PoissonDisk.Sample(width: 1024, height: 768, radius: 24, seed: 5);
```

Bridson's algorithm: an even, natural-looking scatter in which no two points are closer than `radius`. Use it for trees, rocks, loot or spawn points.

## API overview

| Type | Main members |
|---|---|
| `PerlinNoise`, `SimplexNoise`, `ValueNoise` (`INoise2D`) | `Sample(x, y)` → about [-1, 1] |
| `FractalNoise` | `Fbm`, `Ridged`, `Turbulence`, `FillFbm` |
| `TileGrid` | indexer, `Fill`, `FillRect`, `SetBorder`, `FloodFill`, `GetRegions`, `IsConnected`, `KeepLargestRegion`, `ConnectRegions`, `PlaceSpawnAndExit`, `ToNavGrid`, `ToArray`/`FromArray`, `ToAscii`/`FromAscii` |
| `Tiles` | Default tile ids, `IsWalkable`, `DefaultLegend` |
| `CellularAutomataCaves` | `Generate(w, h, seed, options)` |
| `BspDungeon` / `DungeonLayout` | `Generate(w, h, seed, options)` → grid, rooms, connections |
| `DrunkardWalk` | `Generate(w, h, seed, coverage, walkers)` |
| `WaveFunctionCollapse` | `new(sample, periodic)`, `Run(w, h, seed, constraints)`, `IsAllowed`, `MaxAttempts` |
| `PoissonDisk` | `Sample(w, h, radius, seed, k, maxPoints)` |

The [AI level generator](ai.md#ai-level-generator) builds on these: it uses them as the offline path and as the fallback when LLM output can't be repaired.

## Performance notes

- Noise sampling allocates nothing. `FillFbm` fills a caller-provided span.
- Caves, BSP and the drunkard walk are O(cells) plus connectivity post-processing. An 80×50 map takes well under a millisecond to a few milliseconds.
- WFC stores each cell as a 64-bit mask and propagates with a stack. Cost grows with grid size × tile count, so prefer outputs of a few thousand cells.
- `ConnectRegions` samples cells when it searches for the closest pair, which bounds its cost on large maps.

## Limitations

- WFC is the *simple tiled* model with 4-neighbour adjacency learned from a sample. It is not the overlapping N×N model, and it does not support tile symmetry or rotation variants. It handles at most 64 distinct tile ids.
- Generators produce logical tiles. Choosing sprites (autotiling, rule tiles) is up to the tilemap layer.
- `SimplexNoise` is a classic 2D simplex implementation on the OpenSimplex-style lattice, not a port of OpenSimplex2.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

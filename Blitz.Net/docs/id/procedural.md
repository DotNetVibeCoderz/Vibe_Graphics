# Generasi prosedural (`Blitz.Net.AI.Procedural`)

Kumpulan generator deterministik berbasis seed untuk noise, gua, dungeon, peta organik, pola tile, dan sebaran titik. Setiap generator menerima `seed`: seed dan parameter yang sama selalu menghasilkan keluaran yang sama di semua platform, karena semuanya memakai `FastRandom` milik engine dan matematika integer. Generator peta juga menjamin hasil yang bisa dimainkan, yaitu satu wilayah yang tersambung dengan tepi yang tertutup.

```csharp
using Blitz.Net.AI.Procedural;

TileGrid cave = CellularAutomataCaves.Generate(80, 50, seed: 42);
cave.PlaceSpawnAndExit();                       // spawn di dekat kiri atas, exit di sel terjauh yang bisa dilewati
NavGrid nav = cave.ToNavGrid(cellSize: 16);     // siap dipakai untuk A* / flow field
Console.WriteLine(cave);                        // pratinjau ASCII: # . S E ...
```

## Konsep utama

- **`TileGrid`** adalah grid `int` berurutan baris (row-major) dengan indeks `grid[x, y]`. ID tile berasal dari `Tiles` (`Floor = 0`, `Wall = 1`, `Door`, `Spawn`, `Exit`, `Water`, `Treasure`, `Enemy`), tetapi int apa pun boleh dipakai. Atur `Walkable` untuk menentukan tile mana yang bisa dilewati (defaultnya semua kecuali dinding dan air).
- **Helper**: `FloodFill` (jarak BFS), `LabelRegions` / `GetRegions`, `IsConnected`, `KeepLargestRegion`, `ConnectRegions` (menggali koridor berbentuk L sampai hanya tersisa satu wilayah), `CarveL`, `FindSpawnAndExit` / `PlaceSpawnAndExit`, `ToNavGrid`, `ToArray()` / `FromArray(int[,])` (urutan `[x, y]`), dan `ToAscii` / `FromAscii`.
- **Determinisme**: generator tidak pernah memakai `System.Random` atau jam sistem.

## Generator

### Noise

```csharp
var perlin  = new PerlinNoise(seed: 1);
var simplex = new SimplexNoise(seed: 1);   // kisi segitiga ala OpenSimplex
var value   = new ValueNoise(seed: 1);

float h = FractalNoise.Fbm(simplex, x * 0.02f, y * 0.02f, octaves: 5);   // [-1, 1]
float r = FractalNoise.Ridged(perlin, x * 0.01f, y * 0.01f);              // [0, 1] punggung gunung
float t = FractalNoise.Turbulence(value, x * 0.05f, y * 0.05f);           // [0, 1]

var height = new float[256 * 256];
FractalNoise.FillFbm(simplex, height, 256, 256, scale: 64f);
```

Fungsi fraktal bersifat generik terhadap `INoise2D`, jadi tipe noise berbentuk struct yang kamu tulis sendiri akan di-inline.

### Gua cellular automata

```csharp
var cave = CellularAutomataCaves.Generate(80, 50, seed: 7, new CellularAutomataCaves.Options
{
    FillChance = 0.47f, Iterations = 5, BirthLimit = 5, SurvivalLimit = 4,
    ConnectRegions = true,   // false = hapus semua kecuali gua terbesar
    MinRegionSize = 12,
});
```

### Dungeon BSP

```csharp
DungeonLayout d = BspDungeon.Generate(64, 48, seed: 3, new BspDungeon.Options { MinLeafSize = 10, MinRoomSize = 4, MaxDepth = 6 });
foreach (var room in d.Rooms) SpawnFurniture(room);   // satu RectI per ruangan
foreach (var (a, b) in d.Connections) { /* graf koridor, misalnya untuk pintu terkunci */ }
TileGrid map = d.Grid;
```

Peta dibagi secara rekursif, setiap daun mendapat satu ruangan, dan subtree yang bersaudara disambungkan dengan koridor, sehingga semua ruangan pasti tersambung.

### Drunkard walk

```csharp
TileGrid ruins = DrunkardWalk.Generate(60, 40, seed: 9, coverage: 0.4f, walkers: 4);
```

Setiap walker memulai dari sel yang sudah tergali, sehingga peta tetap tersambung.

### Wave Function Collapse (tiled sederhana)

```csharp
// Pelajari aturan ketetanggaan dan frekuensi dari contoh kecil (urutan [x, y])
int[,] sample = TileGrid.FromAscii(new[]
{
    "~~..TT",
    "~~..TT",
    "~...TT",
}, new Dictionary<char, int> { ['~'] = 5, ['.'] = 0, ['T'] = 6 }).ToArray();

var wfc = new WaveFunctionCollapse(sample);
int[,]? island = wfc.Run(48, 32, seed: 12);                                   // null jika semua percobaan kontradiksi
int[,]? framed = wfc.Run(48, 32, seed: 12, (x, y) => x == 0 || y == 0 ? 5 : null); // kunci tile sebelum diselesaikan
bool ok = wfc.IsAllowed(5, 6, 1, 0);   // bolehkah tile 6 muncul di kanan tile 5?
```

Setiap sel keluaran hanya bertetangga dengan tile yang memang pernah bersebelahan di contoh. Jika terjadi kontradiksi, solver mengulang dengan seed turunan (sampai `MaxAttempts`), sehingga hasilnya tetap deterministik.

### Poisson disk sampling

```csharp
List<Vector2> trees = PoissonDisk.Sample(width: 1024, height: 768, radius: 24, seed: 5);
```

Ini adalah algoritma Bridson: sebaran merata yang tampak alami, dan tidak ada dua titik yang lebih dekat dari `radius`. Cocok untuk pohon, batu, loot, atau titik spawn.

## Ringkasan API

| Tipe | Anggota utama |
|---|---|
| `PerlinNoise`, `SimplexNoise`, `ValueNoise` (`INoise2D`) | `Sample(x, y)` → sekitar [-1, 1] |
| `FractalNoise` | `Fbm`, `Ridged`, `Turbulence`, `FillFbm` |
| `TileGrid` | indexer, `Fill`, `FillRect`, `SetBorder`, `FloodFill`, `GetRegions`, `IsConnected`, `KeepLargestRegion`, `ConnectRegions`, `PlaceSpawnAndExit`, `ToNavGrid`, `ToArray`/`FromArray`, `ToAscii`/`FromAscii` |
| `Tiles` | ID tile default, `IsWalkable`, `DefaultLegend` |
| `CellularAutomataCaves` | `Generate(w, h, seed, options)` |
| `BspDungeon` / `DungeonLayout` | `Generate(w, h, seed, options)` → grid, ruangan, koneksi |
| `DrunkardWalk` | `Generate(w, h, seed, coverage, walkers)` |
| `WaveFunctionCollapse` | `new(sample, periodic)`, `Run(w, h, seed, constraints)`, `IsAllowed`, `MaxAttempts` |
| `PoissonDisk` | `Sample(w, h, radius, seed, k, maxPoints)` |

[Generator level AI](ai.md#generator-level-ai) dibangun di atas generator ini: ia memakainya untuk jalur offline dan sebagai fallback ketika keluaran LLM tidak bisa diperbaiki.

## Catatan performa

- Sampling noise tidak mengalokasi memori. `FillFbm` mengisi span yang kamu sediakan.
- Gua, BSP, dan drunkard walk berjalan dalam O(jumlah sel) ditambah pasca-proses konektivitas. Peta 80×50 selesai dalam waktu di bawah satu milidetik sampai beberapa milidetik.
- WFC menyimpan setiap sel sebagai mask 64-bit dan melakukan propagasi dengan stack. Biayanya naik seiring ukuran grid × jumlah tile, jadi sebaiknya keluaran tidak lebih dari beberapa ribu sel.
- `ConnectRegions` mengambil sampel sel saat mencari pasangan terdekat, sehingga biayanya tetap terkendali pada peta besar.

## Keterbatasan

- WFC di sini memakai model *simple tiled* dengan ketetanggaan 4 arah yang dipelajari dari contoh. Ini bukan model overlapping N×N, dan belum mendukung simetri atau rotasi tile. Jumlah ID tile berbeda paling banyak 64.
- Generator menghasilkan tile logis. Pemilihan sprite (autotiling, rule tile) menjadi tugas lapisan tilemap.
- `SimplexNoise` adalah implementasi simplex 2D klasik pada kisi ala OpenSimplex, bukan port dari OpenSimplex2.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

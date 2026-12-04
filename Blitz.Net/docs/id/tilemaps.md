# Tilemap

`Blitz.Net.Tilemaps` menyimpan dunia sebagai **chunk jarang (sparse)** berisi id tile, sehingga sebuah map bisa berupa ruangan 20×15 atau dunia tak terbatas hasil procedural generation dengan kode yang sama. Modul ini juga menyediakan autotiling berbasis aturan (edge, blob, Wang corner), tile beranimasi, ekstraksi collision dan light occluder, serta navigation grid.

![Dunia tilemap tak terbatas](../images/demo-world.png)

## Mulai cepat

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

## Konsep

| Tipe | Peran |
|---|---|
| `TileSet` | definisi tile: `TextureRegion`, `TileFlags`, `NavCost`, opsional `AnimationFrames` + `AnimationFps`, `Properties` kustom |
| `TileMap` | dictionary berisi `TileChunk` (masing-masing `ChunkSize²` id `ushort`), get/set dalam koordinat tile bertanda apa pun |
| `TileMapNode` | scene node yang menggambar map, bisa men-stream chunk di sekitar kamera, mendukung parallax |
| `AutoTiler` | memilih varian tile yang tepat dari tetangganya |
| `IChunkGenerator` | mengisi chunk sesuai permintaan, untuk dunia tak terbatas |

**Flag:** `Solid` (collision), `OneWay` (bisa ditembus dari bawah), `Opaque` (menghalangi cahaya), `Hazard` (duri, lava), ditambah bit kustom untuk game Anda.

## Dunia tak terbatas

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

Streaming memuat paling banyak `MaxChunksPerFrame` chunk baru per frame, sehingga berjalan tidak akan tersendat. Chunk di luar `UnloadRadius` akan di-unload kecuali sudah diubah oleh `SetTile`, jadi hasil editan pemain tetap tersimpan.

## Autotiling

```csharp
var ground = AutoTiler.CreateSequential(AutoTileMode.Blob47, firstTileId: 1);  // 47 tiles laid out in order
ground.Members.UnionWith(Enumerable.Range(1, 47).Select(i => (ushort)i));
ground.Apply(map, new RectI(0, 0, 200, 60), (x, y) => terrain[x, y]);   // choose variants from a terrain mask
ground.Refresh(map, new RectI(x - 1, y - 1, 3, 3));                       // after editing one cell
```

| Mode | Jumlah tile | Dipakai untuk |
|---|---|---|
| `Edges16` | 16 | dinding, pipa, jalan (tetangga N/E/S/W) |
| `Blob47` | 47 | terrain dengan sudut dalam dan luar (8 tetangga, sudut dihitung hanya jika kedua sisinya cocok) |
| `WangCorners16` | 16 | transisi terrain yang mulus (set Wang 2-corner pada grid terrain yang bergeser setengah tile) |

`FromTable` menerima tabel mask→tile buatan Anda sendiri jika tata letak art Anda berbeda.

## Collision, cahaya, dan navigasi

```csharp
List<Rect> solids = map.GetMergedRects(new RectI(0, 0, 200, 60), TileFlags.Solid);  // greedy-merged rectangles
physics.AddStaticRects(solids);                                                       // Blitz.Net.Physics
foreach (var r in map.GetMergedRects(area, TileFlags.Opaque)) Scene.Lighting!.AddRectOccluder(r);

NavGrid grid = map.ToNavGrid(new RectI(0, 0, 200, 60));   // Solid → blocked, otherwise TileDefinition.NavCost
```

Proses merge mengubah ratusan tile menjadi segelintir persegi panjang. Ini mempercepat fisika dan bayangan, serta mencegah rigid body tersangkut di sambungan antar tile.

## Rendering

Setiap chunk di-**bake** ke teksturnya sendiri saat pertama kali digambar (`BakeChunks = true`), dan hanya digambar ulang saat ada tile di dalamnya yang berubah. Menggambar satu layar penuh tile pun jadi hanya beberapa blit. Tile beranimasi (air, lava) digambar di atasnya setiap frame dari `AnimationFrames`, sehingga baking tetap berfungsi untuk chunk yang memuatnya.

`TileMapNode.Parallax` menggulirkan layer dengan kecepatan berbeda untuk latar belakang. Tumpuk beberapa `TileMapNode` untuk membuat layer.

## Catatan performa

- **Demo streaming:** demo dunia tak terbatas men-stream dan menggambar view 640×360 dalam sekitar 1,8 ms pada zoom 0,5, atau kira-kira 1.800 tile yang terlihat.
- **Memori:** 2 byte per tile ditambah satu tekstur hasil bake per chunk yang terlihat. Chunk yang di-unload membebaskan keduanya.

## Keterbatasan

- **Bentuk grid:** hanya grid ortogonal; layout isometrik dan heksagonal ada di roadmap.
- **Format impor:** belum ada importer Tiled (`.tmx`/`.tmj`). `SetFromStrings` dan generator mencukupi untuk map buatan tangan maupun procedural.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

using System.Text;
using Blitz.Net.Mathematics;
using Blitz.Net.Navigation;

namespace Blitz.Net.AI.Procedural;

/// <summary>Tile ids used by the generators. Games can use any other ints; these are the defaults.</summary>
public static class Tiles
{
    public const int Floor = 0;
    public const int Wall = 1;
    public const int Door = 2;
    public const int Spawn = 3;
    public const int Exit = 4;
    public const int Water = 5;
    public const int Treasure = 6;
    public const int Enemy = 7;

    /// <summary>Default walkability: everything except walls and water.</summary>
    public static bool IsWalkable(int tile) => tile != Wall && tile != Water;

    /// <summary>Default ASCII legend used by <see cref="TileGrid.ToAscii"/>/<see cref="TileGrid.FromAscii"/>.</summary>
    public static IReadOnlyDictionary<char, int> DefaultLegend { get; } = new Dictionary<char, int>
    {
        ['.'] = Floor, ['#'] = Wall, ['D'] = Door, ['S'] = Spawn, ['E'] = Exit, ['~'] = Water, ['T'] = Treasure, ['M'] = Enemy,
    };
}

/// <summary>
/// A 2D grid of int tiles (row-major) with the helpers generators need: flood fill, region labelling,
/// guaranteed connectivity, spawn/exit placement and conversion to a <see cref="NavGrid"/>.
/// Indexing is <c>grid[x, y]</c>; <see cref="ToArray"/> returns <c>int[width, height]</c> with the same order.
/// </summary>
public sealed class TileGrid
{
    public TileGrid(int width, int height, int fill = Tiles.Wall)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        Width = width; Height = height;
        Cells = new int[width * height];
        if (fill != 0) Array.Fill(Cells, fill);
    }

    public int Width { get; }
    public int Height { get; }
    /// <summary>Row-major tiles: index = y * Width + x.</summary>
    public int[] Cells { get; }
    /// <summary>Walkability predicate used by flood fill, regions and navigation conversion.</summary>
    public Func<int, bool> Walkable { get; set; } = Tiles.IsWalkable;

    public int this[int x, int y]
    {
        get => Cells[y * Width + x];
        set => Cells[y * Width + x] = value;
    }

    public int this[GridPoint p] { get => this[p.X, p.Y]; set => this[p.X, p.Y] = value; }

    public bool InBounds(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;
    public bool IsWalkable(int x, int y) => InBounds(x, y) && Walkable(Cells[y * Width + x]);

    public void Fill(int tile) => Array.Fill(Cells, tile);

    public void FillRect(int x, int y, int w, int h, int tile)
    {
        for (int j = Math.Max(0, y); j < Math.Min(Height, y + h); j++)
        for (int i = Math.Max(0, x); i < Math.Min(Width, x + w); i++) Cells[j * Width + i] = tile;
    }

    /// <summary>Sets the outer ring to <paramref name="tile"/> (keeps levels closed).</summary>
    public void SetBorder(int tile = Tiles.Wall)
    {
        for (int x = 0; x < Width; x++) { this[x, 0] = tile; this[x, Height - 1] = tile; }
        for (int y = 0; y < Height; y++) { this[0, y] = tile; this[Width - 1, y] = tile; }
    }

    public TileGrid Clone()
    {
        var g = new TileGrid(Width, Height, 0) { Walkable = Walkable };
        Cells.CopyTo(g.Cells, 0);
        return g;
    }

    public int Count(int tile) { int n = 0; foreach (var c in Cells) if (c == tile) n++; return n; }
    public int CountWalkable() { int n = 0; foreach (var c in Cells) if (Walkable(c)) n++; return n; }

    /// <summary>First cell holding <paramref name="tile"/> (row-major scan), or null.</summary>
    public GridPoint? Find(int tile)
    {
        int i = Array.IndexOf(Cells, tile);
        return i < 0 ? null : new GridPoint(i % Width, i / Width);
    }

    // ------------------------------------------------------------------ connectivity

    /// <summary>
    /// 4-connected breadth-first flood fill over walkable cells from <paramref name="start"/>. Returns the number
    /// of cells reached; <paramref name="distances"/> (optional, length Width*Height) receives BFS step counts
    /// (-1 = unreached).
    /// </summary>
    public int FloodFill(GridPoint start, int[]? distances = null)
    {
        var dist = distances ?? new int[Cells.Length];
        Array.Fill(dist, -1);
        if (!IsWalkable(start.X, start.Y)) return 0;
        var queue = new Queue<int>();
        int s = start.Y * Width + start.X;
        dist[s] = 0; queue.Enqueue(s);
        int count = 0;
        while (queue.Count > 0)
        {
            int i = queue.Dequeue(); count++;
            int x = i % Width, y = i / Width;
            Visit(x + 1, y); Visit(x - 1, y); Visit(x, y + 1); Visit(x, y - 1);
            void Visit(int nx, int ny)
            {
                if (!IsWalkable(nx, ny)) return;
                int ni = ny * Width + nx;
                if (dist[ni] >= 0) return;
                dist[ni] = dist[i] + 1;
                queue.Enqueue(ni);
            }
        }
        return count;
    }

    /// <summary>Labels 4-connected walkable regions (labels[i] = region id or -1) and returns the region count.</summary>
    public int LabelRegions(int[] labels)
    {
        Array.Fill(labels, -1);
        int regions = 0;
        var stack = new Stack<int>();
        for (int i = 0; i < Cells.Length; i++)
        {
            if (labels[i] >= 0 || !Walkable(Cells[i])) continue;
            labels[i] = regions;
            stack.Push(i);
            while (stack.Count > 0)
            {
                int c = stack.Pop();
                int x = c % Width, y = c / Width;
                Try(x + 1, y); Try(x - 1, y); Try(x, y + 1); Try(x, y - 1);
                void Try(int nx, int ny)
                {
                    if (!IsWalkable(nx, ny)) return;
                    int ni = ny * Width + nx;
                    if (labels[ni] >= 0) return;
                    labels[ni] = regions;
                    stack.Push(ni);
                }
            }
            regions++;
        }
        return regions;
    }

    /// <summary>Walkable regions as cell lists, largest first.</summary>
    public List<List<GridPoint>> GetRegions()
    {
        var labels = new int[Cells.Length];
        int n = LabelRegions(labels);
        var regions = new List<List<GridPoint>>(n);
        for (int r = 0; r < n; r++) regions.Add(new List<GridPoint>());
        for (int i = 0; i < labels.Length; i++) if (labels[i] >= 0) regions[labels[i]].Add(new GridPoint(i % Width, i / Width));
        regions.Sort((a, b) => b.Count != a.Count ? b.Count.CompareTo(a.Count) : CompareFirst(a, b));
        return regions;

        static int CompareFirst(List<GridPoint> a, List<GridPoint> b) =>
            a[0].Y != b[0].Y ? a[0].Y.CompareTo(b[0].Y) : a[0].X.CompareTo(b[0].X);
    }

    /// <summary>True when every walkable cell is reachable from every other (and at least one exists).</summary>
    public bool IsConnected()
    {
        var labels = new int[Cells.Length];
        return LabelRegions(labels) == 1;
    }

    /// <summary>Fills every region except the largest with <paramref name="fill"/>. Returns cells removed.</summary>
    public int KeepLargestRegion(int fill = Tiles.Wall)
    {
        var regions = GetRegions();
        int removed = 0;
        for (int r = 1; r < regions.Count; r++)
            foreach (var p in regions[r]) { this[p] = fill; removed++; }
        return removed;
    }

    /// <summary>
    /// Guarantees connectivity by carving L-shaped corridors (of <paramref name="corridorTile"/>) from each smaller
    /// region to the closest cell of the main region, until a single region remains. Deterministic.
    /// </summary>
    public void ConnectRegions(int corridorTile = Tiles.Floor)
    {
        for (int guard = 0; guard < 10_000; guard++)
        {
            var regions = GetRegions();
            if (regions.Count <= 1) return;
            var main = regions[0];
            var other = regions[^1]; // smallest first keeps corridors short
            // closest pair by Manhattan distance; sample to bound cost on huge regions
            int stepA = Math.Max(1, main.Count / 2048), stepB = Math.Max(1, other.Count / 256);
            int best = int.MaxValue; GridPoint pa = main[0], pb = other[0];
            for (int i = 0; i < main.Count; i += stepA)
            for (int j = 0; j < other.Count; j += stepB)
            {
                int d = Math.Abs(main[i].X - other[j].X) + Math.Abs(main[i].Y - other[j].Y);
                if (d < best) { best = d; pa = main[i]; pb = other[j]; }
            }
            CarveL(pb, pa, corridorTile);
        }
    }

    /// <summary>Carves a horizontal-then-vertical corridor between two cells (only overwriting non-walkable cells).</summary>
    public void CarveL(GridPoint from, GridPoint to, int tile = Tiles.Floor)
    {
        int x = from.X, y = from.Y;
        while (x != to.X) { x += Math.Sign(to.X - x); if (!IsWalkable(x, y)) this[x, y] = tile; }
        while (y != to.Y) { y += Math.Sign(to.Y - y); if (!IsWalkable(x, y)) this[x, y] = tile; }
    }

    /// <summary>
    /// Picks a spawn and an exit inside the largest region: spawn is the region cell closest to
    /// <paramref name="spawnHint"/> (default: top-left corner); exit is the cell farthest from spawn by walking
    /// distance. Returns false when there is no walkable cell.
    /// </summary>
    public bool FindSpawnAndExit(out GridPoint spawn, out GridPoint exit, GridPoint? spawnHint = null)
    {
        spawn = exit = default;
        var regions = GetRegions();
        if (regions.Count == 0) return false;
        var hint = spawnHint ?? new GridPoint(0, 0);
        int best = int.MaxValue;
        foreach (var p in regions[0])
        {
            int d = Math.Abs(p.X - hint.X) + Math.Abs(p.Y - hint.Y);
            if (d < best) { best = d; spawn = p; }
        }
        var dist = new int[Cells.Length];
        FloodFill(spawn, dist);
        int far = -1;
        for (int i = 0; i < dist.Length; i++) if (dist[i] > far) { far = dist[i]; exit = new GridPoint(i % Width, i / Width); }
        return true;
    }

    /// <summary>Writes <see cref="Tiles.Spawn"/> and <see cref="Tiles.Exit"/> tiles using <see cref="FindSpawnAndExit"/>.</summary>
    public bool PlaceSpawnAndExit(GridPoint? spawnHint = null)
    {
        if (!FindSpawnAndExit(out var s, out var e, spawnHint)) return false;
        this[s] = Tiles.Spawn;
        this[e] = Tiles.Exit;
        return true;
    }

    // ------------------------------------------------------------------ conversions

    /// <summary>Converts to a navigation grid: walkable tiles cost 1, others 0.</summary>
    public NavGrid ToNavGrid(float cellSize = 16f)
    {
        var nav = new NavGrid(Width, Height, 0) { CellSize = cellSize };
        for (int i = 0; i < Cells.Length; i++) nav.Costs[i] = Walkable(Cells[i]) ? (byte)1 : (byte)0;
        return nav;
    }

    /// <summary>Copies into a new <c>int[Width, Height]</c> indexed [x, y].</summary>
    public int[,] ToArray()
    {
        var a = new int[Width, Height];
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++) a[x, y] = Cells[y * Width + x];
        return a;
    }

    /// <summary>Creates a grid from an <c>int[width, height]</c> array indexed [x, y].</summary>
    public static TileGrid FromArray(int[,] tiles)
    {
        var g = new TileGrid(tiles.GetLength(0), tiles.GetLength(1), 0);
        for (int y = 0; y < g.Height; y++)
        for (int x = 0; x < g.Width; x++) g[x, y] = tiles[x, y];
        return g;
    }

    /// <summary>Renders rows of characters using a tile→char legend (inverse of <see cref="Tiles.DefaultLegend"/> by default).</summary>
    public string[] ToAscii(IReadOnlyDictionary<char, int>? legend = null)
    {
        legend ??= Tiles.DefaultLegend;
        var inverse = new Dictionary<int, char>();
        foreach (var (ch, t) in legend) inverse.TryAdd(t, ch);
        var rows = new string[Height];
        var sb = new StringBuilder(Width);
        for (int y = 0; y < Height; y++)
        {
            sb.Clear();
            for (int x = 0; x < Width; x++) sb.Append(inverse.TryGetValue(this[x, y], out var c) ? c : '?');
            rows[y] = sb.ToString();
        }
        return rows;
    }

    /// <summary>
    /// Parses rows of characters. Unknown characters become <paramref name="unknownTile"/>; short rows are
    /// padded with it. Width is the longest row.
    /// </summary>
    public static TileGrid FromAscii(IReadOnlyList<string> rows, IReadOnlyDictionary<char, int>? legend = null, int unknownTile = Tiles.Wall)
    {
        legend ??= Tiles.DefaultLegend;
        int w = 1;
        foreach (var r in rows) w = Math.Max(w, r.Length);
        var g = new TileGrid(w, Math.Max(1, rows.Count), unknownTile);
        for (int y = 0; y < rows.Count; y++)
        for (int x = 0; x < rows[y].Length; x++)
            g[x, y] = legend.TryGetValue(rows[y][x], out var t) ? t : unknownTile;
        return g;
    }

    public override string ToString() => string.Join('\n', ToAscii());
}

using Blitz.Net.Mathematics;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Editor.Tools.Tilemap;

/// <summary>The tile palette's brushes.</summary>
public enum TileBrush : byte { Pencil, Rectangle, Fill, Line, Eraser, Picker, Terrain }

/// <summary>One cell changed by a stroke.</summary>
public readonly record struct TileCellChange(int X, int Y, ushort Old, ushort New);

/// <summary>
/// A rectangular block of tile ids (a multi-tile stamp picked from the palette). Id 0 cells are skipped when painting,
/// so irregular stamps don't erase. Painting a stamp over an area repeats it as a pattern anchored at the stroke start.
/// </summary>
public sealed class TileStamp(int width, int height, ushort[] ids)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public ushort[] Ids { get; } = ids;

    public static TileStamp Single(ushort id) => new(1, 1, [id]);

    /// <summary>The id for cell (x, y) when the pattern is anchored at (ax, ay).</summary>
    public ushort At(int x, int y, int ax, int ay) =>
        Ids[MathB.PositiveMod(y - ay, Height) * Width + MathB.PositiveMod(x - ax, Width)];

    /// <summary>A stamp covering a rectangle of a tile set laid out <paramref name="columns"/> tiles wide (ids row-major from 1).</summary>
    public static TileStamp FromPalette(int columns, int x0, int y0, int w, int h)
    {
        var ids = new ushort[w * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            ids[y * w + x] = (ushort)((y0 + y) * columns + x0 + x + 1);
        return new TileStamp(w, h, ids);
    }
}

/// <summary>
/// Records the cells a brush stroke changes, applying them to the map live. The first write to a cell keeps its
/// original id, so the stroke ends as a minimal diff (only cells whose final id differs from the original).
/// </summary>
public sealed class TileStroke(TileMap map)
{
    private readonly Dictionary<(int, int), ushort> _original = [];

    public TileMap Map { get; } = map;

    public void Set(int x, int y, ushort id)
    {
        ushort old = Map.GetTile(x, y);
        if (old == id) return;
        _original.TryAdd((x, y), old);
        Map.SetTile(x, y, id);
    }

    /// <summary>Puts every touched cell back (cancel, or redrawing a rectangle/line preview).</summary>
    public void Revert()
    {
        foreach (var ((x, y), id) in _original) Map.SetTile(x, y, id);
        _original.Clear();
    }

    /// <summary>The net changes, sorted by row then column (deterministic).</summary>
    public TileCellChange[] Changes() => _original
        .Select(kv => new TileCellChange(kv.Key.Item1, kv.Key.Item2, kv.Value, Map.GetTile(kv.Key.Item1, kv.Key.Item2)))
        .Where(c => c.Old != c.New).OrderBy(c => c.Y).ThenBy(c => c.X).ToArray();
}

/// <summary>
/// A finished brush stroke as one undo step. It stores only the changed cells (old and new id), never a snapshot of
/// the map, and finds the tile map node by index path so it survives undo of structural edits.
/// </summary>
public sealed class TileStrokeCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly int[] _path;

    public TileStrokeCommand(SceneDocument doc, TileMapNode node, TileCellChange[] changes, string name = "Paint tiles")
    {
        _doc = doc; _path = NodePaths.Of(doc.Root, node); Changes = changes; Name = name;
    }

    public override string Name { get; }
    public TileCellChange[] Changes { get; }

    public override void Do() => Apply(true);
    public override void Undo() => Apply(false);

    private void Apply(bool forward)
    {
        var node = (TileMapNode)NodePaths.Resolve(_doc.Root, _path);
        foreach (var c in Changes) node.Map.SetTile(c.X, c.Y, forward ? c.New : c.Old);
        _doc.NotifyChanged(SceneChangeKind.Properties, node);
    }
}

/// <summary>Brush shapes and painting algorithms. Pure functions over a <see cref="TileStroke"/>.</summary>
public static class TileBrushes
{
    /// <summary>Cells on the line from (x0, y0) to (x1, y1) (Bresenham, both ends included).</summary>
    public static IEnumerable<(int X, int Y)> Line(int x0, int y0, int x1, int y1)
    {
        int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1, dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1, err = dx + dy;
        while (true)
        {
            yield return (x0, y0);
            if (x0 == x1 && y0 == y1) yield break;
            int e2 = 2 * err;
            if (e2 >= dy) { err += dy; x0 += sx; }
            if (e2 <= dx) { err += dx; y0 += sy; }
        }
    }

    /// <summary>Cells of the rectangle spanned by two corners (inclusive).</summary>
    public static IEnumerable<(int X, int Y)> Rect(int x0, int y0, int x1, int y1)
    {
        for (int y = Math.Min(y0, y1); y <= Math.Max(y0, y1); y++)
        for (int x = Math.Min(x0, x1); x <= Math.Max(x0, x1); x++)
            yield return (x, y);
    }

    /// <summary>Paints a stamp with its top-left at (x, y) (zero ids skipped).</summary>
    public static void Stamp(TileStroke s, TileStamp stamp, int x, int y)
    {
        for (int j = 0; j < stamp.Height; j++)
        for (int i = 0; i < stamp.Width; i++)
            if (stamp.Ids[j * stamp.Width + i] is var id && id != 0) s.Set(x + i, y + j, id);
    }

    /// <summary>Fills cells with the stamp's repeating pattern anchored at (ax, ay); <paramref name="erase"/> writes 0.</summary>
    public static void Area(TileStroke s, IEnumerable<(int X, int Y)> cells, TileStamp stamp, int ax, int ay, bool erase)
    {
        foreach (var (x, y) in cells)
        {
            ushort id = erase ? (ushort)0 : stamp.At(x, y, ax, ay);
            if (erase || id != 0) s.Set(x, y, id);
        }
    }

    /// <summary>
    /// Flood fills the 4-connected region of cells sharing the start cell's id. Maps are infinite, so the fill is
    /// bounded by the used area grown by one cell (and at most <paramref name="maxCells"/> cells).
    /// </summary>
    public static List<(int X, int Y)> FloodRegion(TileMap map, int x, int y, int maxCells = 65536)
    {
        var used = map.GetUsedCellBounds();
        var bounds = used.IsEmpty ? new RectI(x, y, 1, 1) : Union(used, new RectI(x, y, 1, 1));
        bounds = new RectI(bounds.X - 1, bounds.Y - 1, bounds.Width + 2, bounds.Height + 2);
        ushort target = map.GetTile(x, y);
        var result = new List<(int, int)>();
        var seen = new HashSet<(int, int)> { (x, y) };
        var queue = new Queue<(int X, int Y)>();
        queue.Enqueue((x, y));
        while (queue.Count > 0 && result.Count < maxCells)
        {
            var (cx, cy) = queue.Dequeue();
            result.Add((cx, cy));
            foreach (var (nx, ny) in (ReadOnlySpan<(int, int)>)[(cx + 1, cy), (cx - 1, cy), (cx, cy + 1), (cx, cy - 1)])
            {
                if (nx < bounds.X || ny < bounds.Y || nx >= bounds.Right || ny >= bounds.Bottom) continue;
                if (map.GetTile(nx, ny) != target || !seen.Add((nx, ny))) continue;
                queue.Enqueue((nx, ny));
            }
        }
        return result;
    }

    private static RectI Union(RectI a, RectI b)
    {
        int x0 = Math.Min(a.X, b.X), y0 = Math.Min(a.Y, b.Y), x1 = Math.Max(a.Right, b.Right), y1 = Math.Max(a.Bottom, b.Bottom);
        return new RectI(x0, y0, x1 - x0, y1 - y0);
    }

    // ------------------------------------------------------------------ autotile terrain

    /// <summary>
    /// Paints (or with <paramref name="erase"/>, removes) terrain on <paramref name="cells"/> through the terrain's
    /// <see cref="AutoTiler"/>, then re-tiles the painted cells and their neighbours so edges and corners join up.
    /// For <see cref="AutoTileMode.WangCorners16"/>, cells address terrain-grid vertices (tile corners).
    /// </summary>
    public static void PaintTerrain(TileStroke s, TileTerrain terrain, IEnumerable<(int X, int Y)> cells, bool erase)
    {
        var tiler = terrain.CreateAutoTiler();
        var map = s.Map;
        var painted = cells.ToHashSet();
        if (painted.Count == 0) return;
        if (tiler.Mode == AutoTileMode.WangCorners16) { PaintWang(s, tiler, painted, erase); return; }

        bool IsTerrain(int x, int y) => painted.Contains((x, y)) ? !erase : tiler.Members.Contains(map.GetTile(x, y));
        var refresh = new HashSet<(int, int)>();
        foreach (var (x, y) in painted)
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
                refresh.Add((x + dx, y + dy));
        foreach (var (x, y) in refresh.OrderBy(c => c.Item2).ThenBy(c => c.Item1))
        {
            if (IsTerrain(x, y)) s.Set(x, y, tiler.TileForMask(tiler.ComputeMask(x, y, IsTerrain)));
            else if (painted.Contains((x, y))) s.Set(x, y, 0);
        }
    }

    private static void PaintWang(TileStroke s, AutoTiler tiler, HashSet<(int X, int Y)> vertices, bool erase)
    {
        var map = s.Map;
        // Mask of each terrain tile, to read which corners (vertices) are terrain today.
        var maskOf = new Dictionary<ushort, int>();
        for (int m = 1; m < 16; m++) maskOf.TryAdd(tiler.TileForMask(m), m);
        int Mask(int x, int y) => maskOf.TryGetValue(map.GetTile(x, y), out var m) ? m : 0;
        // Vertex (vx, vy) is NW of tile (vx,vy), NE of (vx-1,vy), SE of (vx-1,vy-1), SW of (vx,vy-1).
        bool Existing(int vx, int vy) =>
            (Mask(vx, vy) & 8) != 0 || (Mask(vx - 1, vy) & 1) != 0 || (Mask(vx - 1, vy - 1) & 2) != 0 || (Mask(vx, vy - 1) & 4) != 0;
        var snapshot = new Dictionary<(int, int), bool>();
        bool IsVertex(int vx, int vy)
        {
            if (vertices.Contains((vx, vy))) return !erase;
            if (!snapshot.TryGetValue((vx, vy), out var v)) snapshot[(vx, vy)] = v = Existing(vx, vy);
            return v;
        }
        var tiles = new HashSet<(int, int)>();
        foreach (var (vx, vy) in vertices)
        {
            tiles.Add((vx, vy)); tiles.Add((vx - 1, vy)); tiles.Add((vx - 1, vy - 1)); tiles.Add((vx, vy - 1));
            // Read all neighbouring vertex states before any tile changes.
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) IsVertex(vx + dx, vy + dy);
        }
        foreach (var (x, y) in tiles.OrderBy(c => c.Item2).ThenBy(c => c.Item1))
        {
            int mask = tiler.ComputeMask(x, y, IsVertex);
            s.Set(x, y, mask == 0 ? (ushort)0 : tiler.TileForMask(mask));
        }
    }
}

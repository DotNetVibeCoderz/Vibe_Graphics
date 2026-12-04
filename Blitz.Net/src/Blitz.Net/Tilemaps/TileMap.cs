using System.Numerics;
using System.Runtime.CompilerServices;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Navigation;

namespace Blitz.Net.Tilemaps;

/// <summary>Fills a freshly created chunk; called by <see cref="TileMap"/> when streaming.</summary>
public interface IChunkGenerator
{
    /// <summary>Writes <c>ChunkSize²</c> tile ids for chunk (cx, cy), row-major, into <paramref name="tiles"/>.</summary>
    void Generate(int chunkX, int chunkY, int chunkSize, Span<ushort> tiles);
}

/// <summary>A square block of tiles. Chunks are created on demand, so the map is effectively infinite.</summary>
public sealed class TileChunk
{
    internal TileChunk(int cx, int cy, int size) { X = cx; Y = cy; Tiles = new ushort[size * size]; }

    public int X { get; }
    public int Y { get; }
    public ushort[] Tiles { get; }
    /// <summary>True once a tile has been edited after generation; modified chunks are never unloaded.</summary>
    public bool Modified { get; internal set; }
    public int NonEmptyCount { get; internal set; }
    public bool HasAnimatedTiles { get; internal set; }

    internal Texture2D? Baked;
    internal bool BakeDirty = true;
    internal int LastTouchedFrame;
}

/// <summary>
/// An infinite, chunked tile layer. Tiles live in <see cref="ChunkSize"/>² chunks keyed by chunk coordinate;
/// only chunks near the camera need to exist. Static tiles of a chunk are pre-rendered ("baked") into one
/// texture, so drawing a screen full of tiles costs a handful of blits instead of thousands.
/// Animated tiles are drawn individually each frame on top of the bake.
/// </summary>
public sealed class TileMap
{
    private readonly Dictionary<long, TileChunk> _chunks = [];
    private int _frame;

    public TileMap(TileSet tileSet, int chunkSize = 32)
    {
        TileSet = tileSet;
        ChunkSize = chunkSize;
    }

    public TileSet TileSet { get; }
    public int ChunkSize { get; }
    public int TileWidth => TileSet.TileWidth;
    public int TileHeight => TileSet.TileHeight;

    /// <summary>Generates chunks on demand for streaming worlds; null means missing chunks are empty.</summary>
    public IChunkGenerator? Generator { get; set; }

    /// <summary>Raised when a chunk is generated or loaded, e.g. to spawn entities or add colliders.</summary>
    public event Action<TileChunk>? ChunkLoaded;
    /// <summary>Raised before a chunk is unloaded.</summary>
    public event Action<TileChunk>? ChunkUnloaded;
    /// <summary>Raised when a single tile changes: (x, y, oldId, newId).</summary>
    public event Action<int, int, ushort, ushort>? TileChanged;

    public int ChunkCount => _chunks.Count;
    public IEnumerable<TileChunk> Chunks => _chunks.Values;

    /// <summary>Enable baking of chunk textures (default on). Off for maps that change every frame.</summary>
    public bool BakeChunks { get; set; } = true;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Key(int cx, int cy) => (long)cx << 32 | (uint)cy;

    // ------------------------------------------------------------------ tiles

    public TileChunk? GetChunk(int cx, int cy) => _chunks.GetValueOrDefault(Key(cx, cy));

    /// <summary>Returns the chunk, generating it if needed.</summary>
    public TileChunk GetOrCreateChunk(int cx, int cy)
    {
        if (_chunks.TryGetValue(Key(cx, cy), out var c)) return c;
        c = new TileChunk(cx, cy, ChunkSize);
        Generator?.Generate(cx, cy, ChunkSize, c.Tiles);
        RecountChunk(c);
        _chunks[Key(cx, cy)] = c;
        ChunkLoaded?.Invoke(c);
        return c;
    }

    private void RecountChunk(TileChunk c)
    {
        int n = 0; bool anim = false;
        foreach (var t in c.Tiles)
        {
            if (t == 0) continue;
            n++;
            if (TileSet.Get(t) is { IsAnimated: true }) anim = true;
        }
        c.NonEmptyCount = n; c.HasAnimatedTiles = anim; c.BakeDirty = true;
    }

    /// <summary>Tile id at a cell; 0 when empty or the chunk is not loaded (does not generate).</summary>
    public ushort GetTile(int x, int y)
    {
        int cx = MathB.FloorDiv(x, ChunkSize), cy = MathB.FloorDiv(y, ChunkSize);
        if (!_chunks.TryGetValue(Key(cx, cy), out var c)) return 0;
        return c.Tiles[MathB.PositiveMod(y, ChunkSize) * ChunkSize + MathB.PositiveMod(x, ChunkSize)];
    }

    public void SetTile(int x, int y, ushort id)
    {
        int cx = MathB.FloorDiv(x, ChunkSize), cy = MathB.FloorDiv(y, ChunkSize);
        var c = GetOrCreateChunk(cx, cy);
        int i = MathB.PositiveMod(y, ChunkSize) * ChunkSize + MathB.PositiveMod(x, ChunkSize);
        ushort old = c.Tiles[i];
        if (old == id) return;
        c.Tiles[i] = id;
        c.Modified = true;
        c.BakeDirty = true;
        c.NonEmptyCount += (id != 0 ? 1 : 0) - (old != 0 ? 1 : 0);
        if (id != 0 && TileSet.Get(id) is { IsAnimated: true }) c.HasAnimatedTiles = true;
        TileChanged?.Invoke(x, y, old, id);
    }

    public void FillRect(int x, int y, int w, int h, ushort id)
    {
        for (int j = y; j < y + h; j++)
        for (int i = x; i < x + w; i++) SetTile(i, j, id);
    }

    /// <summary>Fills from a 2D char layout; <paramref name="legend"/> maps characters to tile ids.</summary>
    public void SetFromStrings(int originX, int originY, IReadOnlyList<string> rows, IReadOnlyDictionary<char, ushort> legend)
    {
        for (int y = 0; y < rows.Count; y++)
        for (int x = 0; x < rows[y].Length; x++)
            if (legend.TryGetValue(rows[y][x], out var id)) SetTile(originX + x, originY + y, id);
    }

    public TileFlags GetFlags(int x, int y) => TileSet.GetFlags(GetTile(x, y));
    public bool IsSolid(int x, int y) => (GetFlags(x, y) & TileFlags.Solid) != 0;

    public GridPoint WorldToCell(Vector2 world) => new(MathB.FloorToInt(world.X / TileWidth), MathB.FloorToInt(world.Y / TileHeight));
    public Vector2 CellToWorld(int x, int y) => new(x * TileWidth, y * TileHeight);
    public Vector2 CellCenter(int x, int y) => new((x + 0.5f) * TileWidth, (y + 0.5f) * TileHeight);

    /// <summary>Bounds in cells of all loaded non-empty chunks.</summary>
    public RectI GetUsedCellBounds()
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        foreach (var c in _chunks.Values)
        {
            if (c.NonEmptyCount == 0) continue;
            for (int i = 0; i < c.Tiles.Length; i++)
            {
                if (c.Tiles[i] == 0) continue;
                int x = c.X * ChunkSize + i % ChunkSize, y = c.Y * ChunkSize + i / ChunkSize;
                minX = Math.Min(minX, x); minY = Math.Min(minY, y); maxX = Math.Max(maxX, x); maxY = Math.Max(maxY, y);
            }
        }
        return minX == int.MaxValue ? default : new RectI(minX, minY, maxX - minX + 1, maxY - minY + 1);
    }

    // ------------------------------------------------------------------ streaming

    /// <summary>
    /// Ensures chunks within <paramref name="loadRadius"/> chunks of the world point exist, and unloads
    /// unmodified chunks farther than <paramref name="unloadRadius"/>. Generates at most
    /// <paramref name="maxNewChunks"/> per call to spread the cost over frames.
    /// </summary>
    public int Stream(Vector2 worldCenter, int loadRadius = 2, int unloadRadius = 4, int maxNewChunks = 4)
    {
        _frame++;
        int ccx = MathB.FloorToInt(worldCenter.X / (TileWidth * ChunkSize)), ccy = MathB.FloorToInt(worldCenter.Y / (TileHeight * ChunkSize));
        int created = 0;
        // Spiral-ish order: nearest chunks first.
        for (int r = 0; r <= loadRadius && created < maxNewChunks; r++)
        for (int dy = -r; dy <= r && created < maxNewChunks; dy++)
        for (int dx = -r; dx <= r && created < maxNewChunks; dx++)
        {
            if (Math.Max(Math.Abs(dx), Math.Abs(dy)) != r) continue;
            if (!_chunks.ContainsKey(Key(ccx + dx, ccy + dy))) { GetOrCreateChunk(ccx + dx, ccy + dy); created++; }
        }
        List<long>? remove = null;
        foreach (var (key, c) in _chunks)
        {
            if (c.Modified) continue;
            if (Math.Max(Math.Abs(c.X - ccx), Math.Abs(c.Y - ccy)) > unloadRadius) (remove ??= []).Add(key);
        }
        if (remove != null)
            foreach (var k in remove)
            {
                ChunkUnloaded?.Invoke(_chunks[k]);
                _chunks.Remove(k);
            }
        return created;
    }

    public void Clear() { _chunks.Clear(); }

    // ------------------------------------------------------------------ rendering

    /// <summary>Draws tiles intersecting <paramref name="worldView"/>. The batch must be in world space.</summary>
    public void Draw(SpriteBatch batch, Rect worldView, Vector2 offset, Color tint, double time)
    {
        int cw = TileWidth * ChunkSize, ch = TileHeight * ChunkSize;
        int cx0 = MathB.FloorToInt((worldView.X - offset.X) / cw), cx1 = MathB.FloorToInt((worldView.Right - offset.X) / cw);
        int cy0 = MathB.FloorToInt((worldView.Y - offset.Y) / ch), cy1 = MathB.FloorToInt((worldView.Bottom - offset.Y) / ch);
        for (int cy = cy0; cy <= cy1; cy++)
        for (int cx = cx0; cx <= cx1; cx++)
        {
            if (!_chunks.TryGetValue(Key(cx, cy), out var c) || c.NonEmptyCount == 0) continue;
            c.LastTouchedFrame = _frame;
            var origin = offset + new Vector2(cx * cw, cy * ch);
            if (BakeChunks)
            {
                if (c.BakeDirty || c.Baked == null) Bake(c);
                batch.Draw(new TextureRegion(c.Baked!), origin, tint);
            }
            else DrawChunkTiles(batch, c, origin, tint, worldView, animatedOnly: false, time);
            if (c.HasAnimatedTiles) DrawChunkTiles(batch, c, origin, tint, worldView, animatedOnly: true, time);
        }
    }

    private void DrawChunkTiles(SpriteBatch batch, TileChunk c, Vector2 origin, Color tint, Rect view, bool animatedOnly, double time)
    {
        int tw = TileWidth, th = TileHeight;
        for (int ty = 0; ty < ChunkSize; ty++)
        {
            float wy = origin.Y + ty * th;
            if (wy + th < view.Y || wy > view.Bottom) continue;
            for (int tx = 0; tx < ChunkSize; tx++)
            {
                ushort id = c.Tiles[ty * ChunkSize + tx];
                if (id == 0) continue;
                var def = TileSet.Get(id);
                if (def == null) continue;
                bool anim = def.IsAnimated;
                if (animatedOnly != anim) continue; // animated tiles always draw in their own pass
                var region = anim ? def.AnimationFrames![(int)(time * def.AnimationFps) % def.AnimationFrames.Length] : def.Region;
                batch.Draw(region, new Vector2(origin.X + tx * tw, wy), tint);
            }
        }
    }

    private void Bake(TileChunk c)
    {
        c.Baked ??= new Texture2D(TileWidth * ChunkSize, TileHeight * ChunkSize);
        Array.Clear(c.Baked.Pixels);
        var batch = new SpriteBatch(ChunkSize * ChunkSize) { ParallelThreshold = int.MaxValue };
        batch.Begin(c.Baked);
        for (int ty = 0; ty < ChunkSize; ty++)
        for (int tx = 0; tx < ChunkSize; tx++)
        {
            ushort id = c.Tiles[ty * ChunkSize + tx];
            var def = id == 0 ? null : TileSet.Get(id);
            if (def == null || def.IsAnimated) continue;
            batch.Draw(def.Region, new Vector2(tx * TileWidth, ty * TileHeight), Color.White);
        }
        batch.End();
        c.BakeDirty = false;
    }

    // ------------------------------------------------------------------ queries for other systems

    /// <summary>
    /// Merges solid tiles in a cell range into as few rectangles as possible (greedy: horizontal runs,
    /// then stacked vertically). Feed the result to a physics world as static boxes, or to lighting as occluders.
    /// </summary>
    public List<Rect> GetMergedRects(RectI cells, TileFlags flags = TileFlags.Solid)
    {
        var result = new List<Rect>();
        var runs = new Dictionary<(int X, int W), (int Y, int H)>();
        var next = new Dictionary<(int X, int W), (int Y, int H)>();
        for (int y = cells.Y; y <= cells.Bottom; y++)
        {
            next.Clear();
            if (y < cells.Bottom)
            {
                int x = cells.X;
                while (x < cells.Right)
                {
                    if ((GetFlags(x, y) & flags) == 0) { x++; continue; }
                    int start = x;
                    while (x < cells.Right && (GetFlags(x, y) & flags) != 0) x++;
                    var key = (start, x - start);
                    next[key] = runs.TryGetValue(key, out var r) ? (r.Y, r.H + 1) : (y, 1);
                }
            }
            foreach (var (key, r) in runs)
                if (!next.ContainsKey(key))
                    result.Add(new Rect(key.X * TileWidth, r.Y * TileHeight, key.W * TileWidth, r.H * TileHeight));
            (runs, next) = (next, runs);
        }
        return result;
    }

    /// <summary>Builds a navigation grid covering <paramref name="cells"/> from each tile's <see cref="TileDefinition.NavCost"/>.</summary>
    public NavGrid ToNavGrid(RectI cells)
    {
        var grid = new NavGrid(cells.Width, cells.Height) { CellSize = TileWidth };
        for (int y = 0; y < cells.Height; y++)
        for (int x = 0; x < cells.Width; x++)
        {
            ushort id = GetTile(cells.X + x, cells.Y + y);
            grid.Costs[y * cells.Width + x] = id == 0 ? (byte)1 : TileSet.Get(id)?.NavCost ?? 1;
        }
        return grid;
    }
}

namespace Blitz.Net.Tilemaps;

/// <summary>Which neighbourhood an <see cref="AutoTiler"/> rule looks at.</summary>
public enum AutoTileMode : byte
{
    /// <summary>4-bit edge mask (N=1, E=2, S=4, W=8): 16 tiles. Simple walls, pipes, roads.</summary>
    Edges16,
    /// <summary>8-neighbour "blob" with corners only counted when both adjacent edges match: 47 distinct tiles.</summary>
    Blob47,
    /// <summary>2-corner Wang tiles: each tile corner is terrain or not (NE=1, SE=2, SW=4, NW=8): 16 tiles.
    /// Use with a terrain grid offset by half a tile, the standard for smooth terrain transitions.</summary>
    WangCorners16,
}

/// <summary>
/// Rule tiles. Paint a terrain (a set of cells that "belong together") and the auto-tiler picks the tile
/// variant from the neighbours. A rule is a lookup table from neighbour mask to tile id; the default
/// tables assume the variants are laid out in mask order, which is what <see cref="CreateSequential"/> builds.
/// </summary>
public sealed class AutoTiler
{
    private readonly ushort[] _lookup;

    public AutoTileMode Mode { get; }

    /// <summary>Tile ids that count as "same terrain" when computing masks (defaults to every id the rule outputs).</summary>
    public HashSet<ushort> Members { get; } = [];

    private AutoTiler(AutoTileMode mode, ushort[] lookup)
    {
        Mode = mode; _lookup = lookup;
        foreach (var id in lookup) if (id != 0) Members.Add(id);
    }

    /// <summary>
    /// Builds a rule whose variants are consecutive tile ids starting at <paramref name="firstTileId"/>,
    /// ordered by mask (Edges16 / WangCorners16: mask 0..15; Blob47: the 47 canonical masks in ascending order).
    /// </summary>
    public static AutoTiler CreateSequential(AutoTileMode mode, ushort firstTileId)
    {
        if (mode == AutoTileMode.Blob47)
        {
            var lookup = new ushort[256];
            for (int m = 0; m < 256; m++) lookup[m] = (ushort)(firstTileId + Array.IndexOf(BlobCanonical, ReduceBlob(m)));
            return new AutoTiler(mode, lookup);
        }
        var l16 = new ushort[16];
        for (int m = 0; m < 16; m++) l16[m] = (ushort)(firstTileId + m);
        return new AutoTiler(mode, l16);
    }

    /// <summary>Builds a rule from an explicit mask → tile table (length 16 or 256).</summary>
    public static AutoTiler FromTable(AutoTileMode mode, ushort[] table) => new(mode, (ushort[])table.Clone());

    /// <summary>The 47 distinct reduced blob masks, ascending.</summary>
    public static readonly int[] BlobCanonical = Enumerable.Range(0, 256).Select(ReduceBlob).Distinct().Order().ToArray();

    /// <summary>Drops corner bits whose two adjacent edges are not both set (they don't change the look).</summary>
    public static int ReduceBlob(int m)
    {
        // Bits: N=1, NE=2, E=4, SE=8, S=16, SW=32, W=64, NW=128
        if ((m & 1) == 0 || (m & 4) == 0) m &= ~2;
        if ((m & 4) == 0 || (m & 16) == 0) m &= ~8;
        if ((m & 16) == 0 || (m & 64) == 0) m &= ~32;
        if ((m & 64) == 0 || (m & 1) == 0) m &= ~128;
        return m;
    }

    /// <summary>Computes the mask for cell (x, y) given a membership test.</summary>
    public int ComputeMask(int x, int y, Func<int, int, bool> isTerrain)
    {
        switch (Mode)
        {
            case AutoTileMode.Edges16:
                return (isTerrain(x, y - 1) ? 1 : 0) | (isTerrain(x + 1, y) ? 2 : 0) | (isTerrain(x, y + 1) ? 4 : 0) | (isTerrain(x - 1, y) ? 8 : 0);
            case AutoTileMode.WangCorners16:
                // (x, y) addresses the tile; its corners are vertices (x+1,y), (x+1,y+1), (x,y+1), (x,y) of the terrain grid.
                return (isTerrain(x + 1, y) ? 1 : 0) | (isTerrain(x + 1, y + 1) ? 2 : 0) | (isTerrain(x, y + 1) ? 4 : 0) | (isTerrain(x, y) ? 8 : 0);
            default:
                int m = (isTerrain(x, y - 1) ? 1 : 0) | (isTerrain(x + 1, y - 1) ? 2 : 0) | (isTerrain(x + 1, y) ? 4 : 0) |
                        (isTerrain(x + 1, y + 1) ? 8 : 0) | (isTerrain(x, y + 1) ? 16 : 0) | (isTerrain(x - 1, y + 1) ? 32 : 0) |
                        (isTerrain(x - 1, y) ? 64 : 0) | (isTerrain(x - 1, y - 1) ? 128 : 0);
                return ReduceBlob(m);
        }
    }

    public ushort TileForMask(int mask) => _lookup[mask];

    /// <summary>
    /// Re-tiles every terrain cell of <paramref name="map"/> in the cell range from a terrain predicate,
    /// writing the matching variant (or leaving non-terrain cells untouched).
    /// </summary>
    public void Apply(TileMap map, Mathematics.RectI cells, Func<int, int, bool> isTerrain)
    {
        for (int y = cells.Y; y < cells.Bottom; y++)
        for (int x = cells.X; x < cells.Right; x++)
        {
            if (Mode != AutoTileMode.WangCorners16 && !isTerrain(x, y)) continue;
            int mask = ComputeMask(x, y, isTerrain);
            if (Mode == AutoTileMode.WangCorners16 && mask == 0) { map.SetTile(x, y, 0); continue; }
            map.SetTile(x, y, TileForMask(mask));
        }
    }

    /// <summary>Re-tiles terrain cells in place, using the map's current tiles (members of this rule) as the terrain.</summary>
    public void Refresh(TileMap map, Mathematics.RectI cells) =>
        Apply(map, cells, (x, y) => Members.Contains(map.GetTile(x, y)));
}

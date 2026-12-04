using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Tilemaps;

/// <summary>Per-tile behaviour flags.</summary>
[Flags]
public enum TileFlags : byte
{
    None = 0,
    /// <summary>Blocks movement; contributes to collision rectangles.</summary>
    Solid = 1,
    /// <summary>Solid only from above (jump-through platforms).</summary>
    OneWay = 2,
    /// <summary>Blocks light; contributes to light occluders.</summary>
    Opaque = 4,
    /// <summary>Dangerous (spikes, lava); games decide what that means.</summary>
    Hazard = 8,
    /// <summary>Climbable (ladders, vines).</summary>
    Climbable = 16,
}

/// <summary>Definition of one tile type in a <see cref="TileSet"/>.</summary>
public sealed class TileDefinition
{
    public required TextureRegion Region { get; init; }
    public TileFlags Flags { get; set; }
    /// <summary>Navigation cost for pathfinding (0 = blocked, 1 = normal).</summary>
    public byte NavCost { get; set; } = 1;
    /// <summary>Animated tiles cycle through these regions; null for static tiles.</summary>
    public TextureRegion[]? AnimationFrames { get; set; }
    public float AnimationFps { get; set; } = 6f;
    public Dictionary<string, string>? Properties { get; set; }

    public bool IsAnimated => AnimationFrames is { Length: > 1 };
}

/// <summary>
/// A palette of tiles cut from a grid-aligned texture. Tile id 0 is always "empty"; ids 1..N refer to
/// <see cref="Tiles"/>. Ids are <see cref="ushort"/>, so a set can hold up to 65535 tiles.
/// </summary>
public sealed class TileSet
{
    private readonly List<TileDefinition> _tiles = [];

    public int TileWidth { get; }
    public int TileHeight { get; }
    public IReadOnlyList<TileDefinition> Tiles => _tiles;
    public int Count => _tiles.Count;

    public TileSet(int tileWidth, int tileHeight) { TileWidth = tileWidth; TileHeight = tileHeight; }

    /// <summary>Creates a tile set with one tile per grid cell of <paramref name="texture"/>, row by row.</summary>
    public static TileSet FromGrid(Texture2D texture, int tileWidth, int tileHeight, int spacing = 0, int margin = 0)
    {
        var set = new TileSet(tileWidth, tileHeight);
        for (int y = margin; y + tileHeight <= texture.Height; y += tileHeight + spacing)
        for (int x = margin; x + tileWidth <= texture.Width; x += tileWidth + spacing)
            set.Add(new TextureRegion(texture, new RectI(x, y, tileWidth, tileHeight)));
        return set;
    }

    /// <summary>Adds a tile and returns its id (≥ 1).</summary>
    public ushort Add(TextureRegion region, TileFlags flags = TileFlags.None)
    {
        if (_tiles.Count >= ushort.MaxValue) throw new InvalidOperationException("Tile set is full.");
        _tiles.Add(new TileDefinition { Region = region, Flags = flags, NavCost = (flags & TileFlags.Solid) != 0 ? (byte)0 : (byte)1 });
        return (ushort)_tiles.Count;
    }

    public TileDefinition? Get(ushort id) => id == 0 || id > _tiles.Count ? null : _tiles[id - 1];
    public TileDefinition this[ushort id] => _tiles[id - 1];

    public TileFlags GetFlags(ushort id) => id == 0 || id > _tiles.Count ? TileFlags.None : _tiles[id - 1].Flags;

    public void SetFlags(ushort id, TileFlags flags)
    {
        var t = _tiles[id - 1];
        t.Flags = flags;
        t.NavCost = (flags & TileFlags.Solid) != 0 ? (byte)0 : t.NavCost == 0 ? (byte)1 : t.NavCost;
    }

    /// <summary>Marks several ids with the same flags.</summary>
    public void SetFlags(TileFlags flags, params ushort[] ids) { foreach (var id in ids) SetFlags(id, flags); }
}

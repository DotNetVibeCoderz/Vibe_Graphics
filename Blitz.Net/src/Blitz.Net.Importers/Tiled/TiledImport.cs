using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Importers.Tiled;

/// <summary>Options for converting a <see cref="TiledMap"/> into engine tile maps.</summary>
public sealed class TiledImportOptions
{
    /// <summary>Chunk size of the created <see cref="TileMap"/>s.</summary>
    public int ChunkSize { get; set; } = 32;
    /// <summary>Tiles with collision shapes drawn in Tiled's collision editor become <see cref="TileFlags.Solid"/> (default true).</summary>
    public bool CollisionShapesAreSolid { get; set; } = true;
    /// <summary>Custom mapping from a tile's properties and class to flags, applied after the built-in rules.</summary>
    public Func<TiledTile?, TiledTileset, TileFlags, TileFlags>? MapFlags { get; set; }
}

/// <summary>A Tiled tile layer and the engine map built from it.</summary>
public sealed record TiledLayerMap(TiledTileLayer Layer, TileMap Map);

/// <summary>
/// Converts a <see cref="TiledMap"/> into one shared <see cref="TileSet"/> and one <see cref="TileMap"/> per tile layer,
/// and builds scene nodes with <see cref="BuildScene"/>.
/// </summary>
/// <remarks>
/// <para><b>Ids.</b> Tiled global ids (several tilesets, each starting at its <c>firstgid</c>) are remapped to dense engine
/// ids in one <see cref="TileSet"/>. Flipped or rotated cells (Tiled's H/V/diagonal flags) become extra tile variants
/// with pre-flipped pixels, created on first use, so the renderer stays a plain blit.</para>
/// <para><b>Tile data.</b> Properties are copied to <see cref="TileDefinition.Properties"/>. Boolean properties named
/// <c>solid</c>/<c>collision</c>/<c>collides</c>/<c>blocked</c>, <c>oneway</c>/<c>platform</c>, <c>opaque</c>,
/// <c>hazard</c>/<c>damage</c> and <c>climbable</c>/<c>ladder</c>, a <c>flags</c> string such as <c>"Solid, Opaque"</c>,
/// a tile class with one of those names, and (by default) collision shapes set <see cref="TileFlags"/>. An integer
/// <c>navcost</c> sets <see cref="TileDefinition.NavCost"/>. Animations become <see cref="TileDefinition.AnimationFrames"/>;
/// uneven frame durations are expressed by repeating frames at the greatest common divisor of the durations.</para>
/// </remarks>
public sealed class TiledImport
{
    private readonly Dictionary<uint, ushort> _ids = [];
    private readonly List<TiledLayerMap> _layers = [];
    private Texture2D? _missing;

    private TiledImport(TiledMap map, TiledImportOptions options)
    {
        Map = map;
        Options = options;
        TileSet = new TileSet(Math.Max(1, map.TileWidth), Math.Max(1, map.TileHeight));
    }

    /// <summary>Builds the tile set and one tile map per tile layer (including layers inside groups).</summary>
    public static TiledImport Create(TiledMap map, TiledImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        var import = new TiledImport(map, options ?? new TiledImportOptions());
        foreach (var layer in map.AllLayers().OfType<TiledTileLayer>())
        {
            var tm = new TileMap(import.TileSet, import.Options.ChunkSize);
            layer.ForEachTile((x, y, gid) =>
            {
                ushort id = import.GetTileId(gid);
                if (id != 0) tm.SetTile(x, y, id);
            });
            import._layers.Add(new TiledLayerMap(layer, tm));
        }
        return import;
    }

    /// <summary>Loads and converts a map in one call.</summary>
    public static TiledImport Load(string path, ImportContext? context = null, TiledImportOptions? options = null) =>
        Create(TiledReader.Load(path, context ?? ImportContext.FileSystem()), options);

    public TiledMap Map { get; }
    public TiledImportOptions Options { get; }

    /// <summary>The tile set shared by every layer map.</summary>
    public TileSet TileSet { get; }

    /// <summary>Tile layers in draw order with their engine maps.</summary>
    public IReadOnlyList<TiledLayerMap> TileLayers => _layers;

    /// <summary>The engine map for a tile layer by name, or null.</summary>
    public TileMap? GetTileMap(string layerName) => _layers.FirstOrDefault(l => l.Layer.Name == layerName)?.Map;

    /// <summary>
    /// Engine tile id for a raw Tiled gid (flip flags included), creating the tile (or flipped variant) on first use.
    /// Returns 0 for empty cells and gids that belong to no tileset.
    /// </summary>
    public ushort GetTileId(uint rawGid)
    {
        uint key = TiledGid.Id(rawGid) | TiledGid.Flips(rawGid);
        if (TiledGid.Id(key) == 0) return 0;
        if (_ids.TryGetValue(key, out var id)) return id;
        id = CreateTile(key);
        _ids[key] = id;
        return id;
    }

    /// <summary>Region for a raw gid with flips applied (e.g. to draw tile objects), or null.</summary>
    public TextureRegion? GetRegion(uint rawGid)
    {
        ushort id = GetTileId(rawGid);
        return id == 0 ? (TextureRegion?)null : TileSet[id].Region;
    }

    /// <summary>The Tiled tile data for a gid (properties, class, collision), when the tileset defines any.</summary>
    public TiledTile? GetTiledTile(uint rawGid)
    {
        var ts = Map.FindTileset(rawGid);
        return ts != null && ts.Tiles.TryGetValue((int)(TiledGid.Id(rawGid) - (uint)ts.FirstGid), out var t) ? t : null;
    }

    private ushort CreateTile(uint key)
    {
        uint gid = TiledGid.Id(key), flips = TiledGid.Flips(key);
        var ts = Map.FindTileset(gid);
        if (ts == null) return 0;
        int local = (int)(gid - (uint)ts.FirstGid);
        ts.Tiles.TryGetValue(local, out var tile);

        var region = Flip(ts.GetRegion(local) ?? Missing(), flips);
        var flags = ComputeFlags(tile, ts);
        ushort id = TileSet.Add(region, flags);
        var def = TileSet[id];
        if (tile != null)
        {
            if (tile.Properties.Count > 0 || tile.Class != null)
            {
                def.Properties = tile.Properties.ToDictionary();
                if (tile.Class != null) def.Properties["class"] = tile.Class;
            }
            int nav = tile.Properties.GetInt("navcost", -1);
            if (nav >= 0) def.NavCost = (byte)Math.Clamp(nav, 0, 255);
            if (tile.Animation.Count > 1)
            {
                int step = 0;
                foreach (var f in tile.Animation) step = Gcd(step, Math.Max(1, f.DurationMs));
                step = Math.Max(step, 10);
                var frames = new List<TextureRegion>();
                foreach (var f in tile.Animation)
                {
                    var fr = Flip(ts.GetRegion(f.TileId) ?? Missing(), flips);
                    int repeat = Math.Max(1, (int)Math.Round(f.DurationMs / (double)step));
                    for (int r = 0; r < repeat && frames.Count < 256; r++) frames.Add(fr);
                }
                def.AnimationFrames = [.. frames];
                def.AnimationFps = 1000f / step;
            }
        }
        return id;
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return a; }

    private TileFlags ComputeFlags(TiledTile? tile, TiledTileset ts)
    {
        var flags = TileFlags.None;
        if (tile != null)
        {
            var p = tile.Properties;
            if (p.GetBool("solid") || p.GetBool("collision") || p.GetBool("collides") || p.GetBool("blocked")) flags |= TileFlags.Solid;
            if (p.GetBool("oneway") || p.GetBool("one_way") || p.GetBool("platform")) flags |= TileFlags.OneWay;
            if (p.GetBool("opaque")) flags |= TileFlags.Opaque;
            if (p.GetBool("hazard") || p.GetBool("damage")) flags |= TileFlags.Hazard;
            if (p.GetBool("climbable") || p.GetBool("ladder")) flags |= TileFlags.Climbable;
            if (p.GetString("flags") is { } text && Enum.TryParse<TileFlags>(text, ignoreCase: true, out var parsed)) flags |= parsed;
            switch (tile.Class?.ToLowerInvariant())
            {
                case "solid" or "wall" or "ground": flags |= TileFlags.Solid; break;
                case "oneway" or "platform": flags |= TileFlags.OneWay; break;
                case "hazard": flags |= TileFlags.Hazard; break;
                case "ladder" or "climbable": flags |= TileFlags.Climbable; break;
            }
            if (Options.CollisionShapesAreSolid && tile.ObjectGroup is { Objects.Count: > 0 } && (flags & TileFlags.OneWay) == 0) flags |= TileFlags.Solid;
        }
        return Options.MapFlags?.Invoke(tile, ts, flags) ?? flags;
    }

    private TextureRegion Missing()
    {
        // A magenta checker makes missing images obvious instead of silently drawing nothing.
        _missing ??= TextureFactory.Checkerboard(TileSet.TileWidth, TileSet.TileHeight, Math.Max(1, TileSet.TileWidth / 2), new Color(255, 0, 255), new Color(40, 0, 40));
        return new TextureRegion(_missing);
    }

    /// <summary>Returns a copy of the region's pixels with Tiled's flips applied (diagonal first, then H, then V).</summary>
    internal static TextureRegion Flip(TextureRegion region, uint flips)
    {
        if (flips == 0) return region;
        bool d = (flips & TiledGid.FlippedDiagonally) != 0, h = (flips & TiledGid.FlippedHorizontally) != 0, v = (flips & TiledGid.FlippedVertically) != 0;
        int sw = region.Width, sh = region.Height;
        int w = d ? sh : sw, hgt = d ? sw : sh;
        var dst = new Texture2D(w, hgt);
        var src = region.Texture;
        var s = region.Source;
        for (int y = 0; y < hgt; y++)
        for (int x = 0; x < w; x++)
        {
            int ux = h ? w - 1 - x : x, uy = v ? hgt - 1 - y : y;
            int sx = d ? uy : ux, sy = d ? ux : uy;
            dst.Pixels[y * w + x] = src.Pixels[(s.Y + sy) * src.Width + s.X + sx];
        }
        return new TextureRegion(dst);
    }

    /// <summary>
    /// Builds the scene: one <see cref="TileMapNode"/> per tile layer, an object container per object layer (with a node
    /// per object from <see cref="TiledSceneOptions.ObjectFactories"/> or the default), image layers and groups.
    /// </summary>
    public TiledMapNode BuildScene(TiledSceneOptions? options = null) => TiledSceneBuilder.Build(this, options ?? new TiledSceneOptions());
}

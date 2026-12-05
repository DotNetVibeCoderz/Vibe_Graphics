using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Tilemaps;

/// <summary>
/// A named autotile terrain of a tile map: the rule (<see cref="AutoTileMode"/>) and where its variants live in the
/// tile set. Saved with the <see cref="TileMapNode"/>, so editors and games share the same terrain definitions.
/// </summary>
/// <param name="Name">Display name ("Grass").</param>
/// <param name="Mode">Neighbourhood rule.</param>
/// <param name="FirstTileId">First variant id when the variants are laid out in mask order (see <see cref="AutoTiler.CreateSequential"/>).</param>
/// <param name="Table">Optional explicit mask → tile table (16 or 256 entries); wins over <paramref name="FirstTileId"/>.</param>
public sealed record TileTerrain(string Name, AutoTileMode Mode, ushort FirstTileId, ushort[]? Table = null)
{
    /// <summary>Builds the <see cref="AutoTiler"/> for this terrain.</summary>
    public AutoTiler CreateAutoTiler() => Table is { } t ? AutoTiler.FromTable(Mode, t) : AutoTiler.CreateSequential(Mode, FirstTileId);
}

/// <summary>
/// Puts a <see cref="TileMap"/> in the scene tree. Draws only chunks visible to the game camera and, when
/// <see cref="StreamAroundCamera"/> is set, streams chunks in and out around it (infinite worlds).
/// The node's position offsets the map; rotation and scale are not applied (tile maps are axis-aligned).
/// </summary>
/// <remarks>
/// Scenes save the tile set as an asset path plus tile size (<c>"tileset"</c>, <c>"tileSize"</c>), per-tile flags and
/// properties that differ from the defaults (<c>"tileDefs"</c>), autotile <see cref="Terrains"/>, and the cells as
/// one entry per non-empty chunk: <c>{"at":[cx,cy],"rle":"…"}</c>, where <c>rle</c> is base64 of little-endian
/// <c>ushort</c> pairs (run length, tile id) over the chunk's row-major cells. A 32×32 chunk of mostly empty space or
/// long runs encodes to a few dozen bytes instead of 1024 numbers.
/// </remarks>
public class TileMapNode : Node2D
{
    /// <summary>Creates a node with an empty 16×16 tile set (assign one with <see cref="SetTileSet"/> or by loading a scene).</summary>
    public TileMapNode(string? name = null) : base(name) => Map = new TileMap(new TileSet(16, 16));

    public TileMapNode(TileMap map, string? name = null) : base(name) => Map = map;

    /// <summary>The map. Replaced (tiles copied over) when <see cref="SetTileSet"/> changes the tile set.</summary>
    public TileMap Map { get; private set; }
    /// <summary>Asset path of the tile set texture, used when the scene is saved and loaded; null for code-built sets.</summary>
    public string? TileSetPath { get; private set; }
    /// <summary>Autotile terrains defined for this map (saved with the scene).</summary>
    public List<TileTerrain> Terrains { get; } = [];
    public bool StreamAroundCamera { get; set; }
    public int LoadRadius { get; set; } = 2;
    public int UnloadRadius { get; set; } = 4;
    public int MaxChunksPerFrame { get; set; } = 2;
    /// <summary>Scroll factor relative to the camera for parallax layers (1 = moves with the world).</summary>
    public Vector2 Parallax { get; set; } = Vector2.One;

    private double _time;

    /// <summary>
    /// Changes the tile set texture (cut into a grid of <paramref name="tileWidth"/>×<paramref name="tileHeight"/>) and
    /// keeps the cell contents and the flags/properties of tile ids that still exist. A null texture gives an empty set
    /// of that tile size. The <see cref="Map"/> object is replaced; its generator and baking setting carry over.
    /// </summary>
    public void SetTileSet(Texture2D? texture, string? path, int tileWidth, int tileHeight, int chunkSize = 0)
    {
        var set = texture != null ? TileSet.FromGrid(texture, tileWidth, tileHeight) : new TileSet(tileWidth, tileHeight);
        var old = Map;
        for (ushort id = 1; id <= Math.Min(set.Count, old.TileSet.Count); id++)
        {
            var (from, to) = (old.TileSet[id], set[id]);
            to.Flags = from.Flags;
            to.NavCost = from.NavCost;
            to.Properties = from.Properties is { } p ? new Dictionary<string, string>(p, StringComparer.Ordinal) : null;
        }
        var map = new TileMap(set, chunkSize > 0 ? chunkSize : old.ChunkSize) { Generator = old.Generator, BakeChunks = old.BakeChunks };
        foreach (var c in old.Chunks)
        {
            if (c.NonEmptyCount == 0) continue;
            for (int i = 0; i < c.Tiles.Length; i++)
                if (c.Tiles[i] != 0) map.SetTile(c.X * old.ChunkSize + i % old.ChunkSize, c.Y * old.ChunkSize + i / old.ChunkSize, c.Tiles[i]);
        }
        Map = map;
        TileSetPath = path;
    }

    protected override void OnUpdate(in GameTime time)
    {
        _time = time.Total;
        if (StreamAroundCamera && Tree?.Game is { } game)
            Map.Stream(game.Camera.Position - GlobalPosition, LoadRadius, UnloadRadius, MaxChunksPerFrame);
    }

    public override void Draw(SpriteBatch batch)
    {
        if (Tree?.Game is not { } game) return;
        var view = game.Camera.VisibleBounds;
        Vector2 offset = GlobalPosition;
        if (Parallax != Vector2.One)
            offset += game.Camera.Position * (Vector2.One - Parallax);
        Map.Draw(batch, view, offset, EffectiveModulate, _time);
    }

    public override Rect? GetBounds() => null;

    // ------------------------------------------------------------------ serialization

    public override void Save(NodeWriter w)
    {
        base.Save(w);
        if (TileSetPath != null) w.Write("tileset", TileSetPath);
        w.Write("tileSize", new Vector2(Map.TileWidth, Map.TileHeight));
        if (Map.ChunkSize != 32) w.Write("chunkSize", Map.ChunkSize);
        if (Parallax != Vector2.One) w.Write("parallax", Parallax);
        if (StreamAroundCamera) w.Write("stream", true);
        if (LoadRadius != 2) w.Write("loadRadius", LoadRadius);
        if (UnloadRadius != 4) w.Write("unloadRadius", UnloadRadius);
        if (HasCustomTileDefs()) w.WriteJson("tileDefs", WriteTileDefs);
        if (Terrains.Count > 0) w.WriteJson("terrains", WriteTerrains);
        w.WriteJson("chunks", WriteChunks);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        Parallax = r.ReadVector2("parallax", Parallax);
        StreamAroundCamera = r.ReadBool("stream", StreamAroundCamera);
        LoadRadius = r.ReadInt("loadRadius", LoadRadius);
        UnloadRadius = r.ReadInt("unloadRadius", UnloadRadius);
        string? path = r.ReadString("tileset", TileSetPath);
        if (path == "") path = null;
        var size = r.ReadVector2("tileSize", new Vector2(Map.TileWidth, Map.TileHeight));
        int tw = Math.Max(1, (int)size.X), th = Math.Max(1, (int)size.Y);
        int chunkSize = Math.Max(1, r.ReadInt("chunkSize", Map.ChunkSize));
        if (path != TileSetPath || tw != Map.TileWidth || th != Map.TileHeight || chunkSize != Map.ChunkSize || (path != null && Map.TileSet.Count == 0))
        {
            Texture2D? tex = path != null && r.Assets != null && r.Assets.Exists(path) ? r.Assets.Load<Texture2D>(path) : null;
            SetTileSet(tex, path, tw, th, chunkSize);
        }
        if (r.TryReadJson("tileDefs", out var defs)) ReadTileDefs(defs);
        if (r.TryReadJson("terrains", out var terrains)) ReadTerrains(terrains);
        if (r.TryReadJson("chunks", out var chunks)) ReadChunks(chunks);
        else if (r.Has("cells")) ReadLegacyCells(r.ReadRectI("cells", default), r.ReadFloats("tiles"));
    }

    private bool HasCustomTileDefs()
    {
        foreach (var t in Map.TileSet.Tiles)
            if (IsCustom(t)) return true;
        return false;
    }

    private static bool IsCustom(TileDefinition t) =>
        t.Flags != TileFlags.None || t.NavCost != ((t.Flags & TileFlags.Solid) != 0 ? 0 : 1) || t.Properties is { Count: > 0 };

    private void WriteTileDefs(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        var tiles = Map.TileSet.Tiles;
        for (int i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            if (!IsCustom(t)) continue;
            w.WriteStartObject((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (t.Flags != TileFlags.None) w.WriteNumber("flags", (int)t.Flags);
            if (t.NavCost != ((t.Flags & TileFlags.Solid) != 0 ? 0 : 1)) w.WriteNumber("nav", t.NavCost);
            if (t.Properties is { Count: > 0 } props)
            {
                w.WriteStartObject("props");
                foreach (var kv in props.OrderBy(kv => kv.Key, StringComparer.Ordinal)) w.WriteString(kv.Key, kv.Value);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private void ReadTileDefs(JsonElement e)
    {
        // Present = authoritative: tiles not listed go back to the defaults (this is what makes undo of a flag edit work).
        foreach (var t in Map.TileSet.Tiles) { t.Flags = TileFlags.None; t.NavCost = 1; t.Properties = null; }
        if (e.ValueKind != JsonValueKind.Object) return;
        Texture2D? blank = null;
        foreach (var p in e.EnumerateObject())
        {
            if (!ushort.TryParse(p.Name, out var id) || id == 0) continue;
            // Without the tile set texture (missing asset, no asset manager) keep the definitions on blank tiles.
            while (Map.TileSet.Count < id) Map.TileSet.Add(new TextureRegion(blank ??= new Texture2D(Map.TileWidth, Map.TileHeight)));
            var def = Map.TileSet[id];
            var flags = p.Value.TryGetProperty("flags", out var f) ? (TileFlags)f.GetInt32() : TileFlags.None;
            def.Flags = flags;
            def.NavCost = p.Value.TryGetProperty("nav", out var n) ? (byte)n.GetInt32() : (flags & TileFlags.Solid) != 0 ? (byte)0 : (byte)1;
            if (p.Value.TryGetProperty("props", out var props) && props.ValueKind == JsonValueKind.Object)
            {
                def.Properties = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var kv in props.EnumerateObject()) def.Properties[kv.Name] = kv.Value.GetString() ?? "";
            }
        }
    }

    private void WriteTerrains(Utf8JsonWriter w)
    {
        w.WriteStartArray();
        foreach (var t in Terrains)
        {
            w.WriteStartObject();
            w.WriteString("name", t.Name);
            w.WriteString("mode", t.Mode.ToString());
            w.WriteNumber("first", t.FirstTileId);
            if (t.Table is { } table)
            {
                w.WriteStartArray("table");
                foreach (var id in table) w.WriteNumberValue(id);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private void ReadTerrains(JsonElement e)
    {
        Terrains.Clear();
        if (e.ValueKind != JsonValueKind.Array) return;
        foreach (var t in e.EnumerateArray())
        {
            string name = t.TryGetProperty("name", out var n) ? n.GetString() ?? "Terrain" : "Terrain";
            var mode = t.TryGetProperty("mode", out var m) && Enum.TryParse<AutoTileMode>(m.GetString(), out var mm) ? mm : AutoTileMode.Edges16;
            ushort first = t.TryGetProperty("first", out var f) ? (ushort)f.GetInt32() : (ushort)1;
            ushort[]? table = t.TryGetProperty("table", out var tb) && tb.ValueKind == JsonValueKind.Array
                ? tb.EnumerateArray().Select(x => (ushort)x.GetInt32()).ToArray() : null;
            Terrains.Add(new TileTerrain(name, mode, first, table));
        }
    }

    private void WriteChunks(Utf8JsonWriter w)
    {
        w.WriteStartArray();
        int size = Map.ChunkSize;
        // Worst case: every cell its own run (2 ushorts each).
        byte[] buffer = ArrayPool<byte>.Shared.Rent(size * size * 4);
        try
        {
            foreach (var c in Map.Chunks.Where(c => c.NonEmptyCount > 0).OrderBy(c => c.Y).ThenBy(c => c.X))
            {
                int len = EncodeRuns(c.Tiles, buffer);
                w.WriteStartObject();
                w.WriteStartArray("at"); w.WriteNumberValue(c.X); w.WriteNumberValue(c.Y); w.WriteEndArray();
                w.WriteBase64String("rle", buffer.AsSpan(0, len));
                w.WriteEndObject();
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        w.WriteEndArray();
    }

    /// <summary>Run-length encodes tile ids as little-endian (count, id) ushort pairs. Returns the byte count.</summary>
    internal static int EncodeRuns(ReadOnlySpan<ushort> tiles, Span<byte> dest)
    {
        int o = 0, i = 0;
        while (i < tiles.Length)
        {
            ushort id = tiles[i];
            int run = 1;
            while (i + run < tiles.Length && tiles[i + run] == id && run < ushort.MaxValue) run++;
            BinaryPrimitives.WriteUInt16LittleEndian(dest[o..], (ushort)run);
            BinaryPrimitives.WriteUInt16LittleEndian(dest[(o + 2)..], id);
            o += 4;
            i += run;
        }
        return o;
    }

    /// <summary>Decodes <see cref="EncodeRuns"/> output into <paramref name="tiles"/>; returns the number of cells written.</summary>
    internal static int DecodeRuns(ReadOnlySpan<byte> data, Span<ushort> tiles)
    {
        int t = 0;
        for (int o = 0; o + 3 < data.Length && t < tiles.Length; o += 4)
        {
            int run = BinaryPrimitives.ReadUInt16LittleEndian(data[o..]);
            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(data[(o + 2)..]);
            run = Math.Min(run, tiles.Length - t);
            tiles.Slice(t, run).Fill(id);
            t += run;
        }
        return t;
    }

    private void ReadChunks(JsonElement e)
    {
        Map.Clear();
        if (e.ValueKind != JsonValueKind.Array) return;
        int size = Map.ChunkSize;
        var tiles = new ushort[size * size];
        foreach (var c in e.EnumerateArray())
        {
            if (!c.TryGetProperty("at", out var at) || !c.TryGetProperty("rle", out var rle)) continue;
            int cx = at[0].GetInt32(), cy = at[1].GetInt32();
            Array.Clear(tiles);
            DecodeRuns(rle.GetBytesFromBase64(), tiles);
            for (int i = 0; i < tiles.Length; i++)
                if (tiles[i] != 0) Map.SetTile(cx * size + i % size, cy * size + i / size, tiles[i]);
        }
    }

    /// <summary>Reads the format of the editor's former interim node: a used-cell rectangle plus a row-major id array.</summary>
    private void ReadLegacyCells(RectI cells, float[] ids)
    {
        Map.Clear();
        for (int i = 0; i < ids.Length && i < cells.Width * cells.Height; i++)
            if (ids[i] != 0) Map.SetTile(cells.X + i % cells.Width, cells.Y + i / cells.Width, (ushort)ids[i]);
    }
}

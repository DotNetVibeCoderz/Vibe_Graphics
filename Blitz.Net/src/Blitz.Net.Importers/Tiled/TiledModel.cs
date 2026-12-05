using System.Collections;
using System.Globalization;
using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Tiled;

/// <summary>Tiled custom property types.</summary>
public enum TiledPropertyType : byte { String, Int, Float, Bool, Color, File, Object, Class }

/// <summary>One custom property. <see cref="Value"/> is the raw text; class properties carry <see cref="Members"/>.</summary>
public sealed record TiledProperty(string Name, TiledPropertyType Type, string Value, TiledProperties? Members = null, string? PropertyType = null);

/// <summary>An ordered bag of Tiled custom properties with typed getters.</summary>
public sealed class TiledProperties : IEnumerable<TiledProperty>
{
    private readonly List<TiledProperty> _items = [];

    /// <summary>A shared empty instance (never mutate it).</summary>
    public static TiledProperties Empty { get; } = new();

    public int Count => _items.Count;

    /// <summary>Adds or replaces a property.</summary>
    public void Set(TiledProperty property)
    {
        for (int i = 0; i < _items.Count; i++)
            if (string.Equals(_items[i].Name, property.Name, StringComparison.Ordinal)) { _items[i] = property; return; }
        _items.Add(property);
    }

    public bool TryGet(string name, out TiledProperty property)
    {
        foreach (var p in _items)
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) { property = p; return true; }
        property = null!;
        return false;
    }

    public bool Contains(string name) => TryGet(name, out _);

    public string? GetString(string name, string? fallback = null) => TryGet(name, out var p) ? p.Value : fallback;

    public int GetInt(string name, int fallback = 0) =>
        TryGet(name, out var p) && double.TryParse(p.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? (int)v : fallback;

    public float GetFloat(string name, float fallback = 0) =>
        TryGet(name, out var p) && float.TryParse(p.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public bool GetBool(string name, bool fallback = false) =>
        TryGet(name, out var p) ? p.Value is "true" or "True" or "1" : fallback;

    public Color GetColor(string name, Color fallback) => TryGet(name, out var p) && TiledColor.TryParse(p.Value, out var c) ? c : fallback;

    /// <summary>Flattens to string pairs (class members as <c>name.member</c>), e.g. for <see cref="Tilemaps.TileDefinition.Properties"/>.</summary>
    public Dictionary<string, string> ToDictionary()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        Flatten(d, "");
        return d;
    }

    private void Flatten(Dictionary<string, string> d, string prefix)
    {
        foreach (var p in _items)
        {
            if (p.Members is { } m) m.Flatten(d, prefix + p.Name + ".");
            else d[prefix + p.Name] = p.Value;
        }
    }

    public IEnumerator<TiledProperty> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Tiled colour strings: <c>#RRGGBB</c> or <c>#AARRGGBB</c>.</summary>
public static class TiledColor
{
    public static bool TryParse(string? text, out Color color)
    {
        color = Color.White;
        if (string.IsNullOrEmpty(text)) return false;
        var s = text.AsSpan().TrimStart('#');
        if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return false;
        if (s.Length == 6) { color = new Color((byte)(v >> 16), (byte)(v >> 8), (byte)v); return true; }
        if (s.Length == 8) { color = new Color((byte)(v >> 16), (byte)(v >> 8), (byte)v, (byte)(v >> 24)); return true; }
        return false;
    }
}

/// <summary>Flip flags stored in the top bits of a Tiled global tile id.</summary>
public static class TiledGid
{
    public const uint FlippedHorizontally = 0x80000000;
    public const uint FlippedVertically = 0x40000000;
    /// <summary>Anti-diagonal flip (swap x/y); combined with H/V it encodes 90° rotations.</summary>
    public const uint FlippedDiagonally = 0x20000000;
    /// <summary>Hexagonal 120° rotation; ignored on orthogonal maps.</summary>
    public const uint RotatedHexagonal120 = 0x10000000;
    public const uint FlagMask = 0xF0000000;
    public const uint IdMask = 0x0FFFFFFF;

    /// <summary>The tile id without flip flags.</summary>
    public static uint Id(uint gid) => gid & IdMask;
    /// <summary>The orthogonal flip flags (H, V, D).</summary>
    public static uint Flips(uint gid) => gid & (FlippedHorizontally | FlippedVertically | FlippedDiagonally);
}

public enum TiledOrientation : byte { Orthogonal, Isometric, Staggered, Hexagonal }

/// <summary>A parsed Tiled map (.tmj or .tmx). Pure data: convert with <see cref="TiledImport"/>.</summary>
public sealed class TiledMap
{
    public string Path { get; set; } = "";
    public string? Version { get; set; }
    public string? TiledVersion { get; set; }
    public string? Class { get; set; }
    public TiledOrientation Orientation { get; set; }
    public string RenderOrder { get; set; } = "right-down";
    /// <summary>Size in cells (for infinite maps, the editor's nominal size).</summary>
    public int Width { get; set; }
    public int Height { get; set; }
    public int TileWidth { get; set; }
    public int TileHeight { get; set; }
    public bool Infinite { get; set; }
    public Color? BackgroundColor { get; set; }
    public Vector2 ParallaxOrigin { get; set; }
    public TiledProperties Properties { get; set; } = new();
    public List<TiledTileset> Tilesets { get; } = [];
    /// <summary>Top-level layers in draw order (bottom first); groups contain their own children.</summary>
    public List<TiledLayer> Layers { get; } = [];

    /// <summary>Pixel size of the nominal map area.</summary>
    public Vector2 PixelSize => new(Width * TileWidth, Height * TileHeight);

    /// <summary>Every layer, depth first, in draw order (groups before their children).</summary>
    public IEnumerable<TiledLayer> AllLayers()
    {
        foreach (var l in Layers)
            foreach (var x in Walk(l)) yield return x;
        static IEnumerable<TiledLayer> Walk(TiledLayer l)
        {
            yield return l;
            if (l is TiledGroupLayer g)
                foreach (var c in g.Layers)
                    foreach (var x in Walk(c)) yield return x;
        }
    }

    /// <summary>First layer with the given name (searching groups too).</summary>
    public TiledLayer? FindLayer(string name) => AllLayers().FirstOrDefault(l => l.Name == name);

    /// <summary>All objects in all object layers.</summary>
    public IEnumerable<TiledObject> AllObjects() => AllLayers().OfType<TiledObjectLayer>().SelectMany(l => l.Objects);

    /// <summary>The tileset owning a global id (flags are ignored).</summary>
    public TiledTileset? FindTileset(uint gid)
    {
        uint id = TiledGid.Id(gid);
        if (id == 0) return null;
        TiledTileset? best = null;
        foreach (var ts in Tilesets)
            if (ts.FirstGid <= id && (best == null || ts.FirstGid > best.FirstGid)) best = ts;
        return best;
    }
}

/// <summary>A tileset: an image grid or a collection of individual images.</summary>
public sealed class TiledTileset
{
    public int FirstGid { get; set; } = 1;
    /// <summary>External file this tileset came from (.tsj/.tsx), or null when embedded.</summary>
    public string? Source { get; set; }
    public string Name { get; set; } = "";
    public string? Class { get; set; }
    public int TileWidth { get; set; }
    public int TileHeight { get; set; }
    public int Spacing { get; set; }
    public int Margin { get; set; }
    public int TileCount { get; set; }
    public int Columns { get; set; }
    public string? ImagePath { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public Color? TransparentColor { get; set; }
    /// <summary>Drawing offset for tiles of this set (pixels).</summary>
    public Vector2 TileOffset { get; set; }
    public string? ObjectAlignment { get; set; }
    public TiledProperties Properties { get; set; } = new();
    /// <summary>Tiles with extra data (properties, animation, collision, own image), keyed by local id.</summary>
    public Dictionary<int, TiledTile> Tiles { get; } = [];
    /// <summary>The loaded image for grid tilesets (null when images were not loaded).</summary>
    public Texture2D? Image { get; set; }

    /// <summary>True when every tile has its own image (an "image collection" tileset).</summary>
    public bool IsCollection => ImagePath == null;

    /// <summary>Number of local tile ids this tileset spans.</summary>
    public int IdCount => IsCollection ? (Tiles.Count == 0 ? 0 : Tiles.Keys.Max() + 1) : Math.Max(TileCount, Columns > 0 && TileHeight > 0 ? Columns * Math.Max(1, (ImageHeight - Margin * 2 + Spacing) / (TileHeight + Spacing)) : 0);

    /// <summary>Source rectangle of a local id inside <see cref="Image"/> (grid tilesets).</summary>
    public RectI GetSourceRect(int localId)
    {
        int cols = Columns > 0 ? Columns : Math.Max(1, (ImageWidth - Margin * 2 + Spacing) / (TileWidth + Spacing));
        int cx = localId % cols, cy = localId / cols;
        return new RectI(Margin + cx * (TileWidth + Spacing), Margin + cy * (TileHeight + Spacing), TileWidth, TileHeight);
    }

    /// <summary>Region for a local id (grid or collection), or null when the image is missing.</summary>
    public TextureRegion? GetRegion(int localId)
    {
        if (IsCollection)
            return Tiles.TryGetValue(localId, out var t) && t.Image is { } img ? new TextureRegion(img, t.SourceRect ?? img.Bounds) : (TextureRegion?)null;
        return Image is { } tex ? new TextureRegion(tex, GetSourceRect(localId)) : (TextureRegion?)null;
    }
}

/// <summary>Per-tile data from a tileset.</summary>
public sealed class TiledTile
{
    public int Id { get; set; }
    /// <summary>The tile's class (called "type" before Tiled 1.9).</summary>
    public string? Class { get; set; }
    public float Probability { get; set; } = 1;
    public TiledProperties Properties { get; set; } = new();
    public List<TiledFrame> Animation { get; } = [];
    /// <summary>Collision shapes drawn in Tiled's tile collision editor.</summary>
    public TiledObjectLayer? ObjectGroup { get; set; }
    /// <summary>Own image (collection tilesets).</summary>
    public string? ImagePath { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    /// <summary>Sub-rectangle of the own image (Tiled 1.9+ x/y/width/height), when set.</summary>
    public RectI? SourceRect { get; set; }
    public Texture2D? Image { get; set; }
}

/// <summary>One animation frame: a local tile id shown for a duration.</summary>
public readonly record struct TiledFrame(int TileId, int DurationMs);

/// <summary>Base of all layer kinds.</summary>
public abstract class TiledLayer
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Class { get; set; }
    public bool Visible { get; set; } = true;
    public bool Locked { get; set; }
    public float Opacity { get; set; } = 1;
    public Color? Tint { get; set; }
    /// <summary>Pixel offset (offsetx/offsety).</summary>
    public Vector2 Offset { get; set; }
    /// <summary>Parallax scroll factor (1 = moves with the camera).</summary>
    public Vector2 Parallax { get; set; } = Vector2.One;
    public TiledProperties Properties { get; set; } = new();
    public TiledGroupLayer? Parent { get; internal set; }

    /// <summary>Opacity multiplied through parent groups.</summary>
    public float EffectiveOpacity => Opacity * (Parent?.EffectiveOpacity ?? 1);
    /// <summary>Offset summed through parent groups.</summary>
    public Vector2 EffectiveOffset => Offset + (Parent?.EffectiveOffset ?? Vector2.Zero);
    /// <summary>Parallax multiplied through parent groups.</summary>
    public Vector2 EffectiveParallax => Parallax * (Parent?.EffectiveParallax ?? Vector2.One);
    /// <summary>Visible only if every parent group is visible too.</summary>
    public bool EffectiveVisible => Visible && (Parent?.EffectiveVisible ?? true);
    /// <summary>Tint multiplied through parent groups (white when none).</summary>
    public Color EffectiveTint => (Tint ?? Color.White) * (Parent?.EffectiveTint ?? Color.White);

    public override string ToString() => $"{GetType().Name} '{Name}'";
}

/// <summary>A grid of global tile ids, stored densely (finite maps) or as chunks (infinite maps).</summary>
public sealed class TiledTileLayer : TiledLayer
{
    /// <summary>Size in cells (finite maps).</summary>
    public int Width { get; set; }
    public int Height { get; set; }
    /// <summary>Cell origin of the layer (normally 0).</summary>
    public int X { get; set; }
    public int Y { get; set; }
    /// <summary>Raw gids including flip flags, row-major, <c>Width*Height</c> long (finite maps).</summary>
    public uint[]? Data { get; set; }
    /// <summary>Chunks (infinite maps).</summary>
    public List<TiledChunk> Chunks { get; } = [];
    public string? Encoding { get; set; }
    public string? Compression { get; set; }

    /// <summary>Raw gid at a cell (0 when empty or outside the data).</summary>
    public uint GetGid(int x, int y)
    {
        if (Data != null)
        {
            int lx = x - X, ly = y - Y;
            return lx < 0 || ly < 0 || lx >= Width || ly >= Height ? 0 : Data[ly * Width + lx];
        }
        foreach (var c in Chunks)
            if (x >= c.X && y >= c.Y && x < c.X + c.Width && y < c.Y + c.Height) return c.Data[(y - c.Y) * c.Width + x - c.X];
        return 0;
    }

    /// <summary>Calls <paramref name="visit"/> for every non-empty cell: (x, y, raw gid).</summary>
    public void ForEachTile(Action<int, int, uint> visit)
    {
        if (Data != null)
        {
            for (int i = 0; i < Data.Length; i++)
                if (Data[i] != 0) visit(X + i % Width, Y + i / Width, Data[i]);
            return;
        }
        foreach (var c in Chunks)
            for (int i = 0; i < c.Data.Length; i++)
                if (c.Data[i] != 0) visit(c.X + i % c.Width, c.Y + i / c.Width, c.Data[i]);
    }
}

/// <summary>A rectangular block of an infinite tile layer.</summary>
public sealed record TiledChunk(int X, int Y, int Width, int Height, uint[] Data);

/// <summary>An object layer ("objectgroup").</summary>
public sealed class TiledObjectLayer : TiledLayer
{
    public Color? Color { get; set; }
    /// <summary>"topdown" or "index".</summary>
    public string DrawOrder { get; set; } = "topdown";
    public List<TiledObject> Objects { get; } = [];
}

/// <summary>A single image drawn as a layer (backgrounds, parallax skies).</summary>
public sealed class TiledImageLayer : TiledLayer
{
    public string? ImagePath { get; set; }
    public Texture2D? Image { get; set; }
    public bool RepeatX { get; set; }
    public bool RepeatY { get; set; }
    public Color? TransparentColor { get; set; }
}

/// <summary>A folder of layers whose offset, opacity, tint, parallax and visibility apply to its children.</summary>
public sealed class TiledGroupLayer : TiledLayer
{
    public List<TiledLayer> Layers { get; } = [];

    internal void AddChild(TiledLayer layer) { layer.Parent = this; Layers.Add(layer); }
}

public enum TiledObjectShape : byte { Rectangle, Point, Ellipse, Polygon, Polyline, Text, Tile }

/// <summary>A map object. Positions are in pixels; tile objects are anchored at their bottom-left corner (Tiled's convention).</summary>
public sealed class TiledObject
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>The object's class (called "type" before Tiled 1.9).</summary>
    public string Class { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Width { get; set; }
    public float Height { get; set; }
    /// <summary>Clockwise rotation in degrees around (X, Y).</summary>
    public float Rotation { get; set; }
    public bool Visible { get; set; } = true;
    /// <summary>Raw gid including flip flags (tile objects), else 0.</summary>
    public uint Gid { get; set; }
    public TiledObjectShape Shape { get; set; }
    /// <summary>Polygon/polyline points relative to (X, Y).</summary>
    public Vector2[] Points { get; set; } = [];
    public TiledText? Text { get; set; }
    /// <summary>Template file (.tx/.tj) the object came from; templates are not expanded.</summary>
    public string? Template { get; set; }
    public TiledProperties Properties { get; set; } = new();

    public Vector2 Position => new(X, Y);

    /// <summary>Axis-aligned bounds ignoring rotation (tile objects extend upward from their anchor).</summary>
    public Rect Bounds => Shape switch
    {
        TiledObjectShape.Tile => new Rect(X, Y - Height, Width, Height),
        TiledObjectShape.Polygon or TiledObjectShape.Polyline when Points.Length > 0 =>
            Rect.FromMinMax(Points.Aggregate(new Vector2(float.MaxValue), Vector2.Min) + Position, Points.Aggregate(new Vector2(float.MinValue), Vector2.Max) + Position),
        _ => new Rect(X, Y, Width, Height),
    };

    public override string ToString() => $"TiledObject #{Id} '{Name}' ({Class}) {Shape} @ {X},{Y}";
}

/// <summary>Text object settings.</summary>
public sealed class TiledText
{
    public string Text { get; set; } = "";
    public string FontFamily { get; set; } = "sans-serif";
    public int PixelSize { get; set; } = 16;
    public bool Wrap { get; set; }
    public Color Color { get; set; } = Color.Black;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public string HAlign { get; set; } = "left";
    public string VAlign { get; set; } = "top";
}

using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Tiled;

/// <summary>Options for <see cref="TiledReader"/>.</summary>
public sealed class TiledReadOptions
{
    /// <summary>Load tileset and image-layer PNGs (default true). Turn off to inspect map data only.</summary>
    public bool LoadImages { get; set; } = true;
    /// <summary>Accept isometric/staggered/hexagonal maps (their data loads, but conversion treats them as orthogonal).</summary>
    public bool AllowNonOrthogonal { get; set; }
}

/// <summary>
/// Reads Tiled maps in JSON (<c>.tmj</c>/<c>.json</c>) and XML (<c>.tmx</c>) form, including external tilesets
/// (<c>.tsj</c>/<c>.tsx</c>). The format is detected from the content. Uses <see cref="JsonDocument"/> and
/// <see cref="XmlReader"/> only, so it is trimming and Native AOT safe.
/// </summary>
public static class TiledReader
{
    /// <summary>Loads a map from disk.</summary>
    public static TiledMap Load(string path, TiledReadOptions? options = null) => Load(path, ImportContext.FileSystem(), options);

    /// <summary>Loads a map through a context (asset manager, memory, disk).</summary>
    public static TiledMap Load(string path, ImportContext context, TiledReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        path = path.Replace('\\', '/');
        return Parse(context.ReadAllBytes(path), path, context, options);
    }

    /// <summary>Parses map bytes; <paramref name="path"/> is used to resolve relative references.</summary>
    public static TiledMap Parse(byte[] data, string path, ImportContext context, TiledReadOptions? options = null)
    {
        options ??= new TiledReadOptions();
        var map = IsXml(data) ? ReadTmx(data, path, context, options) : ReadTmj(data, path, context, options);
        map.Path = path;
        if (map.Orientation != TiledOrientation.Orthogonal && !options.AllowNonOrthogonal)
            throw new NotSupportedException($"Only orthogonal Tiled maps are supported ('{path}' is {map.Orientation}). Set AllowNonOrthogonal to load the data anyway.");
        return map;
    }

    /// <summary>Loads an external tileset (.tsj/.tsx) on its own (firstgid defaults to 1).</summary>
    public static TiledTileset LoadTileset(string path, ImportContext context, TiledReadOptions? options = null)
    {
        path = path.Replace('\\', '/');
        var data = context.ReadAllBytes(path);
        options ??= new TiledReadOptions();
        TiledTileset ts;
        if (IsXml(data))
        {
            var root = LoadXml(data).Root!;
            ts = ReadTsx(root, path, context, options);
        }
        else
        {
            using var doc = JsonDocument.Parse(data);
            ts = ReadTsj(doc.RootElement, path, context, options);
        }
        ts.Source = path;
        return ts;
    }

    private static bool IsXml(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) data = data[3..];
        foreach (byte b in data)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') continue;
            return b == (byte)'<';
        }
        return false;
    }

    private static TiledOrientation ParseOrientation(string? s) => s switch
    {
        "isometric" => TiledOrientation.Isometric,
        "staggered" => TiledOrientation.Staggered,
        "hexagonal" => TiledOrientation.Hexagonal,
        _ => TiledOrientation.Orthogonal,
    };

    private static TiledPropertyType ParsePropertyType(string? s) => s switch
    {
        "int" => TiledPropertyType.Int,
        "float" => TiledPropertyType.Float,
        "bool" => TiledPropertyType.Bool,
        "color" => TiledPropertyType.Color,
        "file" => TiledPropertyType.File,
        "object" => TiledPropertyType.Object,
        "class" => TiledPropertyType.Class,
        _ => TiledPropertyType.String,
    };

    private static Texture2D? LoadImage(ImportContext ctx, TiledReadOptions o, string baseFile, string? relative, Color? transparent)
    {
        if (!o.LoadImages || string.IsNullOrEmpty(relative)) return null;
        var tex = ctx.LoadTexture(ImportContext.Resolve(baseFile, relative));
        if (transparent is { } key)
        {
            // Colour-keyed images: clear matching pixels on a copy (the cached original stays untouched).
            tex = tex.Clone();
            uint k = new Color(key.R, key.G, key.B).Premultiplied();
            var px = tex.Pixels;
            for (int i = 0; i < px.Length; i++) if (px[i] == k) px[i] = 0;
        }
        return tex;
    }

    private static void LoadTilesetImages(TiledTileset ts, string baseFile, ImportContext ctx, TiledReadOptions o)
    {
        ts.Image = LoadImage(ctx, o, baseFile, ts.ImagePath, ts.TransparentColor);
        if (ts.Image != null)
        {
            if (ts.ImageWidth == 0) ts.ImageWidth = ts.Image.Width;
            if (ts.ImageHeight == 0) ts.ImageHeight = ts.Image.Height;
        }
        foreach (var t in ts.Tiles.Values)
            if (t.ImagePath != null) t.Image = LoadImage(ctx, o, baseFile, t.ImagePath, null);
        if (ts.Columns == 0 && ts.ImageWidth > 0 && ts.TileWidth > 0)
            ts.Columns = Math.Max(1, (ts.ImageWidth - ts.Margin * 2 + ts.Spacing) / (ts.TileWidth + ts.Spacing));
    }

    // ===================================================================== JSON (.tmj / .tsj)

    private static TiledMap ReadTmj(byte[] data, string path, ImportContext ctx, TiledReadOptions o)
    {
        using var doc = JsonDocument.Parse(data, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("layers", out _))
            throw new InvalidDataException($"'{path}' is not a Tiled JSON map.");
        var map = new TiledMap
        {
            Version = JStr(r, "version"),
            TiledVersion = JStr(r, "tiledversion"),
            Class = JStr(r, "class"),
            Orientation = ParseOrientation(JStr(r, "orientation")),
            RenderOrder = JStr(r, "renderorder") ?? "right-down",
            Width = JInt(r, "width"),
            Height = JInt(r, "height"),
            TileWidth = JInt(r, "tilewidth"),
            TileHeight = JInt(r, "tileheight"),
            Infinite = JBool(r, "infinite"),
            BackgroundColor = TiledColor.TryParse(JStr(r, "backgroundcolor"), out var bg) ? bg : null,
            ParallaxOrigin = new Vector2(JFloat(r, "parallaxoriginx"), JFloat(r, "parallaxoriginy")),
            Properties = JProps(r),
        };
        if (r.TryGetProperty("tilesets", out var tilesets))
            foreach (var t in tilesets.EnumerateArray())
            {
                int first = JInt(t, "firstgid", 1);
                TiledTileset ts;
                if (JStr(t, "source") is { } src)
                {
                    ts = LoadTileset(ImportContext.Resolve(path, src), ctx, o);
                }
                else
                {
                    ts = ReadTsj(t, path, ctx, o);
                }
                ts.FirstGid = first;
                map.Tilesets.Add(ts);
            }
        foreach (var l in r.GetProperty("layers").EnumerateArray())
            if (ReadJsonLayer(l, map, path, ctx, o) is { } layer) map.Layers.Add(layer);
        return map;
    }

    private static TiledTileset ReadTsj(JsonElement t, string path, ImportContext ctx, TiledReadOptions o)
    {
        var ts = new TiledTileset
        {
            Name = JStr(t, "name") ?? "",
            Class = JStr(t, "class"),
            TileWidth = JInt(t, "tilewidth"),
            TileHeight = JInt(t, "tileheight"),
            Spacing = JInt(t, "spacing"),
            Margin = JInt(t, "margin"),
            TileCount = JInt(t, "tilecount"),
            Columns = JInt(t, "columns"),
            ImagePath = JStr(t, "image"),
            ImageWidth = JInt(t, "imagewidth"),
            ImageHeight = JInt(t, "imageheight"),
            TransparentColor = TiledColor.TryParse(JStr(t, "transparentcolor"), out var tc) ? tc : null,
            ObjectAlignment = JStr(t, "objectalignment"),
            Properties = JProps(t),
        };
        if (t.TryGetProperty("tileoffset", out var off)) ts.TileOffset = new Vector2(JFloat(off, "x"), JFloat(off, "y"));
        if (t.TryGetProperty("tiles", out var tiles))
            foreach (var e in tiles.EnumerateArray())
            {
                var tile = new TiledTile
                {
                    Id = JInt(e, "id"),
                    Class = JStr(e, "class") ?? JStr(e, "type"),
                    Probability = JFloat(e, "probability", 1),
                    Properties = JProps(e),
                    ImagePath = JStr(e, "image"),
                    ImageWidth = JInt(e, "imagewidth"),
                    ImageHeight = JInt(e, "imageheight"),
                };
                if (e.TryGetProperty("width", out _) && tile.ImagePath != null)
                    tile.SourceRect = new RectI(JInt(e, "x"), JInt(e, "y"), JInt(e, "width"), JInt(e, "height"));
                if (e.TryGetProperty("animation", out var anim))
                    foreach (var f in anim.EnumerateArray()) tile.Animation.Add(new TiledFrame(JInt(f, "tileid"), JInt(f, "duration", 100)));
                if (e.TryGetProperty("objectgroup", out var og) && og.ValueKind == JsonValueKind.Object)
                    tile.ObjectGroup = (TiledObjectLayer?)ReadJsonLayer(og, null, path, ctx, o, forceType: "objectgroup");
                ts.Tiles[tile.Id] = tile;
            }
        LoadTilesetImages(ts, path, ctx, o);
        return ts;
    }

    private static TiledLayer? ReadJsonLayer(JsonElement l, TiledMap? map, string path, ImportContext ctx, TiledReadOptions o, string? forceType = null)
    {
        string type = forceType ?? JStr(l, "type") ?? "";
        TiledLayer layer;
        switch (type)
        {
            case "tilelayer":
            {
                var tl = new TiledTileLayer
                {
                    Width = JInt(l, "width"), Height = JInt(l, "height"), X = JInt(l, "x"), Y = JInt(l, "y"),
                    Encoding = JStr(l, "encoding") ?? "csv", Compression = JStr(l, "compression"),
                };
                if (l.TryGetProperty("data", out var d)) tl.Data = JsonData(d, tl.Encoding, tl.Compression, tl.Width * tl.Height);
                if (l.TryGetProperty("chunks", out var chunks))
                    foreach (var c in chunks.EnumerateArray())
                    {
                        int w = JInt(c, "width"), h = JInt(c, "height");
                        tl.Chunks.Add(new TiledChunk(JInt(c, "x"), JInt(c, "y"), w, h, JsonData(c.GetProperty("data"), tl.Encoding, tl.Compression, w * h)));
                    }
                if (tl.Chunks.Count > 0) tl.Data = null;
                layer = tl;
                break;
            }
            case "objectgroup":
            {
                var ol = new TiledObjectLayer
                {
                    Color = TiledColor.TryParse(JStr(l, "color"), out var c) ? c : null,
                    DrawOrder = JStr(l, "draworder") ?? "topdown",
                };
                if (l.TryGetProperty("objects", out var objs))
                    foreach (var e in objs.EnumerateArray()) ol.Objects.Add(ReadJsonObject(e));
                layer = ol;
                break;
            }
            case "imagelayer":
            {
                var il = new TiledImageLayer
                {
                    ImagePath = JStr(l, "image") is { Length: > 0 } img ? img : null,
                    RepeatX = JBool(l, "repeatx"),
                    RepeatY = JBool(l, "repeaty"),
                    TransparentColor = TiledColor.TryParse(JStr(l, "transparentcolor"), out var c) ? c : null,
                };
                il.Image = LoadImage(ctx, o, path, il.ImagePath, il.TransparentColor);
                layer = il;
                break;
            }
            case "group":
            {
                var g = new TiledGroupLayer();
                if (l.TryGetProperty("layers", out var children))
                    foreach (var c in children.EnumerateArray())
                        if (ReadJsonLayer(c, map, path, ctx, o) is { } child) g.AddChild(child);
                layer = g;
                break;
            }
            default:
                return null;
        }
        layer.Id = JInt(l, "id");
        layer.Name = JStr(l, "name") ?? "";
        layer.Class = JStr(l, "class");
        layer.Visible = JBool(l, "visible", true);
        layer.Locked = JBool(l, "locked");
        layer.Opacity = JFloat(l, "opacity", 1);
        layer.Tint = TiledColor.TryParse(JStr(l, "tintcolor"), out var tint) ? tint : null;
        layer.Offset = new Vector2(JFloat(l, "offsetx"), JFloat(l, "offsety"));
        layer.Parallax = new Vector2(JFloat(l, "parallaxx", 1), JFloat(l, "parallaxy", 1));
        layer.Properties = JProps(l);
        return layer;
    }

    private static uint[] JsonData(JsonElement d, string? encoding, string? compression, int count)
    {
        if (d.ValueKind == JsonValueKind.String) return TiledData.Decode(d.GetString()!, "base64", compression, count);
        var arr = new uint[Math.Max(count, d.GetArrayLength())];
        int i = 0;
        foreach (var v in d.EnumerateArray()) arr[i++] = v.TryGetUInt32(out var u) ? u : (uint)v.GetInt64();
        return arr;
    }

    private static TiledObject ReadJsonObject(JsonElement e)
    {
        var obj = new TiledObject
        {
            Id = JInt(e, "id"),
            Name = JStr(e, "name") ?? "",
            Class = JStr(e, "class") ?? JStr(e, "type") ?? "",
            X = JFloat(e, "x"), Y = JFloat(e, "y"),
            Width = JFloat(e, "width"), Height = JFloat(e, "height"),
            Rotation = JFloat(e, "rotation"),
            Visible = JBool(e, "visible", true),
            Template = JStr(e, "template"),
            Properties = JProps(e),
        };
        if (e.TryGetProperty("gid", out var gid)) { obj.Gid = gid.TryGetUInt32(out var g) ? g : (uint)gid.GetInt64(); obj.Shape = TiledObjectShape.Tile; }
        else if (JBool(e, "point")) obj.Shape = TiledObjectShape.Point;
        else if (JBool(e, "ellipse")) obj.Shape = TiledObjectShape.Ellipse;
        else if (e.TryGetProperty("polygon", out var poly)) { obj.Shape = TiledObjectShape.Polygon; obj.Points = JPoints(poly); }
        else if (e.TryGetProperty("polyline", out var line)) { obj.Shape = TiledObjectShape.Polyline; obj.Points = JPoints(line); }
        else if (e.TryGetProperty("text", out var text))
        {
            obj.Shape = TiledObjectShape.Text;
            obj.Text = new TiledText
            {
                Text = JStr(text, "text") ?? "",
                FontFamily = JStr(text, "fontfamily") ?? "sans-serif",
                PixelSize = JInt(text, "pixelsize", 16),
                Wrap = JBool(text, "wrap"),
                Color = TiledColor.TryParse(JStr(text, "color"), out var c) ? c : Color.Black,
                Bold = JBool(text, "bold"),
                Italic = JBool(text, "italic"),
                HAlign = JStr(text, "halign") ?? "left",
                VAlign = JStr(text, "valign") ?? "top",
            };
        }
        return obj;
    }

    private static Vector2[] JPoints(JsonElement arr)
    {
        var pts = new Vector2[arr.GetArrayLength()];
        int i = 0;
        foreach (var p in arr.EnumerateArray()) pts[i++] = new Vector2(JFloat(p, "x"), JFloat(p, "y"));
        return pts;
    }

    private static TiledProperties JProps(JsonElement e)
    {
        var props = new TiledProperties();
        if (!e.TryGetProperty("properties", out var arr) || arr.ValueKind != JsonValueKind.Array) return props;
        foreach (var p in arr.EnumerateArray())
        {
            string name = JStr(p, "name") ?? "";
            var type = ParsePropertyType(JStr(p, "type"));
            p.TryGetProperty("value", out var v);
            if (type == TiledPropertyType.Class)
                props.Set(new TiledProperty(name, type, "", JClassMembers(v), JStr(p, "propertytype")));
            else
                props.Set(new TiledProperty(name, type, JValueText(v), null, JStr(p, "propertytype")));
        }
        return props;
    }

    private static TiledProperties JClassMembers(JsonElement v)
    {
        var props = new TiledProperties();
        if (v.ValueKind != JsonValueKind.Object) return props;
        foreach (var m in v.EnumerateObject())
        {
            var t = m.Value.ValueKind switch
            {
                JsonValueKind.True or JsonValueKind.False => TiledPropertyType.Bool,
                JsonValueKind.Number => m.Value.TryGetInt64(out _) ? TiledPropertyType.Int : TiledPropertyType.Float,
                JsonValueKind.Object => TiledPropertyType.Class,
                _ => TiledPropertyType.String,
            };
            props.Set(t == TiledPropertyType.Class
                ? new TiledProperty(m.Name, t, "", JClassMembers(m.Value))
                : new TiledProperty(m.Name, t, JValueText(m.Value)));
        }
        return props;
    }

    private static string JValueText(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString() ?? "",
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.Undefined or JsonValueKind.Null => "",
        _ => v.GetRawText(),
    };

    private static string? JStr(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int JInt(JsonElement e, string name, int fallback = 0) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (v.TryGetInt32(out var i) ? i : (int)v.GetDouble()) : fallback;

    private static float JFloat(JsonElement e, string name, float fallback = 0) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : fallback;

    private static bool JBool(JsonElement e, string name, bool fallback = false) =>
        e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => fallback } : fallback;

    // ===================================================================== XML (.tmx / .tsx)

    private static XDocument LoadXml(byte[] data)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreComments = true };
        using var reader = XmlReader.Create(new MemoryStream(data), settings);
        return XDocument.Load(reader);
    }

    private static TiledMap ReadTmx(byte[] data, string path, ImportContext ctx, TiledReadOptions o)
    {
        var root = LoadXml(data).Root ?? throw new InvalidDataException($"'{path}' is empty.");
        if (root.Name.LocalName != "map") throw new InvalidDataException($"'{path}' is not a Tiled TMX map.");
        var map = new TiledMap
        {
            Version = XStr(root, "version"),
            TiledVersion = XStr(root, "tiledversion"),
            Class = XStr(root, "class"),
            Orientation = ParseOrientation(XStr(root, "orientation")),
            RenderOrder = XStr(root, "renderorder") ?? "right-down",
            Width = XInt(root, "width"),
            Height = XInt(root, "height"),
            TileWidth = XInt(root, "tilewidth"),
            TileHeight = XInt(root, "tileheight"),
            Infinite = XInt(root, "infinite") != 0,
            BackgroundColor = TiledColor.TryParse(XStr(root, "backgroundcolor"), out var bg) ? bg : null,
            ParallaxOrigin = new Vector2(XFloat(root, "parallaxoriginx"), XFloat(root, "parallaxoriginy")),
            Properties = XProps(root),
        };
        foreach (var t in root.Elements("tileset"))
        {
            int first = XInt(t, "firstgid", 1);
            var ts = XStr(t, "source") is { } src ? LoadTileset(ImportContext.Resolve(path, src), ctx, o) : ReadTsx(t, path, ctx, o);
            ts.FirstGid = first;
            map.Tilesets.Add(ts);
        }
        foreach (var l in root.Elements())
            if (ReadXmlLayer(l, path, ctx, o) is { } layer) map.Layers.Add(layer);
        return map;
    }

    private static TiledTileset ReadTsx(XElement t, string path, ImportContext ctx, TiledReadOptions o)
    {
        var ts = new TiledTileset
        {
            Name = XStr(t, "name") ?? "",
            Class = XStr(t, "class"),
            TileWidth = XInt(t, "tilewidth"),
            TileHeight = XInt(t, "tileheight"),
            Spacing = XInt(t, "spacing"),
            Margin = XInt(t, "margin"),
            TileCount = XInt(t, "tilecount"),
            Columns = XInt(t, "columns"),
            ObjectAlignment = XStr(t, "objectalignment"),
            Properties = XProps(t),
        };
        if (t.Element("tileoffset") is { } off) ts.TileOffset = new Vector2(XFloat(off, "x"), XFloat(off, "y"));
        if (t.Element("image") is { } img)
        {
            ts.ImagePath = XStr(img, "source");
            ts.ImageWidth = XInt(img, "width");
            ts.ImageHeight = XInt(img, "height");
            ts.TransparentColor = TiledColor.TryParse(XStr(img, "trans"), out var tc) ? tc : null;
        }
        foreach (var e in t.Elements("tile"))
        {
            var tile = new TiledTile
            {
                Id = XInt(e, "id"),
                Class = XStr(e, "class") ?? XStr(e, "type"),
                Probability = XFloat(e, "probability", 1),
                Properties = XProps(e),
            };
            if (e.Element("image") is { } ti)
            {
                tile.ImagePath = XStr(ti, "source");
                tile.ImageWidth = XInt(ti, "width");
                tile.ImageHeight = XInt(ti, "height");
                if (e.Attribute("width") != null) tile.SourceRect = new RectI(XInt(e, "x"), XInt(e, "y"), XInt(e, "width"), XInt(e, "height"));
            }
            if (e.Element("animation") is { } anim)
                foreach (var f in anim.Elements("frame")) tile.Animation.Add(new TiledFrame(XInt(f, "tileid"), XInt(f, "duration", 100)));
            if (e.Element("objectgroup") is { } og) tile.ObjectGroup = (TiledObjectLayer?)ReadXmlLayer(og, path, ctx, o);
            ts.Tiles[tile.Id] = tile;
        }
        LoadTilesetImages(ts, path, ctx, o);
        return ts;
    }

    private static TiledLayer? ReadXmlLayer(XElement l, string path, ImportContext ctx, TiledReadOptions o)
    {
        TiledLayer layer;
        switch (l.Name.LocalName)
        {
            case "layer":
            {
                var tl = new TiledTileLayer { Width = XInt(l, "width"), Height = XInt(l, "height"), X = XInt(l, "x"), Y = XInt(l, "y") };
                if (l.Element("data") is { } d)
                {
                    tl.Encoding = XStr(d, "encoding");
                    tl.Compression = XStr(d, "compression");
                    var chunks = d.Elements("chunk").ToList();
                    if (chunks.Count > 0)
                    {
                        foreach (var c in chunks)
                        {
                            int w = XInt(c, "width"), h = XInt(c, "height");
                            tl.Chunks.Add(new TiledChunk(XInt(c, "x"), XInt(c, "y"), w, h, XmlData(c, tl.Encoding, tl.Compression, w * h)));
                        }
                    }
                    else tl.Data = XmlData(d, tl.Encoding, tl.Compression, tl.Width * tl.Height);
                }
                layer = tl;
                break;
            }
            case "objectgroup":
            {
                var ol = new TiledObjectLayer
                {
                    Color = TiledColor.TryParse(XStr(l, "color"), out var c) ? c : null,
                    DrawOrder = XStr(l, "draworder") ?? "topdown",
                };
                foreach (var e in l.Elements("object")) ol.Objects.Add(ReadXmlObject(e));
                layer = ol;
                break;
            }
            case "imagelayer":
            {
                var il = new TiledImageLayer { RepeatX = XInt(l, "repeatx") != 0, RepeatY = XInt(l, "repeaty") != 0 };
                if (l.Element("image") is { } img)
                {
                    il.ImagePath = XStr(img, "source");
                    il.TransparentColor = TiledColor.TryParse(XStr(img, "trans"), out var c) ? c : null;
                }
                il.Image = LoadImage(ctx, o, path, il.ImagePath, il.TransparentColor);
                layer = il;
                break;
            }
            case "group":
            {
                var g = new TiledGroupLayer();
                foreach (var c in l.Elements())
                    if (ReadXmlLayer(c, path, ctx, o) is { } child) g.AddChild(child);
                layer = g;
                break;
            }
            default:
                return null;
        }
        layer.Id = XInt(l, "id");
        layer.Name = XStr(l, "name") ?? "";
        layer.Class = XStr(l, "class");
        layer.Visible = XInt(l, "visible", 1) != 0;
        layer.Locked = XInt(l, "locked") != 0;
        layer.Opacity = XFloat(l, "opacity", 1);
        layer.Tint = TiledColor.TryParse(XStr(l, "tintcolor"), out var tint) ? tint : null;
        layer.Offset = new Vector2(XFloat(l, "offsetx"), XFloat(l, "offsety"));
        layer.Parallax = new Vector2(XFloat(l, "parallaxx", 1), XFloat(l, "parallaxy", 1));
        layer.Properties = XProps(l);
        return layer;
    }

    private static uint[] XmlData(XElement d, string? encoding, string? compression, int count)
    {
        if (encoding == null)
        {
            // Legacy XML format: one <tile gid="…"/> element per cell.
            var arr = new uint[count];
            int i = 0;
            foreach (var t in d.Elements("tile"))
            {
                if (i >= count) break;
                arr[i++] = uint.TryParse(XStr(t, "gid"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var g) ? g : 0;
            }
            return arr;
        }
        // Chunk elements carry their own text; for <data> skip nested chunk text.
        var text = new StringBuilder();
        foreach (var n in d.Nodes()) if (n is XText xt) text.Append(xt.Value);
        return TiledData.Decode(text.ToString(), encoding, compression, count);
    }

    private static TiledObject ReadXmlObject(XElement e)
    {
        var obj = new TiledObject
        {
            Id = XInt(e, "id"),
            Name = XStr(e, "name") ?? "",
            Class = XStr(e, "class") ?? XStr(e, "type") ?? "",
            X = XFloat(e, "x"), Y = XFloat(e, "y"),
            Width = XFloat(e, "width"), Height = XFloat(e, "height"),
            Rotation = XFloat(e, "rotation"),
            Visible = XInt(e, "visible", 1) != 0,
            Template = XStr(e, "template"),
            Properties = XProps(e),
        };
        if (XStr(e, "gid") is { } gid) { obj.Gid = uint.Parse(gid, CultureInfo.InvariantCulture); obj.Shape = TiledObjectShape.Tile; }
        else if (e.Element("point") != null) obj.Shape = TiledObjectShape.Point;
        else if (e.Element("ellipse") != null) obj.Shape = TiledObjectShape.Ellipse;
        else if (e.Element("polygon") is { } poly) { obj.Shape = TiledObjectShape.Polygon; obj.Points = XPoints(XStr(poly, "points")); }
        else if (e.Element("polyline") is { } line) { obj.Shape = TiledObjectShape.Polyline; obj.Points = XPoints(XStr(line, "points")); }
        else if (e.Element("text") is { } text)
        {
            obj.Shape = TiledObjectShape.Text;
            obj.Text = new TiledText
            {
                Text = text.Value,
                FontFamily = XStr(text, "fontfamily") ?? "sans-serif",
                PixelSize = XInt(text, "pixelsize", 16),
                Wrap = XInt(text, "wrap") != 0,
                Color = TiledColor.TryParse(XStr(text, "color"), out var c) ? c : Color.Black,
                Bold = XInt(text, "bold") != 0,
                Italic = XInt(text, "italic") != 0,
                HAlign = XStr(text, "halign") ?? "left",
                VAlign = XStr(text, "valign") ?? "top",
            };
        }
        return obj;
    }

    private static Vector2[] XPoints(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return [];
        var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var pts = new Vector2[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            int comma = parts[i].IndexOf(',');
            pts[i] = new Vector2(
                float.Parse(parts[i].AsSpan(0, comma), NumberStyles.Float, CultureInfo.InvariantCulture),
                float.Parse(parts[i].AsSpan(comma + 1), NumberStyles.Float, CultureInfo.InvariantCulture));
        }
        return pts;
    }

    private static TiledProperties XProps(XElement e)
    {
        var props = new TiledProperties();
        if (e.Element("properties") is not { } list) return props;
        foreach (var p in list.Elements("property"))
        {
            string name = XStr(p, "name") ?? "";
            var type = ParsePropertyType(XStr(p, "type"));
            if (type == TiledPropertyType.Class)
                props.Set(new TiledProperty(name, type, "", XProps(p), XStr(p, "propertytype")));
            else
                props.Set(new TiledProperty(name, type, XStr(p, "value") ?? p.Value, null, XStr(p, "propertytype")));
        }
        return props;
    }

    private static string? XStr(XElement e, string name) => e.Attribute(name)?.Value;

    private static int XInt(XElement e, string name, int fallback = 0) =>
        e.Attribute(name) is { } a && double.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? (int)v : fallback;

    private static float XFloat(XElement e, string name, float fallback = 0) =>
        e.Attribute(name) is { } a && float.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
}

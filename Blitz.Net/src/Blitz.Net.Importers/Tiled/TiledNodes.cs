using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Importers.Tiled;

/// <summary>Information handed to a <see cref="TiledObjectFactory"/>.</summary>
public sealed class TiledObjectContext
{
    internal TiledObjectContext(TiledImport import, TiledObjectLayer layer, Node2D layerNode, TiledSceneOptions options)
    {
        Import = import; Layer = layer; LayerNode = layerNode; Options = options;
    }

    public TiledImport Import { get; }
    public TiledObjectLayer Layer { get; }
    /// <summary>The container node of the object layer (objects are added to it).</summary>
    public Node2D LayerNode { get; }
    public TiledSceneOptions Options { get; }

    /// <summary>Creates the node the builder would make without a factory (a <see cref="TiledObjectNode"/> or tile sprite).</summary>
    public Node2D CreateDefault(TiledObject obj) => TiledSceneBuilder.CreateDefault(obj, this);
}

/// <summary>
/// Creates a node for a map object, or returns null to skip it. If the returned <see cref="Node2D"/> is left at
/// position zero, the builder moves it to the object's position (its anchor) and applies its rotation.
/// </summary>
public delegate Node? TiledObjectFactory(TiledObject obj, TiledObjectContext context);

/// <summary>Options for <see cref="TiledImport.BuildScene"/>.</summary>
public sealed class TiledSceneOptions
{
    /// <summary>Factories keyed by object class (case-insensitive), e.g. <c>"spawn"</c>, <c>"coin"</c>, <c>"enemy"</c>.</summary>
    public Dictionary<string, TiledObjectFactory> ObjectFactories { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Used for objects whose class has no factory. Null means the default node.</summary>
    public TiledObjectFactory? FallbackFactory { get; set; }
    /// <summary>Draw shapes of non-tile, non-text objects (rectangles, points, polygons) for debugging.</summary>
    public bool DebugDrawObjects { get; set; }
    /// <summary>Skip layers that are hidden in Tiled (default false: they are built but made invisible).</summary>
    public bool SkipHiddenLayers { get; set; }

    /// <summary>Registers a factory for a class and returns this for chaining.</summary>
    public TiledSceneOptions On(string objectClass, TiledObjectFactory factory) { ObjectFactories[objectClass] = factory; return this; }
}

/// <summary>Root node of an imported map. Holds the <see cref="TiledImport"/> and indexes created object nodes.</summary>
public class TiledMapNode : Node2D
{
    private readonly List<(TiledObject Object, Node Node)> _objects = [];

    public TiledMapNode(TiledImport import, string? name = null) : base(name ?? "TiledMap") => Import = import;

    public TiledImport Import { get; }
    public TiledMap Map => Import.Map;

    /// <summary>Every object node created by the builder with its source object.</summary>
    public IReadOnlyList<(TiledObject Object, Node Node)> ObjectNodes => _objects;

    internal void Register(TiledObject obj, Node node) => _objects.Add((obj, node));

    /// <summary>Object nodes whose Tiled class matches (case-insensitive).</summary>
    public IEnumerable<Node> FindObjects(string objectClass) =>
        _objects.Where(o => string.Equals(o.Object.Class, objectClass, StringComparison.OrdinalIgnoreCase)).Select(o => o.Node);

    /// <summary>The first object with the given name, or null.</summary>
    public TiledObject? FindObject(string name) => _objects.FirstOrDefault(o => o.Object.Name == name).Object;

    /// <summary>The tile map node built for a layer name, or null.</summary>
    public TileMapNode? GetLayerNode(string layerName) => FindChildrenRecursive<TileMapNode>(this).FirstOrDefault(n => n.Name == layerName);

    private static IEnumerable<T> FindChildrenRecursive<T>(Node n) where T : Node
    {
        foreach (var c in n.Children)
        {
            if (c is T t) yield return t;
            foreach (var x in FindChildrenRecursive<T>(c)) yield return x;
        }
    }

    /// <summary>Pixel bounds of the map's nominal area.</summary>
    public Rect PixelBounds => new(0, 0, Map.Width * Map.TileWidth, Map.Height * Map.TileHeight);
}

/// <summary>Default node for a map object: positioned at the object, carrying its data, optionally drawing its shape.</summary>
public class TiledObjectNode : Node2D
{
    public TiledObjectNode(TiledObject obj, string? name = null) : base(name) => Object = obj;

    public TiledObject Object { get; }
    /// <summary>Draw the shape outline (text objects always draw their text).</summary>
    public bool DebugDraw { get; set; }
    public Color DebugColor { get; set; } = new(94, 230, 208);

    public override void Draw(SpriteBatch batch)
    {
        var o = Object;
        var m = GlobalTransform;
        var c = DebugColor * EffectiveModulate;
        if (o.Shape == TiledObjectShape.Text && o.Text is { } text)
        {
            var font = BitmapFont.Default;
            float scale = MathF.Max(1, MathF.Round(text.PixelSize / (float)font.LineHeight));
            batch.DrawStringShadowed(font, text.Text, Vector2.Transform(Vector2.Zero, m), text.Color * EffectiveModulate, scale);
            return;
        }
        if (!DebugDraw) return;
        switch (o.Shape)
        {
            case TiledObjectShape.Point:
                batch.FillCircle(m.Translation, 3, c);
                break;
            case TiledObjectShape.Ellipse:
            {
                var r = new Vector2(o.Width, o.Height) * 0.5f;
                Vector2 prev = default;
                for (int i = 0; i <= 24; i++)
                {
                    float a = i / 24f * MathF.Tau;
                    var p = Vector2.Transform(r + new Vector2(MathF.Cos(a) * r.X, MathF.Sin(a) * r.Y), m);
                    if (i > 0) batch.DrawLine(prev, p, c);
                    prev = p;
                }
                break;
            }
            case TiledObjectShape.Polygon or TiledObjectShape.Polyline:
                for (int i = 0; i + 1 < o.Points.Length; i++)
                    batch.DrawLine(Vector2.Transform(o.Points[i], m), Vector2.Transform(o.Points[i + 1], m), c);
                if (o.Shape == TiledObjectShape.Polygon && o.Points.Length > 2)
                    batch.DrawLine(Vector2.Transform(o.Points[^1], m), Vector2.Transform(o.Points[0], m), c);
                break;
            default:
            {
                Vector2 a = Vector2.Transform(Vector2.Zero, m), b = Vector2.Transform(new Vector2(o.Width, 0), m),
                    d = Vector2.Transform(new Vector2(o.Width, o.Height), m), e = Vector2.Transform(new Vector2(0, o.Height), m);
                batch.DrawLine(a, b, c); batch.DrawLine(b, d, c); batch.DrawLine(d, e, c); batch.DrawLine(e, a, c);
                break;
            }
        }
    }
}

/// <summary>Draws a Tiled image layer, optionally repeated across the view, with parallax.</summary>
public class TiledImageLayerNode : Node2D
{
    public TiledImageLayerNode(TiledImageLayer layer, string? name = null) : base(name ?? layer.Name) => Layer = layer;

    public TiledImageLayer Layer { get; }
    public Vector2 Parallax { get; set; } = Vector2.One;

    public override void Draw(SpriteBatch batch)
    {
        if (Layer.Image is not { } img || Tree?.Game is not { } game) return;
        var view = game.Camera.VisibleBounds;
        var origin = GlobalPosition + game.Camera.Position * (Vector2.One - Parallax);
        var tint = EffectiveModulate;
        float x0 = origin.X, y0 = origin.Y;
        int nx = 1, ny = 1;
        if (Layer.RepeatX)
        {
            x0 = origin.X + MathF.Floor((view.X - origin.X) / img.Width) * img.Width;
            nx = (int)MathF.Ceiling((view.Right - x0) / img.Width) + 1;
        }
        if (Layer.RepeatY)
        {
            y0 = origin.Y + MathF.Floor((view.Y - origin.Y) / img.Height) * img.Height;
            ny = (int)MathF.Ceiling((view.Bottom - y0) / img.Height) + 1;
        }
        for (int j = 0; j < ny; j++)
        for (int i = 0; i < nx; i++)
            batch.Draw(img, new Vector2(x0 + i * img.Width, y0 + j * img.Height), tint);
    }
}

internal static class TiledSceneBuilder
{
    public static TiledMapNode Build(TiledImport import, TiledSceneOptions options)
    {
        var root = new TiledMapNode(import, string.IsNullOrEmpty(import.Map.Path) ? "TiledMap" : Path.GetFileNameWithoutExtension(import.Map.Path));
        foreach (var layer in import.Map.Layers) AddLayer(root, root, layer, import, options);
        return root;
    }

    private static void AddLayer(TiledMapNode root, Node2D parent, TiledLayer layer, TiledImport import, TiledSceneOptions options)
    {
        if (options.SkipHiddenLayers && !layer.Visible) return;
        Node2D node;
        switch (layer)
        {
            case TiledTileLayer tl:
            {
                var map = import.TileLayers.First(l => ReferenceEquals(l.Layer, tl)).Map;
                var tset = import.Map.FindTileset(FirstGid(tl));
                node = new TileMapNode(map, layer.Name) { Parallax = layer.EffectiveParallax };
                node.Position = layer.Offset + (tset?.TileOffset ?? Vector2.Zero) + ParallaxShift(import.Map, layer);
                break;
            }
            case TiledObjectLayer ol:
            {
                node = new Node2D(layer.Name) { Position = layer.Offset };
                var ctx = new TiledObjectContext(import, ol, node, options);
                foreach (var obj in ol.Objects)
                {
                    TiledObjectFactory? f = options.ObjectFactories.TryGetValue(obj.Class, out var byClass) ? byClass : options.FallbackFactory;
                    var created = f != null ? f(obj, ctx) : CreateDefault(obj, ctx);
                    if (created == null) continue;
                    if (created is Node2D n2 && n2.Position == Vector2.Zero && f != null)
                    {
                        n2.Position = obj.Position;
                        if (n2.Rotation == 0) n2.RotationDegrees = obj.Rotation;
                    }
                    if (!obj.Visible && created is Node2D hidden) hidden.Visible = false;
                    created.Meta["tiled.id"] = obj.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (obj.Class.Length > 0) created.Meta["tiled.class"] = obj.Class;
                    foreach (var (k, v) in obj.Properties.ToDictionary()) created.Meta[k] = v;
                    if (created.Parent == null) node.AddChild(created);
                    root.Register(obj, created);
                }
                break;
            }
            case TiledImageLayer il:
                node = new TiledImageLayerNode(il) { Position = layer.Offset + ParallaxShift(import.Map, layer), Parallax = layer.EffectiveParallax };
                break;
            case TiledGroupLayer g:
                node = new Node2D(layer.Name) { Position = layer.Offset };
                parent.AddChild(node);
                ApplyCommon(node, layer);
                foreach (var c in g.Layers) AddLayer(root, node, c, import, options);
                return;
            default:
                return;
        }
        ApplyCommon(node, layer);
        parent.AddChild(node);
    }

    // Parallax nodes shift by camera·(1 − factor); Tiled measures that from the map's parallax origin, so the layers
    // line up exactly when the camera is centred on the origin.
    private static Vector2 ParallaxShift(TiledMap map, TiledLayer layer)
    {
        var p = layer.EffectiveParallax;
        return p == Vector2.One ? Vector2.Zero : -map.ParallaxOrigin * (Vector2.One - p);
    }

    private static void ApplyCommon(Node2D node, TiledLayer layer)
    {
        node.Visible = layer.Visible;
        // Group tint/opacity reach children through Node2D.EffectiveModulate, so apply only the layer's own values.
        var tint = layer.Tint ?? Color.White;
        if (layer.Opacity < 1f) tint = tint.WithAlpha((byte)Math.Clamp((int)(tint.A * layer.Opacity + 0.5f), 0, 255));
        node.Modulate = tint;
        if (layer.Class != null) node.Meta["tiled.class"] = layer.Class;
        foreach (var (k, v) in layer.Properties.ToDictionary()) node.Meta[k] = v;
    }

    private static uint FirstGid(TiledTileLayer tl)
    {
        uint found = 0;
        tl.ForEachTile((_, _, gid) => { if (found == 0) found = gid; });
        return found;
    }

    public static Node2D CreateDefault(TiledObject obj, TiledObjectContext ctx)
    {
        string name = obj.Name.Length > 0 ? obj.Name : $"{(obj.Class.Length > 0 ? obj.Class : obj.Shape.ToString())}#{obj.Id}";
        if (obj.Shape == TiledObjectShape.Tile && ctx.Import.GetRegion(obj.Gid) is { } region)
        {
            // Tile objects are anchored bottom-left and stretched to the object's size.
            float w = obj.Width > 0 ? obj.Width : region.Width, h = obj.Height > 0 ? obj.Height : region.Height;
            return new Sprite2D(region, name)
            {
                Position = obj.Position,
                RotationDegrees = obj.Rotation,
                Centered = false,
                Offset = new Vector2(0, -region.Height),
                Scale = new Vector2(w / region.Width, h / region.Height),
            };
        }
        return new TiledObjectNode(obj, name)
        {
            Position = obj.Position,
            RotationDegrees = obj.Rotation,
            DebugDraw = ctx.Options.DebugDrawObjects,
            DebugColor = ctx.Layer.Color ?? new Color(94, 230, 208),
        };
    }
}

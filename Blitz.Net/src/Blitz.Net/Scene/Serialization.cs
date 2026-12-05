using System.Numerics;
using System.Text;
using System.Text.Json;
using Blitz.Net.Assets;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Scene;

/// <summary>
/// Maps node type names to factories, so scenes can be loaded without reflection (Native AOT safe).
/// Built-in nodes are pre-registered; register your own with <see cref="Register{T}(Func{T})"/>.
/// </summary>
public static class NodeRegistry
{
    private static readonly Dictionary<string, Func<Node>> Factories = new(StringComparer.Ordinal);
    private static readonly Dictionary<Type, string> Names = [];

    static NodeRegistry()
    {
        Register("Node", () => new Node());
        Register("Node2D", () => new Node2D());
        Register("CanvasLayer", () => new CanvasLayer());
        Register("Sprite2D", () => new Sprite2D());
        Register("ColorRect", () => new ColorRect());
        Register("Label", () => new Label());
        Register("CameraFollow2D", () => new CameraFollow2D());
        Register("Timer", () => new Timer());
        Register("SceneInstance", () => new SceneInstance());
        Register("TileMapNode", () => new Tilemaps.TileMapNode());
        Register("LightNode2D", () => new LightNode2D());
        Register("LightingEnvironment2D", () => new LightingEnvironment2D());
        Register("AnimationPlayer", () => new Animation.AnimationPlayer());
        Register("AnimatedSprite2D", () => new Animation.AnimatedSprite2D());
        Register("Skeleton2D", () => new Animation.Skeleton2D());
    }

    /// <summary>
    /// Makes <paramref name="alias"/> load as <paramref name="typeName"/> (for renamed node types). Only the factory
    /// is shared: nodes keep saving under their registered name, so old scenes upgrade when re-saved.
    /// </summary>
    public static void RegisterAlias(string alias, string typeName)
    {
        lock (Factories)
        {
            if (!Factories.TryGetValue(typeName, out var f)) throw new KeyNotFoundException($"Node type '{typeName}' is not registered.");
            Factories[alias] = f;
        }
    }

    public static void Register<T>(string typeName, Func<T> factory) where T : Node
    {
        lock (Factories)
        {
            Factories[typeName] = factory;
            Names[typeof(T)] = typeName;
        }
    }

    public static void Register<T>(Func<T> factory) where T : Node => Register(typeof(T).Name, factory);

    public static Node Create(string typeName)
    {
        lock (Factories)
            return Factories.TryGetValue(typeName, out var f) ? f() : throw new KeyNotFoundException($"Node type '{typeName}' is not registered. Call NodeRegistry.Register.");
    }

    public static string NameOf(Node node)
    {
        lock (Factories)
            return Names.TryGetValue(node.GetType(), out var n) ? n : throw new InvalidOperationException($"Node type {node.GetType().Name} is not registered.");
    }

    public static IEnumerable<string> RegisteredTypes { get { lock (Factories) return Factories.Keys.ToArray(); } }
}

/// <summary>Writes node properties as JSON. Passed to <see cref="Node.Save"/>.</summary>
public sealed class NodeWriter
{
    private readonly Utf8JsonWriter _w;
    internal NodeWriter(Utf8JsonWriter w) => _w = w;

    public void Write(string key, string value) => _w.WriteString(key, value);
    public void Write(string key, float value) => _w.WriteNumber(key, value);
    public void Write(string key, int value) => _w.WriteNumber(key, value);
    public void Write(string key, bool value) => _w.WriteBoolean(key, value);
    public void Write(string key, Color value) => _w.WriteString(key, value.ToString());
    public void Write(string key, Vector2 v)
    {
        _w.WriteStartArray(key); _w.WriteNumberValue(v.X); _w.WriteNumberValue(v.Y); _w.WriteEndArray();
    }
    public void Write(string key, RectI r)
    {
        _w.WriteStartArray(key);
        _w.WriteNumberValue(r.X); _w.WriteNumberValue(r.Y); _w.WriteNumberValue(r.Width); _w.WriteNumberValue(r.Height);
        _w.WriteEndArray();
    }
    public void Write(string key, IEnumerable<float> values)
    {
        _w.WriteStartArray(key); foreach (var v in values) _w.WriteNumberValue(v); _w.WriteEndArray();
    }

    /// <summary>
    /// Writes a nested JSON value (an object or array) under <paramref name="key"/>. <paramref name="writeValue"/>
    /// must write exactly one value. Used by nodes with structured data (animation clips, state machines, bones).
    /// </summary>
    public void WriteJson(string key, Action<Utf8JsonWriter> writeValue)
    {
        _w.WritePropertyName(key);
        writeValue(_w);
    }
}

/// <summary>Reads node properties. Every method takes a fallback used when the key is absent.</summary>
public sealed class NodeReader
{
    private readonly JsonElement _props;
    internal NodeReader(JsonElement props, AssetManager? assets) { _props = props; Assets = assets; }

    /// <summary>Asset manager for resolving texture and scene paths; may be null.</summary>
    public AssetManager? Assets { get; }

    private bool TryGet(string key, out JsonElement e) =>
        _props.ValueKind == JsonValueKind.Object && _props.TryGetProperty(key, out e) || (e = default).ValueKind != JsonValueKind.Undefined;

    public bool Has(string key) => TryGet(key, out _);
    public string? ReadString(string key, string? fallback = null) => TryGet(key, out var e) ? e.GetString() : fallback;
    public float ReadFloat(string key, float fallback = 0) => TryGet(key, out var e) ? e.GetSingle() : fallback;
    public int ReadInt(string key, int fallback = 0) => TryGet(key, out var e) ? e.GetInt32() : fallback;
    public bool ReadBool(string key, bool fallback = false) => TryGet(key, out var e) ? e.GetBoolean() : fallback;
    public Color ReadColor(string key, Color fallback) => TryGet(key, out var e) ? Color.FromHex(e.GetString()!) : fallback;
    public Vector2 ReadVector2(string key, Vector2 fallback) =>
        TryGet(key, out var e) ? new Vector2(e[0].GetSingle(), e[1].GetSingle()) : fallback;
    public RectI ReadRectI(string key, RectI fallback) =>
        TryGet(key, out var e) ? new RectI(e[0].GetInt32(), e[1].GetInt32(), e[2].GetInt32(), e[3].GetInt32()) : fallback;
    public float[] ReadFloats(string key) => TryGet(key, out var e) ? e.EnumerateArray().Select(x => x.GetSingle()).ToArray() : [];

    /// <summary>The raw JSON value of <paramref name="key"/> (written by <see cref="NodeWriter.WriteJson"/>). Valid only during <c>Load</c>.</summary>
    public bool TryReadJson(string key, out JsonElement value) => TryGet(key, out value);
}

/// <summary>
/// A serialized subtree that can be instantiated any number of times — Blitz.Net's prefab. Scenes are
/// JSON: <c>{ "type", "name", "props": {...}, "groups": [...], "children": [...] }</c>.
/// A <see cref="SceneInstance"/> node inside a scene nests another scene file by path.
/// </summary>
public sealed class PackedScene
{
    private readonly string _json;

    public PackedScene(string json)
    {
        using var _ = JsonDocument.Parse(json); // validate eagerly
        _json = json;
    }

    public string Json => _json;

    /// <summary>Serializes a node and its descendants.</summary>
    public static PackedScene Pack(Node root) => new(Serialize(root));

    public static string Serialize(Node root, bool indented = true)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
            WriteNode(w, root);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteNode(Utf8JsonWriter w, Node node)
    {
        w.WriteStartObject();
        w.WriteString("type", NodeRegistry.NameOf(node));
        w.WriteString("name", node.Name);
        w.WriteStartObject("props");
        node.Save(new NodeWriter(w));
        w.WriteEndObject();
        if (node.Groups.Count > 0)
        {
            w.WriteStartArray("groups");
            foreach (var g in node.Groups) w.WriteStringValue(g);
            w.WriteEndArray();
        }
        if (node.Meta.Count > 0)
        {
            w.WriteStartObject("meta");
            foreach (var (k, v) in node.Meta) w.WriteString(k, v);
            w.WriteEndObject();
        }
        // Children of a scene instance come from its own file; don't inline them.
        if (node is not SceneInstance && node.Children.Count > 0)
        {
            w.WriteStartArray("children");
            foreach (var c in node.Children) WriteNode(w, c);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    /// <summary>Builds a fresh node tree. Assets (textures, nested scenes) are resolved through <paramref name="assets"/>.</summary>
    public Node Instantiate(AssetManager? assets = null)
    {
        using var doc = JsonDocument.Parse(_json);
        return ReadNode(doc.RootElement, assets, 0);
    }

    public T Instantiate<T>(AssetManager? assets = null) where T : Node => (T)Instantiate(assets);

    private static Node ReadNode(JsonElement e, AssetManager? assets, int depth)
    {
        if (depth > 64) throw new InvalidDataException("Scene nesting too deep (cyclic SceneInstance?).");
        var node = NodeRegistry.Create(e.GetProperty("type").GetString()!);
        if (e.TryGetProperty("name", out var name)) node.Name = name.GetString()!;
        node.Load(new NodeReader(e.TryGetProperty("props", out var p) ? p : default, assets));
        if (e.TryGetProperty("groups", out var groups))
            foreach (var g in groups.EnumerateArray()) node.AddToGroup(g.GetString()!);
        if (e.TryGetProperty("meta", out var meta))
            foreach (var m in meta.EnumerateObject()) node.Meta[m.Name] = m.Value.GetString() ?? "";
        if (node is SceneInstance si && si.ScenePath != null && assets != null)
        {
            var nested = assets.Load<PackedScene>(si.ScenePath);
            using var doc = JsonDocument.Parse(nested._json);
            si.AddChild(ReadNode(doc.RootElement, assets, depth + 1));
        }
        if (e.TryGetProperty("children", out var children))
            foreach (var c in children.EnumerateArray()) node.AddChild(ReadNode(c, assets, depth + 1));
        return node;
    }
}

/// <summary>Instantiates another scene file as its child (nested scenes).</summary>
public class SceneInstance : Node2D
{
    public SceneInstance(string? name = null) : base(name) { }
    public string? ScenePath { get; set; }

    public override void Save(NodeWriter w) { base.Save(w); if (ScenePath != null) w.Write("scene", ScenePath); }
    public override void Load(NodeReader r) { base.Load(r); ScenePath = r.ReadString("scene", ScenePath); }
}

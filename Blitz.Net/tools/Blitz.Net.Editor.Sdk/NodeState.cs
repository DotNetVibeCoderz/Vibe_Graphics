using System.Text.Json;
using System.Text.Json.Nodes;
using Blitz.Net.Assets;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor;

/// <summary>
/// Reads and writes a single node's serialized properties (the <c>"props"</c> object of the scene JSON) through
/// its own <see cref="Node.Save"/> / <see cref="Node.Load"/> overrides, without reflection. This is what makes
/// the inspector generic: any node type that serializes itself is editable.
/// </summary>
/// <remarks>
/// <see cref="NodeWriter"/> and <see cref="NodeReader"/> can only be created by the core's scene serializer, so
/// a registered proxy node forwards <c>Save</c>/<c>Load</c> to the target while <see cref="PackedScene"/> runs.
/// </remarks>
public static class NodeState
{
    /// <summary>Registry name of the proxy; hidden from "Add node" menus.</summary>
    public const string ProxyTypeName = "__BlitzEditorStateProxy";

    [ThreadStatic] private static Node? _target;

    static NodeState() => NodeRegistry.Register(ProxyTypeName, static () => new Proxy());

    /// <summary>Makes sure the proxy is registered (static constructors run lazily).</summary>
    public static void EnsureRegistered() { }

    /// <summary>The node's properties as a JSON object string, exactly as the scene file would store them.</summary>
    public static string SaveProps(Node node)
    {
        var proxy = new Proxy();
        _target = node;
        try
        {
            string json = PackedScene.Serialize(proxy, indented: false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("props", out var p) ? p.GetRawText() : "{}";
        }
        finally { _target = null; }
    }

    /// <summary>The node's properties as a mutable <see cref="JsonObject"/>.</summary>
    public static JsonObject SavePropsObject(Node node) => (JsonObject)JsonNode.Parse(SaveProps(node))!;

    /// <summary>Calls <paramref name="node"/>'s <see cref="Node.Load"/> with <paramref name="propsJson"/>. Missing keys keep current values.</summary>
    public static void LoadProps(Node node, string propsJson, AssetManager? assets)
    {
        string wrapper = "{\"type\":\"" + ProxyTypeName + "\",\"props\":" + propsJson + "}";
        _target = node;
        try { new PackedScene(wrapper).Instantiate(assets); }
        finally { _target = null; }
    }

    /// <summary>
    /// Sets one property: re-loads the node's full current props with <paramref name="key"/> replaced by
    /// <paramref name="valueJson"/> (raw JSON). Loading the full set matters for nodes whose <c>Load</c> derives one
    /// field from another (a sprite's region from its texture).
    /// </summary>
    public static void SetProperty(Node node, string key, string valueJson, AssetManager? assets)
    {
        var props = SavePropsObject(node);
        props[key] = JsonNode.Parse(valueJson);
        LoadProps(node, props.ToJsonString(), assets);
    }

    /// <summary>Raw JSON of one property, falling back to the schema default; null when neither exists.</summary>
    public static string? GetProperty(Node node, string key)
    {
        var props = SavePropsObject(node);
        if (props.TryGetPropertyValue(key, out var v) && v != null) return v.ToJsonString();
        return InspectorSchema.FindHint(node, key)?.DefaultFor(node);
    }

    private sealed class Proxy : Node
    {
        public Proxy() : base("proxy") { }
        public override void Save(NodeWriter writer) => _target?.Save(writer);
        public override void Load(NodeReader reader) => _target?.Load(reader);
    }
}

/// <summary>How the inspector edits a field.</summary>
public enum FieldKind : byte
{
    Float,
    Int,
    Bool,
    String,
    Color,
    Vector2,
    RectI,
    /// <summary>A float stored in radians, shown in degrees.</summary>
    Angle,
    /// <summary>A project-relative asset path.</summary>
    AssetPath,
    /// <summary>Anything else: edited as raw JSON text.</summary>
    Json,
}

/// <summary>
/// Describes a field: its editor and, importantly, its default value. Node types usually omit default values
/// when saving, so the inspector needs the default both to show the field and to undo an edit back to "absent".
/// </summary>
public sealed record FieldHint(string Key, FieldKind Kind, string? DefaultJson = null, string? Label = null, float Step = 0.1f)
{
    /// <summary>Optional file extensions for <see cref="FieldKind.AssetPath"/> (for example ".png").</summary>
    public string[]? Extensions { get; init; }

    /// <summary>
    /// Hides the key from the generic inspector (structured data that a dedicated editor owns, such as tile chunks or
    /// animation clips). The value still saves and loads normally.
    /// </summary>
    public bool Hidden { get; init; }

    /// <summary>Default that depends on the node (a sprite's region defaults to its texture bounds). Wins over <see cref="DefaultJson"/>.</summary>
    public Func<Node, string?>? DynamicDefault { get; init; }

    /// <summary>The default value for <paramref name="node"/> as raw JSON, or null.</summary>
    public string? DefaultFor(Node node) => DynamicDefault?.Invoke(node) ?? DefaultJson;
}

/// <summary>One row of the generic inspector.</summary>
/// <param name="Key">Property key in the scene JSON.</param>
/// <param name="Label">Display label.</param>
/// <param name="Kind">Editor to use.</param>
/// <param name="ValueJson">Current value as raw JSON (the default when the node does not save the key).</param>
/// <param name="IsDefault">True when the value came from the hint's default.</param>
/// <param name="Hint">The hint, if any.</param>
/// <param name="Section">Inspector section: the node type that declared the hint, or "Other".</param>
public sealed record InspectorField(string Key, string Label, FieldKind Kind, string ValueJson, bool IsDefault, FieldHint? Hint, string Section = "Other");

/// <summary>
/// Field hints per node type, plus the logic that turns a node's props into inspector rows. Built-in node
/// types are registered here; plugins add hints for theirs with <see cref="Register{T}"/>.
/// </summary>
public static class InspectorSchema
{
    private static readonly List<(Type Type, FieldHint[] Hints)> Entries = [];

    static InspectorSchema()
    {
        Register<Node2D>(
            new FieldHint("position", FieldKind.Vector2, "[0,0]", Step: 1f),
            new FieldHint("rotation", FieldKind.Angle, "0", Step: 1f),
            new FieldHint("scale", FieldKind.Vector2, "[1,1]", Step: 0.05f),
            new FieldHint("z", FieldKind.Int, "0", "Z index", Step: 1f),
            new FieldHint("visible", FieldKind.Bool, "true"),
            new FieldHint("modulate", FieldKind.Color, "\"#FFFFFFFF\""));
        Register<Sprite2D>(
            new FieldHint("texture", FieldKind.AssetPath, null) { Extensions = [".png"] },
            new FieldHint("region", FieldKind.RectI, null, Step: 1f)
            {
                DynamicDefault = n => n is Sprite2D { Region: { } r } ? $"[{r.Texture.Bounds.X},{r.Texture.Bounds.Y},{r.Texture.Width},{r.Texture.Height}]" : null,
            },
            new FieldHint("centered", FieldKind.Bool, "true"),
            new FieldHint("offset", FieldKind.Vector2, "[0,0]", Step: 1f),
            new FieldHint("flipH", FieldKind.Bool, "false", "Flip H"),
            new FieldHint("flipV", FieldKind.Bool, "false", "Flip V"));
        Register<ColorRect>(
            new FieldHint("size", FieldKind.Vector2, "[32,32]", Step: 1f),
            new FieldHint("color", FieldKind.Color, "\"#FFFFFFFF\""));
        Register<Label>(
            new FieldHint("text", FieldKind.String, "\"\""),
            new FieldHint("color", FieldKind.Color, "\"#FFFFFFFF\""),
            new FieldHint("fontScale", FieldKind.Float, "1", "Font scale"),
            new FieldHint("alignX", FieldKind.Float, "0", "Align X", Step: 0.5f));
        Register<CameraFollow2D>(
            new FieldHint("zoom", FieldKind.Float, "1"),
            new FieldHint("smoothing", FieldKind.Float, "8", Step: 0.5f));
        Register<SceneInstance>(
            new FieldHint("scene", FieldKind.AssetPath, null) { Extensions = [".scene.json"] });
    }

    /// <summary>Adds hints for <typeparamref name="T"/> and its subclasses. Later registrations win per key.</summary>
    public static void Register<T>(params FieldHint[] hints) where T : Node => Entries.Add((typeof(T), hints));

    /// <summary>All hints that apply to <paramref name="node"/>, base types first.</summary>
    public static IReadOnlyList<FieldHint> HintsFor(Node node) => HintsWithSection(node).Select(h => h.Hint).ToList();

    private static List<(FieldHint Hint, string Section)> HintsWithSection(Node node)
    {
        var type = node.GetType();
        var applicable = Entries.Where(e => e.Type.IsAssignableFrom(type)).OrderBy(e => Depth(e.Type));
        var result = new List<(FieldHint Hint, string Section)>();
        foreach (var (t, hints) in applicable)
            foreach (var h in hints)
            {
                int i = result.FindIndex(x => x.Hint.Key == h.Key);
                if (i >= 0) result[i] = (h, result[i].Section); else result.Add((h, t.Name));
            }
        return result;
    }

    public static FieldHint? FindHint(Node node, string key) => HintsFor(node).LastOrDefault(h => h.Key == key);

    private static int Depth(Type t) { int d = 0; for (var x = t; x != null; x = x.BaseType) d++; return d; }

    /// <summary>Builds the inspector rows for a node: hinted fields first (with defaults filled in), then any other saved keys.</summary>
    public static List<InspectorField> GetFields(Node node)
    {
        using var doc = JsonDocument.Parse(NodeState.SaveProps(node));
        var props = doc.RootElement;
        var fields = new List<InspectorField>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (h, section) in HintsWithSection(node))
        {
            seen.Add(h.Key);
            if (h.Hidden) continue;
            bool has = props.TryGetProperty(h.Key, out var v);
            string? json = has ? v.GetRawText() : h.DefaultFor(node);
            if (json == null)
            {
                // No value and no default: show path fields empty, skip the rest (e.g. region without a texture).
                if (h.Kind is FieldKind.AssetPath or FieldKind.String) json = "\"\"";
                else continue;
            }
            fields.Add(new InspectorField(h.Key, h.Label ?? Humanize(h.Key), h.Kind, json, !has, h, section));
        }
        foreach (var p in props.EnumerateObject())
        {
            if (!seen.Add(p.Name)) continue;
            fields.Add(new InspectorField(p.Name, Humanize(p.Name), Infer(p.Value), p.Value.GetRawText(), false, null, node.GetType().Name));
        }
        return fields;
    }

    /// <summary>Guesses an editor from a JSON value (used for fields without a hint).</summary>
    public static FieldKind Infer(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True or JsonValueKind.False => FieldKind.Bool,
        JsonValueKind.Number => FieldKind.Float,
        JsonValueKind.String when IsColor(e.GetString()) => FieldKind.Color,
        JsonValueKind.String => FieldKind.String,
        JsonValueKind.Array when e.GetArrayLength() == 2 && AllNumbers(e) => FieldKind.Vector2,
        JsonValueKind.Array when e.GetArrayLength() == 4 && AllIntegers(e) => FieldKind.RectI,
        _ => FieldKind.Json,
    };

    private static bool IsColor(string? s) =>
        s is { Length: 7 or 9 } && s[0] == '#' && s.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    private static bool AllNumbers(JsonElement e) => e.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Number);
    private static bool AllIntegers(JsonElement e) => e.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _));

    /// <summary>"fontScale" → "Font scale".</summary>
    public static string Humanize(string key)
    {
        if (string.IsNullOrEmpty(key)) return key;
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < key.Length; i++)
        {
            char c = key[i];
            if (i == 0) sb.Append(char.ToUpperInvariant(c));
            else if (char.IsUpper(c) && !char.IsUpper(key[i - 1])) sb.Append(' ').Append(char.ToLowerInvariant(c));
            else sb.Append(c == '_' ? ' ' : c);
        }
        return sb.ToString();
    }
}

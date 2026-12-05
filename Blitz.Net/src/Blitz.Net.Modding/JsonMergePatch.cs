using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Blitz.Net.Modding;

/// <summary>
/// JSON Merge Patch (RFC 7386): a patch is a JSON document shaped like the target; objects merge recursively, a
/// <c>null</c> member deletes, and anything else (numbers, strings, arrays) replaces. Data mods use it to change a few
/// fields of a game table without copying (and later conflicting on) the whole file.
/// </summary>
/// <example>
/// <code>
/// base:  { "goblin": { "hp": 20, "speed": 60, "loot": ["coin"] } }
/// patch: { "goblin": { "hp": 35, "loot": ["coin", "gem"] }, "slime": null }
/// =&gt;     { "goblin": { "hp": 35, "speed": 60, "loot": ["coin", "gem"] } }
/// </code>
/// </example>
public static class JsonMergePatch
{
    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = false };
    private static readonly JsonDocumentOptions DocOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Applies <paramref name="patch"/> to <paramref name="target"/> (which may be modified) and returns the result.</summary>
    public static JsonNode? Apply(JsonNode? target, JsonNode? patch)
    {
        if (patch is not JsonObject po) return patch?.DeepClone();
        var to = target as JsonObject ?? new JsonObject();
        foreach (var (name, value) in po)
        {
            if (value is null) { to.Remove(name); continue; }
            var existing = to.TryGetPropertyValue(name, out var cur) ? cur : null;
            var merged = Apply(existing?.DeepClone(), value);
            to[name] = merged;
        }
        return to;
    }

    /// <summary>Applies a patch to JSON text and returns indented JSON text.</summary>
    public static string Apply(string targetJson, string patchJson)
    {
        var target = string.IsNullOrWhiteSpace(targetJson) ? null : JsonNode.Parse(targetJson, NodeOptions, DocOptions);
        var patch = JsonNode.Parse(patchJson, NodeOptions, DocOptions);
        return ToJson(Apply(target, patch));
    }

    /// <summary>
    /// Builds the merge patch that turns <paramref name="original"/> into <paramref name="modified"/>. Note RFC 7386's
    /// limits: arrays are replaced whole, and a value cannot be set to <c>null</c> (null means delete).
    /// </summary>
    public static JsonNode? Create(JsonNode? original, JsonNode? modified)
    {
        if (original is not JsonObject oo || modified is not JsonObject mo) return modified?.DeepClone();
        var patch = new JsonObject();
        foreach (var (name, _) in oo)
            if (!mo.ContainsKey(name)) patch[name] = null;
        foreach (var (name, value) in mo)
        {
            if (oo.TryGetPropertyValue(name, out var ov))
            {
                if (JsonNode.DeepEquals(ov, value)) continue;
                patch[name] = ov is JsonObject && value is JsonObject ? Create(ov, value) : value?.DeepClone();
            }
            else patch[name] = value?.DeepClone();
        }
        return patch;
    }

    /// <summary>Serializes a node (indented, AOT safe).</summary>
    public static string ToJson(JsonNode? node)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            if (node is null) w.WriteNullValue();
            else node.WriteTo(w);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Parses JSON text (comments and trailing commas allowed).</summary>
    public static JsonNode? Parse(string json) => JsonNode.Parse(json, NodeOptions, DocOptions);
}

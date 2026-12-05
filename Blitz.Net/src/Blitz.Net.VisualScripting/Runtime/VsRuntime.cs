using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Blitz.Net.Assets;
using Blitz.Net.Scene;

namespace Blitz.Net.VisualScripting;

/// <summary>Sound playback used by Play Sound nodes; the game wires it to its mixer.</summary>
public interface IVsAudio
{
    /// <summary>Plays a named sound.</summary>
    void Play(string sound, float volume);
}

/// <summary>
/// Hooks a script into an engine module when it starts (the physics adapter forwards body enter/exit to
/// <see cref="VisualScriptBase.RaiseEvent"/>). Register with <see cref="VsRuntime.AddBinder"/>.
/// </summary>
public interface IVsBinder
{
    /// <summary>Called when a script starts.</summary>
    void Attach(VisualScriptBase script);
    /// <summary>Called when a script leaves the tree.</summary>
    void Detach(VisualScriptBase script);
}

/// <summary>JSON (System.Text.Json source generation) for <see cref="VsDocument"/>.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, Converters = [typeof(VsLenientStringConverter)])]
[JsonSerializable(typeof(VsDocument))]
internal sealed partial class VsJsonContext : JsonSerializerContext;

/// <summary>Reads numbers and booleans where strings are expected, so hand-written files may use <c>"count": 3</c>.</summary>
internal sealed class VsLenientStringConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType switch
    {
        JsonTokenType.String => reader.GetString(),
        JsonTokenType.Number => Encoding.UTF8.GetString(reader.HasValueSequence ? reader.ValueSequence.ToArray() : reader.ValueSpan),
        JsonTokenType.True => "true",
        JsonTokenType.False => "false",
        JsonTokenType.Null => null,
        _ => throw new JsonException("Expected a string, number or boolean."),
    };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);

    public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString()!;

    public override void WriteAsPropertyName(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WritePropertyName(value);
}

/// <summary>
/// Entry point of the visual scripting runtime: file I/O, compilation, node and binder registries, and the
/// services nodes use (audio, prefab lookup, graph library).
/// </summary>
public static class VsRuntime
{
    private static readonly Dictionary<string, PackedScene> SceneMap = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, VsDocument> GraphMap = new(StringComparer.Ordinal);
    private static readonly List<IVsBinder> BinderList = [];
    private static readonly ConditionalWeakTable<VsDocument, VsInterpretedProgram> Programs = new();

    /// <summary>File extension of visual script files.</summary>
    public const string Extension = ".bvs.json";

    /// <summary>Default audio for Play Sound (per-script <see cref="VisualScriptBase.Audio"/> wins).</summary>
    public static IVsAudio? Audio { get; set; }

    /// <summary>Registered binders.</summary>
    public static IReadOnlyList<IVsBinder> Binders => BinderList;

    /// <summary>Registers <see cref="VisualScriptNode"/> with <see cref="NodeRegistry"/> (also done automatically on load).</summary>
    [ModuleInitializer]
    internal static void Init() => NodeRegistry.Register("VisualScriptNode", () => new VisualScriptNode());

    /// <summary>Makes sure the module is initialised (registers the node type).</summary>
    public static void EnsureRegistered() { }

    /// <summary>Adds a binder (idempotent).</summary>
    public static void AddBinder(IVsBinder binder) { if (!BinderList.Contains(binder)) BinderList.Add(binder); }

    /// <summary>Registers a prefab under a name usable by Spawn Scene nodes.</summary>
    public static void RegisterScene(string name, PackedScene scene) { lock (SceneMap) SceneMap[name] = scene; }

    /// <summary>Registers a graph under a name usable as <see cref="VisualScriptNode.GraphPath"/>.</summary>
    public static void RegisterGraph(string name, VsDocument doc) { lock (GraphMap) GraphMap[name] = doc; }

    /// <summary>A registered graph, or null.</summary>
    public static VsDocument? FindGraph(string name) { lock (GraphMap) return GraphMap.TryGetValue(name, out var d) ? d : null; }

    /// <summary>Resolves a prefab: registered name first, then an asset path.</summary>
    public static PackedScene? ResolveScene(string name, AssetManager? assets)
    {
        lock (SceneMap) if (SceneMap.TryGetValue(name, out var s)) return s;
        if (assets != null && assets.Exists(name)) return assets.Load<PackedScene>(name);
        return null;
    }

    /// <summary>Resolves a graph: registered name first, then an asset path (the loader is registered on demand).</summary>
    public static VsDocument? ResolveGraph(string name, AssetManager? assets)
    {
        var d = FindGraph(name);
        if (d != null || assets == null || !assets.Exists(name)) return d;
        assets.RegisterLoader<VsDocument>((stream, _, _) => Load(stream));
        return assets.Load<VsDocument>(name);
    }

    // ------------------------------------------------------------------ I/O

    /// <summary>Parses a <c>.bvs.json</c> document.</summary>
    public static VsDocument Parse(string json) =>
        JsonSerializer.Deserialize(json, VsJsonContext.Default.VsDocument) ?? throw new InvalidDataException("Empty visual script document.");

    /// <summary>Reads a document from a stream.</summary>
    public static VsDocument Load(Stream stream) =>
        JsonSerializer.Deserialize(stream, VsJsonContext.Default.VsDocument) ?? throw new InvalidDataException("Empty visual script document.");

    /// <summary>Reads a document from a file.</summary>
    public static VsDocument LoadFile(string path) { using var s = File.OpenRead(path); return Load(s); }

    /// <summary>Serializes a document (indented, nulls omitted).</summary>
    public static string Serialize(VsDocument doc) => JsonSerializer.Serialize(doc, VsJsonContext.Default.VsDocument);

    /// <summary>Writes a document to a file (UTF-8, no BOM).</summary>
    public static void SaveFile(VsDocument doc, string path) => File.WriteAllText(path, Serialize(doc), new UTF8Encoding(false));

    /// <summary>Deep copy (through JSON).</summary>
    public static VsDocument Clone(VsDocument doc) => Parse(Serialize(doc));

    // ------------------------------------------------------------------ compile

    /// <summary>Validates and lowers a document with the node registry (built-ins + custom nodes).</summary>
    public static VsCompilation Compile(VsDocument doc) => GraphCompiler.Compile(doc, VsNodeRegistry.Provider);

    /// <summary>Validates a document; returns its diagnostics.</summary>
    public static IReadOnlyList<VsDiagnostic> Validate(VsDocument doc) => Compile(doc).Diagnostics;

    /// <summary>
    /// The bound interpreter program of a document, cached per document instance (edit a document? call
    /// <see cref="Invalidate"/>). Throws <see cref="VsCompileException"/> when the graph has errors.
    /// </summary>
    public static VsInterpretedProgram GetProgram(VsDocument doc)
    {
        lock (Programs)
        {
            if (Programs.TryGetValue(doc, out var p)) return p;
            p = VsInterpretedProgram.Create(doc);
            Programs.AddOrUpdate(doc, p);
            return p;
        }
    }

    /// <summary>Drops the cached program of an edited document.</summary>
    public static void Invalidate(VsDocument doc) { lock (Programs) Programs.Remove(doc); }
}

/// <summary>Thrown when a graph with validation errors is run.</summary>
public sealed class VsCompileException(VsCompilation compilation)
    : Exception("Visual script '" + compilation.Document.Name + "' has errors:\n" + compilation.ErrorText())
{
    /// <summary>The failed compilation (diagnostics map to node ids).</summary>
    public VsCompilation Compilation { get; } = compilation;
}

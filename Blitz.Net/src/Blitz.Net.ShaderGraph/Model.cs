using System.Numerics;

namespace Blitz.Net.ShaderGraph;

/// <summary>One node instance in a <see cref="ShaderGraph"/>.</summary>
public sealed class GraphNode
{
    internal GraphNode(int id, string kind) { Id = id; Kind = kind; }

    /// <summary>Unique id inside its graph; diagnostics and generated WGSL refer to it.</summary>
    public int Id { get; }

    /// <summary>Node kind, a key of <see cref="NodeLibrary"/> (for example <c>"math.add"</c>).</summary>
    public string Kind { get; }

    /// <summary>Canvas position (editor only).</summary>
    public Vector2 Position { get; set; }

    /// <summary>Property values by name (see <see cref="NodeDefinition.Properties"/>), stored as invariant strings.</summary>
    public Dictionary<string, string> Properties { get; } = new(StringComparer.Ordinal);

    /// <summary>Inline values for unconnected inputs, overriding the port default.</summary>
    public Dictionary<string, Vector4> InputValues { get; } = new(StringComparer.Ordinal);

    /// <summary>The definition, or null when <see cref="Kind"/> is unknown.</summary>
    public NodeDefinition? Definition => NodeLibrary.Find(Kind);

    /// <summary>The property value, or the definition's default.</summary>
    public string GetProperty(string name)
    {
        if (Properties.TryGetValue(name, out var v)) return v;
        return Definition?.Properties.FirstOrDefault(p => p.Name == name)?.Default ?? "";
    }

    public override string ToString() => $"[{Id}] {Definition?.Title ?? Kind}";
}

/// <summary>A connection from an output port to an input port. An input accepts at most one link.</summary>
public readonly record struct GraphLink(int FromNode, string FromPort, int ToNode, string ToPort);

/// <summary>Severity of a <see cref="Diagnostic"/>.</summary>
public enum DiagnosticSeverity { Info, Warning, Error }

/// <summary>A validation or compile message, pointing at a node (and port) when it can.</summary>
public sealed record Diagnostic(DiagnosticSeverity Severity, string Message, int? NodeId = null, string? Port = null)
{
    public override string ToString() => NodeId is { } id ? $"{Severity} [node {id}{(Port != null ? "." + Port : "")}]: {Message}" : $"{Severity}: {Message}";
}

/// <summary>
/// A typed shader node graph: nodes, links and the material it compiles to. Build one in code or load it from
/// JSON, then <see cref="Compile"/> it to WGSL for <c>GpuRenderBackend.CreateMaterial</c>, or preview it on the
/// CPU with <see cref="ShaderGraphEvaluator"/>.
/// <code>
/// var g = new ShaderGraph("pulse");
/// var uv = g.Add("input.uv");
/// var n = g.Add("noise.value", ("Scale", "8"));
/// g.Connect(uv, "UV", n, "UV");
/// var o = g.Add("output");
/// g.Connect(n, "Out", o, "Alpha");
/// var compiled = g.Compile();                      // compiled.Source is the WGSL
/// </code>
/// </summary>
public sealed class ShaderGraph
{
    private readonly List<GraphNode> _nodes = [];
    private readonly List<GraphLink> _links = [];

    public ShaderGraph(string name = "graph") { Name = name; }

    /// <summary>Material name (used in diagnostics and as the <c>MaterialDescriptor</c> name).</summary>
    public string Name { get; set; }

    /// <summary>Free text shown in the editor.</summary>
    public string? Description { get; set; }

    public IReadOnlyList<GraphNode> Nodes => _nodes;
    public IReadOnlyList<GraphLink> Links => _links;

    /// <summary>The id the next <see cref="Add(string, ValueTuple{string, string}[])"/> will use.</summary>
    public int NextId { get; private set; } = 1;

    /// <summary>Raised after any structural or value change (the editor re-compiles on it).</summary>
    public event Action? Changed;

    /// <summary>Signals a change made directly to a node's dictionaries.</summary>
    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>Adds a node of <paramref name="kind"/> with optional property values.</summary>
    public GraphNode Add(string kind, params (string Name, string Value)[] properties) => Add(kind, Vector2.Zero, properties);

    /// <summary>Adds a node at a canvas position.</summary>
    public GraphNode Add(string kind, Vector2 position, params (string Name, string Value)[] properties)
    {
        var n = new GraphNode(NextId++, kind) { Position = position };
        foreach (var (k, v) in properties) n.Properties[k] = v;
        _nodes.Add(n);
        Changed?.Invoke();
        return n;
    }

    /// <summary>Re-adds a node with a known id (JSON load, undo).</summary>
    public GraphNode AddWithId(int id, string kind, Vector2 position)
    {
        if (_nodes.Any(n => n.Id == id)) throw new ArgumentException($"Node id {id} already exists.");
        var n = new GraphNode(id, kind) { Position = position };
        _nodes.Add(n);
        NextId = Math.Max(NextId, id + 1);
        Changed?.Invoke();
        return n;
    }

    public GraphNode? Find(int id) => _nodes.Find(n => n.Id == id);

    /// <summary>Removes a node and its links.</summary>
    public bool Remove(int id)
    {
        int removed = _nodes.RemoveAll(n => n.Id == id);
        _links.RemoveAll(l => l.FromNode == id || l.ToNode == id);
        if (removed > 0) Changed?.Invoke();
        return removed > 0;
    }

    /// <summary>Connects an output to an input, replacing the input's previous link. Port names are not checked here
    /// (validation reports bad ones), so graphs from newer library versions still load.</summary>
    public GraphLink Connect(GraphNode from, string fromPort, GraphNode to, string toPort) => Connect(from.Id, fromPort, to.Id, toPort);

    /// <inheritdoc cref="Connect(GraphNode, string, GraphNode, string)"/>
    public GraphLink Connect(int from, string fromPort, int to, string toPort)
    {
        _links.RemoveAll(l => l.ToNode == to && l.ToPort == toPort);
        var link = new GraphLink(from, fromPort, to, toPort);
        _links.Add(link);
        Changed?.Invoke();
        return link;
    }

    /// <summary>Removes the link feeding an input, if any.</summary>
    public bool Disconnect(int to, string toPort)
    {
        bool r = _links.RemoveAll(l => l.ToNode == to && l.ToPort == toPort) > 0;
        if (r) Changed?.Invoke();
        return r;
    }

    /// <summary>The link feeding an input, if any.</summary>
    public GraphLink? LinkInto(int node, string port)
    {
        foreach (var l in _links) if (l.ToNode == node && l.ToPort == port) return l;
        return null;
    }

    /// <summary>Sets an inline value for an unconnected input.</summary>
    public void SetInput(GraphNode node, string port, Vector4 value)
    {
        node.InputValues[port] = value;
        Changed?.Invoke();
    }

    /// <inheritdoc cref="SetInput(GraphNode, string, Vector4)"/>
    public void SetInput(GraphNode node, string port, float value) => SetInput(node, port, new Vector4(value, 0, 0, 0));

    /// <summary>Sets a property value.</summary>
    public void SetProperty(GraphNode node, string name, string value)
    {
        node.Properties[name] = value;
        Changed?.Invoke();
    }

    /// <summary>Validates without generating code: unknown kinds, bad links, type mismatches, cycles, missing outputs and unconnected required inputs.</summary>
    public IReadOnlyList<Diagnostic> Validate() => GraphAnalysis.Run(this, null).Diagnostics;

    /// <summary>Compiles to WGSL matching the Blitz.Net.Gpu material contract.</summary>
    public CompiledShader Compile() => WgslCompiler.Compile(this);

    /// <summary>Serialises to JSON (System.Text.Json source generation).</summary>
    public string ToJson(bool indented = true) => ShaderGraphJson.Serialize(this, indented);

    /// <summary>Loads a graph saved with <see cref="ToJson"/>.</summary>
    public static ShaderGraph FromJson(string json) => ShaderGraphJson.Deserialize(json);

    /// <summary>A deep copy (through JSON).</summary>
    public ShaderGraph Clone() => FromJson(ToJson(false));
}

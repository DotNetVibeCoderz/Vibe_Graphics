namespace Blitz.Net.VisualScripting;

/// <summary>
/// Builds <see cref="VsDocument"/>s in code (tests, samples, tools). The result is the same data a
/// <c>.bvs.json</c> file holds; <see cref="VsRuntime.Serialize"/> writes it out.
/// <code>
/// var b = new VsBuilder("Spinner");
/// var upd = b.Node("event.update", 0, 0);
/// var rot = b.Node("scene.set_rotation", 220, 0);
/// var t = b.Node("time.total", 0, 120);
/// b.Exec(upd, rot).Link(t, "seconds", rot, "rotation");
/// var node = new VisualScriptNode(b.Document);
/// </code>
/// </summary>
public sealed class VsBuilder
{
    private int _next = 1;
    private VsGraphDef _graph;

    /// <summary>Starts a document.</summary>
    public VsBuilder(string name, int seed = 1)
    {
        Document = new VsDocument { Name = name, Seed = seed };
        _graph = Document.Graph;
    }

    /// <summary>The document being built.</summary>
    public VsDocument Document { get; }

    /// <summary>The graph nodes and links are added to (the event graph, or the function begun last).</summary>
    public VsGraphDef Graph => _graph;

    /// <summary>Adds a variable.</summary>
    public VsBuilder Var(string name, string type, string? value = null)
    {
        Document.Variables.Add(new VsVariableDef { Name = name, Type = type, Value = value });
        return this;
    }

    /// <summary>Adds a node and returns its id. <paramref name="props"/> are key/value pairs.</summary>
    public string Node(string type, float x, float y, params string[] props)
    {
        string id = "n" + _next++;
        while (_graph.FindNode(id) != null) id = "n" + _next++;
        var n = new VsNodeDef { Id = id, Type = type, X = x, Y = y };
        if (BuiltinNodes.Info(type)?.DefaultProps is { } defaults) n.Props = new Dictionary<string, string>(defaults);
        for (int i = 0; i + 1 < props.Length; i += 2) (n.Props ??= [])[props[i]] = props[i + 1];
        _graph.Nodes.Add(n);
        return id;
    }

    /// <summary>Sets the literal of an unconnected input pin.</summary>
    public VsBuilder Lit(string node, string pin, string value)
    {
        var n = _graph.FindNode(node) ?? throw new KeyNotFoundException(node);
        (n.Inputs ??= [])[pin] = value;
        return this;
    }

    /// <summary>Adds a data link.</summary>
    public VsBuilder Link(string from, string fromPin, string to, string toPin)
    {
        _graph.Links.Add(new VsLinkDef { From = from, FromPin = fromPin, To = to, ToPin = toPin });
        return this;
    }

    /// <summary>Adds an exec link (default pins <c>then</c> → <c>exec</c>).</summary>
    public VsBuilder Exec(string from, string to, string fromPin = "then", string toPin = "exec") => Link(from, fromPin, to, toPin);

    /// <summary>Chains exec links through nodes in order (then → exec).</summary>
    public VsBuilder Chain(params string[] nodes)
    {
        for (int i = 0; i + 1 < nodes.Length; i++) Exec(nodes[i], nodes[i + 1]);
        return this;
    }

    /// <summary>Adds a comment box.</summary>
    public VsBuilder Comment(string text, float x, float y, float w, float h, string? color = null)
    {
        _graph.Comments.Add(new VsCommentDef { Id = "c" + (_graph.Comments.Count + 1), Text = text, X = x, Y = y, W = w, H = h, Color = color });
        return this;
    }

    /// <summary>Adds a group around nodes.</summary>
    public VsBuilder Group(string title, string? color, params string[] nodes)
    {
        _graph.Groups.Add(new VsGroupDef { Id = "g" + (_graph.Groups.Count + 1), Title = title, Color = color, Nodes = [.. nodes] });
        return this;
    }

    /// <summary>Starts a function; subsequent nodes and links go into it. Parameters are "name:type".</summary>
    public VsBuilder BeginFunction(string name, string[] inputs, string[] outputs)
    {
        var f = new VsFunctionDef { Name = name };
        foreach (var p in inputs) f.Inputs.Add(Param(p));
        foreach (var p in outputs) f.Outputs.Add(Param(p));
        Document.Functions.Add(f);
        _graph = f.Graph;
        _next = 1;
        return this;
    }

    /// <summary>Returns to the event graph.</summary>
    public VsBuilder EndFunction()
    {
        _graph = Document.Graph;
        _next = Document.Graph.Nodes.Count + 1;
        return this;
    }

    private static VsParamDef Param(string spec)
    {
        int i = spec.IndexOf(':');
        return i < 0 ? new VsParamDef { Name = spec } : new VsParamDef { Name = spec[..i], Type = spec[(i + 1)..] };
    }
}

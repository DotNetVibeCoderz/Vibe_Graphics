using System.Numerics;

namespace Blitz.Net.ShaderGraph;

/// <summary>Resolved data about one input of one node.</summary>
internal struct InputInfo
{
    public GraphNode? From;
    public int FromPort;
    public PortType FromType;
    public PortType ToType;
    public Vector4 Const;
    public DefaultSource Source;
}

internal sealed class NodeInfo(GraphNode node, NodeDefinition def)
{
    public readonly GraphNode Node = node;
    public readonly NodeDefinition Def = def;
    public PortType T = PortType.Float;
    public InputInfo[] Inputs = [];
    public PortType[] OutTypes = [];
}

/// <summary>
/// Validation and type resolution shared by <see cref="WgslCompiler"/> and <see cref="ShaderGraphEvaluator"/>:
/// unknown kinds, bad links, cycles, the output node, dynamic type resolution, conversions and required inputs.
/// </summary>
internal sealed class GraphAnalysis
{
    public readonly List<Diagnostic> Diagnostics = [];
    public GraphNode? Root;
    /// <summary>Nodes the root depends on, dependencies first (root last).</summary>
    public readonly List<GraphNode> Order = [];
    public readonly Dictionary<int, NodeInfo> Info = [];
    /// <summary>Uniforms declared by parameter nodes (deduplicated by name).</summary>
    public readonly List<GraphParameter> Parameters = [];
    /// <summary>(node, output index) pairs read by a reachable node.</summary>
    public readonly HashSet<(int, int)> Consumed = [];

    public bool HasErrors => Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    private void Error(string m, int? node = null, string? port = null) => Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, m, node, port));
    private void Warn(string m, int? node = null, string? port = null) => Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Warning, m, node, port));

    public static GraphAnalysis Run(ShaderGraph graph, int? rootId)
    {
        var a = new GraphAnalysis();
        a.Analyze(graph, rootId);
        return a;
    }

    private void Analyze(ShaderGraph graph, int? rootId)
    {
        // 1. Kinds.
        foreach (var n in graph.Nodes)
        {
            if (n.Definition is { } d) Info[n.Id] = new NodeInfo(n, d);
            else Error($"Unknown node kind '{n.Kind}'.", n.Id);
        }

        // 2. Links.
        var incoming = new Dictionary<(int, string), GraphLink>();
        var valid = new List<GraphLink>();
        foreach (var l in graph.Links)
        {
            if (!Info.TryGetValue(l.ToNode, out var to)) { if (graph.Find(l.ToNode) == null) Error($"Link into missing node {l.ToNode}."); continue; }
            if (!Info.TryGetValue(l.FromNode, out var from)) { Error($"Link from missing or unknown node {l.FromNode}.", l.ToNode, l.ToPort); continue; }
            if (to.Def.InputIndex(l.ToPort) < 0) { Error($"'{to.Def.Title}' has no input '{l.ToPort}'.", l.ToNode, l.ToPort); continue; }
            if (from.Def.OutputIndex(l.FromPort) < 0) { Error($"'{from.Def.Title}' has no output '{l.FromPort}'.", l.FromNode, l.FromPort); continue; }
            if (!incoming.TryAdd((l.ToNode, l.ToPort), l)) { Error($"Input '{l.ToPort}' has more than one link.", l.ToNode, l.ToPort); continue; }
            valid.Add(l);
        }

        // 3. Root.
        if (rootId is { } rid)
        {
            Root = graph.Find(rid);
            if (Root == null || !Info.ContainsKey(rid)) { Error($"Preview node {rid} does not exist."); return; }
        }
        else
        {
            var outputs = graph.Nodes.Where(n => n.Kind == "output").ToList();
            if (outputs.Count == 0) Error("The graph has no Material Output node.");
            for (int i = 1; i < outputs.Count; i++) Error("Only one Material Output node is allowed.", outputs[i].Id);
            Root = outputs.FirstOrDefault();
        }

        // 4. Cycles (whole graph) and a topological order (Kahn, by id for determinism).
        var deps = Info.Keys.ToDictionary(k => k, _ => new List<int>());
        var users = Info.Keys.ToDictionary(k => k, _ => new List<int>());
        foreach (var l in valid) { deps[l.ToNode].Add(l.FromNode); users[l.FromNode].Add(l.ToNode); }
        var indeg = deps.ToDictionary(kv => kv.Key, kv => kv.Value.Count);
        var ready = new SortedSet<int>(indeg.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        var topo = new List<int>();
        while (ready.Count > 0)
        {
            int id = ready.Min;
            ready.Remove(id);
            topo.Add(id);
            foreach (var u in users[id]) if (--indeg[u] == 0) ready.Add(u);
        }
        if (topo.Count < Info.Count)
        {
            foreach (var kv in indeg.Where(kv => kv.Value > 0).OrderBy(kv => kv.Key))
                Error("This node is part of a cycle; shader graphs must be acyclic.", kv.Key);
            return;
        }

        // 5. Type resolution in topological order.
        foreach (int id in topo) Resolve(Info[id], incoming);

        // 6. Reachable set from the root.
        var reach = new HashSet<int>();
        if (Root != null)
        {
            var stack = new Stack<int>();
            stack.Push(Root.Id);
            while (stack.Count > 0)
            {
                int id = stack.Pop();
                if (!reach.Add(id)) continue;
                foreach (var d in deps[id]) stack.Push(d);
            }
        }
        foreach (int id in topo)
            if (reach.Contains(id)) Order.Add(Info[id].Node);
        foreach (var l in valid)
            if (reach.Contains(l.ToNode)) Consumed.Add((l.FromNode, Info[l.FromNode].Def.OutputIndex(l.FromPort)));

        // 7. Per-node checks that depend on reachability.
        foreach (int id in topo)
        {
            var info = Info[id];
            bool live = reach.Contains(id);
            for (int i = 0; i < info.Def.Inputs.Count; i++)
            {
                var p = info.Def.Inputs[i];
                if (p.Required && info.Inputs[i].From == null)
                {
                    string m = $"Required input '{p.Name}' of '{info.Def.Title}' is not connected.";
                    if (live) Error(m, id, p.Name); else Warn(m, id, p.Name);
                }
            }
            if (!live && rootId == null) Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Info, "Not connected to the output; ignored.", id));
        }

        // 8. Parameters (all parameter nodes, so Material.Set* works for every declared one).
        foreach (int id in topo.Order())
        {
            var info = Info[id];
            if (info.Def.Parameter?.Invoke(info.Node) is not { } p) continue;
            if (!IsIdentifier(p.Name)) { Error($"Parameter name '{p.Name}' is not a valid identifier (letters, digits, _).", id, "Name"); continue; }
            var existing = Parameters.Find(q => q.Name == p.Name);
            if (existing == null) Parameters.Add(p);
            else if (existing.Type != p.Type) Error($"Parameter '{p.Name}' is declared with two types ({PortTypes.Display(existing.Type)} and {PortTypes.Display(p.Type)}).", id, "Name");
        }
    }

    private void Resolve(NodeInfo info, Dictionary<(int, string), GraphLink> incoming)
    {
        var def = info.Def;
        info.Inputs = new InputInfo[def.Inputs.Count];
        int width = 1;
        for (int i = 0; i < def.Inputs.Count; i++)
        {
            var p = def.Inputs[i];
            ref var ii = ref info.Inputs[i];
            ii.Source = p.Source;
            if (incoming.TryGetValue((info.Node.Id, p.Name), out var link))
            {
                var from = Info[link.FromNode];
                ii.From = from.Node;
                ii.FromPort = from.Def.OutputIndex(link.FromPort);
                ii.FromType = from.OutTypes[ii.FromPort];
                ii.Source = DefaultSource.Value;
            }
            else
            {
                ii.FromType = p.Source switch
                {
                    DefaultSource.Uv => PortType.Vec2,
                    DefaultSource.BaseRgb => PortType.Vec3,
                    DefaultSource.BaseAlpha => PortType.Float,
                    DefaultSource.BaseRgba => PortType.Vec4,
                    _ => p.Type == PortType.Dynamic ? p.DefaultType : p.Type,
                };
                ii.Const = info.Node.InputValues.TryGetValue(p.Name, out var v) ? v : p.Default;
                // An inline value on a dynamic port keeps its declared width (vectors set in the editor stay vectors).
                if (p.Type == PortType.Dynamic && info.Node.InputValues.ContainsKey(p.Name) && p.Source == DefaultSource.Value)
                    ii.FromType = PortTypes.FromWidth(Math.Max(PortTypes.Width(p.DefaultType), WidthOf(ii.Const, p.DefaultType)));
            }
            if (p.Type == PortType.Dynamic)
            {
                if (ii.FromType is PortType.Texture or PortType.Sampler)
                    Error($"Input '{p.Name}' of '{def.Title}' needs a number, not a {PortTypes.Display(ii.FromType)}.", info.Node.Id, p.Name);
                else width = Math.Max(width, PortTypes.Width(ii.FromType));
            }
        }
        info.T = PortTypes.FromWidth(width);
        for (int i = 0; i < def.Inputs.Count; i++)
        {
            var p = def.Inputs[i];
            ref var ii = ref info.Inputs[i];
            ii.ToType = p.Type == PortType.Dynamic ? info.T : p.Type;
            if (ii.From != null && !PortTypes.CanConvert(ii.FromType, ii.ToType))
                Error($"Cannot connect a {PortTypes.Display(ii.FromType)} to input '{p.Name}' ({PortTypes.Display(ii.ToType)}) of '{def.Title}'.", info.Node.Id, p.Name);
        }
        info.OutTypes = def.Outputs.Select(o => o.Type == PortType.Dynamic ? info.T : o.Type).ToArray();
    }

    /// <summary>Width implied by an inline vector value: trailing zero components do not widen it.</summary>
    private static int WidthOf(Vector4 v, PortType declared)
    {
        if (v.W != 0) return 4;
        if (v.Z != 0) return 3;
        if (v.Y != 0) return 2;
        return PortTypes.Width(declared);
    }

    internal static bool IsIdentifier(string s)
    {
        if (string.IsNullOrEmpty(s) || !(char.IsAsciiLetter(s[0]) || s[0] == '_') || s.StartsWith("__", StringComparison.Ordinal)) return false;
        foreach (char c in s) if (!(char.IsAsciiLetterOrDigit(c) || c == '_')) return false;
        return true;
    }
}

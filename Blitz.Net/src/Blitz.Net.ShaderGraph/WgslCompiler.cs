using System.Text;
using System.Text.RegularExpressions;
using Blitz.Net.Gpu;

namespace Blitz.Net.ShaderGraph;

/// <summary>The result of <see cref="ShaderGraph.Compile"/>.</summary>
public sealed class CompiledShader
{
    internal CompiledShader() { }

    /// <summary>True when there are no error diagnostics (the WGSL can still fail naga: see <see cref="ValidateWgsl"/>).</summary>
    public bool Success => !Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    public IReadOnlyList<Diagnostic> Diagnostics { get; internal set; } = [];

    /// <summary>The full material source: helpers plus <c>fn material</c>. Empty when compilation failed.</summary>
    public string Source { get; internal set; } = "";

    /// <summary>Just the <c>fn material</c> function (what the shader-graph demo shows in its HUD).</summary>
    public string MaterialFunction { get; internal set; } = "";

    /// <summary>Material uniforms declared by parameter nodes, in slot order.</summary>
    public IReadOnlyList<GraphParameter> Parameters { get; internal set; } = [];

    /// <summary>1-based line in <see cref="Source"/> → the node that generated it.</summary>
    public IReadOnlyDictionary<int, int> LineToNode { get; internal set; } = new Dictionary<int, int>();

    /// <summary>The descriptor for <c>GpuRenderBackend.CreateMaterial</c>, or null when compilation failed.</summary>
    public MaterialDescriptor? Descriptor { get; internal set; }

    /// <summary>Node ids in emission order (reachable from the output).</summary>
    public IReadOnlyList<int> NodeOrder { get; internal set; } = [];

    /// <summary>
    /// Validates the WGSL with naga (needs the blitz_gpu native library, not a GPU). Errors are mapped from the
    /// line naga reports back to the node that generated it. Returns an empty list when valid.
    /// </summary>
    public IReadOnlyList<Diagnostic> ValidateWgsl()
    {
        if (Descriptor == null) return Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (!GpuRuntime.IsAvailable) return [new Diagnostic(DiagnosticSeverity.Warning, $"WGSL not validated: {GpuRuntime.UnavailableReason}")];
        string? err = Descriptor.Validate();
        if (err == null) return [];
        int? node = null;
        var m = Regex.Match(err, @"line (\d+) of the material source");
        if (m.Success && LineToNode.TryGetValue(int.Parse(m.Groups[1].Value), out int n)) node = n;
        return [new Diagnostic(DiagnosticSeverity.Error, err, node)];
    }

    /// <summary>The <see cref="Source"/> with line numbers, for display.</summary>
    public string NumberedSource()
    {
        var sb = new StringBuilder();
        var lines = Source.Split('\n');
        for (int i = 0; i < lines.Length; i++) sb.Append((i + 1).ToString().PadLeft(3)).Append("  ").Append(lines[i]).Append('\n');
        return sb.ToString();
    }
}

/// <summary>
/// Turns a <see cref="ShaderGraph"/> into a WGSL <c>fn material(input: MaterialInput) -&gt; vec4&lt;f32&gt;</c>:
/// one <c>let</c> per node output that is actually read, identical expressions emitted once (common-subexpression
/// elimination), trivial expressions inlined, helpers emitted once, and a comment naming the node above its lines.
/// </summary>
public static class WgslCompiler
{
    internal sealed class State
    {
        public readonly SortedSet<string> Helpers = new(StringComparer.Ordinal);
        public void UseHelper(string name)
        {
            if (!WgslLibrary.Helpers.ContainsKey(name)) throw new KeyNotFoundException($"Unknown WGSL helper '{name}'.");
            Helpers.Add(name);
        }
    }

    private static readonly Regex Simple = new(@"^(-?[0-9][0-9.]*|[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*|true|false)$", RegexOptions.Compiled);

    public static CompiledShader Compile(ShaderGraph graph) => Compile(graph, null);

    /// <summary>Compiles; with <paramref name="previewNode"/>, the material outputs that node's first output instead (editor previews).</summary>
    public static CompiledShader Compile(ShaderGraph graph, int? previewNode)
    {
        var analysis = GraphAnalysis.Run(graph, previewNode);
        var result = new CompiledShader { Diagnostics = analysis.Diagnostics.ToList(), Parameters = analysis.Parameters.ToList() };
        if (analysis.HasErrors || analysis.Root == null) return result;

        var state = new State();
        var ctx = new EmitContext(state);
        var body = new List<(string Text, int? Node)>();
        var outExpr = new Dictionary<(int, int), string>();
        var cse = new Dictionary<string, string>(StringComparer.Ordinal);
        bool usesBase = false;
        string returnExpr = "vec4<f32>(0.0)";

        foreach (var node in analysis.Order)
        {
            var info = analysis.Info[node.Id];
            var def = info.Def;
            var inputs = new string[def.Inputs.Count];
            for (int i = 0; i < inputs.Length; i++)
            {
                var ii = info.Inputs[i];
                string e;
                if (ii.From != null) e = outExpr[(ii.From.Id, ii.FromPort)];
                else
                {
                    switch (ii.Source)
                    {
                        case DefaultSource.Uv: e = "input.uv"; break;
                        case DefaultSource.BaseRgb: e = "base.rgb"; usesBase = true; break;
                        case DefaultSource.BaseAlpha: e = "base.a"; usesBase = true; break;
                        case DefaultSource.BaseRgba: e = "base"; usesBase = true; break;
                        default:
                            if (ii.FromType is PortType.Texture or PortType.Sampler) { inputs[i] = ii.FromType == PortType.Texture ? "material_tex0" : ""; continue; }
                            e = PortTypes.Literal(ii.Const, ii.FromType);
                            break;
                    }
                }
                inputs[i] = PortTypes.Convert(e, ii.FromType, ii.ToType);
            }
            ctx.Node = node; ctx.T = info.T; ctx.Inputs = inputs;
            var exprs = def.Emit(ctx);

            bool commented = false;
            bool isRoot = node.Id == analysis.Root.Id;
            for (int o = 0; o < def.Outputs.Count && o < exprs.Length; o++)
            {
                bool needed = analysis.Consumed.Contains((node.Id, o)) || (isRoot && o == 0);
                if (!needed) continue;
                string e = exprs[o];
                var t = info.OutTypes[o];
                if (t is PortType.Texture or PortType.Sampler || Simple.IsMatch(e)) { outExpr[(node.Id, o)] = e; continue; }
                if (cse.TryGetValue(e, out var existing)) { outExpr[(node.Id, o)] = existing; continue; }
                if (isRoot && o == 0 && node.Kind == "output") { outExpr[(node.Id, o)] = e; continue; }
                string name = def.Outputs.Count > 1 ? $"{def.VarName}_{node.Id}_{def.Outputs[o].Name.ToLowerInvariant()}" : $"{def.VarName}_{node.Id}";
                if (!commented) { body.Add(($"    // [{node.Id}] {def.Title}", node.Id)); commented = true; }
                body.Add(($"    let {name} = {e};", node.Id));
                cse[e] = name;
                outExpr[(node.Id, o)] = name;
            }
            if (isRoot)
            {
                string e = outExpr[(node.Id, 0)];
                returnExpr = node.Kind == "output" ? e : PreviewExpression(e, info.OutTypes[0]);
                if (node.Kind == "output") body.Add(($"    // [{node.Id}] {def.Title}: straight color * alpha + emission, premultiplied", node.Id));
                body.Add(($"    return {returnExpr};", node.Id));
            }
        }

        if (usesBase)
        {
            state.UseHelper("sg_unpremul");
            body.Insert(0, ("    let base = sg_unpremul(input.texel * input.color);", null));
        }

        var src = new StringBuilder();
        var lineToNode = new Dictionary<int, int>();
        int line = 1;
        void Append(string text, int? node)
        {
            foreach (var l in text.Split('\n'))
            {
                src.Append(l).Append('\n');
                if (node is { } n) lineToNode[line] = n;
                line++;
            }
        }
        Append($"// Generated by Blitz.Net.ShaderGraph from '{graph.Name}'. Edit the graph, not this code.", null);
        string helpers = WgslLibrary.Emit(state.Helpers).TrimEnd();
        if (helpers.Length > 0) { Append(helpers, null); Append("", null); }
        int fnStart = line;
        Append("fn material(input: MaterialInput) -> vec4<f32> {", null);
        foreach (var (text, node) in body) Append(text, node);
        Append("}", null);

        result.Source = src.ToString();
        result.MaterialFunction = string.Join('\n', result.Source.Split('\n').Skip(fnStart - 1)).TrimEnd();
        result.LineToNode = lineToNode;
        result.NodeOrder = analysis.Order.Select(n => n.Id).ToList();
        result.Descriptor = new MaterialDescriptor(SanitizeName(graph.Name), result.Source)
        {
            Uniforms = analysis.Parameters.Select(p => new MaterialUniform(p.Name, p.Type switch
            {
                PortType.Vec2 => MaterialUniformType.Vec2,
                PortType.Vec3 => MaterialUniformType.Vec3,
                PortType.Vec4 => MaterialUniformType.Vec4,
                _ => MaterialUniformType.Float,
            })).ToList(),
        };
        return result;
    }

    /// <summary>How a non-output preview node becomes a premultiplied color (the CPU evaluator does the same).</summary>
    private static string PreviewExpression(string e, PortType t) => t switch
    {
        PortType.Float => $"vec4<f32>(vec3<f32>({e}), 1.0)",
        PortType.Bool => $"vec4<f32>(vec3<f32>(select(0.0, 1.0, {e})), 1.0)",
        PortType.Vec2 => $"vec4<f32>({e}, 0.0, 1.0)",
        PortType.Vec3 => $"vec4<f32>({e}, 1.0)",
        PortType.Vec4 => $"vec4<f32>(({e}).rgb * ({e}).a, ({e}).a)",
        _ => "vec4<f32>(1.0, 0.0, 1.0, 1.0)",
    };

    private static string SanitizeName(string name) => string.IsNullOrWhiteSpace(name) ? "shadergraph" : name;
}

/// <summary>Creating GPU materials from compiled graphs.</summary>
public static class ShaderGraphMaterials
{
    /// <summary>
    /// Compiles <paramref name="graph"/>, creates the material and sets every parameter to its default.
    /// Throws <see cref="MaterialCompileException"/> listing the graph diagnostics when it does not compile.
    /// </summary>
    public static Material CreateMaterial(this GpuRenderBackend gpu, ShaderGraph graph) => gpu.CreateMaterial(graph.Compile());

    /// <inheritdoc cref="CreateMaterial(GpuRenderBackend, ShaderGraph)"/>
    public static Material CreateMaterial(this GpuRenderBackend gpu, CompiledShader compiled)
    {
        if (compiled.Descriptor == null)
            throw new MaterialCompileException(string.Join("\n", compiled.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        var m = gpu.CreateMaterial(compiled.Descriptor);
        foreach (var p in compiled.Parameters) m.SetParameter(p, p.Default);
        return m;
    }

    /// <summary>Sets a graph parameter by its declared type.</summary>
    public static void SetParameter(this Material m, GraphParameter p, System.Numerics.Vector4 v)
    {
        switch (p.Type)
        {
            case PortType.Float: m.SetFloat(p.Name, v.X); break;
            case PortType.Vec2: m.SetVector2(p.Name, new System.Numerics.Vector2(v.X, v.Y)); break;
            case PortType.Vec3: m.SetVector3(p.Name, new System.Numerics.Vector3(v.X, v.Y, v.Z)); break;
            default: m.SetVector4(p.Name, v); break;
        }
    }
}

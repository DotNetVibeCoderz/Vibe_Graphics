using System.Text.Json;
using Blitz.Net.Diagnostics;
using Blitz.Net.Scene;

namespace Blitz.Net.VisualScripting;

/// <summary>One graph (event graph or function) bound for the interpreter. Immutable and shared by all instances.</summary>
public sealed class VsBoundProgram
{
    internal VsBoundProgram(VsProgramIR ir)
    {
        Ir = ir;
        Table = VsProgramTable.FromIR(ir);
        Instrs = ir.Instrs.Select(o => new VsBoundOp(o)).ToArray();
        Pures = ir.Pures.Select(o => new VsBoundOp(o)).ToArray();
        SlotTemplate = new VsValue[ir.Slots.Count];
        var self = new List<int>();
        var parent = new List<int>();
        var paths = new List<(int, string)>();
        foreach (var s in ir.Slots)
        {
            if (!s.IsConst) { SlotTemplate[s.Index] = VsValue.DefaultOf(s.Type.IsList ? VsType.Any : s.Type); continue; }
            if (s.Type.Kind == VsKind.Node && !s.Type.IsList)
            {
                if (s.Literal == VsLiteral.Self) self.Add(s.Index);
                else if (s.Literal == VsLiteral.Parent) parent.Add(s.Index);
                else if (!string.IsNullOrEmpty(s.Literal)) paths.Add((s.Index, s.Literal));
                SlotTemplate[s.Index] = VsValue.FromNode(null);
            }
            else SlotTemplate[s.Index] = VsValue.Parse(s.Literal, s.Type);
        }
        SelfSlots = [.. self]; ParentSlots = [.. parent]; PathSlots = [.. paths];
    }

    /// <summary>The lowered graph.</summary>
    public VsProgramIR Ir { get; }
    /// <summary>Flow tables.</summary>
    public VsProgramTable Table { get; }
    internal readonly VsBoundOp[] Instrs, Pures;
    internal readonly VsValue[] SlotTemplate;
    internal readonly int[] SelfSlots, ParentSlots;
    internal readonly (int Slot, string Path)[] PathSlots;

    internal void Bind()
    {
        foreach (var op in Instrs.Concat(Pures))
        {
            if (op.Ir.TypeId == VsOp.ConvertType) { op.Fn = BuiltinOps.BindConvert(op); continue; }
            var def = VsNodeRegistry.Get(op.Ir.TypeId) ?? throw new InvalidOperationException($"Node type '{op.Ir.TypeId}' is not registered.");
            op.Fn = def.Bind(op);
        }
    }

    internal VsValue[] NewFrame(Node self)
    {
        var f = (VsValue[])SlotTemplate.Clone();
        InitFrame(f, self, false);
        return f;
    }

    internal void InitFrame(VsValue[] f, Node self, bool copyTemplate)
    {
        if (copyTemplate) Array.Copy(SlotTemplate, f, f.Length);
        foreach (var s in SelfSlots) f[s] = VsValue.FromNode(self);
        foreach (var s in ParentSlots) f[s] = VsValue.FromNode(self.Parent);
        foreach (var (s, p) in PathSlots) f[s] = VsValue.FromNode(self.GetNodeOrNull(p));
    }
}

/// <summary>A compiled and bound document, ready to run in any number of <see cref="VisualScriptNode"/>s.</summary>
public sealed class VsInterpretedProgram
{
    private VsInterpretedProgram(VsCompilation c)
    {
        Compilation = c;
        Main = new VsBoundProgram(c.Main);
        Functions = c.Functions.Select(f => new VsBoundProgram(f)).ToArray();
        Main.Bind();
        foreach (var f in Functions) f.Bind();
    }

    /// <summary>The compilation (diagnostics, IR).</summary>
    public VsCompilation Compilation { get; }
    /// <summary>The document.</summary>
    public VsDocument Document => Compilation.Document;
    /// <summary>The event graph.</summary>
    public VsBoundProgram Main { get; }
    /// <summary>Functions by index.</summary>
    public VsBoundProgram[] Functions { get; }
    /// <summary>Flow tables of the event graph.</summary>
    public VsProgramTable Table => Main.Table;

    /// <summary>Compiles and binds; throws <see cref="VsCompileException"/> on validation errors.</summary>
    public static VsInterpretedProgram Create(VsDocument doc)
    {
        var c = VsRuntime.Compile(doc);
        if (c.HasErrors) throw new VsCompileException(c);
        return new VsInterpretedProgram(c);
    }
}

/// <summary>
/// Runs a visual script by interpretation. Load a document (<see cref="Document"/>) or name one
/// (<see cref="GraphPath"/>: a registered graph or an asset path); the graph is compiled once per document to a
/// flat instruction list, and each instance only owns its value-slot frame, node state and variables, so the steady
/// state allocates nothing. Serializes with scenes as type <c>VisualScriptNode</c>.
/// </summary>
public class VisualScriptNode : VisualScriptBase
{
    private VsInterpretedProgram? _program;
    private VsValue[] _slots = [], _state = [];
    internal VsValue[] Vars = [];
    private List<FnFrame>[]? _fnFrames;
    private int[]? _fnActive;
    private int _fnDepth;
    private VsDocument? _document;
    private int? _seed;
    private Assets.AssetManager? _loadAssets;

    /// <summary>Creates an empty script node (set <see cref="Document"/> or <see cref="GraphPath"/>).</summary>
    public VisualScriptNode() : base("VisualScript") { }

    /// <summary>Creates a script node running <paramref name="document"/>.</summary>
    public VisualScriptNode(VsDocument document, string? name = null) : base(name ?? document.Name) { _document = document; }

    /// <summary>The graph document (resolved from <see cref="GraphPath"/> on first use when null).</summary>
    public VsDocument? Document
    {
        get => _document;
        set { if (_document != value) { _document = value; _program = null; } }
    }

    /// <summary>Registered graph name or asset path of the document; saved with the scene.</summary>
    public string? GraphPath { get; set; }

    /// <summary>Overrides the document's random seed.</summary>
    public int? Seed { get => _seed; set => _seed = value; }

    /// <summary>The bound program (compiled on first use).</summary>
    public VsInterpretedProgram? Program => EnsureProgram();

    /// <inheritdoc/>
    protected override VsProgramTable? Table => EnsureProgram()?.Table;

    private VsInterpretedProgram? EnsureProgram()
    {
        if (_program != null) return _program;
        _document ??= GraphPath != null ? VsRuntime.ResolveGraph(GraphPath, Tree?.Game?.Assets ?? _loadAssets) : null;
        if (_document == null) return null;
        _program = VsRuntime.GetProgram(_document);
        return _program;
    }

    /// <inheritdoc/>
    protected override void InitializeScript()
    {
        var p = _program!;
        SetSeed(_seed ?? p.Document.Seed);
        _slots = p.Main.NewFrame(Self);
        _state = new VsValue[p.Main.Ir.StateSize];
        _fnActive = new int[p.Functions.Length];
        var vars = p.Document.Variables;
        Vars = new VsValue[vars.Count];
        for (int i = 0; i < vars.Count; i++)
        {
            var t = p.Compilation.VariableTypes[i];
            Vars[i] = t.Kind == VsKind.Node && !t.IsList
                ? VsValue.FromNode(ResolveNodeLiteral(vars[i].Value))
                : VsValue.Parse(vars[i].Value, t);
        }
    }

    /// <inheritdoc/>
    protected override int ExecuteOp(int pc, ref VsControl ctl)
    {
        var main = _program!.Main;
        var op = main.Instrs[pc];
        EvalDeps(main, op.Deps, _slots, _state, null);
        var ctx = new VsContext(this, op, _slots, _state, ref ctl, null);
        return op.Fn(ref ctx);
    }

    /// <inheritdoc/>
    /// <remarks>Inputs are previewed only when no random node feeds them, so debugging never shifts the random sequence.</remarks>
    protected override void PrepareBreak(int pc)
    {
        var main = _program!.Main;
        var deps = main.Instrs[pc].Deps;
        foreach (var d in deps) if (main.Pures[d].Ir.TypeId.StartsWith("math.random", StringComparison.Ordinal)) return;
        EvalDeps(main, deps, _slots, _state, null);
    }

    private void EvalDeps(VsBoundProgram p, int[] deps, VsValue[] slots, VsValue[] state, VsCall? call)
    {
        if (deps.Length == 0) return;
        var ctl = default(VsControl);
        for (int i = 0; i < deps.Length; i++)
        {
            var pure = p.Pures[deps[i]];
            var ctx = new VsContext(this, pure, slots, state, ref ctl, call);
            pure.Fn(ref ctx);
        }
    }

    /// <summary>Runs function <paramref name="fn"/> for a Call Function node (inputs/outputs taken from the caller's op).</summary>
    internal void CallFunction(int fn, ref VsContext caller)
    {
        var p = _program!.Functions[fn];
        if (_fnDepth >= 64)
        {
            Log.Error($"Visual script '{Name}': function recursion deeper than 64; call skipped.", "vscript");
            return;
        }
        var frames = _fnFrames ??= new List<FnFrame>[_program.Functions.Length];
        var list = frames[fn] ??= [];
        int depth = _fnActive![fn];
        FnFrame frame;
        if (list.Count <= depth) list.Add(frame = new FnFrame(p.NewFrame(Self), new VsValue[p.Ir.StateSize], new VsCall()));
        else
        {
            frame = list[depth];
            p.InitFrame(frame.Slots, Self, true);
            Array.Clear(frame.State);
        }
        var slots = frame.Slots;
        var state = frame.State;
        var call = frame.Call;
        var callerOuts = caller.Op.Out;
        call.Returned = false;

        var entryOp = p.Instrs[p.Ir.EntryPc];
        for (int k = 0; k < entryOp.Out.Length && k < caller.Op.In.Length; k++) slots[entryOp.Out[k]] = caller.Slots[caller.Op.In[k]];

        _fnDepth++;
        _fnActive[fn]++;
        Span<int> rs = stackalloc int[64];
        int sp = 0, pc = p.Ir.EntryPc, entry = 0;
        bool resume = false;
        var t = p.Table;
        try
        {
            while (true)
            {
                if (!OnFunctionInstruction(fn, pc)) break;
                var op = p.Instrs[pc];
                EvalDeps(p, op.Deps, slots, state, call);
                var ctl = new VsControl { EntryPin = entry, IsResume = resume, Delta = caller.Ctl.Delta, EventArg = caller.Ctl.EventArg };
                var ctx = new VsContext(this, op, slots, state, ref ctl, call);
                int pin = op.Fn(ref ctx);
                if (call.Returned)
                {
                    var ret = op.In;
                    for (int k = 0; k < ret.Length && k < callerOuts.Length; k++) caller.Slots[callerOuts[k]] = slots[ret[k]];
                    break;
                }
                if (ctl.PushReturn) { if (sp >= rs.Length) break; rs[sp++] = pc; }
                int target = -1;
                if (pin >= 0 && t.ExecOutStart[pc] + pin < t.ExecOutStart[pc + 1]) target = t.ExecOut[t.ExecOutStart[pc] + pin];
                if (target >= 0) { pc = target >> 8; entry = target & 0xFF; resume = false; continue; }
                if (sp > 0) { pc = rs[--sp]; entry = 0; resume = true; continue; }
                break;
            }
        }
        finally { _fnDepth--; _fnActive[fn]--; }
    }

    /// <summary>
    /// Called before each instruction of a function body runs (<paramref name="function"/> is the function index,
    /// <paramref name="pc"/> the instruction within it); return false to abandon the call. Event-graph instructions go
    /// through <see cref="ExecuteOp"/>, which subclasses can also override, so together the two hooks see every
    /// instruction: sandboxes (mod execution budgets) count and stop runaway scripts here. The default does nothing.
    /// </summary>
    protected virtual bool OnFunctionInstruction(int function, int pc) => true;

    private sealed record FnFrame(VsValue[] Slots, VsValue[] State, VsCall Call);

    /// <summary>Pin values of a node of the event graph, formatted (for the debugger).</summary>
    public IReadOnlyList<VsPinValue> CapturePins(string nodeId)
    {
        var p = _program;
        if (p == null || _slots.Length == 0) return [];
        VsOp? op = p.Main.Ir.PcOf.TryGetValue(nodeId, out int pc) ? p.Main.Ir.Instrs[pc] : p.Main.Ir.PureOf.TryGetValue(nodeId, out int pi) ? p.Main.Ir.Pures[pi] : null;
        if (op?.Signature == null) return [];
        var list = new List<VsPinValue>();
        var ins = op.Signature.Select(VsPinDir.In, false);
        for (int i = 0; i < ins.Count; i++) list.Add(new(ins[i].DisplayName, true, ins[i].Type.ToString(), VsOps.Format(_slots[op.In[i]])));
        var outs = op.Signature.Select(VsPinDir.Out, false);
        for (int i = 0; i < outs.Count; i++) list.Add(new(outs[i].DisplayName, false, outs[i].Type.ToString(), VsOps.Format(_slots[op.Out[i]])));
        return list;
    }

    /// <inheritdoc/>
    public override bool TryGetVariable(string name, out VsValue value)
    {
        int i = _program?.Document.IndexOfVariable(name) ?? -1;
        value = i >= 0 && i < Vars.Length ? Vars[i] : default;
        return i >= 0 && i < Vars.Length;
    }

    /// <inheritdoc/>
    public override bool TrySetVariable(string name, VsValue value)
    {
        int i = _program?.Document.IndexOfVariable(name) ?? -1;
        if (i < 0 || i >= Vars.Length) return false;
        Vars[i] = value;
        return true;
    }

    /// <inheritdoc/>
    public override IReadOnlyList<string> VariableNames => _document?.Variables.Select(v => v.Name).ToArray() ?? [];

    // ------------------------------------------------------------------ serialization

    /// <inheritdoc/>
    public override void Save(NodeWriter w)
    {
        base.Save(w);
        if (GraphPath != null) w.Write("graph", GraphPath);
        else if (_document != null) w.WriteJson("document", jw => { using var d = JsonDocument.Parse(VsRuntime.Serialize(_document)); d.RootElement.WriteTo(jw); });
        if (SelfPath != ".") w.Write("self", SelfPath);
        if (_seed is { } s) w.Write("seed", s);
    }

    /// <inheritdoc/>
    public override void Load(NodeReader r)
    {
        base.Load(r);
        GraphPath = r.ReadString("graph", GraphPath);
        SelfPath = r.ReadString("self", SelfPath) ?? ".";
        if (r.Has("seed")) _seed = r.ReadInt("seed");
        _loadAssets = r.Assets;
        if (r.TryReadJson("document", out var e)) _document = VsRuntime.Parse(e.GetRawText());
        else if (GraphPath != null) _document = VsRuntime.ResolveGraph(GraphPath, r.Assets);
        _program = null;
    }
}

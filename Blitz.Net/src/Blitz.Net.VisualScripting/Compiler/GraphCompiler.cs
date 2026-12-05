// Shared source (runtime + generator): netstandard2.0-safe. Validates a document and lowers each graph to a flat
// instruction list with typed value slots. The interpreter binds delegates to it; the generator prints C# from it.
using System;
using System.Collections.Generic;

namespace Blitz.Net.VisualScripting
{
    /// <summary>Diagnostic severity.</summary>
    public enum VsSeverity : byte
    {
        /// <summary>Informational.</summary>
        Info,
        /// <summary>Suspicious but runnable.</summary>
        Warning,
        /// <summary>The graph cannot run.</summary>
        Error,
    }

    /// <summary>A validation message, mapped to a node (and pin) of a graph.</summary>
    public sealed class VsDiagnostic
    {
        /// <summary>Creates a diagnostic.</summary>
        public VsDiagnostic(VsSeverity severity, string code, string message, string? function, string? nodeId, string? pin = null)
        {
            Severity = severity; Code = code; Message = message; Function = function; NodeId = nodeId; Pin = pin;
        }
        /// <summary>Severity.</summary>
        public VsSeverity Severity { get; }
        /// <summary>Stable code (BVS001...).</summary>
        public string Code { get; }
        /// <summary>Message.</summary>
        public string Message { get; }
        /// <summary>Function name, or null for the event graph.</summary>
        public string? Function { get; }
        /// <summary>Node id, or null for document-level problems.</summary>
        public string? NodeId { get; }
        /// <summary>Pin name, when the problem is on one pin.</summary>
        public string? Pin { get; }
        /// <inheritdoc/>
        public override string ToString() => Code + " " + Severity + (NodeId != null ? " [" + (Function != null ? Function + "/" : "") + NodeId + (Pin != null ? "." + Pin : "") + "]" : "") + ": " + Message;
    }

    /// <summary>A link that needs a conversion; the editor shows it as a hint on the link.</summary>
    public sealed class VsLinkConversion
    {
        /// <summary>Creates an entry.</summary>
        public VsLinkConversion(string? function, int linkIndex, VsType from, VsType to, VsConversion kind)
        { Function = function; LinkIndex = linkIndex; From = from; To = to; Kind = kind; }
        /// <summary>Function name or null.</summary>
        public string? Function { get; }
        /// <summary>Index in the graph's link list.</summary>
        public int LinkIndex { get; }
        /// <summary>Source type.</summary>
        public VsType From { get; }
        /// <summary>Pin type.</summary>
        public VsType To { get; }
        /// <summary>Implicit or dynamic.</summary>
        public VsConversion Kind { get; }
    }

    /// <summary>A typed value slot of a program frame.</summary>
    public sealed class VsSlot
    {
        /// <summary>Index in the frame.</summary>
        public int Index { get; internal set; }
        /// <summary>Type.</summary>
        public VsType Type { get; internal set; }
        /// <summary>True for constant (literal) slots.</summary>
        public bool IsConst { get; internal set; }
        /// <summary>Literal of a constant slot (may be <see cref="VsLiteral.Self"/> or <see cref="VsLiteral.Parent"/>).</summary>
        public string? Literal { get; internal set; }
    }

    /// <summary>One lowered node: an instruction (exec-able) or a pure evaluation.</summary>
    public sealed class VsOp
    {
        /// <summary>Type id used for conversion ops.</summary>
        public const string ConvertType = "$convert";
        /// <summary>Index in <see cref="VsProgramIR.Instrs"/> (the pc) or in <see cref="VsProgramIR.Pures"/>.</summary>
        public int Index { get; internal set; }
        /// <summary>True for pure ops.</summary>
        public bool IsPure { get; internal set; }
        /// <summary>Node id (for conversion ops: the id of the node whose input is converted).</summary>
        public string NodeId { get; internal set; } = "";
        /// <summary>Type id, or <see cref="ConvertType"/>.</summary>
        public string TypeId { get; internal set; } = "";
        /// <summary>The node (null for conversions).</summary>
        public VsNodeDef? Node { get; internal set; }
        /// <summary>Signature (null for conversions).</summary>
        public VsNodeSignature? Signature { get; internal set; }
        /// <summary>Slot per data input pin.</summary>
        public int[] In { get; internal set; } = new int[0];
        /// <summary>Slot per data output pin.</summary>
        public int[] Out { get; internal set; } = new int[0];
        /// <summary>Per exec output: <c>targetPc &lt;&lt; 8 | entryPin</c>, or -1.</summary>
        public int[] ExecTargets { get; internal set; } = new int[0];
        /// <summary>Per exec output: index of the link in the graph, or -1.</summary>
        public int[] ExecLinks { get; internal set; } = new int[0];
        /// <summary>Pure ops to evaluate (in order) before this instruction runs.</summary>
        public int[] Deps { get; internal set; } = new int[0];
        /// <summary>First state slot of the node.</summary>
        public int StateBase { get; internal set; }
        /// <summary>Number of state slots.</summary>
        public int StateSize { get; internal set; }
        /// <summary>Conversion source type.</summary>
        public VsType ConvFrom { get; internal set; }
        /// <summary>Conversion target type.</summary>
        public VsType ConvTo { get; internal set; }
        /// <summary>Function index of <c>function.call</c>.</summary>
        public int FunctionIndex { get; internal set; } = -1;
        /// <summary>Variable index of <c>var.get</c>/<c>var.set</c>.</summary>
        public int VariableIndex { get; internal set; } = -1;
        /// <summary>Shortcut to a node property.</summary>
        public string? Prop(string key, string? fallback = null) => Node != null ? Node.Prop(key, fallback) : fallback;
    }

    /// <summary>The lowered form of one graph (the event graph or a function).</summary>
    public sealed class VsProgramIR
    {
        /// <summary>Function name, or null for the event graph.</summary>
        public string? FunctionName { get; internal set; }
        /// <summary>Function index, or -1.</summary>
        public int FunctionIndex { get; internal set; } = -1;
        /// <summary>The source graph.</summary>
        public VsGraphDef Graph { get; internal set; } = new VsGraphDef();
        /// <summary>Frame slots.</summary>
        public List<VsSlot> Slots { get; } = new List<VsSlot>();
        /// <summary>Instructions by pc.</summary>
        public List<VsOp> Instrs { get; } = new List<VsOp>();
        /// <summary>Pure ops.</summary>
        public List<VsOp> Pures { get; } = new List<VsOp>();
        /// <summary>Total state slots.</summary>
        public int StateSize { get; internal set; }
        /// <summary>Pc of the function entry, or -1.</summary>
        public int EntryPc { get; internal set; } = -1;
        /// <summary>Pc by node id (instructions only).</summary>
        public Dictionary<string, int> PcOf { get; } = new Dictionary<string, int>();
        /// <summary>Pure op index by node id.</summary>
        public Dictionary<string, int> PureOf { get; } = new Dictionary<string, int>();
    }

    /// <summary>Result of <see cref="GraphCompiler.Compile"/>.</summary>
    public sealed class VsCompilation
    {
        internal VsCompilation(VsDocument doc) { Document = doc; }
        /// <summary>The source document.</summary>
        public VsDocument Document { get; }
        /// <summary>The event graph program.</summary>
        public VsProgramIR Main { get; internal set; } = new VsProgramIR();
        /// <summary>Function programs, in document order.</summary>
        public List<VsProgramIR> Functions { get; } = new List<VsProgramIR>();
        /// <summary>Variable types, in document order.</summary>
        public List<VsType> VariableTypes { get; } = new List<VsType>();
        /// <summary>All diagnostics.</summary>
        public List<VsDiagnostic> Diagnostics { get; } = new List<VsDiagnostic>();
        /// <summary>Links that convert values.</summary>
        public List<VsLinkConversion> Conversions { get; } = new List<VsLinkConversion>();
        /// <summary>True when any diagnostic is an error.</summary>
        public bool HasErrors
        {
            get { foreach (var d in Diagnostics) if (d.Severity == VsSeverity.Error) return true; return false; }
        }
        /// <summary>Errors formatted one per line.</summary>
        public string ErrorText()
        {
            var parts = new List<string>();
            foreach (var d in Diagnostics) if (d.Severity == VsSeverity.Error) parts.Add(d.ToString());
            return string.Join("\n", parts);
        }
    }

    /// <summary>Validates documents and lowers them to <see cref="VsProgramIR"/>.</summary>
    public static class GraphCompiler
    {
        /// <summary>Validates and lowers <paramref name="doc"/>. Never throws for bad graphs; check <see cref="VsCompilation.HasErrors"/>.</summary>
        public static VsCompilation Compile(VsDocument doc, IVsSignatureProvider provider)
        {
            var c = new VsCompilation(doc);
            var seenVars = new HashSet<string>();
            foreach (var v in doc.Variables)
            {
                VsType t;
                if (!VsType.TryParse(v.Type, out t) || t.IsExec)
                {
                    c.Diagnostics.Add(new VsDiagnostic(VsSeverity.Error, "BVS011", "Variable '" + v.Name + "' has an unknown type '" + v.Type + "'.", null, null));
                    t = VsType.Any;
                }
                else if (v.Value != null && !VsLiteral.IsValid(v.Value, t))
                    c.Diagnostics.Add(new VsDiagnostic(VsSeverity.Error, "BVS011", "Variable '" + v.Name + "' has an invalid " + t + " value '" + v.Value + "'.", null, null));
                if (v.Name.Length == 0 || !seenVars.Add(v.Name))
                    c.Diagnostics.Add(new VsDiagnostic(VsSeverity.Error, "BVS011", "Variable name '" + v.Name + "' is empty or duplicated.", null, null));
                c.VariableTypes.Add(t);
            }
            var seenFns = new HashSet<string>();
            foreach (var f in doc.Functions)
                if (f.Name.Length == 0 || !seenFns.Add(f.Name))
                    c.Diagnostics.Add(new VsDiagnostic(VsSeverity.Error, "BVS012", "Function name '" + f.Name + "' is empty or duplicated.", f.Name, null));

            c.Main = new Lowering(c, provider, null, -1, doc.Graph).Run();
            for (int i = 0; i < doc.Functions.Count; i++)
                c.Functions.Add(new Lowering(c, provider, doc.Functions[i], i, doc.Functions[i].Graph).Run());
            return c;
        }

        private sealed class Lowering
        {
            private readonly VsCompilation _c;
            private readonly IVsSignatureProvider _provider;
            private readonly VsFunctionDef? _fn;
            private readonly string? _fnName;
            private readonly VsGraphDef _g;
            private readonly VsProgramIR _p;
            private readonly VsSignatureContext _ctx;
            private readonly List<int> _producer = new List<int>(); // per slot: pure op index or -1
            private readonly Dictionary<string, VsOp> _opOf = new Dictionary<string, VsOp>();
            private readonly Dictionary<long, int> _convCache = new Dictionary<long, int>();

            public Lowering(VsCompilation c, IVsSignatureProvider provider, VsFunctionDef? fn, int fnIndex, VsGraphDef g)
            {
                _c = c; _provider = provider; _fn = fn; _fnName = fn?.Name; _g = g;
                _p = new VsProgramIR { FunctionName = fn?.Name, FunctionIndex = fnIndex, Graph = g };
                _ctx = new VsSignatureContext(c.Document, fn);
            }

            private void Err(string code, string msg, string? node, string? pin = null) => _c.Diagnostics.Add(new VsDiagnostic(VsSeverity.Error, code, msg, _fnName, node, pin));
            private void Warn(string code, string msg, string? node, string? pin = null) => _c.Diagnostics.Add(new VsDiagnostic(VsSeverity.Warning, code, msg, _fnName, node, pin));

            private int NewSlot(VsType t, bool isConst = false, string? literal = null)
            {
                var s = new VsSlot { Index = _p.Slots.Count, Type = t, IsConst = isConst, Literal = literal };
                _p.Slots.Add(s);
                _producer.Add(-1);
                return s.Index;
            }

            public VsProgramIR Run()
            {
                // 1. signatures and ops
                var ids = new HashSet<string>();
                int entries = 0;
                foreach (var n in _g.Nodes)
                {
                    if (n.Id.Length == 0 || !ids.Add(n.Id)) { Err("BVS002", "Duplicate or empty node id '" + n.Id + "'.", n.Id); continue; }
                    var sig = _provider.GetSignature(n, _ctx);
                    if (sig == null) { Err("BVS001", "Unknown node type '" + n.Type + "'.", n.Id); continue; }
                    bool inFn = _fn != null;
                    if (sig.Kind == VsNodeKind.Event && inFn) { Err("BVS009", "Event nodes cannot be used inside a function.", n.Id); continue; }
                    if (sig.Kind == VsNodeKind.Latent && inFn) { Err("BVS009", "Latent nodes (delay, wait) cannot be used inside a function: functions run to completion.", n.Id); continue; }
                    if ((sig.Kind == VsNodeKind.FunctionEntry || sig.Kind == VsNodeKind.FunctionReturn) && !inFn) { Err("BVS009", "Function entry/return nodes only belong in function graphs.", n.Id); continue; }
                    if (sig.Kind == VsNodeKind.FunctionEntry) entries++;

                    var op = new VsOp { NodeId = n.Id, TypeId = n.Type, Node = n, Signature = sig, IsPure = sig.IsPure, StateSize = sig.StateSize };
                    if (n.Type == "function.call")
                    {
                        op.FunctionIndex = _c.Document.IndexOfFunction(n.Prop("function"));
                        if (op.FunctionIndex < 0) Err("BVS010", "Unknown function '" + n.Prop("function") + "'.", n.Id);
                    }
                    if (n.Type == "var.get" || n.Type == "var.set")
                    {
                        op.VariableIndex = _c.Document.IndexOfVariable(n.Prop("name"));
                        if (op.VariableIndex < 0) Err("BVS010", "Unknown variable '" + n.Prop("name") + "'.", n.Id);
                    }
                    if (n.Type == "event.signal" && string.IsNullOrEmpty(n.Prop("name"))) Warn("BVS101", "Signal event without a name never fires.", n.Id);
                    if (op.IsPure) { op.Index = _p.Pures.Count; _p.Pures.Add(op); _p.PureOf[n.Id] = op.Index; }
                    else
                    {
                        op.Index = _p.Instrs.Count; _p.Instrs.Add(op); _p.PcOf[n.Id] = op.Index;
                        if (sig.Kind == VsNodeKind.FunctionEntry) _p.EntryPc = op.Index;
                    }
                    op.StateBase = _p.StateSize;
                    _p.StateSize += sig.StateSize;
                    _opOf[n.Id] = op;
                }
                if (_fn != null && entries != 1) Err("BVS012", "Function '" + _fn.Name + "' needs exactly one Function Entry node (found " + entries + ").", null);

                // 2. output slots
                foreach (var op in _opOf.Values)
                {
                    var outs = op.Signature!.Select(VsPinDir.Out, false);
                    op.Out = new int[outs.Count];
                    for (int k = 0; k < outs.Count; k++)
                    {
                        op.Out[k] = NewSlot(outs[k].Type);
                        if (op.IsPure) _producer[op.Out[k]] = op.Index;
                    }
                    op.ExecTargets = new int[op.Signature.Select(VsPinDir.Out, true).Count];
                    op.ExecLinks = new int[op.ExecTargets.Length];
                    for (int k = 0; k < op.ExecTargets.Length; k++) { op.ExecTargets[k] = -1; op.ExecLinks[k] = -1; }
                }

                // 3. links
                var dataIn = new Dictionary<string, int>();     // "node\npin" → link index
                var execInbound = new HashSet<string>();
                for (int li = 0; li < _g.Links.Count; li++)
                {
                    var l = _g.Links[li];
                    VsOp? a, b;
                    _opOf.TryGetValue(l.From, out a);
                    _opOf.TryGetValue(l.To, out b);
                    if (a == null || b == null)
                    {
                        if (_g.FindNode(l.From) == null || _g.FindNode(l.To) == null)
                            Err("BVS003", "Link " + l.From + "." + l.FromPin + " -> " + l.To + "." + l.ToPin + " refers to a missing node.", a != null ? l.From : b != null ? l.To : null);
                        continue;
                    }
                    var fp = a.Signature!.Find(l.FromPin, VsPinDir.Out);
                    var tp = b.Signature!.Find(l.ToPin, VsPinDir.In);
                    if (fp == null) { Err("BVS003", "Node has no output pin '" + l.FromPin + "'.", l.From, l.FromPin); continue; }
                    if (tp == null) { Err("BVS003", "Node has no input pin '" + l.ToPin + "'.", l.To, l.ToPin); continue; }
                    if (fp.IsExec != tp.IsExec) { Err("BVS004", "Cannot link an exec pin to a data pin.", l.To, l.ToPin); continue; }
                    if (fp.IsExec)
                    {
                        int k = a.Signature.IndexOf(l.FromPin, VsPinDir.Out, true);
                        if (a.ExecTargets[k] != -1) { Err("BVS005", "Exec output '" + l.FromPin + "' has more than one link.", l.From, l.FromPin); continue; }
                        a.ExecTargets[k] = b.Index << 8 | b.Signature.IndexOf(l.ToPin, VsPinDir.In, true);
                        a.ExecLinks[k] = li;
                        execInbound.Add(l.To);
                    }
                    else
                    {
                        string key = l.To + "\n" + l.ToPin;
                        if (dataIn.ContainsKey(key)) { Err("BVS005", "Data input '" + l.ToPin + "' has more than one link.", l.To, l.ToPin); continue; }
                        dataIn[key] = li;
                    }
                }

                // 4. inputs
                foreach (var op in _opOf.Values)
                {
                    var ins = op.Signature!.Select(VsPinDir.In, false);
                    op.In = new int[ins.Count];
                    for (int k = 0; k < ins.Count; k++) op.In[k] = ResolveInput(op, ins[k], dataIn);
                }

                // 5. reachability warnings
                foreach (var op in _p.Instrs)
                {
                    var kind = op.Signature!.Kind;
                    if (kind == VsNodeKind.Event || kind == VsNodeKind.FunctionEntry) continue;
                    if (!execInbound.Contains(op.NodeId)) Warn("BVS100", "'" + op.Signature.Title + "' has no incoming exec link and never runs.", op.NodeId);
                }

                // 6. data cycles, then per-instruction pure dependency lists
                DetectCycles();
                var stamp = new int[_p.Pures.Count];
                int round = 0;
                foreach (var op in _p.Instrs)
                {
                    round++;
                    var deps = new List<int>();
                    foreach (var s in op.In) Visit(s, deps, stamp, round);
                    op.Deps = deps.ToArray();
                }
                return _p;
            }

            private int ResolveInput(VsOp op, VsPinSpec pin, Dictionary<string, int> dataIn)
            {
                int li;
                if (dataIn.TryGetValue(op.NodeId + "\n" + pin.Name, out li))
                {
                    var l = _g.Links[li];
                    var src = _opOf[l.From];
                    int ok = src.Signature!.IndexOf(l.FromPin, VsPinDir.Out, false);
                    int slot = src.Out[ok];
                    var from = _p.Slots[slot].Type;
                    var conv = VsConversions.Classify(from, pin.Type);
                    if (conv == VsConversion.None)
                    {
                        Err("BVS004", "Type mismatch: cannot connect " + from + " to " + pin.Type + ".", op.NodeId, pin.Name);
                        return NewSlot(pin.Type, true, "");
                    }
                    if (conv == VsConversion.Identity) return slot;
                    _c.Conversions.Add(new VsLinkConversion(_fnName, li, from, pin.Type, conv));
                    long key = (long)slot << 16 | (long)(int)pin.Type.Kind << 1 | (pin.Type.IsList ? 1L : 0L);
                    int cached;
                    if (_convCache.TryGetValue(key, out cached)) return cached;
                    var cop = new VsOp { NodeId = op.NodeId, TypeId = VsOp.ConvertType, IsPure = true, ConvFrom = from, ConvTo = pin.Type, In = new[] { slot } };
                    cop.Index = _p.Pures.Count;
                    _p.Pures.Add(cop);
                    int outSlot = NewSlot(pin.Type);
                    cop.Out = new[] { outSlot };
                    _producer[outSlot] = cop.Index;
                    _convCache[key] = outSlot;
                    return outSlot;
                }
                string? lit = op.Node!.InputLiteral(pin.Name) ?? pin.Default;
                if (lit == null)
                {
                    if (pin.Required) Err("BVS006", "Required input '" + pin.DisplayName + "' is not connected.", op.NodeId, pin.Name);
                    lit = "";
                }
                else if (lit != VsLiteral.Self && lit != VsLiteral.Parent && !VsLiteral.IsValid(lit, pin.Type))
                {
                    Err("BVS007", "Invalid " + pin.Type + " literal '" + lit + "'.", op.NodeId, pin.Name);
                    lit = "";
                }
                if (pin.Required && lit.Length == 0 && pin.Type.Kind == VsKind.String)
                    Err("BVS006", "Required input '" + pin.DisplayName + "' is empty.", op.NodeId, pin.Name);
                return NewSlot(pin.Type, true, lit);
            }

            private void DetectCycles()
            {
                var color = new byte[_p.Pures.Count];
                for (int i = 0; i < _p.Pures.Count; i++) if (color[i] == 0) Dfs(i, color);
            }

            private void Dfs(int i, byte[] color)
            {
                color[i] = 1;
                foreach (var s in _p.Pures[i].In)
                {
                    int p = _producer[s];
                    if (p < 0) continue;
                    if (color[p] == 1)
                    {
                        Err("BVS008", "Data cycle: this node's value depends on itself.", _p.Pures[p].NodeId);
                        continue;
                    }
                    if (color[p] == 0) Dfs(p, color);
                }
                color[i] = 2;
            }

            private void Visit(int slot, List<int> deps, int[] stamp, int round)
            {
                int p = _producer[slot];
                if (p < 0 || stamp[p] == round) return;
                stamp[p] = round; // marked before recursing: cycles terminate (they are reported by DetectCycles)
                foreach (var s in _p.Pures[p].In) Visit(s, deps, stamp, round);
                deps.Add(p);
            }
        }
    }
}

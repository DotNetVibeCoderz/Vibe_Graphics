using System.Numerics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.VisualScripting;

/// <summary>
/// Executes one node in the interpreter. Returns the exec output index to fire, or -1 to end the flow
/// (pure nodes return -1). Use static lambdas: binding happens once per program, execution must not allocate.
/// </summary>
public delegate int VsExecFn(ref VsContext ctx);

/// <summary>
/// A node type: menu metadata, the pins for a given node instance, and the interpreter delegate. Custom nodes
/// implement this (or use <see cref="VsNodeDefinition"/>) and register with <see cref="VsNodeRegistry.Register"/>.
/// No reflection is involved anywhere.
/// </summary>
public interface INodeDefinition
{
    /// <summary>Menu metadata (type id, title, category, kind).</summary>
    VsNodeInfo Info { get; }
    /// <summary>Pins of a node instance (may depend on its properties and on the document), or null if invalid.</summary>
    VsNodeSignature? BuildSignature(VsNodeDef node, VsSignatureContext context);
    /// <summary>Returns the executor of an op; may precompute parameters into <see cref="VsBoundOp.Mode"/>, <see cref="VsBoundOp.Text"/> or <see cref="VsBoundOp.Data"/>.</summary>
    VsExecFn Bind(VsBoundOp op);
}

/// <summary>A node definition built from a descriptor and delegates.</summary>
/// <example>
/// <code>
/// VsNodeRegistry.Register(new VsNodeDefinition(
///     new VsNodeInfo("game.heal", "Heal", "Game", "Adds health.", VsNodeKind.Impure),
///     s =&gt; s.ExecIn().In("amount", VsType.Int, "10").ExecOut(),
///     static (ref VsContext c) =&gt; { Player.Health += c.I(0); return 0; }));
/// </code>
/// </example>
public sealed class VsNodeDefinition : INodeDefinition
{
    private readonly Func<VsNodeDef, VsSignatureContext, VsNodeSignature?> _sig;
    private readonly Func<VsBoundOp, VsExecFn> _bind;

    /// <summary>Static pins.</summary>
    public VsNodeDefinition(VsNodeInfo info, Action<VsNodeSignature> pins, VsExecFn exec, VsEventKind eventKind = VsEventKind.None, string? eventKey = null, int stateSize = 0)
    {
        Info = info;
        _sig = (_, _) =>
        {
            var s = new VsNodeSignature(info.TypeId, info.Title, info.Category, info.Kind) { EventKind = eventKind, EventKey = eventKey, StateSize = stateSize };
            pins(s);
            return s;
        };
        _bind = _ => exec;
    }

    /// <summary>Dynamic pins and binding.</summary>
    public VsNodeDefinition(VsNodeInfo info, Func<VsNodeDef, VsSignatureContext, VsNodeSignature?> signature, Func<VsBoundOp, VsExecFn> bind)
    {
        Info = info; _sig = signature; _bind = bind;
    }

    /// <inheritdoc/>
    public VsNodeInfo Info { get; }
    /// <inheritdoc/>
    public VsNodeSignature? BuildSignature(VsNodeDef node, VsSignatureContext context) => _sig(node, context);
    /// <inheritdoc/>
    public VsExecFn Bind(VsBoundOp op) => _bind(op);
}

/// <summary>The node type registry: built-ins plus whatever games and plugins register.</summary>
public static class VsNodeRegistry
{
    private static readonly Dictionary<string, INodeDefinition> Defs = new(StringComparer.Ordinal);

    static VsNodeRegistry() => BuiltinOps.RegisterBuiltins();

    /// <summary>Registers (or replaces) a node type.</summary>
    public static void Register(INodeDefinition definition) { lock (Defs) Defs[definition.Info.TypeId] = definition; }

    /// <summary>Removes a node type.</summary>
    public static bool Unregister(string typeId) { lock (Defs) return Defs.Remove(typeId); }

    /// <summary>A node type, or null.</summary>
    public static INodeDefinition? Get(string typeId) { lock (Defs) return Defs.TryGetValue(typeId, out var d) ? d : null; }

    /// <summary>True when registered.</summary>
    public static bool IsRegistered(string typeId) { lock (Defs) return Defs.ContainsKey(typeId); }

    /// <summary>Every registered node type's metadata (for add-node menus).</summary>
    public static IReadOnlyList<VsNodeInfo> All { get { lock (Defs) return Defs.Values.Select(d => d.Info).ToArray(); } }

    /// <summary>Signature provider over the registry.</summary>
    public static IVsSignatureProvider Provider { get; } = new RegistryProvider();

    private sealed class RegistryProvider : IVsSignatureProvider
    {
        public VsNodeSignature? GetSignature(VsNodeDef node, VsSignatureContext context) => Get(node.Type)?.BuildSignature(node, context);
    }
}

/// <summary>An op bound for the interpreter: slots, dependencies and its executor.</summary>
public sealed class VsBoundOp
{
    internal VsBoundOp(VsOp ir) { Ir = ir; In = ir.In; Out = ir.Out; Deps = ir.Deps; StateBase = ir.StateBase; }
    /// <summary>The lowered op.</summary>
    public VsOp Ir { get; }
    internal readonly int[] In, Out, Deps;
    internal readonly int StateBase;
    internal VsExecFn Fn = static (ref VsContext _) => -1;
    /// <summary>Bind-time integer parameter (operator, mode...).</summary>
    public int Mode;
    /// <summary>Bind-time float parameter.</summary>
    public float Param;
    /// <summary>Bind-time string parameter.</summary>
    public string? Text;
    /// <summary>Bind-time object parameter.</summary>
    public object? Data;
}

/// <summary>State of a function invocation in the interpreter.</summary>
internal sealed class VsCall
{
    public VsValue[] CallerSlots = [];
    public int[] CallerOuts = [];
    public bool Returned;
}

/// <summary>What an executing node sees: its inputs and outputs, its state, flow control and the script's services.</summary>
public ref struct VsContext
{
    internal readonly VisualScriptNode Script0;
    internal readonly VsBoundOp Op;
    internal readonly VsValue[] Slots;
    internal readonly VsValue[] StateArr;
    internal readonly VsCall? Call;
    internal ref VsControl Ctl;

    internal VsContext(VisualScriptNode script, VsBoundOp op, VsValue[] slots, VsValue[] state, ref VsControl ctl, VsCall? call)
    {
        Script0 = script; Op = op; Slots = slots; StateArr = state; Ctl = ref ctl; Call = call;
    }

    /// <summary>The script.</summary>
    public readonly VisualScriptBase Script => Script0;
    /// <summary>The node "Self" refers to.</summary>
    public readonly Node Self => Script0.Self;
    /// <summary>The op (bind-time parameters).</summary>
    public readonly VsBoundOp Bound => Op;
    /// <summary>Frame delta.</summary>
    public readonly float Delta => Ctl.Delta;
    /// <summary>Argument of the external event being dispatched.</summary>
    public readonly VsValue EventArg => Ctl.EventArg;
    /// <summary>Exec input that fired.</summary>
    public readonly int EntryPin => Ctl.EntryPin;
    /// <summary>True on re-entry after a loop body or a wait.</summary>
    public readonly bool IsResume => Ctl.IsResume;
    /// <summary>The input state, or null.</summary>
    public readonly InputState? Input => Script0.Input;
    /// <summary>The script's random generator.</summary>
    public readonly ref FastRandom Random => ref Script0.Random;
    /// <summary>Re-enter when the fired flow finishes.</summary>
    public readonly void ReturnHere() => Ctl.ReturnHere();
    /// <summary>Suspend for seconds.</summary>
    public readonly void WaitSeconds(float s) => Ctl.WaitSeconds(s);
    /// <summary>Suspend for frames.</summary>
    public readonly void WaitFrames(int n) => Ctl.WaitFrames(n);

    /// <summary>Data input <paramref name="i"/>.</summary>
    public readonly VsValue In(int i) => Slots[Op.In[i]];
    /// <summary>bool input.</summary>
    public readonly bool B(int i) => Slots[Op.In[i]].AsBool;
    /// <summary>int input.</summary>
    public readonly int I(int i) => Slots[Op.In[i]].AsInt;
    /// <summary>float input.</summary>
    public readonly float F(int i) => Slots[Op.In[i]].AsFloat;
    /// <summary>Vector2 input.</summary>
    public readonly Vector2 V(int i) => Slots[Op.In[i]].AsVector2;
    /// <summary>Color input.</summary>
    public readonly Color C(int i) => Slots[Op.In[i]].AsColor;
    /// <summary>string input.</summary>
    public readonly string S(int i) => Slots[Op.In[i]].AsString;
    /// <summary>Node input.</summary>
    public readonly Node? N(int i) => Slots[Op.In[i]].AsNode;
    /// <summary>List input.</summary>
    public readonly VsList? L(int i) => Slots[Op.In[i]].AsList;

    /// <summary>Sets data output <paramref name="i"/>.</summary>
    public readonly void Out(int i, VsValue v) => Slots[Op.Out[i]] = v;
    /// <summary>bool output.</summary>
    public readonly void OutB(int i, bool v) => Slots[Op.Out[i]] = VsValue.FromBool(v);
    /// <summary>int output.</summary>
    public readonly void OutI(int i, int v) => Slots[Op.Out[i]] = VsValue.FromInt(v);
    /// <summary>float output.</summary>
    public readonly void OutF(int i, float v) => Slots[Op.Out[i]] = VsValue.FromFloat(v);
    /// <summary>Vector2 output.</summary>
    public readonly void OutV(int i, Vector2 v) => Slots[Op.Out[i]] = VsValue.FromVector2(v);
    /// <summary>Color output.</summary>
    public readonly void OutC(int i, Color v) => Slots[Op.Out[i]] = VsValue.FromColor(v);
    /// <summary>string output.</summary>
    public readonly void OutS(int i, string v) => Slots[Op.Out[i]] = VsValue.FromString(v);
    /// <summary>Node output.</summary>
    public readonly void OutN(int i, Node? v) => Slots[Op.Out[i]] = VsValue.FromNode(v);

    /// <summary>State slot <paramref name="k"/> of this node.</summary>
    public readonly ref VsValue State(int k) => ref StateArr[Op.StateBase + k];

    internal readonly VsValue[] Variables => Script0.Vars;
}

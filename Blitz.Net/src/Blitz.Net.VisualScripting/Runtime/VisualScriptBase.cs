using System.Numerics;
using Blitz.Net.Diagnostics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.VisualScripting;

/// <summary>
/// The control channel between the machine and one node execution. A node reads <see cref="EntryPin"/> (which exec
/// input fired) and <see cref="IsResume"/> (re-entered after a loop body or a wait), and may ask to be re-entered
/// when the flow it starts finishes (<see cref="ReturnHere"/>) or to suspend (<see cref="WaitSeconds"/>).
/// </summary>
public struct VsControl
{
    /// <summary>Index of the exec input that fired (0 on resume).</summary>
    public int EntryPin;
    /// <summary>True when the node is re-entered after its loop body finished or its wait ended.</summary>
    public bool IsResume;
    /// <summary>Frame delta (update or fixed step).</summary>
    public float Delta;
    /// <summary>Argument of the external event being dispatched.</summary>
    public VsValue EventArg;
    internal bool PushReturn;
    internal bool Suspend;
    internal bool ByFrames;
    internal double WaitTime;
    internal int WaitFrameCount;

    /// <summary>True after <see cref="ReturnHere"/> (used by generated function bodies).</summary>
    public readonly bool ReturnRequested => PushReturn;
    /// <summary>Re-enter this node (with <see cref="IsResume"/>) when the flow started from the fired output ends.</summary>
    public void ReturnHere() => PushReturn = true;
    /// <summary>Suspends the flow; the node is re-entered with <see cref="IsResume"/> after <paramref name="seconds"/>.</summary>
    public void WaitSeconds(float seconds) { Suspend = true; ByFrames = false; WaitTime = seconds; }
    /// <summary>Suspends the flow for <paramref name="frames"/> frames (at least one).</summary>
    public void WaitFrames(int frames) { Suspend = true; ByFrames = true; WaitFrameCount = Math.Max(1, frames); }
}

/// <summary>An event entry point of a program.</summary>
public readonly record struct VsEventEntry(VsEventKind Kind, string? Key, int Pc);

/// <summary>
/// The flow tables of one program, shared by every instance: for each instruction (pc) the exec targets of its
/// outputs (<c>pc &lt;&lt; 8 | entryPin</c>, or -1) and the graph link index of each (for debugger link counters).
/// The interpreter builds it from <see cref="VsProgramIR"/>; generated scripts embed it as static arrays.
/// </summary>
public sealed class VsProgramTable
{
    /// <summary>Creates a table.</summary>
    public VsProgramTable(string[] nodeIds, int[] execOutStart, int[] execOut, int[] execLink, VsEventEntry[] events, int linkCount)
    {
        NodeIds = nodeIds; ExecOutStart = execOutStart; ExecOut = execOut; ExecLink = execLink; Events = events; LinkCount = linkCount;
    }

    /// <summary>Node id per pc.</summary>
    public string[] NodeIds { get; }
    /// <summary>Start of each pc's outputs in <see cref="ExecOut"/> (length = pc count + 1).</summary>
    public int[] ExecOutStart { get; }
    /// <summary>Encoded exec targets.</summary>
    public int[] ExecOut { get; }
    /// <summary>Link index per exec output, or -1.</summary>
    public int[] ExecLink { get; }
    /// <summary>Event entry points.</summary>
    public VsEventEntry[] Events { get; }
    /// <summary>Number of links in the graph.</summary>
    public int LinkCount { get; }
    /// <summary>Instruction count.</summary>
    public int OpCount => NodeIds.Length;

    /// <summary>Builds the table of a lowered program.</summary>
    public static VsProgramTable FromIR(VsProgramIR p)
    {
        var ids = new string[p.Instrs.Count];
        var start = new int[p.Instrs.Count + 1];
        var outs = new List<int>();
        var links = new List<int>();
        var events = new List<VsEventEntry>();
        for (int pc = 0; pc < p.Instrs.Count; pc++)
        {
            var op = p.Instrs[pc];
            ids[pc] = op.NodeId;
            start[pc] = outs.Count;
            outs.AddRange(op.ExecTargets);
            links.AddRange(op.ExecLinks);
            if (op.Signature!.Kind == VsNodeKind.Event) events.Add(new VsEventEntry(op.Signature.EventKind, op.Signature.EventKey, pc));
        }
        start[p.Instrs.Count] = outs.Count;
        return new VsProgramTable(ids, start, outs.ToArray(), links.ToArray(), events.ToArray(), p.Graph.Links.Count);
    }
}

/// <summary>
/// Shared machine of interpreted (<see cref="VisualScriptNode"/>) and compiled (<see cref="CompiledVisualScript"/>)
/// scripts: event dispatch, exec-flow following with a return stack (sequence, loops), pooled coroutine fibers
/// (delay, wait), signals and the debugger hooks. Derived classes supply <see cref="ExecuteOp"/>.
/// The steady state allocates nothing: the return stack is a fixed array and fibers are pooled.
/// </summary>
public abstract class VisualScriptBase : Node2D
{
    private const int MaxDepth = 32;
    private const int StackSize = 256;
    private readonly int[] _stack = new int[StackSize];
    private int _sp;
    private int _depth;
    private readonly List<VsFiber> _fibers = [];
    private readonly Stack<VsFiber> _fiberPool = new();
    private VsFiber? _paused;
    private int[] _ready = [], _update = [], _fixed = [];
    private readonly Dictionary<string, int[]> _external = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int[]> _signals = new(StringComparer.Ordinal);
    private VsProgramTable? _table;
    private Node? _self;
    private bool _started;
    private float _delta;
    private VsValue _eventArg;
    private FastRandom _random;

    /// <summary>Creates a script node.</summary>
    protected VisualScriptBase(string? name = null) : base(name) { }

    /// <summary>The flow tables, or null when the script has no program yet.</summary>
    protected abstract VsProgramTable? Table { get; }

    /// <summary>Executes instruction <paramref name="pc"/> (after evaluating its pure dependencies) and returns the exec output to fire, or -1.</summary>
    protected abstract int ExecuteOp(int pc, ref VsControl ctl);

    /// <summary>Called once before the first event, after <see cref="Self"/> is resolved: set up frames and variables here.</summary>
    protected virtual void InitializeScript() { }

    /// <summary>Path (relative to this node) of the node the script controls; "." (default) is the script node itself, ".." its parent.</summary>
    public string SelfPath { get; set; } = ".";

    /// <summary>The node "Self" refers to.</summary>
    public Node Self => _self ?? this;

    /// <summary>Input used by input nodes; defaults to the game's input.</summary>
    public InputState? InputOverride { get; set; }
    /// <summary>The input state seen by input nodes.</summary>
    public InputState? Input => InputOverride ?? Tree?.Game?.Input;

    /// <summary>Audio used by Play Sound; null falls back to <see cref="VsRuntime.Audio"/>.</summary>
    public IVsAudio? Audio { get; set; }

    /// <summary>Seconds of update time since the script started.</summary>
    public double ScriptTime { get; private set; }
    /// <summary>Updates since the script started.</summary>
    public long ScriptFrame { get; private set; }

    /// <summary>The script's deterministic random generator.</summary>
    public ref FastRandom Random => ref _random;

    /// <summary>Raised by Print nodes.</summary>
    public event Action<VisualScriptBase, string>? Printed;

    /// <summary>Optional trace: every Print and Play Sound appends a line (used by tests and the gallery).</summary>
    public List<string>? Trace { get; set; }

    /// <summary>The attached debugger, or null.</summary>
    public VsDebugger? Debugger { get; private set; }

    /// <summary>Live coroutines (pending delays and waits).</summary>
    public int PendingCoroutines => _fibers.Count;

    /// <summary>Pc of the instruction executing (or last executed).</summary>
    public int CurrentPc { get; private set; } = -1;

    /// <summary>True once the program started (ready events ran).</summary>
    public bool IsStarted => _started;

    /// <summary>Seeds the random generator (call before the script starts, or to reset it).</summary>
    public void SetSeed(int seed) => _random = new FastRandom((ulong)(uint)seed);

    /// <summary>Attaches (or returns) a debugger: breakpoints, stepping, counters.</summary>
    public VsDebugger EnableDebugging()
    {
        if (Debugger != null) return Debugger;
        var t = Table ?? throw new InvalidOperationException("The script has no program.");
        Debugger = new VsDebugger(this, t);
        return Debugger;
    }

    /// <summary>Detaches the debugger (a paused flow is resumed on the next update).</summary>
    public void DisableDebugging()
    {
        if (Debugger is { IsPaused: true } d) d.Continue();
        Debugger = null;
    }

    /// <summary>Reads a variable by name.</summary>
    public virtual bool TryGetVariable(string name, out VsValue value) { value = default; return false; }
    /// <summary>Writes a variable by name.</summary>
    public virtual bool TrySetVariable(string name, VsValue value) => false;
    /// <summary>Variable names.</summary>
    public virtual IReadOnlyList<string> VariableNames => [];

    // ------------------------------------------------------------------ lifecycle

    /// <inheritdoc/>
    protected sealed override void OnReady()
    {
        base.OnReady();
        Start();
    }

    /// <inheritdoc/>
    protected override void OnExitTree()
    {
        foreach (var b in VsRuntime.Binders) b.Detach(this);
        base.OnExitTree();
    }

    /// <summary>Starts the script (normally called when the node becomes ready).</summary>
    public void Start()
    {
        if (_started) return;
        _table = Table;
        if (_table == null) return;
        _self = SelfPath is "" or "." ? this : GetNodeOrNull(SelfPath) ?? this;
        InitializeScript();
        BuildEventIndex(_table);
        _started = true;
        foreach (var b in VsRuntime.Binders) b.Attach(this);
        for (int i = 0; i < _ready.Length; i++) Dispatch(_ready[i], 0, default);
    }

    private void BuildEventIndex(VsProgramTable t)
    {
        List<int> r = [], u = [], f = [];
        var ext = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        foreach (var e in t.Events)
        {
            switch (e.Kind)
            {
                case VsEventKind.Ready: r.Add(e.Pc); break;
                case VsEventKind.Update: u.Add(e.Pc); break;
                case VsEventKind.FixedUpdate: f.Add(e.Pc); break;
                case VsEventKind.External when e.Key != null:
                    if (!ext.TryGetValue(e.Key, out var l)) ext[e.Key] = l = [];
                    l.Add(e.Pc);
                    break;
            }
        }
        _ready = [.. r]; _update = [.. u]; _fixed = [.. f];
        _external.Clear(); _signals.Clear();
        foreach (var (k, l) in ext)
        {
            _external[k] = [.. l];
            if (k.StartsWith("signal:", StringComparison.Ordinal)) _signals[k[7..]] = [.. l];
        }
    }

    /// <summary>True when the program has an external event with this key (for example <c>body_entered</c>).</summary>
    public bool HasEvent(string key) => _external.ContainsKey(key);

    /// <inheritdoc/>
    protected sealed override void OnUpdate(in GameTime time)
    {
        if (!_started) return;
        if (!ResumeDebugger()) return;
        ScriptFrame++;
        ScriptTime += time.Delta;
        _delta = time.Delta;

        for (int i = 0; i < _fibers.Count;)
        {
            var f = _fibers[i];
            bool due = f.Born < ScriptFrame && (f.ByFrames ? ScriptFrame >= f.WakeFrame : ScriptTime >= f.WakeTime);
            if (!due) { i++; continue; }
            _fibers.RemoveAt(i);
            RunInternal(f.Pc, 0, true, f);
            _fiberPool.Push(f);
            if (_paused != null) return;
        }
        for (int i = 0; i < _update.Length && _paused == null; i++) Dispatch(_update[i], 0, default);
    }

    /// <inheritdoc/>
    protected sealed override void OnFixedUpdate(in GameTime time)
    {
        if (!_started || _paused != null) return;
        _delta = time.Delta;
        for (int i = 0; i < _fixed.Length && _paused == null; i++) Dispatch(_fixed[i], 0, default);
    }

    /// <summary>Raises an external event by key (physics adapters use <c>body_entered</c>/<c>body_exited</c>).</summary>
    public void RaiseEvent(string key, VsValue arg = default)
    {
        if (!_started || _paused != null || !_external.TryGetValue(key, out var pcs)) return;
        for (int i = 0; i < pcs.Length && _paused == null; i++) Dispatch(pcs[i], 0, arg);
    }

    /// <summary>Raises the On Signal events with this name.</summary>
    public void EmitSignal(string name, VsValue arg = default)
    {
        if (!_started || _paused != null || !_signals.TryGetValue(name, out var pcs)) return;
        for (int i = 0; i < pcs.Length && _paused == null; i++) Dispatch(pcs[i], 0, arg);
    }

    private void Dispatch(int pc, int entry, VsValue arg)
    {
        var prevArg = _eventArg;
        _eventArg = arg;
        try { RunInternal(pc, entry, false, null); }
        finally { _eventArg = prevArg; }
    }

    // ------------------------------------------------------------------ the flow loop

    private void RunInternal(int pc, int entry, bool resume, VsFiber? restore)
    {
        var t = _table!;
        if (_depth >= MaxDepth)
        {
            Log.Error($"Visual script '{Name}': flow nested deeper than {MaxDepth} (signal loop?); aborted.", "vscript");
            return;
        }
        _depth++;
        int baseSp = _sp;
        if (restore != null)
        {
            Array.Copy(restore.Stack, 0, _stack, _sp, restore.Sp);
            _sp += restore.Sp;
        }
        var dbg = Debugger;
        try
        {
            while (true)
            {
                if (dbg != null && dbg.ShouldBreak(pc))
                {
                    _paused = Capture(pc, entry, resume, baseSp);
                    PrepareBreak(pc);
                    dbg.OnPaused(pc);
                    break;
                }
                CurrentPc = pc;
                var ctl = new VsControl { EntryPin = entry, IsResume = resume, Delta = _delta, EventArg = _eventArg };
                int pin = ExecuteOp(pc, ref ctl);
                if (dbg != null) dbg.CountNode(pc);
                if (ctl.Suspend)
                {
                    var f = Capture(pc, 0, true, baseSp);
                    f.Born = ScriptFrame;
                    f.ByFrames = ctl.ByFrames;
                    f.WakeFrame = ScriptFrame + ctl.WaitFrameCount;
                    f.WakeTime = ScriptTime + ctl.WaitTime;
                    if (_fibers.Count >= 4096) Log.Warn($"Visual script '{Name}': more than 4096 pending coroutines.", "vscript");
                    _fibers.Add(f);
                    break;
                }
                if (ctl.PushReturn)
                {
                    if (_sp >= StackSize) { Log.Error($"Visual script '{Name}': return stack overflow.", "vscript"); break; }
                    _stack[_sp++] = pc;
                }
                int target = -1;
                if (pin >= 0)
                {
                    int idx = t.ExecOutStart[pc] + pin;
                    if (idx < t.ExecOutStart[pc + 1])
                    {
                        target = t.ExecOut[idx];
                        if (target >= 0 && dbg != null) dbg.CountLink(t.ExecLink[idx]);
                    }
                }
                if (target >= 0) { pc = target >> 8; entry = target & 0xFF; resume = false; continue; }
                if (_sp > baseSp) { pc = _stack[--_sp]; entry = 0; resume = true; continue; }
                break;
            }
        }
        finally
        {
            _sp = baseSp;
            _depth--;
        }
    }

    private VsFiber Capture(int pc, int entry, bool resume, int baseSp)
    {
        var f = _fiberPool.Count > 0 ? _fiberPool.Pop() : new VsFiber();
        f.Pc = pc; f.Entry = entry; f.Resume = resume;
        int n = _sp - baseSp;
        if (f.Stack.Length < n) f.Stack = new int[Math.Max(n, f.Stack.Length * 2)];
        Array.Copy(_stack, baseSp, f.Stack, 0, n);
        f.Sp = n;
        return f;
    }

    /// <summary>Called when a breakpoint parks instruction <paramref name="pc"/>, before observers are notified (the interpreter evaluates its inputs for the pin inspector).</summary>
    protected virtual void PrepareBreak(int pc) { }

    /// <summary>Returns false while the debugger holds the script paused.</summary>
    private bool ResumeDebugger()
    {
        if (_paused == null) return true;
        var dbg = Debugger;
        if (dbg != null && !dbg.ResumeRequested) return false;
        var f = _paused;
        _paused = null;
        dbg?.OnResumed();
        RunInternal(f.Pc, f.Entry, f.Resume, f);
        _fiberPool.Push(f);
        return _paused == null;
    }

    // ------------------------------------------------------------------ services for nodes

    /// <summary>Current external event argument.</summary>
    protected VsValue EventArg => _eventArg;

    internal void Print(string text)
    {
        Trace?.Add(text);
        Printed?.Invoke(this, text);
        if (Log.IsEnabled(LogLevel.Info)) Log.Write(LogLevel.Info, "vscript", text);
    }

    internal void RecordSound(string sound) => Trace?.Add("sound:" + sound);

    /// <summary>Resolves the literal <see cref="VsLiteral.Self"/> / <see cref="VsLiteral.Parent"/> / a node path.</summary>
    protected Node? ResolveNodeLiteral(string? literal) => literal switch
    {
        null or "" => null,
        VsLiteral.Self => Self,
        VsLiteral.Parent => Self.Parent,
        _ => Self.GetNodeOrNull(literal),
    };

    internal sealed class VsFiber
    {
        public int Pc, Entry, Sp;
        public bool Resume, ByFrames;
        public int[] Stack = new int[16];
        public long Born, WakeFrame;
        public double WakeTime;
    }
}

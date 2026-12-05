namespace Blitz.Net.VisualScripting;

/// <summary>A captured pin value (for the editor's inspector while paused).</summary>
public readonly record struct VsPinValue(string Pin, bool IsInput, string Type, string Value);

/// <summary>
/// Live debugging of one script instance (event graph): breakpoints by node id, step over / continue, the node being
/// executed, execution counters per node and per exec link (the editor animates links whose counter changed), and
/// pin values captured on demand. Attach with <see cref="VisualScriptBase.EnableDebugging"/>.
/// </summary>
/// <remarks>
/// When a breakpoint hits, the current flow is parked and the script stops dispatching events (events raised while
/// paused are dropped). <see cref="Continue"/> and <see cref="StepOver"/> take effect on the script's next update,
/// so a host that pauses its game must tick it once (the editor uses its frame-step) or unpause it.
/// Breakpoints inside functions are not supported; functions run to completion.
/// </remarks>
public sealed class VsDebugger
{
    private readonly VisualScriptBase _script;
    private readonly VsProgramTable _table;
    private readonly bool[] _breakAt;
    private bool _stepping, _skipOnce;

    internal VsDebugger(VisualScriptBase script, VsProgramTable table)
    {
        _script = script;
        _table = table;
        _breakAt = new bool[table.OpCount];
        NodeCounts = new long[table.OpCount];
        LinkCounts = new long[table.LinkCount];
    }

    /// <summary>The script being debugged.</summary>
    public VisualScriptBase Script => _script;
    /// <summary>Executions per instruction (pc order; see <see cref="PcOf"/>).</summary>
    public long[] NodeCounts { get; }
    /// <summary>Traversals per link of the event graph (by link index; data links stay 0).</summary>
    public long[] LinkCounts { get; }
    /// <summary>True while a breakpoint (or step) holds the script.</summary>
    public bool IsPaused { get; private set; }
    /// <summary>True after <see cref="Continue"/>/<see cref="StepOver"/> until the script resumes.</summary>
    public bool ResumeRequested { get; private set; }
    /// <summary>Node id where the script is paused.</summary>
    public string? PausedNodeId { get; private set; }
    /// <summary>Node id executing (or last executed).</summary>
    public string? CurrentNodeId => _script.CurrentPc >= 0 && _script.CurrentPc < _table.OpCount ? _table.NodeIds[_script.CurrentPc] : null;
    /// <summary>Total breakpoint/step hits.</summary>
    public int HitCount { get; private set; }

    /// <summary>Raised (on the game thread) when the script pauses.</summary>
    public event Action<VsDebugger>? Paused;
    /// <summary>Raised when the script resumes.</summary>
    public event Action<VsDebugger>? Resumed;

    /// <summary>Pc of a node id, or -1 (pure nodes have no pc).</summary>
    public int PcOf(string nodeId) => Array.IndexOf(_table.NodeIds, nodeId);

    /// <summary>Executions of a node (0 for pure or unknown nodes).</summary>
    public long CountOf(string nodeId) { int pc = PcOf(nodeId); return pc >= 0 ? NodeCounts[pc] : 0; }

    /// <summary>Sets or clears a breakpoint; returns false for nodes that cannot break (pure nodes).</summary>
    public bool SetBreakpoint(string nodeId, bool enabled = true)
    {
        int pc = PcOf(nodeId);
        if (pc < 0) return false;
        _breakAt[pc] = enabled;
        return true;
    }

    /// <summary>True when a breakpoint is set on the node.</summary>
    public bool HasBreakpoint(string nodeId) { int pc = PcOf(nodeId); return pc >= 0 && _breakAt[pc]; }

    /// <summary>Removes every breakpoint.</summary>
    public void ClearBreakpoints() => Array.Clear(_breakAt);

    /// <summary>Pauses at the next node that executes.</summary>
    public void BreakNext() => _stepping = true;

    /// <summary>Resumes; takes effect on the script's next update.</summary>
    public void Continue()
    {
        if (!IsPaused) return;
        _stepping = false;
        ResumeRequested = true;
    }

    /// <summary>Executes the paused node and pauses at the next node that executes.</summary>
    public void StepOver()
    {
        if (!IsPaused) return;
        _stepping = true;
        ResumeRequested = true;
    }

    /// <summary>Resets the counters.</summary>
    public void ResetCounters() { Array.Clear(NodeCounts); Array.Clear(LinkCounts); }

    /// <summary>Pin values of a node right now (interpreted scripts only; compiled scripts return an empty list).</summary>
    public IReadOnlyList<VsPinValue> CapturePins(string nodeId) => _script is VisualScriptNode n ? n.CapturePins(nodeId) : [];

    internal bool ShouldBreak(int pc)
    {
        if (_skipOnce) { _skipOnce = false; return false; }
        return _stepping || _breakAt[pc];
    }

    internal void OnPaused(int pc)
    {
        IsPaused = true;
        ResumeRequested = false;
        _stepping = false;
        PausedNodeId = _table.NodeIds[pc];
        HitCount++;
        Paused?.Invoke(this);
    }

    internal void OnResumed()
    {
        IsPaused = false;
        ResumeRequested = false;
        PausedNodeId = null;
        _skipOnce = true;
        Resumed?.Invoke(this);
    }

    internal void CountNode(int pc) => NodeCounts[pc]++;
    internal void CountLink(int link) { if ((uint)link < (uint)LinkCounts.Length) LinkCounts[link]++; }
}

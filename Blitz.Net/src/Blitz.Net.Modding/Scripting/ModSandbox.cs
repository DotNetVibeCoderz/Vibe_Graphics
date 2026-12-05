using Blitz.Net.Scene;
using Blitz.Net.VisualScripting;

namespace Blitz.Net.Modding;

/// <summary>
/// What scripted mods are allowed and how much they may run. One policy is shared by every mod of a
/// <see cref="ModManager"/>; the limits apply per mod.
/// </summary>
public sealed class ModSandboxPolicy
{
    /// <summary>Permissions the game grants when a mod asks for them. A mod asking for anything else is not loaded.</summary>
    public HashSet<string> GrantablePermissions { get; } = new(ModPermissions.DefaultGrantable, StringComparer.Ordinal);

    /// <summary>Instructions (impure nodes executed, loop iterations included) all scripts of one mod may run per frame.</summary>
    public int MaxInstructionsPerFrame { get; set; } = 20_000;

    /// <summary>Instructions one event dispatch (or one resumed coroutine) may run.</summary>
    public int MaxInstructionsPerEvent { get; set; } = 5_000;

    /// <summary>Nodes allowed under a mod's root (its scripts and everything they spawned).</summary>
    public int MaxNodes { get; set; } = 256;

    /// <summary>Spawn Scene executions per frame.</summary>
    public int MaxSpawnsPerFrame { get; set; } = 16;

    /// <summary>Estimated bytes held in script variables (lists and strings) per mod.</summary>
    public long MaxVariableBytes { get; set; } = 256 * 1024;

    /// <summary>
    /// When false (default), node literals in mod scripts may only name the script itself, its mod root
    /// (<c>$parent</c>) or a path below it, so a script cannot reach game nodes except through what the mod API hands it.
    /// Granting <see cref="ModPermissions.SceneQuery"/> lifts this per mod.
    /// </summary>
    public bool AllowEscapingNodePaths { get; set; }
}

/// <summary>
/// The root node of one scripted mod: its scripts are children, and so is everything they spawn by default. It
/// enforces the budgets of <see cref="ModSandboxPolicy"/> and, when a script faults or exceeds a budget, disables the
/// whole mod (frees the subtree) and reports why through <see cref="Faulted"/>; the game keeps running.
/// </summary>
public sealed class ModSandbox : Node2D
{
    private readonly List<ModScriptNode> _scripts = [];
    private long _frameKey = -1, _localFrame;
    private int _frameInstructions, _frameSpawns, _nodeCount;

    internal ModSandbox(string modId, ModSandboxPolicy policy, IReadOnlySet<string> granted) : base("mod:" + modId)
    {
        ModId = modId; Policy = policy; Granted = granted;
    }

    /// <summary>The mod.</summary>
    public string ModId { get; }
    /// <summary>The limits in force.</summary>
    public ModSandboxPolicy Policy { get; }
    /// <summary>Permissions granted to this mod.</summary>
    public IReadOnlySet<string> Granted { get; }
    /// <summary>The mod's scripts.</summary>
    public IReadOnlyList<ModScriptNode> Scripts => _scripts;
    /// <summary>True once the mod was disabled for a fault.</summary>
    public bool IsFaulted => Fault != null;
    /// <summary>Why the mod was disabled, or null.</summary>
    public ModDiagnostic? Fault { get; private set; }
    /// <summary>Instructions run so far this frame (all scripts).</summary>
    public int InstructionsThisFrame => _frameInstructions;
    /// <summary>Highest per-frame instruction count seen.</summary>
    public int PeakInstructionsPerFrame { get; private set; }
    /// <summary>Total instructions run.</summary>
    public long TotalInstructions { get; private set; }
    /// <summary>Nodes under the root at the start of this frame.</summary>
    public int NodeCount => _nodeCount;

    /// <summary>Raised once when the mod is disabled.</summary>
    public event Action<ModSandbox, ModDiagnostic>? Faulted;

    /// <summary>The sandbox of the mod script that is executing a node, or null when the script is not a mod's.</summary>
    public static ModSandbox? Of(in VsContext context) => (context.Script as ModScriptNode)?.Sandbox;

    /// <summary>True when the mod has <paramref name="permission"/>.</summary>
    public bool HasPermission(string permission) => Granted.Contains(permission);

    /// <summary>True when <paramref name="node"/> belongs to this mod (is the root or below it).</summary>
    public bool Owns(Node? node) => node != null && (node == this || node.IsDescendantOf(this));

    internal void AddScript(ModScriptNode script) { _scripts.Add(script); AddChild(script); }

    /// <summary>
    /// Adds a node the game's mod API created on the mod's behalf (under <paramref name="parent"/>, default the root),
    /// charging the spawn and node budgets. Returns false (and disables the mod) when a budget is exceeded.
    /// </summary>
    public bool Adopt(Node node, Node? parent = null)
    {
        if (!ChargeSpawn()) return false;
        (parent ?? this).AddChild(node);
        _nodeCount += CountBelow(node);
        return true;
    }

    private void Roll()
    {
        long key = Tree?.Game?.FrameCount ?? _localFrame;
        if (key == _frameKey) return;
        _frameKey = key;
        _frameInstructions = 0;
        _frameSpawns = 0;
    }

    /// <summary>Charges one instruction; false when over budget (the mod is then faulted).</summary>
    internal bool ChargeInstruction()
    {
        if (Fault != null) return false;
        Roll();
        TotalInstructions++;
        if (++_frameInstructions > PeakInstructionsPerFrame) PeakInstructionsPerFrame = _frameInstructions;
        if (_frameInstructions <= Policy.MaxInstructionsPerFrame) return true;
        Disable(ModCodes.BudgetExceeded, $"scripts ran more than {Policy.MaxInstructionsPerFrame} instructions in one frame (infinite loop?); the mod was disabled.");
        return false;
    }

    /// <summary>Charges one spawn; false when over the spawn or node budget (the mod is then faulted).</summary>
    internal bool ChargeSpawn()
    {
        if (Fault != null) return false;
        Roll();
        if (++_frameSpawns > Policy.MaxSpawnsPerFrame)
        {
            Disable(ModCodes.BudgetExceeded, $"scripts spawned more than {Policy.MaxSpawnsPerFrame} scenes in one frame; the mod was disabled.");
            return false;
        }
        if (_nodeCount + 1 > Policy.MaxNodes)
        {
            Disable(ModCodes.BudgetExceeded, $"the mod would own more than {Policy.MaxNodes} nodes; the mod was disabled.");
            return false;
        }
        _nodeCount++;
        return true;
    }

    /// <inheritdoc/>
    protected override void OnUpdate(in GameTime time)
    {
        // Runs before the scripts (parents update first): roll the frame, recount nodes, check memory.
        _localFrame++;
        Roll();
        if (Fault != null) return;
        _nodeCount = CountBelow(this);
        if (_nodeCount > Policy.MaxNodes)
        {
            Disable(ModCodes.BudgetExceeded, $"the mod owns {_nodeCount} nodes, more than the limit of {Policy.MaxNodes}; the mod was disabled.");
            return;
        }
        long bytes = 0;
        foreach (var s in _scripts) bytes += s.EstimateVariableBytes();
        if (bytes > Policy.MaxVariableBytes)
            Disable(ModCodes.BudgetExceeded, $"script variables hold about {bytes / 1024} KB, more than the limit of {Policy.MaxVariableBytes / 1024} KB; the mod was disabled.");
    }

    private static int CountBelow(Node n)
    {
        int c = 0;
        var children = n.Children;
        for (int i = 0; i < children.Count; i++) c += 1 + CountBelow(children[i]);
        return c;
    }

    /// <summary>
    /// Disables the mod: stops its scripts, frees its subtree at the end of the frame and raises <see cref="Faulted"/>.
    /// Safe to call from inside a script (the remaining instructions of the frame are skipped).
    /// </summary>
    public void Disable(string code, string message)
    {
        if (Fault != null) return;
        Fault = ModDiagnostic.Error(code, ModId, message);
        ProcessEnabled = false;
        Visible = false;
        QueueFree();
        Faulted?.Invoke(this, Fault);
    }
}

/// <summary>
/// A visual script running inside a <see cref="ModSandbox"/>: the regular interpreter, plus instruction counting on
/// every event-graph and function instruction and an exception barrier, so a broken or hostile graph disables its mod
/// instead of crashing the game.
/// </summary>
public sealed class ModScriptNode : VisualScriptNode
{
    private readonly bool[] _isEvent, _isLatent, _isSpawn;
    private readonly string[] _varNames;
    private int _eventInstructions;

    internal ModScriptNode(VsDocument doc, ModSandbox sandbox, string scriptPath) : base(doc, doc.Name)
    {
        Sandbox = sandbox;
        ScriptPath = scriptPath;
        var program = Program!;
        var instrs = program.Main.Ir.Instrs;
        _isEvent = new bool[instrs.Count];
        _isLatent = new bool[instrs.Count];
        _isSpawn = new bool[instrs.Count];
        foreach (var e in program.Table.Events) _isEvent[e.Pc] = true;
        for (int pc = 0; pc < instrs.Count; pc++)
        {
            var t = instrs[pc].TypeId;
            _isLatent[pc] = t is "flow.delay" or "flow.wait_frames";
            _isSpawn[pc] = t == "scene.spawn";
        }
        _varNames = doc.Variables.Select(v => v.Name).ToArray();
    }

    /// <summary>The mod's sandbox.</summary>
    public ModSandbox Sandbox { get; }
    /// <summary>Path of the graph inside the mod.</summary>
    public string ScriptPath { get; }

    /// <inheritdoc/>
    protected override int ExecuteOp(int pc, ref VsControl ctl)
    {
        var sb = Sandbox;
        if (sb.IsFaulted) return -1;   // drain: no instruction runs, so loops and stacks unwind immediately
        // A new event dispatch, or a coroutine resuming on a later frame, starts a fresh per-event budget.
        if ((_isEvent[pc] && !ctl.IsResume) || (_isLatent[pc] && ctl.IsResume)) _eventInstructions = 0;
        if (!Charge()) return -1;
        if (_isSpawn[pc] && !sb.ChargeSpawn()) return -1;
        try
        {
            return base.ExecuteOp(pc, ref ctl);
        }
        catch (Exception ex)
        {
            sb.Disable(ModCodes.ScriptFault, $"script '{ScriptPath}' threw {ex.GetType().Name} at node '{Program?.Main.Ir.Instrs[pc].NodeId}': {ex.Message}");
            return -1;
        }
    }

    /// <inheritdoc/>
    protected override bool OnFunctionInstruction(int function, int pc) => !Sandbox.IsFaulted && Charge();

    private bool Charge()
    {
        if (++_eventInstructions > Sandbox.Policy.MaxInstructionsPerEvent)
        {
            Sandbox.Disable(ModCodes.BudgetExceeded, $"script '{ScriptPath}' ran more than {Sandbox.Policy.MaxInstructionsPerEvent} instructions in one event (infinite loop?); the mod was disabled.");
            return false;
        }
        return Sandbox.ChargeInstruction();
    }

    /// <summary>Rough bytes held by list and string variables (16 per list item, 2 per character).</summary>
    public long EstimateVariableBytes()
    {
        long bytes = 0;
        foreach (var name in _varNames)
        {
            if (!TryGetVariable(name, out var v)) continue;
            if (v.AsList is { } l)
            {
                bytes += 16L * l.Count;
                foreach (var item in l.Items) if (item.Kind == VsKind.String) bytes += 2L * item.AsString.Length;
            }
            else if (v.Kind == VsKind.String) bytes += 2L * v.AsString.Length;
        }
        return bytes;
    }
}

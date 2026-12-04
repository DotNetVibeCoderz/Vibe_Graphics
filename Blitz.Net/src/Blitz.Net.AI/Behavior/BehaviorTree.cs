using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Behavior;

/// <summary>Result of ticking a behavior tree node.</summary>
public enum NodeStatus : byte
{
    /// <summary>Not ticked yet (or reset). Never returned by a tick.</summary>
    Invalid = 0,
    Success,
    Failure,
    Running,
}

/// <summary>
/// Per-agent, per-node scratch state. Tree nodes are stateless and shared between agents; everything that
/// changes during a tick lives here, in one flat array owned by the <see cref="BehaviorTreeInstance"/>.
/// That is what makes ticking thousands of agents allocation-free.
/// </summary>
public struct NodeState
{
    /// <summary>Generic int slot (current child index, repeat counter...).</summary>
    public int Int0;
    /// <summary>Second generic int slot.</summary>
    public int Int1;
    /// <summary>Generic time / float slot (start time, ready time, elapsed...).</summary>
    public double Time0;
    /// <summary>Bit mask slot (finished children of a parallel node).</summary>
    public ulong Mask;
    /// <summary>Second bit mask slot.</summary>
    public ulong Mask2;
    /// <summary>Status returned by the last tick of this node.</summary>
    public NodeStatus LastStatus;
    /// <summary>Tick number of the last time this node ran; lets debug views highlight the active branch.</summary>
    public uint LastTick;
    /// <summary>True while the node is mid-execution (returned Running last time).</summary>
    public bool IsOpen;
}

/// <summary>Everything a node sees while ticking: the agent, its blackboard, timing and its state array.</summary>
public sealed class BehaviorContext
{
    internal NodeState[] States = [];
    internal FastRandom Rng;

    /// <summary>The object the tree controls (cast with <see cref="AgentAs{T}"/>).</summary>
    public object? Agent { get; set; }
    public Blackboard Blackboard { get; set; } = new();
    /// <summary>Seconds since the previous tick.</summary>
    public float DeltaTime { get; internal set; }
    /// <summary>Accumulated tree time in seconds (sum of deltas), used by Wait/Cooldown/TimeLimit.</summary>
    public double Time { get; internal set; }
    /// <summary>Incremented on each tree tick (starts at 1).</summary>
    public uint TickCount { get; internal set; }

    public T AgentAs<T>() where T : class => (T)Agent!;

    /// <summary>Deterministic per-agent random numbers (RandomSelector uses this).</summary>
    public ref FastRandom Random => ref Rng;

    public ref NodeState StateOf(BtNode node) => ref States[node.Index];
}

/// <summary>
/// Base class of all behavior tree nodes. Override <see cref="OnTick"/>; store per-agent data only in the
/// <see cref="NodeState"/> passed in, never in fields, so one tree can drive many agents.
/// </summary>
public abstract class BtNode
{
    protected BtNode(string? name) => Name = name ?? GetType().Name.Replace("Node", "");

    public string Name { get; set; }
    /// <summary>Index into the per-agent state array; assigned by <see cref="BehaviorTree"/>.</summary>
    public int Index { get; internal set; } = -1;
    public virtual IReadOnlyList<BtNode> Children => [];

    /// <summary>Ticks this node, recording its status for the debug snapshot.</summary>
    public NodeStatus Tick(BehaviorContext ctx)
    {
        ref var s = ref ctx.States[Index];
        if (!s.IsOpen) OnStart(ctx, ref s);
        var status = OnTick(ctx, ref s);
        s = ref ctx.States[Index]; // children may not resize, but keep the ref fresh for clarity
        s.LastStatus = status;
        s.LastTick = ctx.TickCount;
        s.IsOpen = status == NodeStatus.Running;
        return status;
    }

    /// <summary>
    /// Stops a running node (and its running children) because its parent no longer needs it, e.g. a
    /// higher-priority branch took over or a time limit expired. Resets the node's state.
    /// </summary>
    public void Halt(BehaviorContext ctx)
    {
        ref var s = ref ctx.States[Index];
        if (!s.IsOpen) return;
        foreach (var c in Children) c.Halt(ctx);
        OnHalt(ctx, ref ctx.States[Index]);
        var last = s.LastStatus; var tick = s.LastTick;
        s = default;
        s.LastStatus = last; s.LastTick = tick;
    }

    /// <summary>Called on the first tick of a new execution (when the node was not Running).</summary>
    protected virtual void OnStart(BehaviorContext ctx, ref NodeState state) { }
    protected abstract NodeStatus OnTick(BehaviorContext ctx, ref NodeState state);
    /// <summary>Called when a Running node is interrupted.</summary>
    protected virtual void OnHalt(BehaviorContext ctx, ref NodeState state) { }

    public override string ToString() => $"{GetType().Name}('{Name}')";
}

/// <summary>A node with any number of children.</summary>
public abstract class CompositeNode : BtNode
{
    protected readonly List<BtNode> _children = new();
    protected CompositeNode(string? name) : base(name) { }
    public override IReadOnlyList<BtNode> Children => _children;
    public CompositeNode Add(BtNode child) { _children.Add(child); return this; }
}

/// <summary>A node wrapping exactly one child.</summary>
public abstract class DecoratorNode : BtNode
{
    private BtNode? _child;
    protected DecoratorNode(string? name) : base(name) { }
    public BtNode? Child { get => _child; set => _child = value; }
    protected BtNode RequiredChild => _child ?? throw new InvalidOperationException($"{this} has no child.");
    public override IReadOnlyList<BtNode> Children => _child == null ? [] : [_child];
}

/// <summary>
/// An immutable, shareable behavior tree definition. Create per-agent runners with <see cref="CreateInstance"/>.
/// </summary>
public sealed class BehaviorTree
{
    private readonly BtNode[] _nodes;
    private readonly int[] _depths;

    public BehaviorTree(BtNode root)
    {
        Root = root;
        var nodes = new List<BtNode>();
        var depths = new List<int>();
        var seen = new HashSet<BtNode>(ReferenceEqualityComparer.Instance);
        void Visit(BtNode n, int depth)
        {
            if (!seen.Add(n)) throw new InvalidOperationException($"{n} appears twice in the tree; create a new node instance for each use.");
            n.Index = nodes.Count;
            nodes.Add(n); depths.Add(depth);
            foreach (var c in n.Children) Visit(c, depth + 1);
        }
        Visit(root, 0);
        _nodes = nodes.ToArray();
        _depths = depths.ToArray();
    }

    public BtNode Root { get; }
    public int NodeCount => _nodes.Length;
    /// <summary>Nodes in depth-first order (index order).</summary>
    public ReadOnlySpan<BtNode> Nodes => _nodes;
    public int DepthOf(int index) => _depths[index];

    public BehaviorTreeInstance CreateInstance(object? agent = null, Blackboard? blackboard = null, ulong seed = 1) =>
        new(this, agent, blackboard ?? new Blackboard(), seed);
}

/// <summary>One line of a behavior tree debug snapshot.</summary>
public readonly record struct BtNodeDebugInfo(int Index, int Depth, string Name, string Type, NodeStatus Status, bool TickedThisFrame);

/// <summary>
/// Runs a <see cref="BehaviorTree"/> for one agent. Holds the agent's node states, so the shared tree stays
/// stateless. <see cref="Tick"/> allocates nothing.
/// </summary>
public sealed class BehaviorTreeInstance
{
    private readonly BehaviorContext _ctx;

    internal BehaviorTreeInstance(BehaviorTree tree, object? agent, Blackboard blackboard, ulong seed)
    {
        Tree = tree;
        _ctx = new BehaviorContext { Agent = agent, Blackboard = blackboard, States = new NodeState[tree.NodeCount], Rng = new FastRandom(seed) };
    }

    public BehaviorTree Tree { get; }
    public BehaviorContext Context => _ctx;
    public Blackboard Blackboard => _ctx.Blackboard;
    public NodeStatus LastStatus { get; private set; }

    /// <summary>Ticks the tree once from the root.</summary>
    public NodeStatus Tick(float deltaTime)
    {
        _ctx.DeltaTime = deltaTime;
        _ctx.Time += deltaTime;
        _ctx.TickCount++;
        LastStatus = Tree.Root.Tick(_ctx);
        return LastStatus;
    }

    /// <summary>Halts any running branch and clears all node state.</summary>
    public void Reset()
    {
        Tree.Root.Halt(_ctx);
        Array.Clear(_ctx.States);
        LastStatus = NodeStatus.Invalid;
    }

    /// <summary>Status recorded for a node in its last tick.</summary>
    public NodeStatus StatusOf(BtNode node) => _ctx.States[node.Index].LastStatus;

    /// <summary>Fills <paramref name="output"/> with one entry per node (depth-first) for visualisers.</summary>
    public void GetSnapshot(List<BtNodeDebugInfo> output)
    {
        output.Clear();
        var nodes = Tree.Nodes;
        for (int i = 0; i < nodes.Length; i++)
        {
            ref var s = ref _ctx.States[i];
            output.Add(new BtNodeDebugInfo(i, Tree.DepthOf(i), nodes[i].Name, nodes[i].GetType().Name, s.LastStatus, s.LastTick == _ctx.TickCount && s.LastTick != 0));
        }
    }

    /// <summary>Indented text rendering of the last statuses, e.g. for a console overlay.</summary>
    public string ToDebugString()
    {
        var list = new List<BtNodeDebugInfo>();
        GetSnapshot(list);
        var sb = new System.Text.StringBuilder();
        foreach (var n in list)
        {
            sb.Append(' ', n.Depth * 2).Append(n.TickedThisFrame ? "* " : "  ").Append(n.Type).Append(" '").Append(n.Name).Append("' ").Append(n.Status).AppendLine();
        }
        return sb.ToString();
    }
}

namespace Blitz.Net.AI.Behavior;

// ============================================================== composites

/// <summary>
/// Runs children in order until one fails (AND). Remembers the running child, so a Running child is resumed
/// next tick instead of re-evaluating the earlier children.
/// </summary>
public sealed class SequenceNode(string? name = null) : CompositeNode(name)
{
    protected override void OnStart(BehaviorContext ctx, ref NodeState s) => s.Int0 = 0;

    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        for (int i = s.Int0; i < _children.Count; i++)
        {
            var st = _children[i].Tick(ctx);
            if (st == NodeStatus.Running) { ctx.States[Index].Int0 = i; return NodeStatus.Running; }
            if (st == NodeStatus.Failure) { ctx.States[Index].Int0 = 0; return NodeStatus.Failure; }
        }
        ctx.States[Index].Int0 = 0;
        return NodeStatus.Success;
    }
}

/// <summary>
/// Runs children in order until one succeeds (OR, a.k.a. fallback / priority selector). Remembers the running child.
/// </summary>
public sealed class SelectorNode(string? name = null) : CompositeNode(name)
{
    protected override void OnStart(BehaviorContext ctx, ref NodeState s) => s.Int0 = 0;

    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        for (int i = s.Int0; i < _children.Count; i++)
        {
            var st = _children[i].Tick(ctx);
            if (st == NodeStatus.Running) { ctx.States[Index].Int0 = i; return NodeStatus.Running; }
            if (st == NodeStatus.Success) { ctx.States[Index].Int0 = 0; return NodeStatus.Success; }
        }
        ctx.States[Index].Int0 = 0;
        return NodeStatus.Failure;
    }
}

/// <summary>
/// Like <see cref="SelectorNode"/> but re-evaluates higher-priority children every tick and halts a lower
/// running child when a higher one succeeds or starts running. Use it for "react to danger" style roots.
/// </summary>
public sealed class ReactiveSelectorNode(string? name = null) : CompositeNode(name)
{
    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        for (int i = 0; i < _children.Count; i++)
        {
            var st = _children[i].Tick(ctx);
            if (st != NodeStatus.Failure)
            {
                for (int j = i + 1; j < _children.Count; j++) _children[j].Halt(ctx);
                return st;
            }
        }
        return NodeStatus.Failure;
    }
}

/// <summary>When a <see cref="ParallelNode"/> succeeds or fails.</summary>
public enum ParallelPolicy : byte
{
    /// <summary>As soon as one child reaches the outcome.</summary>
    RequireOne,
    /// <summary>Only when every child reached the outcome.</summary>
    RequireAll,
}

/// <summary>
/// Ticks all children every tick (children that already finished in this run are not re-ticked).
/// Succeeds/fails according to the policies; when it finishes, still-running children are halted.
/// Supports up to 64 children.
/// </summary>
public sealed class ParallelNode(ParallelPolicy successPolicy = ParallelPolicy.RequireAll, ParallelPolicy failurePolicy = ParallelPolicy.RequireOne, string? name = null) : CompositeNode(name)
{
    public ParallelPolicy SuccessPolicy { get; } = successPolicy;
    public ParallelPolicy FailurePolicy { get; } = failurePolicy;

    protected override void OnStart(BehaviorContext ctx, ref NodeState s) { s.Mask = 0; s.Mask2 = 0; }

    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        if (_children.Count > 64) throw new InvalidOperationException("ParallelNode supports at most 64 children.");
        ulong succeeded = s.Mask, failed = s.Mask2;
        for (int i = 0; i < _children.Count; i++)
        {
            ulong bit = 1UL << i;
            if (((succeeded | failed) & bit) != 0) continue;
            var st = _children[i].Tick(ctx);
            if (st == NodeStatus.Success) succeeded |= bit;
            else if (st == NodeStatus.Failure) failed |= bit;
        }
        int ns = System.Numerics.BitOperations.PopCount(succeeded), nf = System.Numerics.BitOperations.PopCount(failed), n = _children.Count;
        ref var st2 = ref ctx.States[Index];
        st2.Mask = succeeded; st2.Mask2 = failed;

        NodeStatus result = NodeStatus.Running;
        if (FailurePolicy == ParallelPolicy.RequireOne ? nf > 0 : nf == n) result = NodeStatus.Failure;
        else if (SuccessPolicy == ParallelPolicy.RequireOne ? ns > 0 : ns == n) result = NodeStatus.Success;
        else if (ns + nf == n) result = NodeStatus.Failure; // everyone finished but neither policy met

        if (result != NodeStatus.Running)
        {
            foreach (var c in _children) c.Halt(ctx);
            st2 = ref ctx.States[Index];
            st2.Mask = 0; st2.Mask2 = 0;
        }
        return result;
    }
}

/// <summary>A selector that tries its children in a random order (shuffled per run with the agent's seeded RNG).</summary>
public sealed class RandomSelectorNode(string? name = null) : CompositeNode(name)
{
    protected override void OnStart(BehaviorContext ctx, ref NodeState s)
    {
        s.Int0 = 0;
        s.Int1 = (int)ctx.Random.NextUInt(); // permutation seed for this run
    }

    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        int n = _children.Count;
        if (n > 256) throw new InvalidOperationException("RandomSelectorNode supports at most 256 children.");
        Span<byte> order = stackalloc byte[n];
        for (int i = 0; i < n; i++) order[i] = (byte)i;
        var rng = new Mathematics.FastRandom((ulong)(uint)s.Int1);
        for (int i = n - 1; i > 0; i--) { int j = rng.Next(i + 1); (order[i], order[j]) = (order[j], order[i]); }

        for (int k = s.Int0; k < n; k++)
        {
            var st = _children[order[k]].Tick(ctx);
            if (st == NodeStatus.Running) { ctx.States[Index].Int0 = k; return NodeStatus.Running; }
            if (st == NodeStatus.Success) { ctx.States[Index].Int0 = 0; return NodeStatus.Success; }
        }
        ctx.States[Index].Int0 = 0;
        return NodeStatus.Failure;
    }
}

// ============================================================== decorators

/// <summary>Swaps Success and Failure.</summary>
public sealed class InverterNode(string? name = null) : DecoratorNode(name)
{
    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s) => RequiredChild.Tick(ctx) switch
    {
        NodeStatus.Success => NodeStatus.Failure,
        NodeStatus.Failure => NodeStatus.Success,
        var other => other,
    };
}

/// <summary>Returns Success whenever the child finishes (useful for optional steps in a sequence).</summary>
public sealed class SucceederNode(string? name = null) : DecoratorNode(name)
{
    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s) =>
        RequiredChild.Tick(ctx) == NodeStatus.Running ? NodeStatus.Running : NodeStatus.Success;
}

/// <summary>
/// Repeats the child <see cref="Count"/> times (negative = forever). One child completion per tick at most,
/// so an instantly-succeeding child cannot hang the frame. With <see cref="StopOnFailure"/> a failing child
/// fails the repeater.
/// </summary>
public sealed class RepeaterNode(int count = -1, bool stopOnFailure = false, string? name = null) : DecoratorNode(name)
{
    public int Count { get; } = count;
    public bool StopOnFailure { get; } = stopOnFailure;

    protected override void OnStart(BehaviorContext ctx, ref NodeState s) => s.Int0 = 0;

    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        var st = RequiredChild.Tick(ctx);
        if (st == NodeStatus.Running) return NodeStatus.Running;
        if (st == NodeStatus.Failure && StopOnFailure) return NodeStatus.Failure;
        ref var me = ref ctx.States[Index];
        me.Int0++;
        if (Count >= 0 && me.Int0 >= Count) return NodeStatus.Success;
        return NodeStatus.Running;
    }
}

/// <summary>Re-runs a failing child up to <see cref="MaxAttempts"/> times (one attempt per tick).</summary>
public sealed class RetryNode(int maxAttempts, string? name = null) : DecoratorNode(name)
{
    public int MaxAttempts { get; } = Math.Max(1, maxAttempts);

    protected override void OnStart(BehaviorContext ctx, ref NodeState s) => s.Int0 = 0;

    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        var st = RequiredChild.Tick(ctx);
        if (st != NodeStatus.Failure) return st;
        ref var me = ref ctx.States[Index];
        me.Int0++;
        return me.Int0 >= MaxAttempts ? NodeStatus.Failure : NodeStatus.Running;
    }
}

/// <summary>
/// After the child finishes, the decorator fails immediately (without ticking the child) for
/// <see cref="Seconds"/> of tree time.
/// </summary>
public sealed class CooldownNode(float seconds, string? name = null) : DecoratorNode(name)
{
    public float Seconds { get; } = seconds;

    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        // Time0 holds the time at which the cooldown ends; it survives between runs on purpose.
        if (ctx.Time < s.Time0) return NodeStatus.Failure;
        var st = RequiredChild.Tick(ctx);
        if (st != NodeStatus.Running) ctx.States[Index].Time0 = ctx.Time + Seconds;
        return st;
    }

    protected override void OnHalt(BehaviorContext ctx, ref NodeState s) { }
}

/// <summary>Fails (and halts the child) when the child has been running longer than <see cref="Seconds"/>.</summary>
public sealed class TimeLimitNode(float seconds, string? name = null) : DecoratorNode(name)
{
    public float Seconds { get; } = seconds;

    protected override void OnStart(BehaviorContext ctx, ref NodeState s) => s.Time0 = ctx.Time;

    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        if (ctx.Time - s.Time0 > Seconds)
        {
            RequiredChild.Halt(ctx);
            return NodeStatus.Failure;
        }
        return RequiredChild.Tick(ctx);
    }
}

/// <summary>Ticks the child only while the condition holds; otherwise halts it and fails. Re-checked every tick.</summary>
public sealed class ConditionDecoratorNode(Func<BehaviorContext, bool> condition, string? name = null) : DecoratorNode(name)
{
    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        if (!condition(ctx)) { RequiredChild.Halt(ctx); return NodeStatus.Failure; }
        return RequiredChild.Tick(ctx);
    }
}

// ============================================================== leaves

/// <summary>Runs a delegate. Returning Running makes it resume on the next tick.</summary>
public sealed class ActionNode(Func<BehaviorContext, NodeStatus> action, Action<BehaviorContext>? onHalt = null, string? name = null) : BtNode(name)
{
    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s) => action(ctx);
    protected override void OnHalt(BehaviorContext ctx, ref NodeState s) => onHalt?.Invoke(ctx);
}

/// <summary>Succeeds when the predicate is true, fails otherwise. Never Running.</summary>
public sealed class ConditionNode(Func<BehaviorContext, bool> predicate, string? name = null) : BtNode(name)
{
    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s) => predicate(ctx) ? NodeStatus.Success : NodeStatus.Failure;
}

/// <summary>Running for <see cref="Seconds"/> of tree time, then Success.</summary>
public sealed class WaitNode(float seconds, string? name = null) : BtNode(name)
{
    public float Seconds { get; } = seconds;
    protected override void OnStart(BehaviorContext ctx, ref NodeState s) => s.Time0 = 0;

    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s)
    {
        s.Time0 += ctx.DeltaTime;
        return s.Time0 >= Seconds ? NodeStatus.Success : NodeStatus.Running;
    }
}

/// <summary>Always returns the given status (handy placeholder and test helper).</summary>
public sealed class ConstantNode(NodeStatus status, string? name = null) : BtNode(name)
{
    protected override NodeStatus OnTick(BehaviorContext ctx, ref NodeState s) => status;
}

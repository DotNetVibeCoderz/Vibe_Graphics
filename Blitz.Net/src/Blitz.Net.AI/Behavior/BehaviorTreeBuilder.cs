namespace Blitz.Net.AI.Behavior;

/// <summary>
/// Fluent builder for behavior trees.
/// <code>
/// var tree = new BehaviorTreeBuilder()
///     .Selector("root")
///         .Sequence("attack")
///             .Condition("enemy near", c => c.Blackboard.Get(EnemyNear))
///             .Do("hit", c => NodeStatus.Success)
///         .End()
///         .Cooldown(2f).Do("taunt", c => NodeStatus.Success)
///         .Wait(1f)
///     .End()
///     .Build();
/// </code>
/// Composites (Sequence, Selector, Parallel, RandomSelector, ReactiveSelector) stay open until <see cref="End"/>.
/// Decorators wrap the next node added and close automatically once it is complete.
/// </summary>
public sealed class BehaviorTreeBuilder
{
    private readonly Stack<BtNode> _open = new();
    private BtNode? _root;

    private BehaviorTreeBuilder Open(BtNode node) { _open.Push(node); return this; }

    private BehaviorTreeBuilder Attach(BtNode node)
    {
        if (_open.Count == 0)
        {
            if (_root != null) throw new InvalidOperationException("The tree already has a root; wrap multiple nodes in a composite.");
            _root = node;
            return this;
        }
        var parent = _open.Peek();
        switch (parent)
        {
            case CompositeNode c: c.Add(node); break;
            case DecoratorNode d:
                d.Child = node;
                _open.Pop();
                Attach(d); // decorator is complete: attach it to its own parent
                break;
            default: throw new InvalidOperationException($"{parent} cannot have children.");
        }
        return this;
    }

    // ---------------------------------------------------------------- composites
    public BehaviorTreeBuilder Sequence(string? name = null) => Open(new SequenceNode(name));
    public BehaviorTreeBuilder Selector(string? name = null) => Open(new SelectorNode(name));
    public BehaviorTreeBuilder ReactiveSelector(string? name = null) => Open(new ReactiveSelectorNode(name));
    public BehaviorTreeBuilder RandomSelector(string? name = null) => Open(new RandomSelectorNode(name));
    public BehaviorTreeBuilder Parallel(ParallelPolicy success = ParallelPolicy.RequireAll, ParallelPolicy failure = ParallelPolicy.RequireOne, string? name = null) =>
        Open(new ParallelNode(success, failure, name));

    /// <summary>Closes the innermost open composite.</summary>
    public BehaviorTreeBuilder End()
    {
        if (_open.Count == 0) throw new InvalidOperationException("End() without an open composite.");
        var node = _open.Peek();
        if (node is DecoratorNode) throw new InvalidOperationException($"{node} is a decorator waiting for its child; add a node before End().");
        _open.Pop();
        return Attach(node);
    }

    // ---------------------------------------------------------------- decorators
    public BehaviorTreeBuilder Inverter(string? name = null) => Open(new InverterNode(name));
    public BehaviorTreeBuilder Succeeder(string? name = null) => Open(new SucceederNode(name));
    public BehaviorTreeBuilder Repeat(int count = -1, bool stopOnFailure = false, string? name = null) => Open(new RepeaterNode(count, stopOnFailure, name));
    public BehaviorTreeBuilder Retry(int maxAttempts, string? name = null) => Open(new RetryNode(maxAttempts, name));
    public BehaviorTreeBuilder Cooldown(float seconds, string? name = null) => Open(new CooldownNode(seconds, name));
    public BehaviorTreeBuilder TimeLimit(float seconds, string? name = null) => Open(new TimeLimitNode(seconds, name));
    public BehaviorTreeBuilder If(Func<BehaviorContext, bool> condition, string? name = null) => Open(new ConditionDecoratorNode(condition, name));

    // ---------------------------------------------------------------- leaves
    public BehaviorTreeBuilder Do(string name, Func<BehaviorContext, NodeStatus> action, Action<BehaviorContext>? onHalt = null) => Attach(new ActionNode(action, onHalt, name));
    public BehaviorTreeBuilder Do(Func<BehaviorContext, NodeStatus> action) => Attach(new ActionNode(action));
    public BehaviorTreeBuilder Condition(string name, Func<BehaviorContext, bool> predicate) => Attach(new ConditionNode(predicate, name));
    public BehaviorTreeBuilder Condition(Func<BehaviorContext, bool> predicate) => Attach(new ConditionNode(predicate));
    public BehaviorTreeBuilder Wait(float seconds, string? name = null) => Attach(new WaitNode(seconds, name));
    public BehaviorTreeBuilder Succeed(string? name = null) => Attach(new ConstantNode(NodeStatus.Success, name));
    public BehaviorTreeBuilder Fail(string? name = null) => Attach(new ConstantNode(NodeStatus.Failure, name));

    /// <summary>Adds any node (custom leaves, or a fully built subtree root).</summary>
    public BehaviorTreeBuilder Node(BtNode node) => Attach(node);

    /// <summary>Validates the structure and returns the tree.</summary>
    public BehaviorTree Build()
    {
        if (_open.Count > 0) throw new InvalidOperationException($"{_open.Count} node(s) not closed; missing End() for {_open.Peek()}.");
        if (_root == null) throw new InvalidOperationException("Empty tree.");
        return new BehaviorTree(_root);
    }
}

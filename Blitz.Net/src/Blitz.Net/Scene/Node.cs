namespace Blitz.Net.Scene;

/// <summary>
/// The base scene-tree node. Nodes form a tree; when attached to a <see cref="SceneTree"/> they receive
/// lifecycle callbacks in tree order: <see cref="OnEnterTree"/>, <see cref="OnReady"/> (once, children
/// first), <see cref="OnUpdate"/> / <see cref="OnFixedUpdate"/> each tick, and <see cref="OnExitTree"/>.
/// </summary>
public class Node
{
    private readonly List<Node> _children = [];
    private readonly HashSet<string> _groups = new(StringComparer.Ordinal);
    private bool _ready;
    private string _name;

    public Node(string? name = null) => _name = name ?? GetType().Name;

    public string Name
    {
        get => _name;
        set => _name = string.IsNullOrWhiteSpace(value) ? GetType().Name : value;
    }

    public Node? Parent { get; private set; }
    public SceneTree? Tree { get; private set; }
    public IReadOnlyList<Node> Children => _children;
    public bool IsInsideTree => Tree != null;
    public bool IsQueuedForDeletion { get; private set; }

    /// <summary>When false the node and its subtree skip update and fixed update.</summary>
    public bool ProcessEnabled { get; set; } = true;

    /// <summary>Keeps processing while <see cref="SceneTree.Paused"/> (menus, pause screens).</summary>
    public bool ProcessWhenPaused { get; set; }

    /// <summary>Free-form metadata, serialized with the scene.</summary>
    public Dictionary<string, string> Meta { get; } = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Groups => _groups;

    // ------------------------------------------------------------- hierarchy

    public T AddChild<T>(T child) where T : Node
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child.Parent != null) throw new InvalidOperationException($"'{child.Name}' already has a parent.");
        if (child == this || IsDescendantOf(child)) throw new InvalidOperationException("A node cannot be its own ancestor.");
        child.Parent = this;
        _children.Add(child);
        if (Tree != null) child.Enter(Tree);
        OnChildAdded(child);
        return child;
    }

    public void RemoveChild(Node child)
    {
        if (child.Parent != this) return;
        if (child.Tree != null) child.Exit();
        _children.Remove(child);
        child.Parent = null;
    }

    /// <summary>Moves a child to a new index among its siblings (affects draw and update order).</summary>
    public void MoveChild(Node child, int index)
    {
        if (_children.Remove(child)) _children.Insert(Math.Clamp(index, 0, _children.Count), child);
    }

    public void RemoveFromParent() => Parent?.RemoveChild(this);

    /// <summary>Removes the node from the tree at the end of the current frame.</summary>
    public void QueueFree()
    {
        if (IsQueuedForDeletion) return;
        IsQueuedForDeletion = true;
        if (Tree != null) Tree.QueueFree(this);
        else RemoveFromParent();
    }

    public bool IsDescendantOf(Node node)
    {
        for (var p = Parent; p != null; p = p.Parent) if (p == node) return true;
        return false;
    }

    /// <summary>Finds a node by slash-separated path relative to this one; ".." goes up.</summary>
    public Node? GetNodeOrNull(string path)
    {
        Node? current = path.StartsWith('/') ? Tree?.Root : this;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (current == null) return null;
            current = part == ".." ? current.Parent : part == "." ? current : current._children.Find(c => c.Name == part);
        }
        return current;
    }

    public T GetNode<T>(string path) where T : Node =>
        GetNodeOrNull(path) as T ?? throw new KeyNotFoundException($"Node '{path}' of type {typeof(T).Name} not found from '{Name}'.");

    /// <summary>Depth-first search of the subtree for the first node of type <typeparamref name="T"/>.</summary>
    public T? FindChild<T>(string? name = null) where T : Node
    {
        foreach (var c in _children)
        {
            if (c is T t && (name == null || c.Name == name)) return t;
            var found = c.FindChild<T>(name);
            if (found != null) return found;
        }
        return null;
    }

    public IEnumerable<T> FindChildren<T>() where T : Node
    {
        foreach (var c in _children)
        {
            if (c is T t) yield return t;
            foreach (var d in c.FindChildren<T>()) yield return d;
        }
    }

    public string GetPath() => Parent == null ? "/" + Name : Parent.GetPath() + "/" + Name;

    // ------------------------------------------------------------- groups

    public void AddToGroup(string group)
    {
        if (_groups.Add(group)) Tree?.RegisterGroup(group, this);
    }

    public void RemoveFromGroup(string group)
    {
        if (_groups.Remove(group)) Tree?.UnregisterGroup(group, this);
    }

    public bool IsInGroup(string group) => _groups.Contains(group);

    // ------------------------------------------------------------- lifecycle

    internal void Enter(SceneTree tree)
    {
        Tree = tree;
        foreach (var g in _groups) tree.RegisterGroup(g, this);
        OnEnterTree();
        foreach (var c in _children.ToArray()) c.Enter(tree);
        if (tree.IsReady) PropagateReady();
    }

    internal void PropagateReady()
    {
        foreach (var c in _children.ToArray()) c.PropagateReady();
        if (!_ready) { _ready = true; OnReady(); }
    }

    internal void Exit()
    {
        foreach (var c in _children.ToArray()) c.Exit();
        OnExitTree();
        foreach (var g in _groups) Tree!.UnregisterGroup(g, this);
        Tree = null;
    }

    internal void PropagateUpdate(in GameTime time, bool paused)
    {
        if (!ProcessEnabled || IsQueuedForDeletion) return;
        bool run = !paused || ProcessWhenPaused;
        if (run) OnUpdate(time);
        for (int i = 0; i < _children.Count; i++) _children[i].PropagateUpdate(time, paused && !ProcessWhenPaused);
    }

    internal void PropagateFixedUpdate(in GameTime time, bool paused)
    {
        if (!ProcessEnabled || IsQueuedForDeletion) return;
        bool run = !paused || ProcessWhenPaused;
        if (run) OnFixedUpdate(time);
        for (int i = 0; i < _children.Count; i++) _children[i].PropagateFixedUpdate(time, paused && !ProcessWhenPaused);
    }

    protected virtual void OnEnterTree() { }
    protected virtual void OnReady() { }
    protected virtual void OnExitTree() { }
    protected virtual void OnUpdate(in GameTime time) { }
    protected virtual void OnFixedUpdate(in GameTime time) { }
    protected virtual void OnChildAdded(Node child) { }

    // ------------------------------------------------------------- serialization

    /// <summary>Writes this node's own properties (not children). Override and call base.</summary>
    public virtual void Save(NodeWriter writer) { }

    /// <summary>Reads properties written by <see cref="Save"/>. Override and call base.</summary>
    public virtual void Load(NodeReader reader) { }

    public override string ToString() => $"{GetType().Name}('{Name}')";
}

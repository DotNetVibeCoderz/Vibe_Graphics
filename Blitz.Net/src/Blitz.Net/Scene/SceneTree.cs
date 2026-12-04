using Blitz.Net.Ecs;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.Lighting;
using Blitz.Net.Graphics.PostProcessing;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Scene;

/// <summary>
/// Hosts a node tree and an ECS <see cref="World"/> side by side — the "hybrid scene tree + ECS" model.
/// Use nodes for things with identity and behaviour (player, UI, level chunks) and the ECS for large
/// homogeneous populations (bullets, crowds, boids). Systems in <see cref="Systems"/> run every update,
/// those in <see cref="FixedSystems"/> every fixed tick.
///
/// Drawing order: world nodes sorted by z (stable within equal z), then <see cref="Lighting"/>, then
/// <see cref="PostProcess"/>, then <see cref="CanvasLayer"/>s in screen space.
/// </summary>
public sealed class SceneTree
{
    private readonly Dictionary<string, List<Node>> _groups = new(StringComparer.Ordinal);
    private readonly List<Node> _freeQueue = [];
    private readonly List<(int Z, int Order, Node2D Node)> _drawList = [];
    private readonly List<CanvasLayer> _layers = [];
    private Node _root;

    public SceneTree(Node? root = null)
    {
        _root = root ?? new Node("Root");
        _root.Enter(this);
    }

    public Node Root => _root;
    public World World { get; } = new();
    public SystemScheduler Systems { get; } = new();
    public SystemScheduler FixedSystems { get; } = new();
    public LightingSystem? Lighting { get; set; }
    public PostProcessor? PostProcess { get; set; }
    public bool Paused { get; set; }
    public bool IsReady { get; private set; }

    /// <summary>The game this tree is drawn by; set on first draw.</summary>
    public Game? Game { get; private set; }

    /// <summary>Culls nodes whose <see cref="Node2D.GetBounds"/> are off screen.</summary>
    public bool Culling { get; set; } = true;

    public int NodesDrawnLastFrame { get; private set; }

    /// <summary>Raised before nodes are drawn, with the batch in world space; for custom world drawing.</summary>
    public event Action<SpriteBatch>? DrawWorld;
    /// <summary>Raised after canvas layers, in screen space; for debug overlays.</summary>
    public event Action<SpriteBatch>? DrawOverlay;

    /// <summary>Replaces the whole tree, e.g. to switch levels.</summary>
    public void ChangeScene(Node newRoot)
    {
        _root.Exit();
        _root = newRoot;
        newRoot.Enter(this);
        if (IsReady) newRoot.PropagateReady();
    }

    internal void EnsureReady()
    {
        if (IsReady) return;
        IsReady = true;
        _root.PropagateReady();
    }

    // ------------------------------------------------------------- groups

    internal void RegisterGroup(string g, Node n)
    {
        if (!_groups.TryGetValue(g, out var list)) _groups[g] = list = [];
        list.Add(n);
    }

    internal void UnregisterGroup(string g, Node n)
    {
        if (_groups.TryGetValue(g, out var list)) list.Remove(n);
    }

    public IReadOnlyList<Node> GetNodesInGroup(string group) =>
        _groups.TryGetValue(group, out var l) ? l.ToArray() : [];

    public void CallGroup(string group, Action<Node> action)
    {
        foreach (var n in GetNodesInGroup(group)) action(n);
    }

    internal void QueueFree(Node n) => _freeQueue.Add(n);

    // ------------------------------------------------------------- loop

    public void FixedUpdate(in GameTime time)
    {
        EnsureReady();
        _root.PropagateFixedUpdate(time, Paused);
        if (!Paused) FixedSystems.Update(World, time);
        FlushFree();
    }

    public void Update(in GameTime time)
    {
        EnsureReady();
        _root.PropagateUpdate(time, Paused);
        if (!Paused) Systems.Update(World, time);
        Lighting?.Update(time.Delta);
        FlushFree();
    }

    private void FlushFree()
    {
        if (_freeQueue.Count == 0) return;
        foreach (var n in _freeQueue.ToArray()) n.RemoveFromParent();
        _freeQueue.Clear();
    }

    public void Draw(Game game, in GameTime time)
    {
        Game = game;
        var batch = game.Batch;
        var target = game.Framebuffer;
        var view = game.Camera.GetViewMatrix();
        Rect visible = game.Camera.VisibleBounds.Inflate(32);

        _drawList.Clear(); _layers.Clear();
        int order = 0;
        Collect(_root, ref order, visible);
        _drawList.Sort(static (a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.Order.CompareTo(b.Order));
        NodesDrawnLastFrame = _drawList.Count;

        batch.Begin(target, view);
        DrawWorld?.Invoke(batch);
        foreach (var (_, _, node) in _drawList) node.Draw(batch);
        batch.End();

        Lighting?.Apply(target, game.Camera);
        PostProcess?.Apply(target);

        _layers.Sort(static (a, b) => a.Layer.CompareTo(b.Layer));
        foreach (var layer in _layers)
        {
            _drawList.Clear();
            order = 0;
            foreach (var c in layer.Children) Collect(c, ref order, null);
            _drawList.Sort(static (a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.Order.CompareTo(b.Order));
            batch.Begin(target);
            foreach (var (_, _, node) in _drawList) node.Draw(batch);
            batch.End();
        }

        if (DrawOverlay != null)
        {
            batch.Begin(target);
            DrawOverlay(batch);
            batch.End();
        }
    }

    private void Collect(Node node, ref int order, Rect? visible)
    {
        if (node is CanvasLayer layer)
        {
            if (layer.Visible && visible.HasValue) _layers.Add(layer);
            if (visible.HasValue) return; // drawn in its own pass
        }
        if (node is Node2D n2)
        {
            if (!n2.Visible) return;
            bool inView = !Culling || visible is not { } v || n2.GetBounds() is not { } b || b.Intersects(v);
            if (inView) _drawList.Add((n2.EffectiveZ, order++, n2));
        }
        foreach (var c in node.Children) Collect(c, ref order, visible);
    }
}

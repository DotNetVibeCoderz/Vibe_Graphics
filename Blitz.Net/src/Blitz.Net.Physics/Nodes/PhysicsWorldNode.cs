using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Physics;

/// <summary>
/// Owns an <see cref="IPhysicsWorld"/> and steps it every fixed update. Body nodes
/// (<see cref="RigidBody2D"/>, <see cref="StaticBody2D"/>, <see cref="Area2D"/>, <see cref="CharacterBody2D"/>)
/// attach to the nearest ancestor <see cref="PhysicsWorldNode"/> (or the first one found in the tree).
///
/// Per fixed tick: node-driven bodies push their transform if game code moved them → <see cref="IPhysicsWorld.Step"/>
/// → rigid bodies copy their transform back to their nodes → contact events are dispatched to the nodes'
/// <see cref="CollisionObject2D.BodyEntered"/> / <see cref="CollisionObject2D.BodyExited"/> events.
/// Physics coordinates are global (scene) coordinates; this node's own transform is ignored.
/// </summary>
public class PhysicsWorldNode : Node2D
{
    private IPhysicsWorld? _world;
    private readonly bool _ownsWorld = true;
    private readonly List<CollisionObject2D> _objects = [];
    private readonly Dictionary<BodyHandle, CollisionObject2D> _byHandle = [];
    private Vector2 _gravity = new(0, 980f);
    private int _subSteps = 1;

    /// <summary>Creates the world used by nodes that do not get one explicitly. Swap it to change the default backend
    /// (e.g. <c>PhysicsWorldNode.DefaultWorldFactory = () =&gt; new RapierPhysicsWorld();</c>).</summary>
    public static Func<IPhysicsWorld> DefaultWorldFactory { get; set; } = static () => new ManagedPhysicsWorld();

    public PhysicsWorldNode(string? name = null) : base(name) { }

    /// <summary>Uses an existing world (any backend). The node does not dispose a world it was given.</summary>
    public PhysicsWorldNode(IPhysicsWorld world, string? name = null) : base(name)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        _ownsWorld = false;
        _gravity = world.Gravity;
        _subSteps = world.SubSteps;
    }

    /// <summary>The simulated world (created lazily with <see cref="DefaultWorldFactory"/>).</summary>
    public IPhysicsWorld World
    {
        get
        {
            if (_world == null)
            {
                _world = DefaultWorldFactory();
                _world.Gravity = _gravity;
                _world.SubSteps = _subSteps;
            }
            return _world;
        }
    }

    /// <summary>Gravity in units/s². Default (0, 980): Y is down.</summary>
    public Vector2 Gravity { get => _gravity; set { _gravity = value; if (_world != null) _world.Gravity = value; } }

    public int SubSteps { get => _subSteps; set { _subSteps = Math.Max(1, value); if (_world != null) _world.SubSteps = _subSteps; } }

    /// <summary>Draws shapes, contacts and joints with <see cref="PhysicsDebugDraw"/>.</summary>
    public bool DebugDraw { get; set; }

    /// <summary>Multiplies the fixed delta (slow motion / fast forward). 0 freezes the simulation.</summary>
    public float TimeScale { get; set; } = 1f;

    /// <summary>Body nodes currently attached to this world, in attach order.</summary>
    public IReadOnlyList<CollisionObject2D> Objects => _objects;

    /// <summary>Finds the node owning a body, if it was created by a node.</summary>
    public CollisionObject2D? GetObject(BodyHandle body) => _byHandle.GetValueOrDefault(body);

    /// <summary>Adds static boxes for merged tilemap solids (no nodes are created). See <see cref="PhysicsWorldExtensions.AddStaticRects(IPhysicsWorld, IEnumerable{Rect}, float, uint, uint, List{BodyHandle}?)"/>.</summary>
    public List<BodyHandle> AddStaticRects(IEnumerable<Rect> rects, float friction = 0.4f, uint category = 1, uint mask = uint.MaxValue) =>
        World.AddStaticRects(rects, friction, category, mask);

    internal void Register(CollisionObject2D node)
    {
        _objects.Add(node);
        _byHandle[node.Body] = node;
    }

    internal void Unregister(CollisionObject2D node, BodyHandle handle)
    {
        _objects.Remove(node);
        _byHandle.Remove(handle);
        // Areas that saw this body must hear that it left, even though no step will report it.
        foreach (var o in _objects)
            if (o is Area2D area) area.ForgetBody(handle, node);
    }

    /// <summary>Advances the simulation one tick. Called automatically from <see cref="Node.OnFixedUpdate"/>.</summary>
    public void StepWorld(float dt)
    {
        var world = World;
        for (int i = 0; i < _objects.Count; i++) _objects[i].PushTransformIfMoved();
        world.Step(dt);
        for (int i = 0; i < _objects.Count; i++) _objects[i].AfterStep();
        DispatchEvents(world);
    }

    protected override void OnFixedUpdate(in GameTime time)
    {
        float dt = time.Delta * TimeScale;
        if (dt > 0) StepWorld(dt);
    }

    private void DispatchEvents(IPhysicsWorld world)
    {
        foreach (var e in world.ContactBeginEvents)
        {
            var a = GetObject(e.A); var b = GetObject(e.B);
            a?.RaiseBodyEntered(b, e.B);
            b?.RaiseBodyEntered(a, e.A);
        }
        foreach (var e in world.ContactEndEvents)
        {
            var a = GetObject(e.A); var b = GetObject(e.B);
            a?.RaiseBodyExited(b, e.B);
            b?.RaiseBodyExited(a, e.A);
        }
    }

    protected override void OnExitTree()
    {
        base.OnExitTree();
        if (_ownsWorld && _world != null && _objects.Count == 0)
        {
            _world.Dispose();
            _world = null;
        }
    }

    public override void Draw(SpriteBatch batch)
    {
        if (DebugDraw && _world != null) PhysicsDebugDraw.Draw(batch, _world);
    }

    public override void Save(NodeWriter w)
    {
        base.Save(w);
        w.Write("gravity", Gravity);
        if (SubSteps != 1) w.Write("substeps", SubSteps);
        if (DebugDraw) w.Write("debugDraw", true);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        Gravity = r.ReadVector2("gravity", Gravity);
        SubSteps = r.ReadInt("substeps", SubSteps);
        DebugDraw = r.ReadBool("debugDraw", DebugDraw);
    }
}

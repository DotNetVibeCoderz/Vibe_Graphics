using System.Numerics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Physics;

/// <summary>
/// Base class of the physics body nodes. Creates its body in the nearest <see cref="PhysicsWorldNode"/>
/// when it enters the tree and destroys it on exit. The node's global position/rotation is the body's
/// transform; who drives whom depends on the subclass (rigid bodies drive their node, the others are
/// driven by their node).
/// </summary>
public abstract class CollisionObject2D : Node2D
{
    private PhysicsShape _shape = PhysicsShape.Box(16, 16);
    private uint _layer = 1, _mask = uint.MaxValue;
    private float _friction = 0.4f, _restitution, _density = 1f;
    private Vector2 _syncedPos;
    private float _syncedRot;

    protected CollisionObject2D(string? name) : base(name) { }

    /// <summary>The collision shape (body-local). Changing it while attached recreates the body.</summary>
    public PhysicsShape Shape
    {
        get => _shape;
        set { _shape = value; if (Body.IsValid) Recreate(); }
    }

    /// <summary>Layers this object is on (bit set). Godot's collision_layer.</summary>
    public uint CollisionLayer { get => _layer; set { _layer = value; if (Attached) PhysicsWorld!.SetCollisionFilter(Body, _layer, _mask); } }
    /// <summary>Layers this object collides with / detects (bit set). Godot's collision_mask.</summary>
    public uint CollisionMask { get => _mask; set { _mask = value; if (Attached) PhysicsWorld!.SetCollisionFilter(Body, _layer, _mask); } }

    public float Friction { get => _friction; set { _friction = value; if (Attached) PhysicsWorld!.SetFriction(Body, value); } }
    public float Restitution { get => _restitution; set { _restitution = value; if (Attached) PhysicsWorld!.SetRestitution(Body, value); } }
    /// <summary>Density (mass per square unit). Applied at body creation.</summary>
    public float Density { get => _density; set { _density = value; if (Body.IsValid) Recreate(); } }

    /// <summary>The body handle, or <see cref="BodyHandle.None"/> while not attached.</summary>
    public BodyHandle Body { get; private set; }
    /// <summary>The world node this object is attached to.</summary>
    public PhysicsWorldNode? WorldNode { get; private set; }
    /// <summary>Shortcut to <see cref="WorldNode"/>'s world.</summary>
    public IPhysicsWorld? PhysicsWorld => WorldNode?.World;
    protected bool Attached => Body.IsValid && WorldNode != null;

    /// <summary>Raised after a step when another body starts touching (or, for areas, entering) this one.
    /// The node is null for bodies that were not created by a node (e.g. tilemap rectangles).</summary>
    public event Action<CollisionObject2D?, BodyHandle>? BodyEntered;
    /// <summary>Raised when a touching body separates, leaves, or is destroyed.</summary>
    public event Action<CollisionObject2D?, BodyHandle>? BodyExited;

    protected abstract BodyType BodyKind { get; }
    protected virtual bool IsSensorBody => false;
    /// <summary>Lets subclasses fill extra body properties before creation.</summary>
    protected virtual void ConfigureBody(ref BodyDef def) { }

    /// <summary>True when the node drives the body (static, kinematic, areas); false for rigid bodies.</summary>
    protected virtual bool NodeDrivesBody => true;

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        TryAttach();
    }

    protected override void OnReady() => TryAttach();

    protected override void OnExitTree()
    {
        Detach();
        base.OnExitTree();
    }

    protected override void OnFixedUpdate(in GameTime time)
    {
        if (!Body.IsValid) TryAttach();
    }

    /// <summary>Attaches to a world if not attached yet (called automatically; useful after building trees by hand).</summary>
    public bool TryAttach()
    {
        if (Body.IsValid || !IsInsideTree) return Body.IsValid;
        var worldNode = FindWorldNode();
        if (worldNode == null) return false;
        WorldNode = worldNode;
        var def = new BodyDef
        {
            Type = BodyKind,
            Shape = _shape,
            Position = GlobalPosition,
            Rotation = GlobalRotation,
            Density = _density,
            Friction = _friction,
            Restitution = _restitution,
            IsSensor = IsSensorBody,
            CategoryBits = _layer,
            MaskBits = _mask,
        };
        ConfigureBody(ref def);
        Body = worldNode.World.CreateBody(def);
        _syncedPos = def.Position; _syncedRot = def.Rotation;
        worldNode.Register(this);
        OnAttached();
        return true;
    }

    /// <summary>Called right after the body was created.</summary>
    protected virtual void OnAttached() { }

    private void Detach()
    {
        if (!Body.IsValid || WorldNode == null) { Body = default; WorldNode = null; return; }
        var handle = Body;
        BeforeDetach();
        WorldNode.World.DestroyBody(handle);
        Body = default;
        var wn = WorldNode;
        WorldNode = null;
        wn.Unregister(this, handle);
    }

    /// <summary>Called right before the body is destroyed (read final state here).</summary>
    protected virtual void BeforeDetach() { }

    private void Recreate()
    {
        if (!Attached) return;
        Detach();
        TryAttach();
    }

    private PhysicsWorldNode? FindWorldNode()
    {
        for (var p = Parent; p != null; p = p.Parent)
            if (p is PhysicsWorldNode w) return w;
        var root = Tree?.Root;
        if (root == null) return null;
        return root as PhysicsWorldNode ?? root.FindChild<PhysicsWorldNode>();
    }

    /// <summary>Pushes the node transform to the body if game code moved the node since the last sync.</summary>
    internal void PushTransformIfMoved()
    {
        if (!Attached || !NodeDrivesBody) return;
        var p = GlobalPosition; float r = GlobalRotation;
        if (p == _syncedPos && r == _syncedRot) return;
        PhysicsWorld!.SetTransform(Body, p, r);
        _syncedPos = p; _syncedRot = r;
    }

    /// <summary>Records the transform that is already in the physics world (after the node moved its own body).</summary>
    protected void MarkSynced(Vector2 position, float rotation) { _syncedPos = position; _syncedRot = rotation; }

    /// <summary>Copies the body's transform to the node (used by rigid bodies after each step).</summary>
    protected void PullTransform()
    {
        var world = PhysicsWorld!;
        var p = world.GetPosition(Body);
        float r = world.GetRotation(Body);
        GlobalPosition = p;
        Rotation = r - (Parent is Node2D parent ? parent.GlobalRotation : 0);
        _syncedPos = p; _syncedRot = r;
    }

    internal virtual void AfterStep() { }

    internal void RaiseBodyEntered(CollisionObject2D? other, BodyHandle handle)
    {
        OnBodyEntered(other, handle);
        BodyEntered?.Invoke(other, handle);
    }

    internal void RaiseBodyExited(CollisionObject2D? other, BodyHandle handle)
    {
        OnBodyExited(other, handle);
        BodyExited?.Invoke(other, handle);
    }

    protected virtual void OnBodyEntered(CollisionObject2D? other, BodyHandle handle) { }
    protected virtual void OnBodyExited(CollisionObject2D? other, BodyHandle handle) { }

    // ------------------------------------------------------------------ serialization

    public override void Save(NodeWriter w)
    {
        base.Save(w);
        switch (_shape.Type)
        {
            case ShapeType.Circle: w.Write("shape", "circle"); w.Write("radius", _shape.Radius); break;
            case ShapeType.Box: w.Write("shape", "box"); w.Write("size", _shape.HalfExtents * 2); break;
            default:
                w.Write("shape", "polygon");
                var pts = new float[_shape.VertexCount * 2];
                for (int i = 0; i < _shape.VertexCount; i++) { var v = _shape.GetVertex(i); pts[i * 2] = v.X; pts[i * 2 + 1] = v.Y; }
                w.Write("points", pts);
                break;
        }
        if (_layer != 1) w.Write("layer", unchecked((int)_layer));
        if (_mask != uint.MaxValue) w.Write("mask", unchecked((int)_mask));
        if (_friction != 0.4f) w.Write("friction", _friction);
        if (_restitution != 0) w.Write("restitution", _restitution);
        if (_density != 1f) w.Write("density", _density);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        switch (r.ReadString("shape"))
        {
            case "circle": _shape = PhysicsShape.Circle(r.ReadFloat("radius", 8)); break;
            case "box": _shape = PhysicsShape.Box(r.ReadVector2("size", new Vector2(32, 32))); break;
            case "polygon":
                var f = r.ReadFloats("points");
                var pts = new Vector2[f.Length / 2];
                for (int i = 0; i < pts.Length; i++) pts[i] = new Vector2(f[i * 2], f[i * 2 + 1]);
                if (pts.Length >= 3) _shape = PhysicsShape.Polygon(pts);
                break;
        }
        _layer = unchecked((uint)r.ReadInt("layer", unchecked((int)_layer)));
        _mask = unchecked((uint)r.ReadInt("mask", unchecked((int)_mask)));
        _friction = r.ReadFloat("friction", _friction);
        _restitution = r.ReadFloat("restitution", _restitution);
        _density = r.ReadFloat("density", _density);
    }
}

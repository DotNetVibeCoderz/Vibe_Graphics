using System.Numerics;
using Blitz.Net.Scene;

namespace Blitz.Net.Physics;

/// <summary>A simulated body: gravity, forces, collisions. The physics drives the node's transform.</summary>
public class RigidBody2D : CollisionObject2D
{
    private Vector2 _velocity;
    private float _angularVelocity, _gravityScale = 1f, _linearDamping;
    private bool _fixedRotation, _isBullet;

    public RigidBody2D(string? name = null) : base(name) { }

    protected override BodyType BodyKind => BodyType.Dynamic;
    protected override bool NodeDrivesBody => false;

    public Vector2 LinearVelocity
    {
        get => Attached ? PhysicsWorld!.GetLinearVelocity(Body) : _velocity;
        set { _velocity = value; if (Attached) PhysicsWorld!.SetLinearVelocity(Body, value); }
    }

    public float AngularVelocity
    {
        get => Attached ? PhysicsWorld!.GetAngularVelocity(Body) : _angularVelocity;
        set { _angularVelocity = value; if (Attached) PhysicsWorld!.SetAngularVelocity(Body, value); }
    }

    public float GravityScale { get => _gravityScale; set { _gravityScale = value; if (Attached) PhysicsWorld!.SetGravityScale(Body, value); } }
    public float LinearDamping { get => _linearDamping; set { _linearDamping = value; if (Attached) PhysicsWorld!.SetLinearDamping(Body, value); } }
    public bool FixedRotation { get => _fixedRotation; set { _fixedRotation = value; if (Attached) PhysicsWorld!.SetFixedRotation(Body, value); } }
    /// <summary>Continuous collision hint (honoured by the Rapier backend).</summary>
    public bool IsBullet { get => _isBullet; set => _isBullet = value; }

    /// <summary>Mass computed from shape and density (0 while not attached).</summary>
    public float Mass => Attached ? PhysicsWorld!.GetMass(Body) : 0;

    public void ApplyImpulse(Vector2 impulse) { if (Attached) PhysicsWorld!.ApplyImpulse(Body, impulse); }
    public void ApplyImpulse(Vector2 impulse, Vector2 worldPoint) { if (Attached) PhysicsWorld!.ApplyImpulse(Body, impulse, worldPoint); }
    public void ApplyForce(Vector2 force) { if (Attached) PhysicsWorld!.ApplyForce(Body, force); }
    public void ApplyForce(Vector2 force, Vector2 worldPoint) { if (Attached) PhysicsWorld!.ApplyForce(Body, force, worldPoint); }
    public void ApplyTorque(float torque) { if (Attached) PhysicsWorld!.ApplyTorque(Body, torque); }

    /// <summary>Teleports the body (and node).</summary>
    public void Teleport(Vector2 globalPosition, float rotation = 0)
    {
        GlobalPosition = globalPosition;
        Rotation = rotation;
        if (Attached) { PhysicsWorld!.SetTransform(Body, globalPosition, rotation); MarkSynced(globalPosition, rotation); }
    }

    protected override void ConfigureBody(ref BodyDef def)
    {
        def.LinearVelocity = _velocity;
        def.AngularVelocity = _angularVelocity;
        def.GravityScale = _gravityScale;
        def.LinearDamping = _linearDamping;
        def.FixedRotation = _fixedRotation;
        def.IsBullet = _isBullet;
    }

    protected override void BeforeDetach()
    {
        _velocity = PhysicsWorld!.GetLinearVelocity(Body);
        _angularVelocity = PhysicsWorld.GetAngularVelocity(Body);
    }

    internal override void AfterStep() => PullTransform();

    public override void Save(NodeWriter w)
    {
        base.Save(w);
        if (_gravityScale != 1f) w.Write("gravityScale", _gravityScale);
        if (_linearDamping != 0) w.Write("linearDamping", _linearDamping);
        if (_fixedRotation) w.Write("fixedRotation", true);
        if (_isBullet) w.Write("bullet", true);
        if (LinearVelocity != Vector2.Zero) w.Write("velocity", LinearVelocity);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        _gravityScale = r.ReadFloat("gravityScale", _gravityScale);
        _linearDamping = r.ReadFloat("linearDamping", _linearDamping);
        _fixedRotation = r.ReadBool("fixedRotation", _fixedRotation);
        _isBullet = r.ReadBool("bullet", _isBullet);
        _velocity = r.ReadVector2("velocity", _velocity);
    }
}

/// <summary>An immovable collider (walls, floors, platforms). Moving the node teleports the body.</summary>
public class StaticBody2D : CollisionObject2D
{
    public StaticBody2D(string? name = null) : base(name) { }
    protected override BodyType BodyKind => BodyType.Static;
}

/// <summary>
/// A sensor region: detects bodies entering and leaving (<see cref="CollisionObject2D.BodyEntered"/>,
/// <see cref="CollisionObject2D.BodyExited"/>) without colliding. Detects rigid and character bodies.
/// </summary>
public class Area2D : CollisionObject2D
{
    private readonly List<BodyHandle> _overlapping = [];

    public Area2D(string? name = null) : base(name) { }

    protected override BodyType BodyKind => BodyType.Static;
    protected override bool IsSensorBody => true;

    /// <summary>Bodies currently inside the area, in entry order.</summary>
    public IReadOnlyList<BodyHandle> OverlappingBodies => _overlapping;

    public bool HasOverlappingBodies => _overlapping.Count > 0;

    /// <summary>Nodes currently inside the area (bodies without nodes are skipped).</summary>
    public IEnumerable<CollisionObject2D> GetOverlappingNodes()
    {
        foreach (var h in _overlapping)
            if (WorldNode?.GetObject(h) is { } n) yield return n;
    }

    protected override void OnBodyEntered(CollisionObject2D? other, BodyHandle handle)
    {
        if (!_overlapping.Contains(handle)) _overlapping.Add(handle);
    }

    protected override void OnBodyExited(CollisionObject2D? other, BodyHandle handle) => _overlapping.Remove(handle);

    /// <summary>Called when a body node leaves the world: raises <see cref="CollisionObject2D.BodyExited"/> if it was inside.</summary>
    internal void ForgetBody(BodyHandle handle, CollisionObject2D node)
    {
        if (_overlapping.Contains(handle)) RaiseBodyExited(node, handle);
    }

    protected override void BeforeDetach() => _overlapping.Clear();
}

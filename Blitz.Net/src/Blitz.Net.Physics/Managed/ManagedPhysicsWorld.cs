using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Physics;

/// <summary>
/// Pure C# rigid body world in the style of Box2D v2: sequential impulses with accumulated impulses and
/// warm starting, a 2-point block solver for stable stacks, non-linear Gauss-Seidel position correction,
/// SAT + clipping contact manifolds, and a dynamic AABB tree broad phase.
///
/// Properties that matter for games:
/// <list type="bullet">
/// <item>Deterministic: no threads, no hash-order iteration, no time-dependent state. Identical inputs give
/// bit-identical results on the same runtime (useful for replays and rollback netcode).</item>
/// <item>No per-step allocations once its pooled arrays have grown.</item>
/// <item>Runs everywhere .NET runs, including WebAssembly where the Rust backend is unavailable.</item>
/// </list>
/// Sleeping and continuous collision for rigid bodies are not implemented; use <see cref="IPhysicsWorld.SubSteps"/>
/// for very fast bodies, and <see cref="CharacterBody2D"/> (shape-cast based, cannot tunnel) for characters.
/// </summary>
public sealed partial class ManagedPhysicsWorld : IPhysicsWorld
{
    internal struct BodyData
    {
        public int Generation;
        public bool Alive;
        public BodyType Type;
        public bool IsSensor, FixedRotation, IsBullet;
        public PhysicsShape Shape;
        public Xf Xf;            // body origin transform
        public Vector2 C;        // world centre of mass
        public float A;          // angle
        public Vector2 LocalCenter;
        public Vector2 V;
        public float W;
        public Vector2 Force;
        public float Torque;
        public float Mass, InvMass, I, InvI;
        public float Density, Friction, Restitution, GravityScale, LinearDamping, AngularDamping;
        public uint Category, Mask;
        public long UserData;
        public int ProxyId;
        public bool InMoveBuffer;
    }

    private readonly PhysicsSettings _settings;
    private BodyData[] _bodies = new BodyData[64];
    private int _bodyHigh;           // highest used index + 1
    private int _bodyCount;
    private readonly Stack<int> _freeBodies = new();
    private readonly DynamicTree _tree;
    private bool _disposed;

    /// <summary>Creates a world with <paramref name="settings"/> (or pixel-world defaults).</summary>
    public ManagedPhysicsWorld(PhysicsSettings? settings = null)
    {
        _settings = settings ?? new PhysicsSettings();
        _tree = new DynamicTree { Margin = _settings.AabbMargin };
        SubSteps = _settings.SubSteps;
        VelocityIterations = _settings.VelocityIterations;
    }

    /// <summary>Tuning parameters (may be changed between steps).</summary>
    public PhysicsSettings Settings => _settings;

    public string BackendName => "Managed";
    public Vector2 Gravity { get; set; } = new(0, 980f);

    private int _subSteps = 1;
    public int SubSteps { get => _subSteps; set => _subSteps = Math.Clamp(value, 1, 64); }

    private int _velocityIterations = 8;
    public int VelocityIterations { get => _velocityIterations; set => _velocityIterations = Math.Max(1, value); }

    public int BodyCount => _bodyCount;

    // ------------------------------------------------------------------ handles

    private ref BodyData Get(BodyHandle h)
    {
        if ((uint)h.Index >= (uint)_bodyHigh || _bodies[h.Index].Generation != h.Generation || !_bodies[h.Index].Alive)
            throw new ArgumentException($"{h} is not a live body.", nameof(h));
        return ref _bodies[h.Index];
    }

    public bool IsAlive(BodyHandle h) =>
        (uint)h.Index < (uint)_bodyHigh && _bodies[h.Index].Alive && _bodies[h.Index].Generation == h.Generation && h.Generation != 0;

    internal BodyHandle HandleOf(int index) => new(index, _bodies[index].Generation);

    public void GetBodies(List<BodyHandle> result)
    {
        result.Clear();
        for (int i = 0; i < _bodyHigh; i++)
            if (_bodies[i].Alive) result.Add(new BodyHandle(i, _bodies[i].Generation));
    }

    // ------------------------------------------------------------------ creation

    public BodyHandle CreateBody(in BodyDef def)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (def.Shape.Type == ShapeType.Circle ? def.Shape.Radius <= 0 : def.Shape.VertexCount < 3)
            throw new ArgumentException("BodyDef.Shape is not initialised; use PhysicsShape.Circle/Box/Polygon.", nameof(def));
        int index;
        if (_freeBodies.Count > 0) index = _freeBodies.Pop();
        else
        {
            if (_bodyHigh == _bodies.Length) Array.Resize(ref _bodies, _bodies.Length * 2);
            index = _bodyHigh++;
        }
        ref var b = ref _bodies[index];
        int gen = b.Generation + 1;
        if (gen <= 0) gen = 1;
        b = default;
        b.Generation = gen;
        b.Alive = true;
        b.Type = def.Type;
        b.Shape = def.Shape;
        b.IsSensor = def.IsSensor;
        b.FixedRotation = def.FixedRotation;
        b.IsBullet = def.IsBullet;
        b.Density = MathF.Max(0, def.Density);
        b.Friction = MathF.Max(0, def.Friction);
        b.Restitution = MathF.Max(0, def.Restitution);
        b.GravityScale = def.GravityScale;
        b.LinearDamping = MathF.Max(0, def.LinearDamping);
        b.AngularDamping = MathF.Max(0, def.AngularDamping);
        b.Category = def.CategoryBits;
        b.Mask = def.MaskBits;
        b.UserData = def.UserData;
        b.Xf = new Xf(def.Position, def.Rotation);
        b.A = def.Rotation;
        ResetMass(ref b);
        b.C = b.Xf.Mul(b.LocalCenter);
        if (b.Type != BodyType.Static)
        {
            b.V = def.LinearVelocity;
            b.W = b.FixedRotation ? 0 : def.AngularVelocity;
        }
        b.ProxyId = _tree.CreateProxy(ComputeAabb(b), index);
        MarkMoved(index);
        _bodyCount++;
        return new BodyHandle(index, gen);
    }

    private static void ResetMass(ref BodyData b)
    {
        b.Mass = b.InvMass = b.I = b.InvI = 0;
        b.LocalCenter = Vector2.Zero;
        if (b.Type != BodyType.Dynamic)
        {
            b.C = b.Xf.P;
            return;
        }
        Geometry.ComputeMass(b.Shape, b.Density, out float mass, out var center, out float inertia);
        b.LocalCenter = center;
        if (mass > 0) { b.Mass = mass; b.InvMass = 1f / mass; }
        else { b.Mass = 1; b.InvMass = 1; } // zero density: behave like a unit mass so it still falls
        if (inertia > 0 && !b.FixedRotation) { b.I = inertia; b.InvI = 1f / inertia; }
        b.C = b.Xf.Mul(b.LocalCenter);
    }

    internal static Aabb ComputeAabb(in BodyData b)
    {
        if (b.Shape.Type == ShapeType.Circle)
        {
            var r = new Vector2(b.Shape.Radius);
            return new Aabb(b.Xf.P - r, b.Xf.P + r);
        }
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < b.Shape.VertexCount; i++)
        {
            var v = b.Xf.Mul(b.Shape.GetVertex(i));
            min = Vector2.Min(min, v); max = Vector2.Max(max, v);
        }
        return new Aabb(min, max);
    }

    public void DestroyBody(BodyHandle body)
    {
        if (!IsAlive(body)) return;
        int index = body.Index;
        // joints attached to this body
        for (int j = 0; j < _jointHigh; j++)
            if (_joints[j].Alive && (_joints[j].A == index || _joints[j].B == index))
                DestroyJoint(new JointHandle(j, _joints[j].Generation));
        // contacts (report end-of-touch, like Box2D)
        _destroying = true;
        for (int c = _contactCount - 1; c >= 0; c--)
            if (_contacts[c].A == index || _contacts[c].B == index)
                DestroyContact(c);
        _destroying = false;
        for (int m = _moveBuffer.Count - 1; m >= 0; m--)
            if (_moveBuffer[m] == index) _moveBuffer.RemoveAt(m);
        ref var b = ref _bodies[index];
        _tree.DestroyProxy(b.ProxyId);
        b.Alive = false;
        b.ProxyId = -1;
        _freeBodies.Push(index);
        _bodyCount--;
    }

    // ------------------------------------------------------------------ accessors

    public BodyType GetBodyType(BodyHandle body) => Get(body).Type;

    public void SetBodyType(BodyHandle body, BodyType type)
    {
        ref var b = ref Get(body);
        if (b.Type == type) return;
        b.Type = type;
        ResetMass(ref b);
        if (type == BodyType.Static) { b.V = Vector2.Zero; b.W = 0; }
        b.Force = Vector2.Zero; b.Torque = 0;
        Touch(body.Index);
    }

    public PhysicsShape GetShape(BodyHandle body) => Get(body).Shape;
    public bool IsSensor(BodyHandle body) => Get(body).IsSensor;

    public void SetSensor(BodyHandle body, bool sensor)
    {
        ref var b = ref Get(body);
        if (b.IsSensor == sensor) return;
        b.IsSensor = sensor;
        Touch(body.Index);
    }

    public Vector2 GetPosition(BodyHandle body) => Get(body).Xf.P;
    public float GetRotation(BodyHandle body) => Get(body).A;

    public void SetTransform(BodyHandle body, Vector2 position, float rotation)
    {
        ref var b = ref Get(body);
        b.Xf = new Xf(position, rotation);
        b.A = rotation;
        b.C = b.Xf.Mul(b.LocalCenter);
        Touch(body.Index);
    }

    /// <summary>Re-fits the proxy and schedules a pair update (after teleports or filter changes).</summary>
    private void Touch(int index)
    {
        ref var b = ref _bodies[index];
        _tree.MoveProxy(b.ProxyId, ComputeAabb(b), Vector2.Zero);
        MarkMoved(index);
    }

    public Vector2 GetLinearVelocity(BodyHandle body) => Get(body).V;

    public void SetLinearVelocity(BodyHandle body, Vector2 velocity)
    {
        ref var b = ref Get(body);
        if (b.Type != BodyType.Static) b.V = velocity;
    }

    public float GetAngularVelocity(BodyHandle body) => Get(body).W;

    public void SetAngularVelocity(BodyHandle body, float omega)
    {
        ref var b = ref Get(body);
        if (b.Type != BodyType.Static && !b.FixedRotation) b.W = omega;
    }

    public float GetMass(BodyHandle body) { ref var b = ref Get(body); return b.Type == BodyType.Dynamic ? b.Mass : 0; }

    public void ApplyForce(BodyHandle body, Vector2 force)
    {
        ref var b = ref Get(body);
        if (b.Type == BodyType.Dynamic) b.Force += force;
    }

    public void ApplyForce(BodyHandle body, Vector2 force, Vector2 worldPoint)
    {
        ref var b = ref Get(body);
        if (b.Type != BodyType.Dynamic) return;
        b.Force += force;
        b.Torque += Geometry.Cross(worldPoint - b.C, force);
    }

    public void ApplyImpulse(BodyHandle body, Vector2 impulse)
    {
        ref var b = ref Get(body);
        if (b.Type == BodyType.Dynamic) b.V += b.InvMass * impulse;
    }

    public void ApplyImpulse(BodyHandle body, Vector2 impulse, Vector2 worldPoint)
    {
        ref var b = ref Get(body);
        if (b.Type != BodyType.Dynamic) return;
        b.V += b.InvMass * impulse;
        b.W += b.InvI * Geometry.Cross(worldPoint - b.C, impulse);
    }

    public void ApplyTorque(BodyHandle body, float torque)
    {
        ref var b = ref Get(body);
        if (b.Type == BodyType.Dynamic) b.Torque += torque;
    }

    public void ApplyAngularImpulse(BodyHandle body, float impulse)
    {
        ref var b = ref Get(body);
        if (b.Type == BodyType.Dynamic) b.W += b.InvI * impulse;
    }

    public void SetGravityScale(BodyHandle body, float scale) => Get(body).GravityScale = scale;
    public void SetLinearDamping(BodyHandle body, float damping) => Get(body).LinearDamping = MathF.Max(0, damping);
    public void SetFriction(BodyHandle body, float friction) => Get(body).Friction = MathF.Max(0, friction);
    public void SetRestitution(BodyHandle body, float restitution) => Get(body).Restitution = MathF.Max(0, restitution);

    public void SetFixedRotation(BodyHandle body, bool fixedRotation)
    {
        ref var b = ref Get(body);
        if (b.FixedRotation == fixedRotation) return;
        b.FixedRotation = fixedRotation;
        b.W = 0;
        ResetMass(ref b);
    }

    public void SetCollisionFilter(BodyHandle body, uint category, uint mask)
    {
        ref var b = ref Get(body);
        b.Category = category; b.Mask = mask;
        Touch(body.Index);
    }

    public uint GetCollisionCategory(BodyHandle body) => Get(body).Category;
    public long GetUserData(BodyHandle body) => Get(body).UserData;
    public void SetUserData(BodyHandle body, long value) => Get(body).UserData = value;

    /// <summary>World-space bounds of a body's shape.</summary>
    public Rect GetBounds(BodyHandle body)
    {
        var a = ComputeAabb(Get(body));
        return Rect.FromMinMax(a.Min, a.Max);
    }

    public void Dispose()
    {
        _disposed = true;
    }
}

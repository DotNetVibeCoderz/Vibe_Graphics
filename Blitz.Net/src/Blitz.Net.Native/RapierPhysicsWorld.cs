using System.Numerics;
using System.Runtime.InteropServices;
using Blitz.Net.Mathematics;
using Blitz.Net.Native.Interop;
using Blitz.Net.Physics;

namespace Blitz.Net.Native;

/// <summary>
/// <see cref="IPhysicsWorld"/> backed by rapier2d (Rust) through the C ABI. Drop-in replacement for
/// <see cref="ManagedPhysicsWorld"/>: same handles, same queries, same events, so scene nodes and
/// <see cref="CharacterBody2D"/> work unchanged.
///
/// <para><b>Memory pool sharing.</b> After every step one FFI call writes the position, rotation and
/// velocities of <i>all</i> bodies into an unmanaged buffer owned by this object (6 floats per slot).
/// <see cref="GetPosition"/>, <see cref="GetRotation"/> and the velocity getters read that buffer, so syncing
/// thousands of nodes costs zero FFI calls. Body metadata (type, shape, layer, user data) is mirrored on
/// the managed side for the same reason.</para>
///
/// <para>Not thread-safe; use one world per thread. Rapier is deterministic for identical inputs on the same
/// build ("enhanced-determinism" feature).</para>
/// </summary>
public sealed unsafe class RapierPhysicsWorld : IPhysicsWorld
{
    private struct Meta
    {
        public int Generation;
        public bool Alive;
        public BodyType Type;
        public bool IsSensor;
        public PhysicsShape Shape;
        public float Density;
        public uint Category;
        public long UserData;
    }

    private readonly PhysicsWorldSafeHandle _world;
    private Meta[] _meta = new Meta[64];
    private int _bodyCount;
    private float* _xf;            // unmanaged transform pool: TransformStride floats per slot
    private int _xfCapacity;       // in slots
    private BnEvent[] _eventScratch = new BnEvent[256];
    private ContactEvent[] _begin = new ContactEvent[32], _end = new ContactEvent[32];
    private int _beginCount, _endCount;
    private BnHit[] _hitScratch = new BnHit[64];
    private ulong[] _handleScratch = new ulong[64];
    private BnContact[] _contactScratch = new BnContact[32];
    private float[] _pointScratch = new float[512 * 4];
    private Vector2 _gravity;
    private int _subSteps = 1, _iterations = 4;
    private bool _disposed;

    /// <param name="gravity">Default (0, 980).</param>
    /// <param name="unitsPerMeter">World units per meter; scales rapier's internal tolerances (100 suits a pixel world with gravity 980).</param>
    public RapierPhysicsWorld(Vector2? gravity = null, float unitsPerMeter = 100f)
    {
        BlitzNative.EnsureAvailable();
        _gravity = gravity ?? new Vector2(0, 980f);
        _world = NativeMethods.blitz_physics_world_create(_gravity.X, _gravity.Y, unitsPerMeter);
        if (_world.IsInvalid) throw new InvalidOperationException("blitz_physics_world_create failed.");
        EnsureXfCapacity(64);
    }

    /// <summary>Creates a Rapier world when the native library is available, otherwise a managed one.</summary>
    public static IPhysicsWorld CreateOrManaged(PhysicsSettings? managedSettings = null) =>
        BlitzNative.IsAvailable ? new RapierPhysicsWorld() : new ManagedPhysicsWorld(managedSettings);

    public string BackendName => "Rapier (native)";

    public Vector2 Gravity
    {
        get => _gravity;
        set { _gravity = value; Check(NativeMethods.blitz_physics_world_set_gravity(_world, value.X, value.Y)); }
    }

    public int SubSteps { get => _subSteps; set => _subSteps = Math.Clamp(value, 1, 64); }

    /// <summary>Rapier solver iterations (rapier's default is 4).</summary>
    public int VelocityIterations
    {
        get => _iterations;
        set { _iterations = Math.Max(1, value); Check(NativeMethods.blitz_physics_world_set_iterations(_world, _iterations)); }
    }

    public int BodyCount => _bodyCount;

    // ------------------------------------------------------------------ helpers

    private static void Check(int rc)
    {
        if (rc < 0) throw new InvalidOperationException($"blitz_native call failed with code {rc}.");
    }

    private void EnsureXfCapacity(int slots)
    {
        if (slots <= _xfCapacity) return;
        int cap = Math.Max(slots, Math.Max(64, _xfCapacity * 2));
        var size = (nuint)(cap * BnConst.TransformStride * sizeof(float));
        var p = (float*)NativeMemory.AlignedAlloc(size, 64);
        NativeMemory.Clear(p, size);
        if (_xf != null)
        {
            Buffer.MemoryCopy(_xf, p, (long)size, (long)_xfCapacity * BnConst.TransformStride * sizeof(float));
            NativeMemory.AlignedFree(_xf);
        }
        _xf = p;
        _xfCapacity = cap;
    }

    private ref Meta Get(BodyHandle h)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)h.Index >= (uint)_meta.Length || !_meta[h.Index].Alive || _meta[h.Index].Generation != h.Generation)
            throw new ArgumentException($"{h} is not a live body.", nameof(h));
        return ref _meta[h.Index];
    }

    private float* Slot(int index) => _xf + index * BnConst.TransformStride;

    public bool IsAlive(BodyHandle h) =>
        !_disposed && h.Generation != 0 && (uint)h.Index < (uint)_meta.Length && _meta[h.Index].Alive && _meta[h.Index].Generation == h.Generation;

    public void GetBodies(List<BodyHandle> result)
    {
        result.Clear();
        for (int i = 0; i < _meta.Length; i++)
            if (_meta[i].Alive) result.Add(new BodyHandle(i, _meta[i].Generation));
    }

    internal static BnShape ToNative(in PhysicsShape s)
    {
        var n = new BnShape { ShapeType = (uint)s.Type, Radius = s.Radius, HalfWidth = s.HalfExtents.X, HalfHeight = s.HalfExtents.Y };
        if (s.Type == ShapeType.Polygon)
        {
            n.VertexCount = (uint)s.VertexCount;
            for (int i = 0; i < s.VertexCount; i++)
            {
                var v = s.GetVertex(i);
                n.Vertices[i * 2] = v.X; n.Vertices[i * 2 + 1] = v.Y;
            }
        }
        return n;
    }

    private static BnFilter ToNative(in QueryFilter f) => new()
    {
        Exclude = f.Exclude.Packed,
        Mask = f.Mask,
        Flags = (f.IncludeSensors ? BnConst.FilterIncludeSensors : 0) | (f.OnlySensors ? BnConst.FilterOnlySensors : 0),
    };

    // ------------------------------------------------------------------ bodies

    public BodyHandle CreateBody(in BodyDef def)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (def.Shape.Type == ShapeType.Circle ? def.Shape.Radius <= 0 : def.Shape.VertexCount < 3)
            throw new ArgumentException("BodyDef.Shape is not initialised; use PhysicsShape.Circle/Box/Polygon.", nameof(def));
        var desc = new BnBodyDesc
        {
            BodyType = (uint)def.Type,
            Flags = (def.FixedRotation ? BnConst.FlagFixedRotation : 0) | (def.IsSensor ? BnConst.FlagSensor : 0) | (def.IsBullet ? BnConst.FlagBullet : 0),
            X = def.Position.X, Y = def.Position.Y, Rotation = def.Rotation,
            Vx = def.LinearVelocity.X, Vy = def.LinearVelocity.Y, AngularVelocity = def.AngularVelocity,
            Density = def.Density, Friction = def.Friction, Restitution = def.Restitution,
            GravityScale = def.GravityScale, LinearDamping = def.LinearDamping, AngularDamping = def.AngularDamping,
            Category = def.CategoryBits, Mask = def.MaskBits,
            Shape = ToNative(def.Shape),
        };
        ulong packed = NativeMethods.blitz_physics_body_create(_world, &desc);
        if (packed == 0) throw new ArgumentException("The native world rejected the body definition.", nameof(def));
        var h = BodyHandle.FromPacked(packed);
        if (h.Index >= _meta.Length) Array.Resize(ref _meta, Math.Max(h.Index + 1, _meta.Length * 2));
        _meta[h.Index] = new Meta
        {
            Generation = h.Generation, Alive = true, Type = def.Type, IsSensor = def.IsSensor, Shape = def.Shape,
            Density = def.Density, Category = def.CategoryBits, UserData = def.UserData,
        };
        EnsureXfCapacity(h.Index + 1);
        var s = Slot(h.Index);
        s[0] = def.Position.X; s[1] = def.Position.Y; s[2] = def.Rotation;
        bool moving = def.Type != BodyType.Static;
        s[3] = moving ? def.LinearVelocity.X : 0; s[4] = moving ? def.LinearVelocity.Y : 0; s[5] = moving && !def.FixedRotation ? def.AngularVelocity : 0;
        _bodyCount++;
        return h;
    }

    public void DestroyBody(BodyHandle body)
    {
        if (!IsAlive(body)) return;
        NativeMethods.blitz_physics_body_destroy(_world, body.Packed);
        _meta[body.Index].Alive = false;
        _bodyCount--;
    }

    public BodyType GetBodyType(BodyHandle body) => Get(body).Type;

    public void SetBodyType(BodyHandle body, BodyType type)
    {
        ref var m = ref Get(body);
        Check(NativeMethods.blitz_physics_body_set_param(_world, body.Packed, BnConst.ParamBodyType, (float)type));
        m.Type = type;
    }

    public PhysicsShape GetShape(BodyHandle body) => Get(body).Shape;
    public bool IsSensor(BodyHandle body) => Get(body).IsSensor;

    public void SetSensor(BodyHandle body, bool sensor)
    {
        ref var m = ref Get(body);
        Check(NativeMethods.blitz_physics_body_set_param(_world, body.Packed, BnConst.ParamSensor, sensor ? 1 : 0));
        m.IsSensor = sensor;
    }

    public Vector2 GetPosition(BodyHandle body) { Get(body); var s = Slot(body.Index); return new Vector2(s[0], s[1]); }
    public float GetRotation(BodyHandle body) { Get(body); return Slot(body.Index)[2]; }
    public Vector2 GetLinearVelocity(BodyHandle body) { Get(body); var s = Slot(body.Index); return new Vector2(s[3], s[4]); }
    public float GetAngularVelocity(BodyHandle body) { Get(body); return Slot(body.Index)[5]; }

    public void SetTransform(BodyHandle body, Vector2 position, float rotation)
    {
        Get(body);
        Check(NativeMethods.blitz_physics_body_set_transform(_world, body.Packed, position.X, position.Y, rotation));
        var s = Slot(body.Index);
        s[0] = position.X; s[1] = position.Y; s[2] = rotation;
    }

    public void SetLinearVelocity(BodyHandle body, Vector2 velocity)
    {
        ref var m = ref Get(body);
        if (m.Type == BodyType.Static) return;
        var s = Slot(body.Index);
        Check(NativeMethods.blitz_physics_body_set_velocity(_world, body.Packed, velocity.X, velocity.Y, s[5]));
        s[3] = velocity.X; s[4] = velocity.Y;
    }

    public void SetAngularVelocity(BodyHandle body, float omega)
    {
        ref var m = ref Get(body);
        if (m.Type == BodyType.Static) return;
        var s = Slot(body.Index);
        Check(NativeMethods.blitz_physics_body_set_velocity(_world, body.Packed, s[3], s[4], omega));
        s[5] = omega;
    }

    /// <summary>Mass = density × area (the same formula rapier uses for a single collider).</summary>
    public float GetMass(BodyHandle body)
    {
        ref var m = ref Get(body);
        return m.Type == BodyType.Dynamic ? m.Density * m.Shape.Area : 0;
    }

    private void Apply(BodyHandle body, int kind, Vector2 v, Vector2 point, bool atPoint)
    {
        ref var m = ref Get(body);
        if (m.Type != BodyType.Dynamic) return;
        Check(NativeMethods.blitz_physics_body_apply(_world, body.Packed, kind, v.X, v.Y, point.X, point.Y, atPoint ? 1 : 0));
        if (kind == 1)
        {
            // Impulses change velocity immediately: refresh the cached velocities for this body.
            float mass = GetMass(body);
            if (mass > 0 && !atPoint)
            {
                var s = Slot(body.Index);
                s[3] += v.X / mass; s[4] += v.Y / mass;
            }
            else RefreshTransforms();
        }
    }

    public void ApplyForce(BodyHandle body, Vector2 force) => Apply(body, 0, force, default, false);
    public void ApplyForce(BodyHandle body, Vector2 force, Vector2 worldPoint) => Apply(body, 0, force, worldPoint, true);
    public void ApplyImpulse(BodyHandle body, Vector2 impulse) => Apply(body, 1, impulse, default, false);
    public void ApplyImpulse(BodyHandle body, Vector2 impulse, Vector2 worldPoint) => Apply(body, 1, impulse, worldPoint, true);

    public void ApplyTorque(BodyHandle body, float torque)
    {
        if (Get(body).Type != BodyType.Dynamic) return;
        Check(NativeMethods.blitz_physics_body_apply_torque(_world, body.Packed, 0, torque));
    }

    public void ApplyAngularImpulse(BodyHandle body, float impulse)
    {
        if (Get(body).Type != BodyType.Dynamic) return;
        Check(NativeMethods.blitz_physics_body_apply_torque(_world, body.Packed, 1, impulse));
        RefreshTransforms();
    }

    private void SetParam(BodyHandle body, uint param, float value)
    {
        Get(body);
        Check(NativeMethods.blitz_physics_body_set_param(_world, body.Packed, param, value));
    }

    public void SetGravityScale(BodyHandle body, float scale) => SetParam(body, BnConst.ParamGravityScale, scale);
    public void SetLinearDamping(BodyHandle body, float damping) => SetParam(body, BnConst.ParamLinearDamping, damping);
    public void SetFriction(BodyHandle body, float friction) => SetParam(body, BnConst.ParamFriction, friction);
    public void SetRestitution(BodyHandle body, float restitution) => SetParam(body, BnConst.ParamRestitution, restitution);
    public void SetFixedRotation(BodyHandle body, bool fixedRotation) => SetParam(body, BnConst.ParamFixedRotation, fixedRotation ? 1 : 0);

    public void SetCollisionFilter(BodyHandle body, uint category, uint mask)
    {
        ref var m = ref Get(body);
        Check(NativeMethods.blitz_physics_body_set_filter(_world, body.Packed, category, mask));
        m.Category = category;
    }

    public uint GetCollisionCategory(BodyHandle body) => Get(body).Category;
    public long GetUserData(BodyHandle body) => Get(body).UserData;
    public void SetUserData(BodyHandle body, long value) => Get(body).UserData = value;

    // ------------------------------------------------------------------ joints

    public JointHandle CreateDistanceJoint(BodyHandle a, BodyHandle b, Vector2 anchorA, Vector2 anchorB, float length = 0, float frequencyHz = 0, float dampingRatio = 0)
    {
        Get(a); Get(b);
        ulong j = NativeMethods.blitz_physics_joint_create_distance(_world, a.Packed, b.Packed, anchorA.X, anchorA.Y, anchorB.X, anchorB.Y, length, frequencyHz, dampingRatio);
        if (j == 0) throw new InvalidOperationException("Native distance joint creation failed.");
        return JointHandle.FromPacked(j);
    }

    public JointHandle CreateRevoluteJoint(BodyHandle a, BodyHandle b, Vector2 worldAnchor)
    {
        Get(a); Get(b);
        if (a == b) throw new ArgumentException("A joint needs two different bodies.");
        ulong j = NativeMethods.blitz_physics_joint_create_revolute(_world, a.Packed, b.Packed, worldAnchor.X, worldAnchor.Y);
        if (j == 0) throw new InvalidOperationException("Native revolute joint creation failed.");
        return JointHandle.FromPacked(j);
    }

    public void DestroyJoint(JointHandle joint)
    {
        if (_disposed || !joint.IsValid) return;
        NativeMethods.blitz_physics_joint_destroy(_world, joint.Packed); // stale handles return an error code: ignored
    }

    // ------------------------------------------------------------------ simulation

    public void Step(float dt)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _beginCount = _endCount = 0;
        if (!(dt > 0)) return;
        Check(NativeMethods.blitz_physics_world_step(_world, dt, _subSteps));
        RefreshTransforms();
        DrainEvents();
    }

    /// <summary>One FFI call: the native world writes every body's state into the shared transform pool.</summary>
    private void RefreshTransforms()
    {
        int slots = NativeMethods.blitz_physics_read_transforms(_world, _xf, _xfCapacity);
        Check(slots);
        if (slots > _xfCapacity)
        {
            EnsureXfCapacity(slots);
            Check(NativeMethods.blitz_physics_read_transforms(_world, _xf, _xfCapacity));
        }
    }

    private void DrainEvents()
    {
        while (true)
        {
            int n;
            fixed (BnEvent* p = _eventScratch) n = NativeMethods.blitz_physics_drain_events(_world, p, _eventScratch.Length);
            Check(n);
            for (int i = 0; i < n; i++)
            {
                ref var e = ref _eventScratch[i];
                var ce = new ContactEvent(BodyHandle.FromPacked(e.A), BodyHandle.FromPacked(e.B), e.Sensor != 0);
                if (e.Kind == 1)
                {
                    if (_beginCount == _begin.Length) Array.Resize(ref _begin, _begin.Length * 2);
                    _begin[_beginCount++] = ce;
                }
                else
                {
                    if (_endCount == _end.Length) Array.Resize(ref _end, _end.Length * 2);
                    _end[_endCount++] = ce;
                }
            }
            if (n < _eventScratch.Length) break;
        }
    }

    public ReadOnlySpan<ContactEvent> ContactBeginEvents => _begin.AsSpan(0, _beginCount);
    public ReadOnlySpan<ContactEvent> ContactEndEvents => _end.AsSpan(0, _endCount);

    // ------------------------------------------------------------------ queries

    public bool RayCast(Vector2 origin, Vector2 translation, out RayHit hit, in QueryFilter filter = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var f = ToNative(filter);
        BnHit h;
        int rc = NativeMethods.blitz_physics_raycast(_world, origin.X, origin.Y, translation.X, translation.Y, &f, &h);
        Check(rc);
        hit = rc == 1 ? new RayHit { Body = BodyHandle.FromPacked(h.Body), Point = new(h.X, h.Y), Normal = new(h.Nx, h.Ny), Fraction = h.Fraction } : default;
        return rc == 1;
    }

    public int RayCastAll(Vector2 origin, Vector2 translation, Span<RayHit> results, in QueryFilter filter = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_hitScratch.Length < results.Length) _hitScratch = new BnHit[results.Length];
        var f = ToNative(filter);
        int n;
        fixed (BnHit* p = _hitScratch)
            n = NativeMethods.blitz_physics_raycast_all(_world, origin.X, origin.Y, translation.X, translation.Y, &f, p, results.Length);
        Check(n);
        for (int i = 0; i < n; i++)
        {
            ref var h = ref _hitScratch[i];
            results[i] = new RayHit { Body = BodyHandle.FromPacked(h.Body), Point = new(h.X, h.Y), Normal = new(h.Nx, h.Ny), Fraction = h.Fraction };
        }
        return n;
    }

    public bool ShapeCast(in PhysicsShape shape, Vector2 position, float rotation, Vector2 translation, out ShapeHit hit, in QueryFilter filter = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var s = ToNative(shape);
        var f = ToNative(filter);
        BnHit h;
        int rc = NativeMethods.blitz_physics_shapecast(_world, &s, position.X, position.Y, rotation, translation.X, translation.Y, &f, &h);
        Check(rc);
        hit = rc == 1 ? new ShapeHit { Body = BodyHandle.FromPacked(h.Body), Point = new(h.X, h.Y), Normal = new(h.Nx, h.Ny), Fraction = h.Fraction } : default;
        return rc == 1;
    }

    public int OverlapShape(in PhysicsShape shape, Vector2 position, float rotation, Span<BodyHandle> results, in QueryFilter filter = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_handleScratch.Length < results.Length) _handleScratch = new ulong[results.Length];
        var s = ToNative(shape);
        var f = ToNative(filter);
        int n;
        fixed (ulong* p = _handleScratch) n = NativeMethods.blitz_physics_overlap_shape(_world, &s, position.X, position.Y, rotation, &f, p, results.Length);
        Check(n);
        for (int i = 0; i < n; i++) results[i] = BodyHandle.FromPacked(_handleScratch[i]);
        return n;
    }

    public int OverlapCircle(Vector2 center, float radius, Span<BodyHandle> results, in QueryFilter filter = default) =>
        OverlapShape(PhysicsShape.Circle(radius), center, 0, results, filter);

    public int OverlapAabb(Rect area, Span<BodyHandle> results, in QueryFilter filter = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_handleScratch.Length < results.Length) _handleScratch = new ulong[results.Length];
        var f = ToNative(filter);
        int n;
        fixed (ulong* p = _handleScratch) n = NativeMethods.blitz_physics_overlap_aabb(_world, area.Left, area.Top, area.Right, area.Bottom, &f, p, results.Length);
        Check(n);
        for (int i = 0; i < n; i++) results[i] = BodyHandle.FromPacked(_handleScratch[i]);
        return n;
    }

    public int CollideShape(in PhysicsShape shape, Vector2 position, float rotation, Span<ShapeContact> results, in QueryFilter filter = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_contactScratch.Length < results.Length) _contactScratch = new BnContact[results.Length];
        var s = ToNative(shape);
        var f = ToNative(filter);
        int n;
        fixed (BnContact* p = _contactScratch) n = NativeMethods.blitz_physics_collide_shape(_world, &s, position.X, position.Y, rotation, &f, p, results.Length);
        Check(n);
        for (int i = 0; i < n; i++)
        {
            ref var c = ref _contactScratch[i];
            results[i] = new ShapeContact { Body = BodyHandle.FromPacked(c.Body), Normal = new(c.Nx, c.Ny), Depth = c.Depth, Point = new(c.X, c.Y) };
        }
        return n;
    }

    public int GetContactPoints(Span<ContactPoint> results)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int cap = Math.Min(results.Length, _pointScratch.Length / 4);
        int n;
        fixed (float* p = _pointScratch) n = NativeMethods.blitz_physics_read_contact_points(_world, p, cap);
        Check(n);
        for (int i = 0; i < n; i++)
            results[i] = new ContactPoint { Point = new(_pointScratch[i * 4], _pointScratch[i * 4 + 1]), Normal = new(_pointScratch[i * 4 + 2], _pointScratch[i * 4 + 3]) };
        return n;
    }

    // ------------------------------------------------------------------ lifetime

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _world.Dispose();
        if (_xf != null) { NativeMemory.AlignedFree(_xf); _xf = null; }
        _xfCapacity = 0;
        GC.SuppressFinalize(this);
    }

    ~RapierPhysicsWorld()
    {
        if (_xf != null) NativeMemory.AlignedFree(_xf);
    }
}

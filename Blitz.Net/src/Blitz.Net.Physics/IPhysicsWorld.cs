using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Physics;

/// <summary>
/// The backend-neutral 2D physics API. Implemented by <see cref="ManagedPhysicsWorld"/> (pure C#,
/// deterministic, runs everywhere including WebAssembly) and by <c>Blitz.Net.Native.RapierPhysicsWorld</c>
/// (Rust rapier2d through a C ABI). Game code and the scene nodes only talk to this interface, so the
/// backend can be swapped with one line.
///
/// Conventions: world units are pixels, Y points down (gravity is positive Y), angles are radians.
/// Each body has exactly one shape. Bodies and joints are addressed by small value-type handles.
/// All query methods write into caller-provided spans and never allocate.
/// </summary>
public interface IPhysicsWorld : IDisposable
{
    /// <summary>Human-readable backend name ("Managed", "Rapier (native)").</summary>
    string BackendName { get; }

    /// <summary>Gravity acceleration in world units/s². Default (0, 980).</summary>
    Vector2 Gravity { get; set; }

    /// <summary>Each <see cref="Step"/> is split into this many equal sub-steps (more = stiffer, costlier). Default 1.</summary>
    int SubSteps { get; set; }

    /// <summary>Constraint solver iterations per (sub-)step.</summary>
    int VelocityIterations { get; set; }

    /// <summary>Number of live bodies.</summary>
    int BodyCount { get; }

    // ------------------------------------------------------------------ bodies

    BodyHandle CreateBody(in BodyDef def);
    /// <summary>Destroys the body and any joint attached to it. Stale handles are ignored.</summary>
    void DestroyBody(BodyHandle body);
    bool IsAlive(BodyHandle body);
    /// <summary>Clears <paramref name="result"/> and fills it with every live body (reuse the list to avoid allocations).</summary>
    void GetBodies(List<BodyHandle> result);

    BodyType GetBodyType(BodyHandle body);
    void SetBodyType(BodyHandle body, BodyType type);
    PhysicsShape GetShape(BodyHandle body);
    bool IsSensor(BodyHandle body);
    void SetSensor(BodyHandle body, bool sensor);

    Vector2 GetPosition(BodyHandle body);
    float GetRotation(BodyHandle body);
    /// <summary>Teleports the body. Contacts are re-evaluated on the next step.</summary>
    void SetTransform(BodyHandle body, Vector2 position, float rotation);

    Vector2 GetLinearVelocity(BodyHandle body);
    void SetLinearVelocity(BodyHandle body, Vector2 velocity);
    float GetAngularVelocity(BodyHandle body);
    void SetAngularVelocity(BodyHandle body, float omega);

    /// <summary>Mass of a dynamic body (0 for static and kinematic bodies).</summary>
    float GetMass(BodyHandle body);

    /// <summary>Adds a force at the centre of mass, applied during the next step.</summary>
    void ApplyForce(BodyHandle body, Vector2 force);
    /// <summary>Adds a force at a world point (also produces torque).</summary>
    void ApplyForce(BodyHandle body, Vector2 force, Vector2 worldPoint);
    /// <summary>Changes velocity immediately by impulse / mass.</summary>
    void ApplyImpulse(BodyHandle body, Vector2 impulse);
    void ApplyImpulse(BodyHandle body, Vector2 impulse, Vector2 worldPoint);
    void ApplyTorque(BodyHandle body, float torque);
    void ApplyAngularImpulse(BodyHandle body, float impulse);

    void SetGravityScale(BodyHandle body, float scale);
    void SetLinearDamping(BodyHandle body, float damping);
    void SetFriction(BodyHandle body, float friction);
    void SetRestitution(BodyHandle body, float restitution);
    void SetFixedRotation(BodyHandle body, bool fixedRotation);
    /// <summary>Changes the collision layer (<paramref name="category"/>) and mask bits.</summary>
    void SetCollisionFilter(BodyHandle body, uint category, uint mask);
    uint GetCollisionCategory(BodyHandle body);

    long GetUserData(BodyHandle body);
    void SetUserData(BodyHandle body, long value);

    // ------------------------------------------------------------------ joints

    /// <summary>
    /// Keeps two anchor points (world space at creation) at a fixed distance. <paramref name="length"/> ≤ 0
    /// uses the current distance. With <paramref name="frequencyHz"/> &gt; 0 the joint becomes a spring
    /// oscillating at that frequency with the given damping ratio (1 = critical); both backends
    /// interpret these the same way, independent of mass.
    /// </summary>
    JointHandle CreateDistanceJoint(BodyHandle a, BodyHandle b, Vector2 anchorA, Vector2 anchorB, float length = 0, float frequencyHz = 0, float dampingRatio = 0);

    /// <summary>Pins two bodies together at a world point; they rotate freely around it and do not collide with each other.</summary>
    JointHandle CreateRevoluteJoint(BodyHandle a, BodyHandle b, Vector2 worldAnchor);

    void DestroyJoint(JointHandle joint);

    // ------------------------------------------------------------------ simulation

    /// <summary>
    /// Advances the simulation by <paramref name="dt"/> seconds (split into <see cref="SubSteps"/>).
    /// Contact events of the previous step are cleared first.
    /// </summary>
    void Step(float dt);

    /// <summary>Bodies that started touching during the last <see cref="Step"/>.</summary>
    ReadOnlySpan<ContactEvent> ContactBeginEvents { get; }
    /// <summary>Bodies that stopped touching during the last <see cref="Step"/> (or were destroyed while touching).</summary>
    ReadOnlySpan<ContactEvent> ContactEndEvents { get; }

    // ------------------------------------------------------------------ queries

    /// <summary>Closest hit along the segment <paramref name="origin"/> → origin + <paramref name="translation"/>. Rays starting inside a shape do not hit it.</summary>
    bool RayCast(Vector2 origin, Vector2 translation, out RayHit hit, in QueryFilter filter = default);

    /// <summary>All hits along the segment, sorted by distance. Returns how many were written.</summary>
    int RayCastAll(Vector2 origin, Vector2 translation, Span<RayHit> results, in QueryFilter filter = default);

    /// <summary>
    /// Sweeps <paramref name="shape"/> from <paramref name="position"/> along <paramref name="translation"/>
    /// and reports the first body hit. Bodies already overlapping at the start are ignored when the motion
    /// separates from them (so a character resting on the floor can still walk), and reported at fraction 0
    /// when the motion goes deeper.
    /// </summary>
    bool ShapeCast(in PhysicsShape shape, Vector2 position, float rotation, Vector2 translation, out ShapeHit hit, in QueryFilter filter = default);

    /// <summary>Bodies overlapping a circle.</summary>
    int OverlapCircle(Vector2 center, float radius, Span<BodyHandle> results, in QueryFilter filter = default);
    /// <summary>Bodies whose bounding box overlaps <paramref name="area"/>.</summary>
    int OverlapAabb(Rect area, Span<BodyHandle> results, in QueryFilter filter = default);
    /// <summary>Bodies overlapping an arbitrary shape.</summary>
    int OverlapShape(in PhysicsShape shape, Vector2 position, float rotation, Span<BodyHandle> results, in QueryFilter filter = default);

    /// <summary>
    /// Penetration query: for each body the shape overlaps, the push-out normal and depth. Character
    /// controllers use this to recover from overlaps.
    /// </summary>
    int CollideShape(in PhysicsShape shape, Vector2 position, float rotation, Span<ShapeContact> results, in QueryFilter filter = default);

    /// <summary>Current contact points (for debug drawing). Returns how many were written.</summary>
    int GetContactPoints(Span<ContactPoint> results);
}

/// <summary>Convenience helpers shared by every backend.</summary>
public static class PhysicsWorldExtensions
{
    /// <summary>
    /// Adds one static box per rectangle — the bridge from tilemaps, which pass their merged solid
    /// rectangles. Returns the created handles (append to <paramref name="handles"/> when given).
    /// </summary>
    public static List<BodyHandle> AddStaticRects(this IPhysicsWorld world, IEnumerable<Rect> rects, float friction = 0.4f,
        uint category = 1, uint mask = uint.MaxValue, List<BodyHandle>? handles = null)
    {
        handles ??= [];
        foreach (var r in rects)
        {
            if (r.Width <= 0 || r.Height <= 0) continue;
            var def = BodyDef.Static(PhysicsShape.Box(r.Width * 0.5f, r.Height * 0.5f), r.Center);
            def.Friction = friction; def.CategoryBits = category; def.MaskBits = mask;
            handles.Add(world.CreateBody(def));
        }
        return handles;
    }

    /// <summary>Span overload of <see cref="AddStaticRects(IPhysicsWorld, IEnumerable{Rect}, float, uint, uint, List{BodyHandle}?)"/>.</summary>
    public static int AddStaticRects(this IPhysicsWorld world, ReadOnlySpan<Rect> rects, Span<BodyHandle> handles, float friction = 0.4f, uint category = 1, uint mask = uint.MaxValue)
    {
        int n = 0;
        foreach (var r in rects)
        {
            if (r.Width <= 0 || r.Height <= 0) continue;
            var def = BodyDef.Static(PhysicsShape.Box(r.Width * 0.5f, r.Height * 0.5f), r.Center);
            def.Friction = friction; def.CategoryBits = category; def.MaskBits = mask;
            var h = world.CreateBody(def);
            if (n < handles.Length) handles[n] = h;
            n++;
        }
        return n;
    }

    /// <summary>Destroys every body in <paramref name="handles"/> and clears the list.</summary>
    public static void DestroyBodies(this IPhysicsWorld world, List<BodyHandle> handles)
    {
        foreach (var h in handles) world.DestroyBody(h);
        handles.Clear();
    }

    /// <summary>Raycast from a point in a direction for a distance.</summary>
    public static bool RayCast(this IPhysicsWorld world, Vector2 origin, Vector2 direction, float distance, out RayHit hit, in QueryFilter filter = default) =>
        world.RayCast(origin, Vector2.Normalize(direction) * distance, out hit, filter);
}

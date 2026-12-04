using System.Numerics;
using System.Runtime.CompilerServices;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Physics;

/// <summary>How a body takes part in the simulation.</summary>
public enum BodyType : byte
{
    /// <summary>Never moves; infinite mass. Floors, walls, tilemap collision.</summary>
    Static = 0,
    /// <summary>Fully simulated: gravity, forces, contacts.</summary>
    Dynamic = 1,
    /// <summary>Moved by code (<see cref="IPhysicsWorld.SetTransform"/> or velocity); pushes dynamic bodies, is not pushed back.</summary>
    Kinematic = 2,
}

/// <summary>Collision shape kind.</summary>
public enum ShapeType : byte
{
    Circle = 0,
    /// <summary>Rectangle given by half extents; rotates with its body.</summary>
    Box = 1,
    /// <summary>Convex polygon with up to <see cref="PhysicsShape.MaxVertices"/> vertices.</summary>
    Polygon = 2,
}

/// <summary>Fixed-size inline vertex storage so <see cref="PhysicsShape"/> stays a plain struct (no heap array per body).</summary>
[InlineArray(PhysicsShape.MaxVertices)]
public struct ShapeVertices
{
    private Vector2 _element0;
}

/// <summary>
/// A collision shape in body-local space. Circles are centred on the body origin; boxes and polygons
/// are stored as convex polygons (counter-clockwise in the mathematical sense) with precomputed edge
/// normals, which is what the narrow phase works with. Value type: copying it is cheap and allocation-free.
/// </summary>
public struct PhysicsShape
{
    /// <summary>Maximum polygon vertex count (same limit as Box2D).</summary>
    public const int MaxVertices = 8;

    private ShapeVertices _vertices;
    private ShapeVertices _normals;

    /// <summary>Shape kind.</summary>
    public ShapeType Type { readonly get; private set; }
    /// <summary>Circle radius (0 for polygons).</summary>
    public float Radius { readonly get; private set; }
    /// <summary>Half extents for boxes; for polygons the half size of their local bounds.</summary>
    public Vector2 HalfExtents { readonly get; private set; }
    /// <summary>Number of polygon vertices (0 for circles, 4 for boxes).</summary>
    public int VertexCount { readonly get; private set; }

    /// <summary>Local-space vertex <paramref name="i"/> (boxes and polygons).</summary>
    public readonly Vector2 GetVertex(int i) => _vertices[i];
    /// <summary>Outward normal of the edge from vertex i to vertex i+1.</summary>
    public readonly Vector2 GetNormal(int i) => _normals[i];

    /// <summary>A circle of the given radius centred on the body origin.</summary>
    public static PhysicsShape Circle(float radius)
    {
        if (!(radius > 0)) throw new ArgumentOutOfRangeException(nameof(radius), "Radius must be positive.");
        return new PhysicsShape { Type = ShapeType.Circle, Radius = radius, HalfExtents = new Vector2(radius) };
    }

    /// <summary>A box with the given half width and half height, centred on the body origin.</summary>
    public static PhysicsShape Box(float halfWidth, float halfHeight)
    {
        if (!(halfWidth > 0) || !(halfHeight > 0)) throw new ArgumentOutOfRangeException(nameof(halfWidth), "Half extents must be positive.");
        var s = new PhysicsShape { Type = ShapeType.Box, HalfExtents = new Vector2(halfWidth, halfHeight), VertexCount = 4 };
        s._vertices[0] = new Vector2(-halfWidth, -halfHeight);
        s._vertices[1] = new Vector2(halfWidth, -halfHeight);
        s._vertices[2] = new Vector2(halfWidth, halfHeight);
        s._vertices[3] = new Vector2(-halfWidth, halfHeight);
        s._normals[0] = new Vector2(0, -1);
        s._normals[1] = new Vector2(1, 0);
        s._normals[2] = new Vector2(0, 1);
        s._normals[3] = new Vector2(-1, 0);
        return s;
    }

    /// <summary>A box from its full size.</summary>
    public static PhysicsShape Box(Vector2 size) => Box(size.X * 0.5f, size.Y * 0.5f);

    /// <summary>
    /// A convex polygon. The convex hull of <paramref name="points"/> is used, so order and winding do
    /// not matter; between 3 and <see cref="MaxVertices"/> hull vertices are allowed. Points are in
    /// body-local space (the body origin need not be the centroid).
    /// </summary>
    public static PhysicsShape Polygon(ReadOnlySpan<Vector2> points)
    {
        Span<Vector2> hull = points.Length <= 32 ? stackalloc Vector2[points.Length * 2 + 2] : new Vector2[points.Length * 2 + 2];
        int n = Geometry.ConvexHull(points, hull);
        if (n < 3) throw new ArgumentException("A polygon needs at least 3 non-collinear points.", nameof(points));
        if (n > MaxVertices) throw new ArgumentException($"A polygon can have at most {MaxVertices} hull vertices.", nameof(points));
        var s = new PhysicsShape { Type = ShapeType.Polygon, VertexCount = n };
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < n; i++)
        {
            s._vertices[i] = hull[i];
            min = Vector2.Min(min, hull[i]); max = Vector2.Max(max, hull[i]);
        }
        for (int i = 0; i < n; i++)
        {
            var e = hull[i + 1 < n ? i + 1 : 0] - hull[i];
            s._normals[i] = Vector2.Normalize(new Vector2(e.Y, -e.X));
        }
        s.HalfExtents = (max - min) * 0.5f;
        return s;
    }

    /// <summary>World-space bounds of the shape placed at <paramref name="position"/> with <paramref name="rotation"/>.</summary>
    public readonly Rect ComputeBounds(Vector2 position, float rotation)
    {
        if (Type == ShapeType.Circle) return new Rect(position.X - Radius, position.Y - Radius, Radius * 2, Radius * 2);
        float c = MathF.Cos(rotation), s = MathF.Sin(rotation);
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        for (int i = 0; i < VertexCount; i++)
        {
            var v = _vertices[i];
            var w = new Vector2(c * v.X - s * v.Y + position.X, s * v.X + c * v.Y + position.Y);
            min = Vector2.Min(min, w); max = Vector2.Max(max, w);
        }
        return Rect.FromMinMax(min, max);
    }

    /// <summary>Area of the shape in square world units.</summary>
    public readonly float Area
    {
        get
        {
            if (Type == ShapeType.Circle) return MathF.PI * Radius * Radius;
            float a = 0;
            for (int i = 0; i < VertexCount; i++)
            {
                var p = _vertices[i]; var q = _vertices[i + 1 < VertexCount ? i + 1 : 0];
                a += p.X * q.Y - p.Y * q.X;
            }
            return a * 0.5f;
        }
    }

    public override readonly string ToString() => Type switch
    {
        ShapeType.Circle => $"Circle(r={Radius})",
        ShapeType.Box => $"Box({HalfExtents.X * 2}x{HalfExtents.Y * 2})",
        _ => $"Polygon({VertexCount})",
    };
}

/// <summary>
/// Handle to a body inside an <see cref="IPhysicsWorld"/>. A small value type (index + generation), so
/// no object is allocated per body and stale handles of destroyed bodies are detected.
/// </summary>
public readonly record struct BodyHandle(int Index, int Generation)
{
    /// <summary>The "no body" handle.</summary>
    public static readonly BodyHandle None = default;
    /// <summary>True for handles that were ever returned by CreateBody (it may still have been destroyed since).</summary>
    public bool IsValid => Generation != 0;
    /// <summary>Packs the handle into 64 bits (generation in the high half), the form used across FFI.</summary>
    public ulong Packed => ((ulong)(uint)Generation << 32) | (uint)Index;
    /// <summary>Inverse of <see cref="Packed"/>.</summary>
    public static BodyHandle FromPacked(ulong v) => new((int)(uint)v, (int)(uint)(v >> 32));
    public override string ToString() => IsValid ? $"Body#{Index}.{Generation}" : "Body#None";
}

/// <summary>Handle to a joint. See <see cref="BodyHandle"/>.</summary>
public readonly record struct JointHandle(int Index, int Generation)
{
    public static readonly JointHandle None = default;
    public bool IsValid => Generation != 0;
    public ulong Packed => ((ulong)(uint)Generation << 32) | (uint)Index;
    public static JointHandle FromPacked(ulong v) => new((int)(uint)v, (int)(uint)(v >> 32));
}

/// <summary>Everything needed to create a body. Start from <see cref="Dynamic"/>, <see cref="Static"/> or <see cref="Kinematic"/>.</summary>
public struct BodyDef
{
    public BodyType Type;
    public PhysicsShape Shape;
    public Vector2 Position;
    /// <summary>Rotation in radians (clockwise on screen, since Y points down).</summary>
    public float Rotation;
    public Vector2 LinearVelocity;
    public float AngularVelocity;
    /// <summary>Mass per square world unit. Mass = density × area.</summary>
    public float Density = 1f;
    /// <summary>Coulomb friction coefficient; pairs combine with the geometric mean.</summary>
    public float Friction = 0.4f;
    /// <summary>Bounciness 0..1; pairs use the maximum.</summary>
    public float Restitution;
    public float GravityScale = 1f;
    /// <summary>Velocity damping per second (v *= 1 / (1 + dt·damping)).</summary>
    public float LinearDamping;
    public float AngularDamping;
    /// <summary>Prevents rotation (infinite inertia) — typical for characters.</summary>
    public bool FixedRotation;
    /// <summary>Sensors detect overlaps (events) but never produce a collision response.</summary>
    public bool IsSensor;
    /// <summary>Hint for fast bodies; the Rapier backend enables CCD. The managed solver ignores it.</summary>
    public bool IsBullet;
    /// <summary>Layers this body is on (bit set).</summary>
    public uint CategoryBits = 1;
    /// <summary>Layers this body collides with (bit set). Both directions must agree for a pair to collide.</summary>
    public uint MaskBits = uint.MaxValue;
    /// <summary>Free value for the game (entity id, node index...).</summary>
    public long UserData;

    public BodyDef() { }

    public static BodyDef Dynamic(in PhysicsShape shape, Vector2 position, float rotation = 0) =>
        new() { Type = BodyType.Dynamic, Shape = shape, Position = position, Rotation = rotation };

    public static BodyDef Static(in PhysicsShape shape, Vector2 position, float rotation = 0) =>
        new() { Type = BodyType.Static, Shape = shape, Position = position, Rotation = rotation };

    public static BodyDef Kinematic(in PhysicsShape shape, Vector2 position, float rotation = 0) =>
        new() { Type = BodyType.Kinematic, Shape = shape, Position = position, Rotation = rotation };
}

/// <summary>
/// Filters scene queries. The default value matches every non-sensor body. <see cref="Mask"/> is tested
/// one way against each body's category bits.
/// </summary>
public struct QueryFilter
{
    private uint _notMask; // stored inverted so default(QueryFilter) means "all layers"

    /// <summary>Category bits a body must share with this mask to be reported. Default: all.</summary>
    public uint Mask { readonly get => ~_notMask; set => _notMask = ~value; }
    /// <summary>A body to ignore (typically the querying body itself).</summary>
    public BodyHandle Exclude;
    /// <summary>Also report sensors.</summary>
    public bool IncludeSensors;
    /// <summary>Report only sensors.</summary>
    public bool OnlySensors;

    public static QueryFilter Default => default;

    public QueryFilter(uint mask, BodyHandle exclude = default, bool includeSensors = false)
    {
        _notMask = ~mask; Exclude = exclude; IncludeSensors = includeSensors; OnlySensors = false;
    }

    internal readonly bool Accepts(BodyHandle h, uint category, bool isSensor)
    {
        if (h == Exclude) return false;
        if ((category & Mask) == 0) return false;
        if (OnlySensors) return isSensor;
        return !isSensor || IncludeSensors;
    }
}

/// <summary>A ray hit.</summary>
public struct RayHit
{
    public BodyHandle Body;
    public Vector2 Point;
    /// <summary>Surface normal at the hit point, pointing out of the hit body.</summary>
    public Vector2 Normal;
    /// <summary>Position along the ray translation, 0..1.</summary>
    public float Fraction;
}

/// <summary>Result of a shape cast (sweep).</summary>
public struct ShapeHit
{
    public BodyHandle Body;
    /// <summary>Approximate contact point on the hit body's surface.</summary>
    public Vector2 Point;
    /// <summary>Surface normal of the hit body, pointing toward the moving shape.</summary>
    public Vector2 Normal;
    /// <summary>Time of impact as a fraction 0..1 of the translation.</summary>
    public float Fraction;
}

/// <summary>Penetration between a query shape and a body.</summary>
public struct ShapeContact
{
    public BodyHandle Body;
    /// <summary>Direction to push the query shape (away from the body) by <see cref="Depth"/> to separate.</summary>
    public Vector2 Normal;
    public float Depth;
    public Vector2 Point;
}

/// <summary>A begin or end touch between two bodies, reported after a step.</summary>
public readonly record struct ContactEvent(BodyHandle A, BodyHandle B, bool IsSensor)
{
    /// <summary>The body that is not <paramref name="self"/>.</summary>
    public BodyHandle Other(BodyHandle self) => A == self ? B : A;
    public bool Involves(BodyHandle h) => A == h || B == h;
}

/// <summary>A contact point, for debug drawing.</summary>
public struct ContactPoint
{
    public Vector2 Point;
    public Vector2 Normal;
}

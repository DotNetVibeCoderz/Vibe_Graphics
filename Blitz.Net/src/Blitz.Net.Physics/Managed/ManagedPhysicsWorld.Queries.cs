using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Physics;

public sealed partial class ManagedPhysicsWorld
{
    private readonly List<int> _candidates = new();
    private RayHit[] _rayScratch = new RayHit[32];
    /// <summary>Points within this distance of a surface count as touching for shape casts (avoids sliding into a face we rest on).</summary>
    private const float TouchEpsilon = 1e-3f;

    private struct CandidateCollector : ITreeQueryCallback
    {
        public List<int> Out;
        public ManagedPhysicsWorld World;
        public bool QueryCallback(int proxyId) { Out.Add(World._tree.GetUserData(proxyId)); return true; }
    }

    /// <summary>Gathers bodies whose fat AABB overlaps <paramref name="box"/>, sorted by index for determinism.</summary>
    private List<int> Gather(in Aabb box)
    {
        _candidates.Clear();
        var cb = new CandidateCollector { Out = _candidates, World = this };
        _tree.Query(box, ref cb);
        _candidates.Sort();
        return _candidates;
    }

    private bool Accepts(int index, in QueryFilter filter)
    {
        ref var b = ref _bodies[index];
        return filter.Accepts(new BodyHandle(index, b.Generation), b.Category, b.IsSensor);
    }

    private static bool RayBody(in BodyData b, Vector2 p1, Vector2 d, float maxFraction, out float t, out Vector2 normal)
    {
        if (b.Shape.Type == ShapeType.Circle)
            return Geometry.RayCircle(b.Xf.P, b.Shape.Radius, p1, d, maxFraction, out t, out normal);
        Span<Vector2> v = stackalloc Vector2[PhysicsShape.MaxVertices];
        for (int i = 0; i < b.Shape.VertexCount; i++) v[i] = b.Xf.Mul(b.Shape.GetVertex(i));
        return Geometry.RayPolygon(v[..b.Shape.VertexCount], p1, d, maxFraction, out t, out normal);
    }

    private struct ClosestRayCallback : ITreeRayCastCallback
    {
        public ManagedPhysicsWorld World;
        public QueryFilter Filter;
        public bool Hit;
        public RayHit Result;
        public float RayCastCallback(Vector2 p1, Vector2 p2, float maxFraction, int proxyId)
        {
            int index = World._tree.GetUserData(proxyId);
            if (!World.Accepts(index, Filter)) return -1;
            ref var b = ref World._bodies[index];
            var d = p2 - p1;
            if (!RayBody(b, p1, d, maxFraction, out float t, out var n)) return -1;
            // Ties resolve to the lower body index so results do not depend on tree layout.
            if (Hit && t == Result.Fraction && index > Result.Body.Index) return maxFraction;
            Hit = true;
            Result = new RayHit { Body = new BodyHandle(index, b.Generation), Fraction = t, Normal = n, Point = p1 + d * t };
            return t;
        }
    }

    private struct AllRayCallback : ITreeRayCastCallback
    {
        public ManagedPhysicsWorld World;
        public QueryFilter Filter;
        public int Count;
        public float RayCastCallback(Vector2 p1, Vector2 p2, float maxFraction, int proxyId)
        {
            int index = World._tree.GetUserData(proxyId);
            if (!World.Accepts(index, Filter)) return -1;
            ref var b = ref World._bodies[index];
            var d = p2 - p1;
            if (!RayBody(b, p1, d, maxFraction, out float t, out var n)) return -1;
            if (Count == World._rayScratch.Length) Array.Resize(ref World._rayScratch, Count * 2);
            World._rayScratch[Count++] = new RayHit { Body = new BodyHandle(index, b.Generation), Fraction = t, Normal = n, Point = p1 + d * t };
            return maxFraction;
        }
    }

    public bool RayCast(Vector2 origin, Vector2 translation, out RayHit hit, in QueryFilter filter = default)
    {
        var cb = new ClosestRayCallback { World = this, Filter = filter };
        _tree.RayCast(origin, origin + translation, 1f, ref cb);
        hit = cb.Result;
        return cb.Hit;
    }

    public int RayCastAll(Vector2 origin, Vector2 translation, Span<RayHit> results, in QueryFilter filter = default)
    {
        var cb = new AllRayCallback { World = this, Filter = filter };
        _tree.RayCast(origin, origin + translation, 1f, ref cb);
        var hits = _rayScratch.AsSpan(0, cb.Count);
        hits.Sort(static (x, y) => x.Fraction != y.Fraction ? x.Fraction.CompareTo(y.Fraction) : x.Body.Index.CompareTo(y.Body.Index));
        int n = Math.Min(hits.Length, results.Length);
        hits[..n].CopyTo(results);
        return n;
    }

    /// <summary>Configuration-space obstacle of body <paramref name="b"/> against the moving shape (see <see cref="Geometry.MinkowskiObstacle"/>).</summary>
    private static int Obstacle(in BodyData b, ReadOnlySpan<Vector2> aRel, float aRadius, Span<Vector2> hull, out float radius)
    {
        Span<Vector2> bPts = stackalloc Vector2[PhysicsShape.MaxVertices];
        int nb = Geometry.WorldPoints(b.Shape, b.Xf, bPts, out float bRadius);
        return Geometry.MinkowskiObstacle(bPts[..nb], bRadius, aRel, aRadius, hull, out radius);
    }

    public bool ShapeCast(in PhysicsShape shape, Vector2 position, float rotation, Vector2 translation, out ShapeHit hit, in QueryFilter filter = default)
    {
        hit = default;
        var xf = new Xf(Vector2.Zero, rotation);
        Span<Vector2> aRel = stackalloc Vector2[PhysicsShape.MaxVertices];
        int na = Geometry.WorldPoints(shape, xf, aRel, out float aRadius);
        aRel = aRel[..na];

        var start = shape.ComputeBounds(position, rotation);
        var end = start.Offset(translation);
        var sweep = new Aabb(new Vector2(MathF.Min(start.Left, end.Left), MathF.Min(start.Top, end.Top)),
                             new Vector2(MathF.Max(start.Right, end.Right), MathF.Max(start.Bottom, end.Bottom)));
        var list = Gather(sweep);
        Span<Vector2> hull = stackalloc Vector2[PhysicsShape.MaxVertices * PhysicsShape.MaxVertices * 2 + 2];
        bool found = false;
        float best = float.MaxValue;
        foreach (int index in list)
        {
            if (!Accepts(index, filter)) continue;
            ref var b = ref _bodies[index];
            if (!ComputeAabb(b).Overlaps(sweep)) continue;
            int nh = Obstacle(b, aRel, aRadius, hull, out float radius);
            var h = hull[..nh];
            float t; Vector2 normal;
            float depth = Geometry.PointPenetration(h, radius, position, out var penNormal);
            if (depth > -TouchEpsilon)
            {
                // Starting in (or exactly on) the body: blocked only if moving further in.
                if (Vector2.Dot(translation, penNormal) >= 0) continue;
                t = 0; normal = penNormal;
            }
            else if (!Geometry.RayRoundedPolygon(h, radius, position, translation, out t, out normal)) continue;
            if (t < best)
            {
                best = t; found = true;
                var at = position + translation * t;
                var contact = at + Geometry.Support(aRel, -normal) - normal * aRadius;
                hit = new ShapeHit { Body = new BodyHandle(index, b.Generation), Fraction = t, Normal = normal, Point = contact };
            }
        }
        return found;
    }

    public int OverlapShape(in PhysicsShape shape, Vector2 position, float rotation, Span<BodyHandle> results, in QueryFilter filter = default)
    {
        int n = 0;
        Penetrations(shape, position, rotation, filter, results.Length, ref n, results, Span<ShapeContact>.Empty, collectContacts: false);
        return n;
    }

    public int CollideShape(in PhysicsShape shape, Vector2 position, float rotation, Span<ShapeContact> results, in QueryFilter filter = default)
    {
        int n = 0;
        Penetrations(shape, position, rotation, filter, results.Length, ref n, Span<BodyHandle>.Empty, results, collectContacts: true);
        return n;
    }

    private void Penetrations(in PhysicsShape shape, Vector2 position, float rotation, in QueryFilter filter, int capacity,
        ref int count, Span<BodyHandle> bodies, Span<ShapeContact> contacts, bool collectContacts)
    {
        var xf = new Xf(Vector2.Zero, rotation);
        Span<Vector2> aRel = stackalloc Vector2[PhysicsShape.MaxVertices];
        int na = Geometry.WorldPoints(shape, xf, aRel, out float aRadius);
        aRel = aRel[..na];
        var r = shape.ComputeBounds(position, rotation);
        var box = new Aabb(r.Position, r.Position + r.Size);
        var list = Gather(box);
        Span<Vector2> hull = stackalloc Vector2[PhysicsShape.MaxVertices * PhysicsShape.MaxVertices * 2 + 2];
        foreach (int index in list)
        {
            if (count >= capacity) return;
            if (!Accepts(index, filter)) continue;
            ref var b = ref _bodies[index];
            if (!ComputeAabb(b).Overlaps(box)) continue;
            int nh = Obstacle(b, aRel, aRadius, hull, out float radius);
            float depth = Geometry.PointPenetration(hull[..nh], radius, position, out var normal);
            if (depth <= 0) continue;
            var handle = new BodyHandle(index, b.Generation);
            if (collectContacts)
            {
                var point = position + Geometry.Support(aRel, -normal) - normal * aRadius;
                contacts[count++] = new ShapeContact { Body = handle, Normal = normal, Depth = depth, Point = point };
            }
            else bodies[count++] = handle;
        }
    }

    public int OverlapCircle(Vector2 center, float radius, Span<BodyHandle> results, in QueryFilter filter = default) =>
        OverlapShape(PhysicsShape.Circle(radius), center, 0, results, filter);

    public int OverlapAabb(Rect area, Span<BodyHandle> results, in QueryFilter filter = default)
    {
        var box = new Aabb(area.Position, area.Position + area.Size);
        var list = Gather(box);
        int n = 0;
        foreach (int index in list)
        {
            if (n >= results.Length) break;
            if (!Accepts(index, filter)) continue;
            ref var b = ref _bodies[index];
            if (!ComputeAabb(b).Overlaps(box)) continue;
            results[n++] = new BodyHandle(index, b.Generation);
        }
        return n;
    }
}

using System.Numerics;
using System.Runtime.CompilerServices;

namespace Blitz.Net.Physics;

/// <summary>Rotation stored as sine/cosine (Box2D's b2Rot).</summary>
internal struct Rot
{
    public float S, C;
    public Rot(float angle) { S = MathF.Sin(angle); C = MathF.Cos(angle); }
    public static readonly Rot Identity = new() { S = 0, C = 1 };
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector2 Mul(Vector2 v) => new(C * v.X - S * v.Y, S * v.X + C * v.Y);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector2 MulT(Vector2 v) => new(C * v.X + S * v.Y, -S * v.X + C * v.Y);
    /// <summary>q^T * r</summary>
    public static Rot MulT(Rot q, Rot r) => new() { S = q.C * r.S - q.S * r.C, C = q.C * r.C + q.S * r.S };
    public static Rot Mul(Rot q, Rot r) => new() { S = q.S * r.C + q.C * r.S, C = q.C * r.C - q.S * r.S };
}

/// <summary>Rigid transform (Box2D's b2Transform).</summary>
internal struct Xf
{
    public Vector2 P;
    public Rot Q;
    public Xf(Vector2 p, float angle) { P = p; Q = new Rot(angle); }
    public Xf(Vector2 p, Rot q) { P = p; Q = q; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector2 Mul(Vector2 v) => Q.Mul(v) + P;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly Vector2 MulT(Vector2 v) => Q.MulT(v - P);
    /// <summary>A^T * B</summary>
    public static Xf MulT(in Xf a, in Xf b) => new(a.Q.MulT(b.P - a.P), Rot.MulT(a.Q, b.Q));
}

/// <summary>Axis-aligned bounding box with min/max corners.</summary>
internal struct Aabb
{
    public Vector2 Min, Max;
    public Aabb(Vector2 min, Vector2 max) { Min = min; Max = max; }
    public readonly float Perimeter => 2f * ((Max.X - Min.X) + (Max.Y - Min.Y));
    public readonly Vector2 Center => (Min + Max) * 0.5f;
    public readonly Vector2 Extents => (Max - Min) * 0.5f;
    public static Aabb Combine(in Aabb a, in Aabb b) => new(Vector2.Min(a.Min, b.Min), Vector2.Max(a.Max, b.Max));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Overlaps(in Aabb o) => !(o.Min.X > Max.X || o.Min.Y > Max.Y || Min.X > o.Max.X || Min.Y > o.Max.Y);
    public readonly bool Contains(in Aabb o) => Min.X <= o.Min.X && Min.Y <= o.Min.Y && o.Max.X <= Max.X && o.Max.Y <= Max.Y;
}

internal static class Geometry
{
    public const float Epsilon = 1.1920929e-07f;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    /// <summary>cross(v, s) = (s·v.y, −s·v.x)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 Cross(Vector2 v, float s) => new(s * v.Y, -s * v.X);
    /// <summary>cross(s, v) = (−s·v.y, s·v.x)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector2 Cross(float s, Vector2 v) => new(-s * v.Y, s * v.X);

    public static Vector2 NormalizeSafe(Vector2 v, out float length)
    {
        length = v.Length();
        return length < Epsilon ? Vector2.Zero : v / length;
    }

    /// <summary>
    /// Andrew's monotone chain. Writes the hull (counter-clockwise in the mathematical sense, i.e. positive
    /// signed area, no collinear points) into <paramref name="output"/> (length ≥ 2n+2) and returns the count.
    /// </summary>
    public static int ConvexHull(ReadOnlySpan<Vector2> points, Span<Vector2> output)
    {
        int n = points.Length;
        if (n == 0) return 0;
        Span<Vector2> p = n <= 64 ? stackalloc Vector2[n] : new Vector2[n];
        points.CopyTo(p);
        // insertion sort by x then y (n is small); deterministic
        for (int i = 1; i < n; i++)
        {
            var key = p[i]; int j = i - 1;
            while (j >= 0 && (p[j].X > key.X || (p[j].X == key.X && p[j].Y > key.Y))) { p[j + 1] = p[j]; j--; }
            p[j + 1] = key;
        }
        // remove near-duplicates
        int m = 1;
        for (int i = 1; i < n; i++)
            if (Vector2.DistanceSquared(p[i], p[m - 1]) > 1e-10f) p[m++] = p[i];
        if (m == 1) { output[0] = p[0]; return 1; }
        int k = 0;
        for (int i = 0; i < m; i++)
        {
            while (k >= 2 && Cross(output[k - 1] - output[k - 2], p[i] - output[k - 2]) <= 0) k--;
            output[k++] = p[i];
        }
        for (int i = m - 2, t = k + 1; i >= 0; i--)
        {
            while (k >= t && Cross(output[k - 1] - output[k - 2], p[i] - output[k - 2]) <= 0) k--;
            output[k++] = p[i];
        }
        return k - 1; // last point equals the first
    }

    /// <summary>World-space points and radius describing a shape as "convex point set inflated by radius".</summary>
    public static int WorldPoints(in PhysicsShape shape, in Xf xf, Span<Vector2> output, out float radius)
    {
        if (shape.Type == ShapeType.Circle)
        {
            output[0] = xf.P; radius = shape.Radius; return 1;
        }
        radius = 0;
        for (int i = 0; i < shape.VertexCount; i++) output[i] = xf.Mul(shape.GetVertex(i));
        return shape.VertexCount;
    }

    /// <summary>
    /// Builds the configuration-space obstacle M = B ⊕ (−A') where A' is the moving shape relative to its
    /// reference point. The moving shape at reference point P touches B exactly when P is on M's boundary.
    /// Returns the hull vertex count; <paramref name="radius"/> is the combined rounding radius.
    /// </summary>
    public static int MinkowskiObstacle(ReadOnlySpan<Vector2> bPts, float bRadius, ReadOnlySpan<Vector2> aRel, float aRadius, Span<Vector2> hull, out float radius)
    {
        Span<Vector2> diff = stackalloc Vector2[PhysicsShape.MaxVertices * PhysicsShape.MaxVertices];
        int n = 0;
        for (int i = 0; i < bPts.Length; i++)
            for (int j = 0; j < aRel.Length; j++)
                diff[n++] = bPts[i] - aRel[j];
        radius = aRadius + bRadius;
        return ConvexHull(diff[..n], hull);
    }

    /// <summary>
    /// Ray (p + t·d, t ∈ [0,1]) against a convex polygon (hull, CCW) inflated by radius. Ignores rays starting inside.
    /// </summary>
    public static bool RayRoundedPolygon(ReadOnlySpan<Vector2> hull, float radius, Vector2 p, Vector2 d, out float t, out Vector2 normal)
    {
        t = float.MaxValue; normal = default;
        int n = hull.Length;
        bool hit = false;
        if (n >= 3 && radius <= 0)
            return RayPolygon(hull, p, d, 1f, out t, out normal);

        if (n >= 3)
        {
            // offset edges
            for (int i = 0; i < n; i++)
            {
                var a = hull[i]; var b = hull[i + 1 < n ? i + 1 : 0];
                var e = b - a;
                var nrm = NormalizeSafe(new Vector2(e.Y, -e.X), out _);
                float den = Vector2.Dot(nrm, d);
                if (den >= 0) continue; // only entering faces
                var oa = a + nrm * radius;
                float ti = Vector2.Dot(nrm, oa - p) / den;
                if (ti < 0 || ti > 1 || ti >= t) continue;
                var q = p + d * ti;
                float s = Vector2.Dot(q - oa, e);
                if (s < 0 || s > e.LengthSquared()) continue;
                t = ti; normal = nrm; hit = true;
            }
        }
        // vertex circles
        for (int i = 0; i < n; i++)
        {
            if (RayCircle(hull[i], radius, p, d, 1f, out float ti, out var nrm) && ti < t)
            {
                t = ti; normal = nrm; hit = true;
            }
        }
        return hit;
    }

    /// <summary>Box2D b2RayCastCircle: segment p→p+d, returns fraction in [0,maxFraction]. Origins inside do not hit.</summary>
    public static bool RayCircle(Vector2 center, float radius, Vector2 p, Vector2 d, float maxFraction, out float t, out Vector2 normal)
    {
        t = 0; normal = default;
        var s = p - center;
        float b = Vector2.Dot(s, s) - radius * radius;
        float c = Vector2.Dot(s, d);
        float rr = Vector2.Dot(d, d);
        float sigma = c * c - rr * b;
        if (sigma < 0 || rr < Epsilon) return false;
        float a = -(c + MathF.Sqrt(sigma));
        if (0 <= a && a <= maxFraction * rr)
        {
            a /= rr;
            t = a;
            normal = NormalizeSafe(s + a * d, out _);
            return true;
        }
        return false;
    }

    /// <summary>Box2D b2PolygonShape::RayCast on world-space CCW vertices. Origins inside do not hit.</summary>
    public static bool RayPolygon(ReadOnlySpan<Vector2> v, Vector2 p, Vector2 d, float maxFraction, out float t, out Vector2 normal)
    {
        t = 0; normal = default;
        float lower = 0, upper = maxFraction;
        int index = -1, n = v.Length;
        Vector2 bestN = default;
        for (int i = 0; i < n; i++)
        {
            var e = v[i + 1 < n ? i + 1 : 0] - v[i];
            var nrm = NormalizeSafe(new Vector2(e.Y, -e.X), out _);
            float numerator = Vector2.Dot(nrm, v[i] - p);
            float denominator = Vector2.Dot(nrm, d);
            if (denominator == 0)
            {
                if (numerator < 0) return false;
            }
            else if (denominator < 0 && numerator < lower * denominator)
            {
                lower = numerator / denominator; index = i; bestN = nrm;
            }
            else if (denominator > 0 && numerator < upper * denominator)
            {
                upper = numerator / denominator;
            }
            if (upper < lower) return false;
        }
        if (index >= 0) { t = lower; normal = bestN; return true; }
        return false;
    }

    /// <summary>
    /// Signed penetration of point <paramref name="p"/> into a rounded convex polygon. Returns depth
    /// (&gt; 0 when inside) and the outward normal at the closest boundary point.
    /// </summary>
    public static float PointPenetration(ReadOnlySpan<Vector2> hull, float radius, Vector2 p, out Vector2 normal)
    {
        int n = hull.Length;
        if (n == 1)
        {
            var dv = p - hull[0];
            float len = dv.Length();
            normal = len > Epsilon ? dv / len : new Vector2(0, -1);
            return radius - len;
        }
        // separation from each face
        float maxSep = float.MinValue; Vector2 maxN = default;
        for (int i = 0; i < n; i++)
        {
            var e = hull[i + 1 < n ? i + 1 : 0] - hull[i];
            var nrm = NormalizeSafe(new Vector2(e.Y, -e.X), out _);
            float s = Vector2.Dot(nrm, p - hull[i]);
            if (s > maxSep) { maxSep = s; maxN = nrm; }
        }
        if (maxSep <= 0)
        {
            normal = maxN;
            return radius - maxSep;
        }
        // outside the core polygon: distance to the closest edge
        float best = float.MaxValue; Vector2 bestPt = default;
        for (int i = 0; i < n; i++)
        {
            var a = hull[i]; var b = hull[i + 1 < n ? i + 1 : 0];
            var ab = b - a;
            float u = Math.Clamp(Vector2.Dot(p - a, ab) / MathF.Max(ab.LengthSquared(), Epsilon), 0f, 1f);
            var q = a + ab * u;
            float dsq = Vector2.DistanceSquared(p, q);
            if (dsq < best) { best = dsq; bestPt = q; }
        }
        float dist = MathF.Sqrt(best);
        normal = dist > Epsilon ? (p - bestPt) / dist : maxN;
        return radius - dist;
    }

    /// <summary>Farthest point of a point set in a direction.</summary>
    public static Vector2 Support(ReadOnlySpan<Vector2> pts, Vector2 dir)
    {
        int best = 0; float bd = Vector2.Dot(pts[0], dir);
        for (int i = 1; i < pts.Length; i++)
        {
            float d = Vector2.Dot(pts[i], dir);
            if (d > bd) { bd = d; best = i; }
        }
        return pts[best];
    }

    /// <summary>Box2D b2PolygonShape::ComputeMass: mass, centroid and rotational inertia about the centroid.</summary>
    public static void ComputeMass(in PhysicsShape shape, float density, out float mass, out Vector2 center, out float inertia)
    {
        if (shape.Type == ShapeType.Circle)
        {
            float r = shape.Radius;
            mass = density * MathF.PI * r * r;
            center = Vector2.Zero;
            inertia = mass * 0.5f * r * r;
            return;
        }
        int count = shape.VertexCount;
        Vector2 c = Vector2.Zero;
        float area = 0, I = 0;
        var s = shape.GetVertex(0);
        const float inv3 = 1f / 3f;
        for (int i = 0; i < count; i++)
        {
            var e1 = shape.GetVertex(i) - s;
            var e2 = (i + 1 < count ? shape.GetVertex(i + 1) : shape.GetVertex(0)) - s;
            float D = Cross(e1, e2);
            float triArea = 0.5f * D;
            area += triArea;
            c += triArea * inv3 * (e1 + e2);
            float ex1 = e1.X, ey1 = e1.Y, ex2 = e2.X, ey2 = e2.Y;
            float intx2 = ex1 * ex1 + ex2 * ex1 + ex2 * ex2;
            float inty2 = ey1 * ey1 + ey2 * ey1 + ey2 * ey2;
            I += (0.25f * inv3 * D) * (intx2 + inty2);
        }
        mass = density * area;
        c *= 1f / area;
        center = c + s;
        // density * I is the inertia about s; shift it to the centroid (parallel axis theorem).
        inertia = density * I - mass * Vector2.Dot(c, c);
    }
}

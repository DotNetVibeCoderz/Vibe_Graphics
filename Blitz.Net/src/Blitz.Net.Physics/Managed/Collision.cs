using System.Numerics;
using static Blitz.Net.Physics.Geometry;

namespace Blitz.Net.Physics;

internal enum ManifoldType : byte { Circles, FaceA, FaceB }

/// <summary>A contact point in local space plus its accumulated impulses (kept for warm starting).</summary>
internal struct ManifoldPoint
{
    public Vector2 LocalPoint;
    public float NormalImpulse, TangentImpulse;
    /// <summary>Feature id: indexA | indexB&lt;&lt;8 | typeA&lt;&lt;16 | typeB&lt;&lt;24. Matching ids carry impulses across frames.</summary>
    public uint Id;
}

/// <summary>Box2D v2 style local-space contact manifold (up to two points).</summary>
internal struct Manifold
{
    public ManifoldType Type;
    public Vector2 LocalNormal, LocalPoint;
    public ManifoldPoint P0, P1;
    public int PointCount;

    [System.Diagnostics.CodeAnalysis.UnscopedRef]
    public ref ManifoldPoint Point(int i) => ref (i == 0 ? ref P0 : ref P1);
}

internal struct ClipVertex
{
    public Vector2 V;
    public uint Id;
}

/// <summary>Narrow phase: ports of Box2D v2.4 b2CollideCircles / b2CollidePolygonAndCircle / b2CollidePolygons.</summary>
internal static class Collision
{
    private const uint TypeVertex = 0, TypeFace = 1;

    private static uint MakeId(int indexA, int indexB, uint typeA, uint typeB) =>
        (uint)(byte)indexA | (uint)(byte)indexB << 8 | typeA << 16 | typeB << 24;

    private static uint FlipId(uint id) =>
        (id >> 8 & 0xFF) | (id & 0xFF) << 8 | (id >> 24 & 0xFF) << 16 | (id >> 16 & 0xFF) << 24;

    /// <summary>
    /// Builds the manifold for shape A at xfA against shape B at xfB. <paramref name="margin"/> lets points
    /// slightly apart (≤ margin) be included, which keeps resting contacts from flickering.
    /// Shapes must be ordered so that a polygon comes before a circle.
    /// </summary>
    public static void Collide(ref Manifold m, in PhysicsShape a, in Xf xfA, in PhysicsShape b, in Xf xfB, float margin)
    {
        m.PointCount = 0;
        if (a.Type == ShapeType.Circle)
            CollideCircles(ref m, a.Radius, xfA, b.Radius, xfB, margin);
        else if (b.Type == ShapeType.Circle)
            CollidePolygonAndCircle(ref m, a, xfA, b.Radius, xfB, margin);
        else
            CollidePolygons(ref m, a, xfA, b, xfB, margin);
    }

    private static void CollideCircles(ref Manifold m, float rA, in Xf xfA, float rB, in Xf xfB, float margin)
    {
        var d = xfB.P - xfA.P;
        float radius = rA + rB + margin;
        if (d.LengthSquared() > radius * radius) return;
        m.Type = ManifoldType.Circles;
        m.LocalPoint = Vector2.Zero;
        m.LocalNormal = Vector2.Zero;
        m.PointCount = 1;
        m.P0.LocalPoint = Vector2.Zero;
        m.P0.Id = 0;
    }

    private static void CollidePolygonAndCircle(ref Manifold m, in PhysicsShape poly, in Xf xfA, float circleRadius, in Xf xfB, float margin)
    {
        var cLocal = xfA.MulT(xfB.P);
        int normalIndex = 0;
        float separation = float.MinValue;
        float radius = circleRadius + margin;
        int count = poly.VertexCount;
        for (int i = 0; i < count; i++)
        {
            float s = Vector2.Dot(poly.GetNormal(i), cLocal - poly.GetVertex(i));
            if (s > radius) return;
            if (s > separation) { separation = s; normalIndex = i; }
        }
        var v1 = poly.GetVertex(normalIndex);
        var v2 = poly.GetVertex(normalIndex + 1 < count ? normalIndex + 1 : 0);

        if (separation < Epsilon)
        {
            m.PointCount = 1; m.Type = ManifoldType.FaceA;
            m.LocalNormal = poly.GetNormal(normalIndex);
            m.LocalPoint = 0.5f * (v1 + v2);
            m.P0.LocalPoint = Vector2.Zero; m.P0.Id = 0;
            return;
        }
        float u1 = Vector2.Dot(cLocal - v1, v2 - v1);
        float u2 = Vector2.Dot(cLocal - v2, v1 - v2);
        if (u1 <= 0)
        {
            if (Vector2.DistanceSquared(cLocal, v1) > radius * radius) return;
            m.PointCount = 1; m.Type = ManifoldType.FaceA;
            m.LocalNormal = NormalizeSafe(cLocal - v1, out _);
            m.LocalPoint = v1;
        }
        else if (u2 <= 0)
        {
            if (Vector2.DistanceSquared(cLocal, v2) > radius * radius) return;
            m.PointCount = 1; m.Type = ManifoldType.FaceA;
            m.LocalNormal = NormalizeSafe(cLocal - v2, out _);
            m.LocalPoint = v2;
        }
        else
        {
            var faceCenter = 0.5f * (v1 + v2);
            float s = Vector2.Dot(cLocal - faceCenter, poly.GetNormal(normalIndex));
            if (s > radius) return;
            m.PointCount = 1; m.Type = ManifoldType.FaceA;
            m.LocalNormal = poly.GetNormal(normalIndex);
            m.LocalPoint = faceCenter;
        }
        m.P0.LocalPoint = Vector2.Zero; m.P0.Id = 0;
    }

    private static float FindMaxSeparation(out int edgeIndex, in PhysicsShape poly1, in Xf xf1, in PhysicsShape poly2, in Xf xf2)
    {
        int count1 = poly1.VertexCount, count2 = poly2.VertexCount;
        var xf = Xf.MulT(xf2, xf1);
        int bestIndex = 0;
        float maxSeparation = float.MinValue;
        for (int i = 0; i < count1; i++)
        {
            var n = xf.Q.Mul(poly1.GetNormal(i));
            var v1 = xf.Mul(poly1.GetVertex(i));
            float si = float.MaxValue;
            for (int j = 0; j < count2; j++)
            {
                float sij = Vector2.Dot(n, poly2.GetVertex(j) - v1);
                if (sij < si) si = sij;
            }
            if (si > maxSeparation) { maxSeparation = si; bestIndex = i; }
        }
        edgeIndex = bestIndex;
        return maxSeparation;
    }

    private static void FindIncidentEdge(Span<ClipVertex> c, in PhysicsShape poly1, in Xf xf1, int edge1, in PhysicsShape poly2, in Xf xf2)
    {
        int count2 = poly2.VertexCount;
        var normal1 = xf2.Q.MulT(xf1.Q.Mul(poly1.GetNormal(edge1)));
        int index = 0;
        float minDot = float.MaxValue;
        for (int i = 0; i < count2; i++)
        {
            float dot = Vector2.Dot(normal1, poly2.GetNormal(i));
            if (dot < minDot) { minDot = dot; index = i; }
        }
        int i1 = index, i2 = i1 + 1 < count2 ? i1 + 1 : 0;
        c[0].V = xf2.Mul(poly2.GetVertex(i1)); c[0].Id = MakeId(edge1, i1, TypeFace, TypeVertex);
        c[1].V = xf2.Mul(poly2.GetVertex(i2)); c[1].Id = MakeId(edge1, i2, TypeFace, TypeVertex);
    }

    private static int ClipSegmentToLine(Span<ClipVertex> vOut, ReadOnlySpan<ClipVertex> vIn, Vector2 normal, float offset, int vertexIndexA)
    {
        int count = 0;
        float d0 = Vector2.Dot(normal, vIn[0].V) - offset;
        float d1 = Vector2.Dot(normal, vIn[1].V) - offset;
        if (d0 <= 0) vOut[count++] = vIn[0];
        if (d1 <= 0) vOut[count++] = vIn[1];
        if (d0 * d1 < 0)
        {
            float interp = d0 / (d0 - d1);
            vOut[count].V = vIn[0].V + interp * (vIn[1].V - vIn[0].V);
            vOut[count].Id = MakeId(vertexIndexA, (int)(vIn[0].Id >> 8 & 0xFF), TypeVertex, TypeFace);
            count++;
        }
        return count;
    }

    private static void CollidePolygons(ref Manifold m, in PhysicsShape polyA, in Xf xfA, in PhysicsShape polyB, in Xf xfB, float margin)
    {
        float totalRadius = margin;
        float separationA = FindMaxSeparation(out int edgeA, polyA, xfA, polyB, xfB);
        if (separationA > totalRadius) return;
        float separationB = FindMaxSeparation(out int edgeB, polyB, xfB, polyA, xfA);
        if (separationB > totalRadius) return;

        float kTol = 0.1f * MathF.Max(margin, 0.005f);
        bool flip;
        int edge1;
        // Pick the reference face; the tolerance keeps the choice stable between frames.
        if (separationB > separationA + kTol)
        {
            flip = true; edge1 = edgeB; m.Type = ManifoldType.FaceB;
        }
        else
        {
            flip = false; edge1 = edgeA; m.Type = ManifoldType.FaceA;
        }
        ref readonly var poly1 = ref flip ? ref polyB : ref polyA;
        ref readonly var poly2 = ref flip ? ref polyA : ref polyB;
        var xf1 = flip ? xfB : xfA;
        var xf2 = flip ? xfA : xfB;

        Span<ClipVertex> incident = stackalloc ClipVertex[2];
        FindIncidentEdge(incident, poly1, xf1, edge1, poly2, xf2);

        int count1 = poly1.VertexCount;
        int iv1 = edge1, iv2 = edge1 + 1 < count1 ? edge1 + 1 : 0;
        var v11 = poly1.GetVertex(iv1);
        var v12 = poly1.GetVertex(iv2);
        var localTangent = NormalizeSafe(v12 - v11, out _);
        var localNormal = Cross(localTangent, 1f);
        var planePoint = 0.5f * (v11 + v12);
        var tangent = xf1.Q.Mul(localTangent);
        var normal = Cross(tangent, 1f);
        v11 = xf1.Mul(v11); v12 = xf1.Mul(v12);
        float frontOffset = Vector2.Dot(normal, v11);
        float sideOffset1 = -Vector2.Dot(tangent, v11) + totalRadius;
        float sideOffset2 = Vector2.Dot(tangent, v12) + totalRadius;

        Span<ClipVertex> clip1 = stackalloc ClipVertex[2];
        Span<ClipVertex> clip2 = stackalloc ClipVertex[2];
        if (ClipSegmentToLine(clip1, incident, -tangent, sideOffset1, iv1) < 2) return;
        if (ClipSegmentToLine(clip2, clip1, tangent, sideOffset2, iv2) < 2) return;

        m.LocalNormal = localNormal;
        m.LocalPoint = planePoint;
        int pointCount = 0;
        for (int i = 0; i < 2; i++)
        {
            float separation = Vector2.Dot(normal, clip2[i].V) - frontOffset;
            if (separation <= totalRadius)
            {
                ref var cp = ref m.Point(pointCount);
                cp.LocalPoint = xf2.MulT(clip2[i].V);
                cp.Id = flip ? FlipId(clip2[i].Id) : clip2[i].Id;
                pointCount++;
            }
        }
        m.PointCount = pointCount;
    }

    /// <summary>b2WorldManifold::Initialize with zero shape skins (circles use their real radius).</summary>
    public static void WorldManifold(in Manifold m, in Xf xfA, float radiusA, in Xf xfB, float radiusB,
        out Vector2 normal, Span<Vector2> points, Span<float> separations)
    {
        normal = default;
        if (m.PointCount == 0) return;
        switch (m.Type)
        {
            case ManifoldType.Circles:
            {
                normal = new Vector2(1, 0);
                var pointA = xfA.Mul(m.LocalPoint);
                var pointB = xfB.Mul(m.P0.LocalPoint);
                if (Vector2.DistanceSquared(pointA, pointB) > Epsilon * Epsilon) normal = Vector2.Normalize(pointB - pointA);
                var cA = pointA + radiusA * normal;
                var cB = pointB - radiusB * normal;
                points[0] = 0.5f * (cA + cB);
                separations[0] = Vector2.Dot(cB - cA, normal);
                break;
            }
            case ManifoldType.FaceA:
            {
                normal = xfA.Q.Mul(m.LocalNormal);
                var planePoint = xfA.Mul(m.LocalPoint);
                for (int i = 0; i < m.PointCount; i++)
                {
                    var clipPoint = xfB.Mul(i == 0 ? m.P0.LocalPoint : m.P1.LocalPoint);
                    var cA = clipPoint + (radiusA - Vector2.Dot(clipPoint - planePoint, normal)) * normal;
                    var cB = clipPoint - radiusB * normal;
                    points[i] = 0.5f * (cA + cB);
                    separations[i] = Vector2.Dot(cB - cA, normal);
                }
                break;
            }
            case ManifoldType.FaceB:
            {
                normal = xfB.Q.Mul(m.LocalNormal);
                var planePoint = xfB.Mul(m.LocalPoint);
                for (int i = 0; i < m.PointCount; i++)
                {
                    var clipPoint = xfA.Mul(i == 0 ? m.P0.LocalPoint : m.P1.LocalPoint);
                    var cB = clipPoint + (radiusB - Vector2.Dot(clipPoint - planePoint, normal)) * normal;
                    var cA = clipPoint - radiusA * normal;
                    points[i] = 0.5f * (cA + cB);
                    separations[i] = Vector2.Dot(cA - cB, normal);
                }
                normal = -normal;
                break;
            }
        }
    }
}

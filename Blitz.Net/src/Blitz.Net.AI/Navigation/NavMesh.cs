using System.Numerics;
using Blitz.Net.Navigation;

namespace Blitz.Net.AI.Navigation;

/// <summary>A convex polygon of a <see cref="NavMesh"/>.</summary>
public sealed class NavPolygon
{
    internal NavPolygon(int id, Vector2[] vertices, float cost)
    {
        Id = id; Vertices = vertices; Cost = cost;
        Vector2 c = Vector2.Zero;
        foreach (var v in vertices) c += v;
        Centroid = c / vertices.Length;
    }

    public int Id { get; }
    /// <summary>Vertices in order (either winding).</summary>
    public Vector2[] Vertices { get; }
    /// <summary>Distance multiplier for travel inside this polygon.</summary>
    public float Cost { get; }
    public Vector2 Centroid { get; }
    public List<NavLink> Links { get; } = new();

    /// <summary>True when <paramref name="p"/> is inside or on the border (convex test).</summary>
    public bool Contains(Vector2 p)
    {
        int sign = 0;
        for (int i = 0; i < Vertices.Length; i++)
        {
            var a = Vertices[i]; var b = Vertices[(i + 1) % Vertices.Length];
            float cross = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            if (MathF.Abs(cross) < 1e-5f) continue;
            int s = cross > 0 ? 1 : -1;
            if (sign == 0) sign = s; else if (s != sign) return false;
        }
        return true;
    }
}

/// <summary>A connection between two polygons through the shared edge segment (the portal) A–B.</summary>
public readonly record struct NavLink(int To, Vector2 A, Vector2 B)
{
    public Vector2 Midpoint => (A + B) * 0.5f;
}

/// <summary>
/// A navigation mesh of convex polygons connected through portals. <see cref="FindPath"/> runs A* over the
/// polygon graph, then the "simple stupid funnel" algorithm to produce the shortest any-angle path inside the
/// corridor of polygons. Build one from a grid with <see cref="FromGrid"/> (walkable cells merged into
/// rectangles) or add your own polygons and call <see cref="AutoLink"/>.
/// </summary>
public sealed class NavMesh
{
    private readonly List<NavPolygon> _polys = new();
    private int[]? _cellOwner;
    private int _gridW, _gridH;
    private float _cellSize = 1f;

    // search buffers (reused)
    private double[] _g = [];
    private int[] _parent = [];
    private Vector2[] _entry = [];
    private int[] _stamp = [], _closed = [];
    private int _searchId;
    private readonly NodeHeap _heap = new();
    private readonly List<int> _corridor = new();
    private readonly List<(Vector2 Left, Vector2 Right)> _portals = new();

    public IReadOnlyList<NavPolygon> Polygons => _polys;

    public NavPolygon AddPolygon(ReadOnlySpan<Vector2> vertices, float cost = 1f)
    {
        if (vertices.Length < 3) throw new ArgumentException("A polygon needs at least 3 vertices.");
        var p = new NavPolygon(_polys.Count, vertices.ToArray(), cost);
        _polys.Add(p);
        return p;
    }

    /// <summary>Adds a two-way link between polygons through portal A–B.</summary>
    public void Link(int a, int b, Vector2 portalA, Vector2 portalB)
    {
        _polys[a].Links.Add(new NavLink(b, portalA, portalB));
        _polys[b].Links.Add(new NavLink(a, portalA, portalB));
    }

    /// <summary>Links every pair of polygons that share an identical edge (within <paramref name="epsilon"/>). O(edges²).</summary>
    public void AutoLink(float epsilon = 1e-3f)
    {
        for (int i = 0; i < _polys.Count; i++)
        for (int j = i + 1; j < _polys.Count; j++)
        {
            var a = _polys[i].Vertices; var b = _polys[j].Vertices;
            for (int ea = 0; ea < a.Length; ea++)
            {
                var a0 = a[ea]; var a1 = a[(ea + 1) % a.Length];
                for (int eb = 0; eb < b.Length; eb++)
                {
                    var b0 = b[eb]; var b1 = b[(eb + 1) % b.Length];
                    bool same = (Near(a0, b0, epsilon) && Near(a1, b1, epsilon)) || (Near(a0, b1, epsilon) && Near(a1, b0, epsilon));
                    if (same) Link(i, j, a0, a1);
                }
            }
        }
    }

    private static bool Near(Vector2 a, Vector2 b, float eps) => Vector2.DistanceSquared(a, b) <= eps * eps;

    /// <summary>
    /// Builds a navmesh from a grid by greedily merging walkable cells of equal cost into maximal rectangles and
    /// linking rectangles that share an edge segment. Coordinates are in world units (cells × <see cref="NavGrid.CellSize"/>).
    /// </summary>
    public static NavMesh FromGrid(NavGrid grid)
    {
        var mesh = new NavMesh();
        int w = grid.Width, h = grid.Height;
        float cs = grid.CellSize;
        var owner = new int[w * h];
        Array.Fill(owner, -1);
        var costs = grid.Costs;
        var rects = new List<(int X, int Y, int W, int H)>();

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = y * w + x;
            if (costs[i] == 0 || owner[i] >= 0) continue;
            byte c = costs[i];
            int rw = 1;
            while (x + rw < w && costs[i + rw] == c && owner[i + rw] < 0) rw++;
            int rh = 1;
            while (y + rh < h)
            {
                bool ok = true;
                int row = (y + rh) * w + x;
                for (int k = 0; k < rw; k++) if (costs[row + k] != c || owner[row + k] >= 0) { ok = false; break; }
                if (!ok) break;
                rh++;
            }
            int id = rects.Count;
            rects.Add((x, y, rw, rh));
            for (int yy = y; yy < y + rh; yy++)
            for (int xx = x; xx < x + rw; xx++) owner[yy * w + xx] = id;
            mesh.AddPolygon([new(x * cs, y * cs), new((x + rw) * cs, y * cs), new((x + rw) * cs, (y + rh) * cs), new(x * cs, (y + rh) * cs)], c);
        }

        // Links: scan the right and bottom borders of each rectangle, grouping runs of the same neighbour.
        for (int id = 0; id < rects.Count; id++)
        {
            var (rx, ry, rw, rh) = rects[id];
            int nxCol = rx + rw;
            if (nxCol < w)
            {
                int yy = ry;
                while (yy < ry + rh)
                {
                    int nb = owner[yy * w + nxCol];
                    int y0 = yy;
                    while (yy < ry + rh && owner[yy * w + nxCol] == nb) yy++;
                    if (nb >= 0) mesh.Link(id, nb, new(nxCol * cs, y0 * cs), new(nxCol * cs, yy * cs));
                }
            }
            int nyRow = ry + rh;
            if (nyRow < h)
            {
                int xx = rx;
                while (xx < rx + rw)
                {
                    int nb = owner[nyRow * w + xx];
                    int x0 = xx;
                    while (xx < rx + rw && owner[nyRow * w + xx] == nb) xx++;
                    if (nb >= 0) mesh.Link(id, nb, new(x0 * cs, nyRow * cs), new(xx * cs, nyRow * cs));
                }
            }
        }
        mesh._cellOwner = owner; mesh._gridW = w; mesh._gridH = h; mesh._cellSize = cs;
        return mesh;
    }

    /// <summary>Polygon containing <paramref name="p"/>, or -1. O(1) for grid-built meshes, linear otherwise.</summary>
    public int FindPolygon(Vector2 p)
    {
        if (_cellOwner != null)
        {
            int cx = (int)MathF.Floor(p.X / _cellSize), cy = (int)MathF.Floor(p.Y / _cellSize);
            if ((uint)cx >= (uint)_gridW || (uint)cy >= (uint)_gridH) return -1;
            return _cellOwner[cy * _gridW + cx];
        }
        for (int i = 0; i < _polys.Count; i++) if (_polys[i].Contains(p)) return i;
        return -1;
    }

    /// <summary>
    /// Finds a path from <paramref name="start"/> to <paramref name="goal"/> (world space). <paramref name="path"/> is
    /// cleared and receives the corner points, including start and goal. Returns false when either point is off
    /// the mesh or unreachable.
    /// </summary>
    public bool FindPath(Vector2 start, Vector2 goal, List<Vector2> path)
    {
        path.Clear();
        int sp = FindPolygon(start), gp = FindPolygon(goal);
        if (sp < 0 || gp < 0) return false;
        if (!FindCorridor(sp, gp, start, goal)) return false;
        BuildPortals(start, goal);
        StringPull(path);
        return true;
    }

    /// <summary>Polygon ids of the last corridor found by <see cref="FindPath"/>.</summary>
    public IReadOnlyList<int> LastCorridor => _corridor;

    private bool FindCorridor(int sp, int gp, Vector2 start, Vector2 goal)
    {
        int n = _polys.Count;
        if (_g.Length < n) { _g = new double[n]; _parent = new int[n]; _entry = new Vector2[n]; _stamp = new int[n]; _closed = new int[n]; _searchId = 0; }
        int sid = ++_searchId;
        float minCost = float.MaxValue;
        foreach (var p in _polys) minCost = MathF.Min(minCost, p.Cost);

        _heap.Clear();
        _g[sp] = 0; _parent[sp] = -1; _entry[sp] = start; _stamp[sp] = sid;
        _heap.Push(Vector2.Distance(start, goal) * minCost, 0, sp);
        while (_heap.Count > 0)
        {
            int cur = _heap.Pop(out _);
            if (_closed[cur] == sid) continue;
            _closed[cur] = sid;
            if (cur == gp) break;
            var poly = _polys[cur];
            foreach (var link in poly.Links)
            {
                if (_closed[link.To] == sid) continue;
                var target = link.To == gp ? goal : ClosestOnSegment(link.A, link.B, _entry[cur]);
                double ng = _g[cur] + Vector2.Distance(_entry[cur], target) * poly.Cost;
                if (_stamp[link.To] == sid && ng >= _g[link.To]) continue;
                _stamp[link.To] = sid; _g[link.To] = ng; _parent[link.To] = cur; _entry[link.To] = target;
                _heap.Push(ng + Vector2.Distance(target, goal) * minCost, ng, link.To);
            }
        }
        if (_closed[gp] != sid) return false;
        _corridor.Clear();
        for (int i = gp; i != -1; i = _parent[i]) _corridor.Add(i);
        _corridor.Reverse();
        return true;
    }

    private static Vector2 ClosestOnSegment(Vector2 a, Vector2 b, Vector2 p)
    {
        var ab = b - a;
        float len2 = ab.LengthSquared();
        float t = len2 > 0 ? Math.Clamp(Vector2.Dot(p - a, ab) / len2, 0f, 1f) : 0f;
        // stay slightly inside the portal so the estimate does not hug walls
        t = Math.Clamp(t, 0.1f, 0.9f);
        return a + ab * t;
    }

    private void BuildPortals(Vector2 start, Vector2 goal)
    {
        _portals.Clear();
        _portals.Add((start, start));
        for (int i = 0; i + 1 < _corridor.Count; i++)
        {
            var from = _polys[_corridor[i]];
            NavLink link = default;
            foreach (var l in from.Links) if (l.To == _corridor[i + 1]) { link = l; break; }
            // Label portal ends relative to the travel direction (centroid -> portal midpoint).
            var c = from.Centroid; var mid = link.Midpoint;
            float side = Cross(mid - c, link.A - c);
            _portals.Add(side > 0 ? (link.A, link.B) : (link.B, link.A));
        }
        _portals.Add((goal, goal));
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    // Mikko Mononen's triarea2 convention.
    private static float TriArea2(Vector2 a, Vector2 b, Vector2 c)
    {
        float ax = b.X - a.X, ay = b.Y - a.Y, bx = c.X - a.X, by = c.Y - a.Y;
        return bx * ay - ax * by;
    }

    private static bool VEqual(Vector2 a, Vector2 b) => Vector2.DistanceSquared(a, b) < 1e-6f;

    /// <summary>Simple Stupid Funnel Algorithm over <see cref="_portals"/>.</summary>
    private void StringPull(List<Vector2> path)
    {
        var portals = _portals;
        Vector2 apex = portals[0].Left, left = portals[0].Left, right = portals[0].Right;
        int apexIndex = 0, leftIndex = 0, rightIndex = 0;
        path.Add(apex);
        for (int i = 1; i < portals.Count; i++)
        {
            var (pl, pr) = portals[i];
            // update right
            if (TriArea2(apex, right, pr) <= 0f)
            {
                if (VEqual(apex, right) || TriArea2(apex, left, pr) > 0f) { right = pr; rightIndex = i; }
                else
                {
                    apex = left; apexIndex = leftIndex;
                    if (!VEqual(path[^1], apex)) path.Add(apex);
                    left = right = apex; leftIndex = rightIndex = apexIndex;
                    i = apexIndex;
                    continue;
                }
            }
            // update left
            if (TriArea2(apex, left, pl) >= 0f)
            {
                if (VEqual(apex, left) || TriArea2(apex, right, pl) < 0f) { left = pl; leftIndex = i; }
                else
                {
                    apex = right; apexIndex = rightIndex;
                    if (!VEqual(path[^1], apex)) path.Add(apex);
                    left = right = apex; leftIndex = rightIndex = apexIndex;
                    i = apexIndex;
                    continue;
                }
            }
        }
        var end = portals[^1].Left;
        if (!VEqual(path[^1], end)) path.Add(end);
    }
}

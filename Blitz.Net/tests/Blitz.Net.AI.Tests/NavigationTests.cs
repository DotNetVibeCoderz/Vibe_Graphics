using System.Numerics;
using Blitz.Net.AI.Navigation;
using Blitz.Net.Mathematics;
using Blitz.Net.Navigation;

namespace Blitz.Net.AI.Tests;

public class NavigationTests
{
    internal static NavGrid RandomGrid(int seed, int w, int h, float blockChance, bool weighted)
    {
        var rng = new FastRandom((ulong)seed);
        var g = new NavGrid(w, h);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            if (rng.NextFloat() < blockChance) g.SetCost(x, y, 0);
            else if (weighted) g.SetCost(x, y, (byte)rng.Next(1, 6));
        }
        return g;
    }

    /// <summary>Independent reference: textbook Dijkstra over all cells with the NavGrid rules re-implemented here.</summary>
    internal static double BruteForceDijkstra(NavGrid g, GridPoint s, GridPoint t, GridConnectivity conn)
    {
        if (!g.IsWalkable(s) || !g.IsWalkable(t)) return double.PositiveInfinity;
        int w = g.Width, h = g.Height;
        var dist = new double[w * h];
        Array.Fill(dist, double.PositiveInfinity);
        var done = new bool[w * h];
        dist[s.Y * w + s.X] = 0;
        var pq = new PriorityQueue<int, double>();
        pq.Enqueue(s.Y * w + s.X, 0);
        while (pq.TryDequeue(out int cur, out double d))
        {
            if (done[cur]) continue;
            done[cur] = true;
            int cx = cur % w, cy = cur / w;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                bool diag = dx != 0 && dy != 0;
                if (diag && conn == GridConnectivity.Four) continue;
                int nx = cx + dx, ny = cy + dy;
                if (!g.IsWalkable(nx, ny)) continue;
                if (diag && (!g.IsWalkable(cx + dx, cy) || !g.IsWalkable(cx, cy + dy))) continue;
                double step = g.GetCost(nx, ny) * (diag ? Math.Sqrt(2) : 1.0);
                int ni = ny * w + nx;
                if (d + step < dist[ni]) { dist[ni] = d + step; pq.Enqueue(ni, d + step); }
            }
        }
        return dist[t.Y * w + t.X];
    }

    [Theory]
    [InlineData(GridConnectivity.Eight, false)]
    [InlineData(GridConnectivity.Eight, true)]
    [InlineData(GridConnectivity.Four, false)]
    [InlineData(GridConnectivity.Four, true)]
    public void AStar_IsOptimal_AgainstBruteForceDijkstra(GridConnectivity conn, bool weighted)
    {
        var astar = new AStarPathfinder();
        var path = new List<GridPoint>();
        int reachable = 0;
        for (int seed = 1; seed <= 150; seed++)
        {
            var rng = new FastRandom((ulong)seed * 977);
            int w = rng.Next(5, 40), h = rng.Next(5, 40);
            var g = RandomGrid(seed, w, h, rng.NextFloat(0.05f, 0.4f), weighted);
            var s = new GridPoint(rng.Next(w), rng.Next(h)); var t = new GridPoint(rng.Next(w), rng.Next(h));
            double expected = BruteForceDijkstra(g, s, t, conn);
            bool found = astar.FindPath(g, s, t, path, conn);
            Assert.Equal(!double.IsPositiveInfinity(expected), found);
            if (!found) { Assert.Empty(path); continue; }
            reachable++;
            Assert.Equal(s, path[0]);
            Assert.Equal(t, path[^1]);
            double cost = GridMoves.PathCost(g, path);
            Assert.False(double.IsNaN(cost), $"seed {seed}: path contains an illegal step");
            Assert.Equal(expected, cost, 9);
            Assert.Equal(expected, astar.LastPathCost, 9);
        }
        Assert.True(reachable > 50);
    }

    [Fact]
    public void AStar_HeuristicsAgreeOnCost()
    {
        var a = new AStarPathfinder { Heuristic = GridHeuristic.Auto };
        var d = new AStarPathfinder { Heuristic = GridHeuristic.None };
        var e = new AStarPathfinder { Heuristic = GridHeuristic.Euclidean };
        var p = new List<GridPoint>();
        for (int seed = 1; seed <= 40; seed++)
        {
            var g = RandomGrid(seed, 48, 48, 0.25f, seed % 2 == 0);
            var s = new GridPoint(0, 0); var t = new GridPoint(47, 47);
            g.SetCost(0, 0, 1); g.SetCost(47, 47, 1);
            bool fa = a.FindPath(g, s, t, p); double ca = a.LastPathCost;
            bool fd = d.FindPath(g, s, t, p); double cd = d.LastPathCost;
            bool fe = e.FindPath(g, s, t, p); double ce = e.LastPathCost;
            Assert.Equal(fd, fa); Assert.Equal(fd, fe);
            if (fd) { Assert.Equal(cd, ca, 9); Assert.Equal(cd, ce, 9); Assert.True(a.LastExpandedCount <= d.LastExpandedCount); }
        }
    }

    [Fact]
    public void AStar_NoCornerCutting()
    {
        // . #
        // # .   diagonal between the two open cells must be rejected
        var g = new NavGrid(2, 2);
        g.SetBlocked(1, 0); g.SetBlocked(0, 1);
        var p = new List<GridPoint>();
        Assert.False(new AStarPathfinder().FindPath(g, new(0, 0), new(1, 1), p));
        Assert.Empty(p);

        // with one side open, the path must go around (cost 2), not diagonally (cost 1.414)
        g.SetBlocked(1, 0, false);
        Assert.True(new AStarPathfinder().FindPath(g, new(0, 0), new(1, 1), p));
        Assert.Equal(3, p.Count);
        Assert.Equal(2.0, GridMoves.PathCost(g, p), 9);
    }

    [Fact]
    public void AStar_EdgeCases()
    {
        var g = new NavGrid(5, 5);
        var astar = new AStarPathfinder();
        var p = new List<GridPoint> { new(9, 9) };
        Assert.True(astar.FindPath(g, new(2, 2), new(2, 2), p));
        Assert.Equal([new GridPoint(2, 2)], p);
        g.SetBlocked(4, 4);
        Assert.False(astar.FindPath(g, new(0, 0), new(4, 4), p));
        Assert.Empty(p);
        Assert.False(astar.FindPath(g, new(-1, 0), new(1, 1), p));
        Assert.Equal("Managed A*", astar.Name);
        IGridPathfinder iface = astar;
        Assert.True(iface.FindPath(g, new(0, 0), new(3, 3), p));
    }

    [Fact]
    public void AStar_DiagonalCostUsesDestinationCost()
    {
        var g = new NavGrid(2, 2, defaultCost: 3);
        var p = new List<GridPoint>();
        var astar = new AStarPathfinder();
        Assert.True(astar.FindPath(g, new(0, 0), new(1, 1), p));
        Assert.Equal(3 * Math.Sqrt(2), astar.LastPathCost, 9);
    }

    [Fact]
    public void AStar_NoAllocationsAfterWarmup()
    {
        var g = RandomGrid(7, 64, 64, 0.2f, true);
        g.SetCost(0, 0, 1); g.SetCost(63, 63, 1);
        var astar = new AStarPathfinder();
        var p = new List<GridPoint>(4096);
        for (int i = 0; i < 5; i++) astar.FindPath(g, new(0, 0), new(63, 63), p);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) astar.FindPath(g, new(0, 0), new(63, 63), p);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Theory]
    [InlineData(GridConnectivity.Eight)]
    [InlineData(GridConnectivity.Four)]
    public void FlowField_MatchesAStarCosts_AndLeadsToGoal(GridConnectivity conn)
    {
        var astar = new AStarPathfinder();
        var p = new List<GridPoint>();
        for (int seed = 1; seed <= 25; seed++)
        {
            var g = RandomGrid(seed, 30, 24, 0.25f, seed % 2 == 0);
            var goal = new GridPoint(15, 12);
            g.SetCost(goal.X, goal.Y, 1);
            var ff = new FlowField(g);
            ff.Compute(goal, conn);
            Assert.False(ff.IsStale);
            for (int y = 0; y < g.Height; y += 3)
            for (int x = 0; x < g.Width; x += 2)
            {
                var start = new GridPoint(x, y);
                bool found = astar.FindPath(g, start, goal, p, conn);
                double c = ff.CostAt(start);
                Assert.Equal(found, !double.IsPositiveInfinity(c));
                if (!found) { Assert.Equal(Vector2.Zero, ff.GetDirection(start)); continue; }
                Assert.Equal(astar.LastPathCost, c, 9);
                // following the field reproduces the optimal cost
                var walk = new List<GridPoint> { start };
                var cur = start;
                for (int i = 0; i < 2000 && cur != goal; i++) { cur = ff.NextCell(cur); walk.Add(cur); }
                Assert.Equal(goal, cur);
                Assert.Equal(c, GridMoves.PathCost(g, walk), 9);
            }
            g.SetCost(0, 0, 2);
            Assert.True(ff.IsStale);
        }
    }

    [Fact]
    public void FlowField_MultipleGoals_PicksNearest()
    {
        var g = new NavGrid(20, 1);
        var ff = new FlowField(g);
        ff.Compute([new GridPoint(0, 0), new GridPoint(19, 0)]);
        Assert.Equal(new Vector2(-1, 0), ff.GetDirection(new(3, 0)));
        Assert.Equal(new Vector2(1, 0), ff.GetDirection(new(16, 0)));
        Assert.Equal(Vector2.Zero, ff.GetDirection(new(0, 0)));
    }

    [Fact]
    public void Smoother_RemovesRedundantWaypoints_AndKeepsLineOfSight()
    {
        var g = new NavGrid(20, 20);
        var astar = new AStarPathfinder();
        var p = new List<GridPoint>(); var s = new List<GridPoint>();
        Assert.True(astar.FindPath(g, new(0, 0), new(19, 7), p));
        PathSmoother.Smooth(g, p, s);
        Assert.Equal([new GridPoint(0, 0), new GridPoint(19, 7)], s);

        for (int seed = 1; seed <= 30; seed++)
        {
            var rg = RandomGrid(seed, 32, 32, 0.2f, false);
            rg.SetCost(0, 0, 1); rg.SetCost(31, 31, 1);
            if (!astar.FindPath(rg, new(0, 0), new(31, 31), p)) continue;
            PathSmoother.Smooth(rg, p, s);
            Assert.True(s.Count <= p.Count);
            Assert.Equal(p[0], s[0]); Assert.Equal(p[^1], s[^1]);
            for (int i = 1; i < s.Count; i++) Assert.True(PathSmoother.HasLineOfSight(rg, s[i - 1], s[i]));
        }
    }

    [Fact]
    public void LineOfSight_BlockedByWallsAndCorners()
    {
        var g = new NavGrid(5, 5);
        g.SetBlocked(2, 2);
        Assert.False(PathSmoother.HasLineOfSight(g, new(0, 2), new(4, 2)));
        Assert.True(PathSmoother.HasLineOfSight(g, new(0, 0), new(4, 0)));
        var c = new NavGrid(2, 2);
        c.SetBlocked(1, 0);
        Assert.False(PathSmoother.HasLineOfSight(c, new(0, 0), new(1, 1))); // corner squeeze
    }

    [Fact]
    public void NavMesh_FromGrid_StraightLineInOpenRoom()
    {
        var g = new NavGrid(10, 10) { CellSize = 1 };
        var mesh = NavMesh.FromGrid(g);
        Assert.Single(mesh.Polygons);
        var path = new List<Vector2>();
        Assert.True(mesh.FindPath(new(0.5f, 0.5f), new(9.5f, 8.5f), path));
        Assert.Equal(2, path.Count);
    }

    [Fact]
    public void NavMesh_LShapedCorridor_BendsAtCorner()
    {
        // ##########
        // #........#
        // #######..#
        // #######..#
        var rows = new[] { "##########", "#........#", "#######..#", "#######..#", "##########" };
        var g = new NavGrid(10, 5) { CellSize = 1 };
        for (int y = 0; y < 5; y++) for (int x = 0; x < 10; x++) g.SetCost(x, y, rows[y][x] == '#' ? (byte)0 : (byte)1);
        var mesh = NavMesh.FromGrid(g);
        Assert.True(mesh.Polygons.Count >= 2);
        var path = new List<Vector2>();
        Assert.True(mesh.FindPath(new(1.5f, 1.5f), new(7.5f, 3.5f), path));
        Assert.Equal(new Vector2(1.5f, 1.5f), path[0]);
        Assert.Equal(new Vector2(7.5f, 3.5f), path[^1]);
        Assert.Equal(3, path.Count);
        Assert.Equal(new Vector2(7, 2), path[1]); // the inner corner of the bend
        // every segment stays on walkable ground
        for (int i = 1; i < path.Count; i++)
            for (float t = 0; t <= 1; t += 0.02f)
            {
                var q = Vector2.Lerp(path[i - 1], path[i], t);
                Assert.True(mesh.FindPolygon(q) >= 0 || IsOnBorder(q), $"segment {i} leaves the mesh at {q}");
            }

        static bool IsOnBorder(Vector2 q) => MathF.Abs(q.X - MathF.Round(q.X)) < 1e-3f || MathF.Abs(q.Y - MathF.Round(q.Y)) < 1e-3f;
    }

    [Fact]
    public void NavMesh_ManualPolygons_AutoLink()
    {
        var mesh = new NavMesh();
        mesh.AddPolygon([new(0, 0), new(10, 0), new(10, 10), new(0, 10)]);
        mesh.AddPolygon([new(10, 0), new(20, 0), new(20, 10), new(10, 10)]);
        mesh.AutoLink();
        Assert.Single(mesh.Polygons[0].Links);
        var path = new List<Vector2>();
        Assert.True(mesh.FindPath(new(1, 5), new(19, 5), path));
        Assert.Equal(2, path.Count);
        Assert.False(mesh.FindPath(new(1, 5), new(30, 5), path));
    }

    [Fact]
    public void NavMesh_RandomGrids_PathsStayWalkable()
    {
        for (int seed = 1; seed <= 20; seed++)
        {
            var g = NavigationTests.RandomGrid(seed, 24, 24, 0.2f, false);
            g.CellSize = 1;
            g.SetCost(0, 0, 1); g.SetCost(23, 23, 1);
            var mesh = NavMesh.FromGrid(g);
            var path = new List<Vector2>();
            bool astar = new AStarPathfinder().FindPath(g, new(0, 0), new(23, 23), new List<GridPoint>(), GridConnectivity.Four);
            bool nm = mesh.FindPath(new(0.5f, 0.5f), new(23.5f, 23.5f), path);
            Assert.Equal(astar, nm);
            if (!nm) continue;
            for (int i = 1; i < path.Count; i++)
                for (float t = 0.01f; t < 1; t += 0.01f)
                {
                    var q = Vector2.Lerp(path[i - 1], path[i], t);
                    // allow points exactly on cell borders (portal edges)
                    var cell = new GridPoint((int)MathF.Floor(q.X), (int)MathF.Floor(q.Y));
                    bool ok = g.IsWalkable(cell) || g.IsWalkable((int)MathF.Floor(q.X - 1e-3f), (int)MathF.Floor(q.Y - 1e-3f))
                                                 || g.IsWalkable((int)MathF.Floor(q.X + 1e-3f), (int)MathF.Floor(q.Y + 1e-3f));
                    Assert.True(ok, $"seed {seed}: segment {i} crosses a wall at {q}");
                }
        }
    }
}

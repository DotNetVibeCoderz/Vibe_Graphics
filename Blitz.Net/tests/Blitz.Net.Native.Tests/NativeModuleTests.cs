using System.Numerics;
using System.Runtime.CompilerServices;
using Blitz.Net.Mathematics;
using Blitz.Net.Native;
using Blitz.Net.Native.Interop;
using Blitz.Net.Navigation;
using Blitz.Net.Particles;
using Blitz.Net.Physics;

namespace Blitz.Net.Native.Tests;

public sealed class NativeLibraryTests
{
    [Fact]
    public void Library_IsAvailable_WithCompatibleVersion()
    {
        Assert.True(BlitzNative.IsAvailable, BlitzNative.UnavailableReason);
        Assert.Equal(1u, BlitzNative.Version >> 16);
        Assert.Equal("1.0", BlitzNative.VersionString);
        Assert.Equal(15u, NativeMethods.blitz_native_features());
    }

    [Fact]
    public void InteropStructs_MatchRustLayout()
    {
        // Sizes of the #[repr(C)] structs in physics.rs
        Assert.Equal(84, Unsafe.SizeOf<BnShape>());
        Assert.Equal(148, Unsafe.SizeOf<BnBodyDesc>());
        Assert.Equal(16, Unsafe.SizeOf<BnFilter>());
        Assert.Equal(32, Unsafe.SizeOf<BnHit>());
        Assert.Equal(32, Unsafe.SizeOf<BnContact>());
        Assert.Equal(24, Unsafe.SizeOf<BnEvent>());
        Assert.Equal(24, Unsafe.SizeOf<ParticleForces>());
    }

    [Fact]
    public unsafe void Ffi_RejectsBadArguments_WithoutCrashing()
    {
        // null world / null buffers return error codes instead of crashing
        Assert.True(NativeMethods.blitz_particles_update(null, null, null, null, null, null, null, 10, null, 0.1f, 0) < 0);
        Assert.Equal(0, NativeMethods.blitz_particles_update(null, null, null, null, null, null, null, 0, null, 0.1f, 0));
        int rc = NativeMethods.blitz_astar_find_path(null, 4, 4, 0, 0, 1, 1, 8, null, 0, null);
        Assert.True(rc <= BnConst.AStarErrorBase);
        byte* grid = stackalloc byte[4] { 1, 1, 1, 1 };
        rc = NativeMethods.blitz_astar_find_path(grid, 2, 2, 0, 0, 1, 1, 5, null, 0, null); // bad connectivity
        Assert.True(rc <= BnConst.AStarErrorBase);

        using var w = new RapierPhysicsWorld();
        var h = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(2), Vector2.Zero));
        w.DestroyBody(h);
        w.DestroyBody(h); // stale: ignored
        Assert.Throws<ArgumentException>(() => w.GetPosition(h));
    }

    [Fact]
    public void Rapier_BatchReadback_TracksManyBodies()
    {
        using var w = new RapierPhysicsWorld();
        w.CreateBody(BodyDef.Static(PhysicsShape.Box(2000, 10), new Vector2(0, 10)));
        var bodies = new List<BodyHandle>();
        for (int i = 0; i < 500; i++) // grows the shared transform pool several times
            bodies.Add(w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(3), new Vector2(-1500 + i * 6, -10 - (i % 7) * 7))));
        for (int i = 0; i < 120; i++) w.Step(1 / 60f);
        foreach (var b in bodies) Assert.InRange(w.GetPosition(b).Y, -60f, 0f);
        Assert.Equal(501, w.BodyCount);
    }

    [Fact]
    public void BackendFactory_PrefersNative()
    {
        using var world = RapierPhysicsWorld.CreateOrManaged();
        Assert.IsType<RapierPhysicsWorld>(world);
        Assert.IsType<NativeParticleKernel>(NativeParticleKernel.CreateOrManaged());
    }
}

public sealed class NativePathfinderTests
{
    /// <summary>Reference Dijkstra with the shared semantics (destination cost, √2 diagonals, no corner cutting).</summary>
    private static double Dijkstra(NavGrid g, GridPoint s, GridPoint t, bool eight)
    {
        if (!g.IsWalkable(s) || !g.IsWalkable(t)) return double.PositiveInfinity;
        var dist = new double[g.Width * g.Height];
        Array.Fill(dist, double.PositiveInfinity);
        var pq = new PriorityQueue<int, double>();
        int si = s.Y * g.Width + s.X;
        dist[si] = 0; pq.Enqueue(si, 0);
        int[] dx = [1, -1, 0, 0, 1, -1, 1, -1], dy = [0, 0, 1, -1, 1, 1, -1, -1];
        while (pq.TryDequeue(out int cur, out double d))
        {
            if (d > dist[cur]) continue;
            int cx = cur % g.Width, cy = cur / g.Width;
            if (cx == t.X && cy == t.Y) return d;
            for (int k = 0; k < (eight ? 8 : 4); k++)
            {
                int nx = cx + dx[k], ny = cy + dy[k];
                if (!g.IsWalkable(nx, ny)) continue;
                bool diag = dx[k] != 0 && dy[k] != 0;
                if (diag && (!g.IsWalkable(nx, cy) || !g.IsWalkable(cx, ny))) continue;
                double nd = d + (diag ? Math.Sqrt(2) : 1) * g.GetCost(nx, ny);
                int ni = ny * g.Width + nx;
                if (nd < dist[ni]) { dist[ni] = nd; pq.Enqueue(ni, nd); }
            }
        }
        return double.PositiveInfinity;
    }

    private static double PathCost(NavGrid g, List<GridPoint> path)
    {
        double c = 0;
        for (int i = 1; i < path.Count; i++)
        {
            var a = path[i - 1]; var b = path[i];
            int ddx = Math.Abs(b.X - a.X), ddy = Math.Abs(b.Y - a.Y);
            Assert.True(ddx <= 1 && ddy <= 1 && ddx + ddy > 0, $"non-adjacent step {a}->{b}");
            Assert.True(g.IsWalkable(b));
            bool diag = ddx == 1 && ddy == 1;
            if (diag) Assert.True(g.IsWalkable(b.X, a.Y) && g.IsWalkable(a.X, b.Y), $"corner cut at {a}->{b}");
            c += (diag ? Math.Sqrt(2) : 1) * g.GetCost(b.X, b.Y);
        }
        return c;
    }

    private static NavGrid RandomGrid(int w, int h, int seed)
    {
        var g = new NavGrid(w, h);
        var rng = new Random(seed);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double r = rng.NextDouble();
                g.Costs[y * w + x] = r < 0.25 ? (byte)0 : r < 0.4 ? (byte)rng.Next(2, 6) : (byte)1;
            }
        return g;
    }

    [Theory]
    [InlineData(GridConnectivity.Eight)]
    [InlineData(GridConnectivity.Four)]
    public void PathCost_EqualsReferenceDijkstra(GridConnectivity conn)
    {
        var finder = new NativeGridPathfinder();
        var path = new List<GridPoint>();
        int checkedPaths = 0, unreachable = 0;
        for (int seed = 0; seed < 40; seed++)
        {
            var g = RandomGrid(48, 40, seed);
            var rng = new Random(seed * 31 + 7);
            for (int q = 0; q < 5; q++)
            {
                var s = new GridPoint(rng.Next(48), rng.Next(40));
                var t = new GridPoint(rng.Next(48), rng.Next(40));
                double reference = Dijkstra(g, s, t, conn == GridConnectivity.Eight);
                bool found = finder.FindPath(g, s, t, path, conn);
                if (double.IsPositiveInfinity(reference))
                {
                    Assert.False(found);
                    Assert.Empty(path);
                    unreachable++;
                    continue;
                }
                Assert.True(found, $"seed {seed}: no path {s}->{t} but Dijkstra found {reference}");
                Assert.Equal(s, path[0]);
                Assert.Equal(t, path[^1]);
                double cost = PathCost(g, path);
                Assert.Equal(reference, cost, 3);
                Assert.Equal(reference, finder.LastPathCost, 2);
                checkedPaths++;
            }
        }
        Assert.True(checkedPaths > 100, $"only {checkedPaths} reachable queries");
        Assert.True(unreachable > 0);
    }

    [Fact]
    public void LongPath_GrowsBuffer()
    {
        // serpentine maze → path far longer than the initial 512-cell buffer
        var g = new NavGrid(101, 101);
        for (int y = 1; y < 100; y += 2)
        {
            g.FillRect(0, y, 101, 1, 0);
            g.SetCost(y % 4 == 1 ? 100 : 0, y, 1);
        }
        var path = new List<GridPoint>();
        Assert.True(new NativeGridPathfinder().FindPath(g, new GridPoint(0, 0), new GridPoint(0, 100), path));
        Assert.True(path.Count > 2000);
        Assert.Equal(Dijkstra(g, new(0, 0), new(0, 100), true), PathCost(g, path), 3);
    }

    [Fact]
    public void TrivialCases()
    {
        var g = new NavGrid(5, 5);
        var path = new List<GridPoint>();
        var f = new NativeGridPathfinder();
        Assert.True(f.FindPath(g, new(2, 2), new(2, 2), path));
        Assert.Equal([new GridPoint(2, 2)], path);
        g.SetBlocked(4, 4);
        Assert.False(f.FindPath(g, new(0, 0), new(4, 4), path));
        Assert.False(f.FindPath(g, new(0, 0), new(9, 9), path)); // out of bounds
        Assert.Empty(path);
    }
}

public sealed class NativeParticleKernelTests
{
    private static ParticleBuffers Make(int n, int seed)
    {
        var b = new ParticleBuffers(n) { Count = n };
        var rng = new FastRandom((ulong)seed);
        for (int i = 0; i < n; i++)
        {
            b.PositionX[i] = rng.NextFloat() * 800 - 400; b.PositionY[i] = rng.NextFloat() * 600 - 300;
            b.VelocityX[i] = rng.NextFloat() * 200 - 100; b.VelocityY[i] = rng.NextFloat() * 200 - 100;
            b.Life[i] = b.MaxLife[i] = 0.5f + rng.NextFloat() * 2;
            b.Rotation[i] = rng.NextFloat() * 6; b.AngularVelocity[i] = rng.NextFloat() * 4 - 2;
        }
        return b;
    }

    private static void AssertSame(ParticleBuffers a, ParticleBuffers b)
    {
        static void Cmp(float[] x, float[] y, int n, string name)
        {
            for (int i = 0; i < n; i++)
                Assert.True(MathF.Abs(x[i] - y[i]) <= 1e-4f * MathF.Max(1, MathF.Abs(x[i])), $"{name}[{i}]: {x[i]} vs {y[i]}");
        }
        int n = a.Count;
        Cmp(a.PositionX, b.PositionX, n, "px"); Cmp(a.PositionY, b.PositionY, n, "py");
        Cmp(a.VelocityX, b.VelocityX, n, "vx"); Cmp(a.VelocityY, b.VelocityY, n, "vy");
        Cmp(a.Life, b.Life, n, "life"); Cmp(a.Rotation, b.Rotation, n, "rot");
    }

    [Theory]
    [InlineData(1, NativeParallelism.Never)]
    [InlineData(37, NativeParallelism.Never)]
    [InlineData(10_000, NativeParallelism.Never)]
    [InlineData(100_003, NativeParallelism.Always)]
    [InlineData(100_003, NativeParallelism.Auto)]
    public void MatchesManagedKernel(int count, NativeParallelism parallelism)
    {
        var managed = Make(count, 42);
        var native = Make(count, 42);
        var forces = new ParticleForces { GravityX = 3, GravityY = 400, Drag = 0.7f, AttractorX = 50, AttractorY = -20, AttractorStrength = 900 };
        var kernel = new NativeParticleKernel { Parallelism = parallelism };
        for (int step = 0; step < 30; step++)
        {
            ManagedParticleKernel.Instance.Update(managed, forces, 1 / 60f);
            kernel.Update(native, forces, 1 / 60f);
        }
        AssertSame(managed, native);
    }

    [Fact]
    public void MatchesManagedKernel_WithoutAttractor()
    {
        var managed = Make(4099, 7);
        var native = Make(4099, 7);
        var forces = new ParticleForces { GravityY = 980, Drag = 0.1f };
        for (int step = 0; step < 60; step++)
        {
            ManagedParticleKernel.Instance.Update(managed, forces, 1 / 60f);
            NativeParticleKernel.Instance.Update(native, forces, 1 / 60f);
        }
        AssertSame(managed, native);
    }

    [Fact]
    public void WorksInsideParticleSystem_EmptyBuffers()
    {
        var b = new ParticleBuffers(16);
        NativeParticleKernel.Instance.Update(b, default, 0.016f); // Count = 0: no-op
        Assert.Equal(0, b.Count);
    }
}

using System.Numerics;
using Blitz.Net.AI.Procedural;
using Blitz.Net.Navigation;

namespace Blitz.Net.AI.Tests;

public class ProceduralTests
{
    [Fact]
    public void Noise_IsDeterministic_Bounded_AndSeedDependent()
    {
        INoise2D[] a = [new PerlinNoise(5), new SimplexNoise(5), new ValueNoise(5)];
        INoise2D[] b = [new PerlinNoise(5), new SimplexNoise(5), new ValueNoise(5)];
        INoise2D[] c = [new PerlinNoise(6), new SimplexNoise(6), new ValueNoise(6)];
        for (int k = 0; k < a.Length; k++)
        {
            int differ = 0; float min = 1, max = -1;
            for (int i = 0; i < 2000; i++)
            {
                float x = i * 0.137f, y = i * 0.071f - 30;
                float v = a[k].Sample(x, y);
                Assert.Equal(v, b[k].Sample(x, y));
                Assert.InRange(v, -1f, 1f);
                if (MathF.Abs(v - c[k].Sample(x, y)) > 1e-4f) differ++;
                min = MathF.Min(min, v); max = MathF.Max(max, v);
            }
            Assert.True(differ > 1000, $"{a[k].GetType().Name} ignores the seed");
            Assert.True(max - min > 0.8f, $"{a[k].GetType().Name} range too small");
        }
    }

    [Fact]
    public void Fractals_AreBounded()
    {
        var n = new SimplexNoise(1);
        for (int i = 0; i < 500; i++)
        {
            float x = i * 0.31f, y = i * 0.17f;
            Assert.InRange(FractalNoise.Fbm(n, x, y), -1f, 1f);
            Assert.InRange(FractalNoise.Ridged(n, x, y), 0f, 1f);
            Assert.InRange(FractalNoise.Turbulence(n, x, y), 0f, 1f);
        }
        var map = new float[64 * 32];
        FractalNoise.FillFbm(new PerlinNoise(2), map, 64, 32, 16f);
        Assert.Contains(map, v => v != 0);
    }

    private static void AssertPlayable(TileGrid g)
    {
        Assert.True(g.CountWalkable() > 0);
        Assert.True(g.IsConnected(), "level must be one connected region\n" + g);
        for (int x = 0; x < g.Width; x++) { Assert.False(g.IsWalkable(x, 0)); Assert.False(g.IsWalkable(x, g.Height - 1)); }
        for (int y = 0; y < g.Height; y++) { Assert.False(g.IsWalkable(0, y)); Assert.False(g.IsWalkable(g.Width - 1, y)); }
    }

    [Fact]
    public void Caves_DeterministicPerSeed_AndConnected()
    {
        for (int seed = 0; seed < 40; seed++)
        {
            var a = CellularAutomataCaves.Generate(60, 40, seed);
            var b = CellularAutomataCaves.Generate(60, 40, seed);
            Assert.Equal(a.Cells, b.Cells);
            AssertPlayable(a);
        }
        Assert.NotEqual(CellularAutomataCaves.Generate(60, 40, 1).Cells, CellularAutomataCaves.Generate(60, 40, 2).Cells);
        var largestOnly = CellularAutomataCaves.Generate(60, 40, 3, new CellularAutomataCaves.Options { ConnectRegions = false });
        AssertPlayable(largestOnly);
    }

    [Fact]
    public void Bsp_DeterministicPerSeed_RoomsConnected()
    {
        for (int seed = 0; seed < 40; seed++)
        {
            var a = BspDungeon.Generate(64, 48, seed);
            var b = BspDungeon.Generate(64, 48, seed);
            Assert.Equal(a.Grid.Cells, b.Grid.Cells);
            Assert.True(a.Rooms.Count >= 2);
            AssertPlayable(a.Grid);
            foreach (var r in a.Rooms) Assert.Equal(Tiles.Floor, a.Grid[r.X + r.Width / 2, r.Y + r.Height / 2]);
        }
    }

    [Fact]
    public void DrunkardWalk_DeterministicPerSeed_CoverageAndConnected()
    {
        for (int seed = 0; seed < 30; seed++)
        {
            var a = DrunkardWalk.Generate(50, 30, seed, 0.35f);
            Assert.Equal(a.Cells, DrunkardWalk.Generate(50, 30, seed, 0.35f).Cells);
            AssertPlayable(a);
            Assert.True(a.CountWalkable() >= (int)(48 * 28 * 0.3f));
        }
    }

    [Fact]
    public void Poisson_RespectsMinimumDistance_AndIsDeterministic()
    {
        var pts = PoissonDisk.Sample(400, 300, 20, seed: 4);
        Assert.Equal(pts, PoissonDisk.Sample(400, 300, 20, seed: 4));
        Assert.True(pts.Count > 100);
        for (int i = 0; i < pts.Count; i++)
        {
            Assert.InRange(pts[i].X, 0, 400); Assert.InRange(pts[i].Y, 0, 300);
            for (int j = i + 1; j < pts.Count; j++) Assert.True(Vector2.Distance(pts[i], pts[j]) >= 20 - 1e-3f);
        }
    }

    [Fact]
    public void Wfc_OutputOnlyContainsLearnedAdjacencies()
    {
        // sample: water(5) touches sand(8), sand touches grass(0); water never touches grass
        var rows = new[]
        {
            "55880000",
            "55880000",
            "55588000",
            "55588000",
            "55880000",
        };
        var sample = new int[8, 5];
        for (int y = 0; y < 5; y++) for (int x = 0; x < 8; x++) sample[x, y] = rows[y][x] - '0';
        var wfc = new WaveFunctionCollapse(sample);
        Assert.False(wfc.IsAllowed(5, 0, 1, 0));
        Assert.True(wfc.IsAllowed(5, 8, 1, 0));

        for (int seed = 0; seed < 20; seed++)
        {
            var output = wfc.Run(24, 16, seed);
            Assert.NotNull(output);
            Assert.Equal(output, wfc.Run(24, 16, seed));
            for (int y = 0; y < 16; y++)
            for (int x = 0; x < 24; x++)
            {
                if (x + 1 < 24) Assert.True(wfc.IsAllowed(output![x, y], output[x + 1, y], 1, 0), $"seed {seed} ({x},{y}) right");
                if (y + 1 < 16) Assert.True(wfc.IsAllowed(output![x, y], output[x, y + 1], 0, 1), $"seed {seed} ({x},{y}) down");
            }
        }
    }

    [Fact]
    public void Wfc_HonoursConstraints()
    {
        var rows = new[] { "1111", "1001", "1001", "1111" };
        var sample = new int[4, 4];
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) sample[x, y] = rows[y][x] - '0';
        var wfc = new WaveFunctionCollapse(sample);
        var outp = wfc.Run(12, 10, 3, (x, y) => x == 0 || y == 0 || x == 11 || y == 9 ? 1 : null);
        Assert.NotNull(outp);
        for (int x = 0; x < 12; x++) { Assert.Equal(1, outp![x, 0]); Assert.Equal(1, outp[x, 9]); }
    }

    [Fact]
    public void TileGrid_Helpers()
    {
        var g = TileGrid.FromAscii(["#####", "#..##", "##.##", "#.#.#", "#####"]);
        Assert.Equal(5, g.CountWalkable());
        Assert.False(g.IsConnected());
        Assert.Equal(3, g.GetRegions().Count);
        g.ConnectRegions();
        Assert.True(g.IsConnected());
        Assert.True(g.PlaceSpawnAndExit(new GridPoint(1, 1)));
        Assert.Equal(new GridPoint(1, 1), g.Find(Tiles.Spawn));
        Assert.NotNull(g.Find(Tiles.Exit));
        var nav = g.ToNavGrid(8);
        Assert.Equal(g.CountWalkable(), nav.Costs.Count(c => c != 0));
        var arr = g.ToArray();
        Assert.Equal(g.Cells, TileGrid.FromArray(arr).Cells);
        Assert.Equal(g.ToAscii(), TileGrid.FromAscii(g.ToAscii()).ToAscii());

        var islands = TileGrid.FromAscii(["#####", "#.#.#", "#####"]);
        Assert.Equal(1, islands.KeepLargestRegion());
        Assert.True(islands.IsConnected());
    }
}

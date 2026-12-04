using System.Numerics;
using Blitz.Net.Mathematics;
using Blitz.Net.Navigation;

namespace Blitz.Net.AI.Procedural;

/// <summary>
/// Cave generator using a cellular automaton ("4-5 rule"): random fill, then repeated smoothing where a cell
/// becomes wall when it has ≥ <see cref="Options.BirthLimit"/> wall neighbours. The result is post-processed so
/// it is always one connected cave with closed borders.
/// </summary>
public static class CellularAutomataCaves
{
    public sealed record Options
    {
        /// <summary>Initial wall probability.</summary>
        public float FillChance { get; init; } = 0.45f;
        public int Iterations { get; init; } = 5;
        /// <summary>A cell becomes / stays wall with at least this many wall neighbours (of 8).</summary>
        public int BirthLimit { get; init; } = 5;
        /// <summary>A wall survives with at least this many wall neighbours.</summary>
        public int SurvivalLimit { get; init; } = 4;
        /// <summary>Connect separate caves with tunnels (true) or delete all but the largest (false).</summary>
        public bool ConnectRegions { get; init; } = true;
        /// <summary>Delete regions smaller than this before connecting (avoids pointless 1-cell pockets).</summary>
        public int MinRegionSize { get; init; } = 12;
    }

    public static TileGrid Generate(int width, int height, int seed, Options? options = null)
    {
        options ??= new Options();
        var rng = new FastRandom((ulong)(uint)seed * 2654435761UL + 17);
        var grid = new TileGrid(width, height, Tiles.Floor);
        var cells = grid.Cells;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            bool border = x == 0 || y == 0 || x == width - 1 || y == height - 1;
            cells[y * width + x] = border || rng.NextFloat() < options.FillChance ? Tiles.Wall : Tiles.Floor;
        }

        var next = new int[cells.Length];
        for (int it = 0; it < options.Iterations; it++)
        {
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int walls = 0;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = x + dx, ny = y + dy;
                    if (!grid.InBounds(nx, ny) || cells[ny * width + nx] == Tiles.Wall) walls++;
                }
                bool isWall = cells[y * width + x] == Tiles.Wall;
                next[y * width + x] = (isWall ? walls >= options.SurvivalLimit : walls >= options.BirthLimit) ? Tiles.Wall : Tiles.Floor;
            }
            Array.Copy(next, cells, cells.Length);
        }
        grid.SetBorder();
        Finalise(grid, options.ConnectRegions, options.MinRegionSize);
        return grid;
    }

    internal static void Finalise(TileGrid grid, bool connect, int minRegionSize)
    {
        var regions = grid.GetRegions();
        if (regions.Count == 0)
        {
            // degenerate: carve a room in the middle so there is always something walkable
            grid.FillRect(grid.Width / 4, grid.Height / 4, Math.Max(1, grid.Width / 2), Math.Max(1, grid.Height / 2), Tiles.Floor);
            grid.SetBorder();
            return;
        }
        for (int r = 1; r < regions.Count; r++)
            if (regions[r].Count < minRegionSize || !connect)
                foreach (var p in regions[r]) grid[p] = Tiles.Wall;
        if (connect) grid.ConnectRegions();
    }
}

/// <summary>Result of <see cref="BspDungeon.Generate"/>.</summary>
public sealed class DungeonLayout
{
    public required TileGrid Grid { get; init; }
    public required List<RectI> Rooms { get; init; }
    /// <summary>Room index pairs connected by corridors.</summary>
    public required List<(int A, int B)> Connections { get; init; }
}

/// <summary>
/// Binary space partition dungeon: the map is split recursively into leaves, a room is placed in each leaf,
/// and sibling subtrees are joined with L-shaped corridors — so every room is reachable by construction.
/// </summary>
public static class BspDungeon
{
    public sealed record Options
    {
        public int MinLeafSize { get; init; } = 10;
        public int MinRoomSize { get; init; } = 4;
        public int MaxDepth { get; init; } = 6;
        /// <summary>Space kept between a room and its leaf border.</summary>
        public int Padding { get; init; } = 1;
    }

    private sealed class Leaf(RectI area)
    {
        public RectI Area = area;
        public Leaf? A, B;
        public int Room = -1;
    }

    public static DungeonLayout Generate(int width, int height, int seed, Options? options = null)
    {
        options ??= new Options();
        var rng = new FastRandom((ulong)(uint)seed * 0x9E3779B97F4A7C15UL + 3);
        var grid = new TileGrid(width, height, Tiles.Wall);
        var rooms = new List<RectI>();
        var connections = new List<(int, int)>();
        var root = new Leaf(new RectI(1, 1, width - 2, height - 2));
        Split(root, 0);
        CreateRooms(root);
        Connect(root);
        grid.SetBorder();
        if (rooms.Count == 0)
        {
            var r = new RectI(1, 1, Math.Max(1, width - 2), Math.Max(1, height - 2));
            grid.FillRect(r.X, r.Y, r.Width, r.Height, Tiles.Floor);
            rooms.Add(r);
        }
        return new DungeonLayout { Grid = grid, Rooms = rooms, Connections = connections };

        void Split(Leaf leaf, int depth)
        {
            if (depth >= options.MaxDepth) return;
            var a = leaf.Area;
            bool canH = a.Height >= options.MinLeafSize * 2, canV = a.Width >= options.MinLeafSize * 2;
            if (!canH && !canV) return;
            bool horizontal = canH && (!canV || (a.Height > a.Width * 1.25f || (a.Width <= a.Height * 1.25f && rng.NextBool())));
            if (horizontal)
            {
                int cut = rng.Next(options.MinLeafSize, a.Height - options.MinLeafSize + 1);
                leaf.A = new Leaf(new RectI(a.X, a.Y, a.Width, cut));
                leaf.B = new Leaf(new RectI(a.X, a.Y + cut, a.Width, a.Height - cut));
            }
            else
            {
                int cut = rng.Next(options.MinLeafSize, a.Width - options.MinLeafSize + 1);
                leaf.A = new Leaf(new RectI(a.X, a.Y, cut, a.Height));
                leaf.B = new Leaf(new RectI(a.X + cut, a.Y, a.Width - cut, a.Height));
            }
            Split(leaf.A, depth + 1);
            Split(leaf.B, depth + 1);
        }

        void CreateRooms(Leaf leaf)
        {
            if (leaf.A != null) { CreateRooms(leaf.A); CreateRooms(leaf.B!); return; }
            var a = leaf.Area;
            int pad = options.Padding;
            int maxW = a.Width - pad * 2, maxH = a.Height - pad * 2;
            if (maxW < 1 || maxH < 1) return;
            int minW = Math.Min(options.MinRoomSize, maxW), minH = Math.Min(options.MinRoomSize, maxH);
            int w = rng.Next(minW, maxW + 1), h = rng.Next(minH, maxH + 1);
            int x = a.X + pad + rng.Next(0, maxW - w + 1), y = a.Y + pad + rng.Next(0, maxH - h + 1);
            var room = new RectI(x, y, w, h);
            leaf.Room = rooms.Count;
            rooms.Add(room);
            grid.FillRect(x, y, w, h, Tiles.Floor);
        }

        // Returns a representative room of the subtree and joins the two halves.
        int Connect(Leaf leaf)
        {
            if (leaf.A == null) return leaf.Room;
            int ra = Connect(leaf.A), rb = Connect(leaf.B!);
            if (ra < 0) return rb;
            if (rb < 0) return ra;
            var ca = Center(rooms[ra]); var cb = Center(rooms[rb]);
            if (rng.NextBool()) grid.CarveL(ca, cb);
            else { grid.CarveL(cb, ca); }
            connections.Add((ra, rb));
            return rng.NextBool() ? ra : rb;
        }
    }

    private static GridPoint Center(RectI r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);
}

/// <summary>Drunkard's walk: random walkers carve floor until a target coverage is reached. Organic, always connected.</summary>
public static class DrunkardWalk
{
    /// <param name="coverage">Fraction of interior cells to turn into floor (0..0.9).</param>
    /// <param name="walkers">Walkers restart from already-carved cells, which keeps the result connected.</param>
    public static TileGrid Generate(int width, int height, int seed, float coverage = 0.4f, int walkers = 4, int maxStepsPerWalker = 0)
    {
        var rng = new FastRandom((ulong)(uint)seed * 0xD6E8FEB86659FD93UL + 5);
        var grid = new TileGrid(width, height, Tiles.Wall);
        int interior = Math.Max(1, (width - 2) * (height - 2));
        int target = (int)(interior * Math.Clamp(coverage, 0.01f, 0.9f));
        if (maxStepsPerWalker <= 0) maxStepsPerWalker = interior * 4 / Math.Max(1, walkers) + 100;
        var carved = new List<GridPoint>();
        var start = new GridPoint(width / 2, height / 2);
        if (width < 3 || height < 3) { grid.Fill(Tiles.Floor); return grid; }
        grid[start] = Tiles.Floor; carved.Add(start);
        int floor = 1;
        ReadOnlySpan<int> dx = [1, -1, 0, 0];
        ReadOnlySpan<int> dy = [0, 0, 1, -1];
        int round = 0;
        while (floor < target && round < walkers * 64)
        {
            var p = carved[rng.Next(carved.Count)];
            for (int s = 0; s < maxStepsPerWalker && floor < target; s++)
            {
                int d = rng.Next(4);
                int nx = Math.Clamp(p.X + dx[d], 1, width - 2), ny = Math.Clamp(p.Y + dy[d], 1, height - 2);
                p = new GridPoint(nx, ny);
                if (grid[p] == Tiles.Wall) { grid[p] = Tiles.Floor; carved.Add(p); floor++; }
            }
            round++;
        }
        return grid;
    }
}

/// <summary>Bridson's Poisson-disk sampling: evenly spread random points, no two closer than the radius.</summary>
public static class PoissonDisk
{
    /// <param name="k">Candidates tried around each active point before it is retired (30 is standard).</param>
    public static List<Vector2> Sample(float width, float height, float radius, int seed, int k = 30, int maxPoints = int.MaxValue)
    {
        if (radius <= 0) throw new ArgumentOutOfRangeException(nameof(radius));
        var rng = new FastRandom((ulong)(uint)seed * 0xA24BAED4963EE407UL + 11);
        float cell = radius / MathF.Sqrt(2);
        int gw = Math.Max(1, (int)MathF.Ceiling(width / cell)), gh = Math.Max(1, (int)MathF.Ceiling(height / cell));
        var grid = new int[gw * gh];
        Array.Fill(grid, -1);
        var points = new List<Vector2>();
        var active = new List<int>();
        float r2 = radius * radius;

        Add(new Vector2(rng.NextFloat() * width, rng.NextFloat() * height));
        while (active.Count > 0 && points.Count < maxPoints)
        {
            int ai = rng.Next(active.Count);
            var p = points[active[ai]];
            bool found = false;
            for (int t = 0; t < k; t++)
            {
                float ang = rng.NextFloat() * MathB.Tau;
                float dist = radius * (1 + rng.NextFloat());
                var c = p + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * dist;
                if (c.X < 0 || c.Y < 0 || c.X >= width || c.Y >= height || !Fits(c)) continue;
                Add(c); found = true; break;
            }
            if (!found) { active[ai] = active[^1]; active.RemoveAt(active.Count - 1); }
        }
        return points;

        void Add(Vector2 p)
        {
            points.Add(p); active.Add(points.Count - 1);
            grid[Math.Min(gh - 1, (int)(p.Y / cell)) * gw + Math.Min(gw - 1, (int)(p.X / cell))] = points.Count - 1;
        }

        bool Fits(Vector2 c)
        {
            int cx = (int)(c.X / cell), cy = (int)(c.Y / cell);
            for (int y = Math.Max(0, cy - 2); y <= Math.Min(gh - 1, cy + 2); y++)
            for (int x = Math.Max(0, cx - 2); x <= Math.Min(gw - 1, cx + 2); x++)
            {
                int idx = grid[y * gw + x];
                if (idx >= 0 && Vector2.DistanceSquared(points[idx], c) < r2) return false;
            }
            return true;
        }
    }
}

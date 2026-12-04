namespace Blitz.Net.Navigation;

/// <summary>A grid cell coordinate.</summary>
public readonly record struct GridPoint(int X, int Y)
{
    public static GridPoint operator +(GridPoint a, GridPoint b) => new(a.X + b.X, a.Y + b.Y);
    public override string ToString() => $"({X},{Y})";
}

/// <summary>Neighbour connectivity for grid pathfinding.</summary>
public enum GridConnectivity : byte
{
    /// <summary>Up, down, left, right.</summary>
    Four = 4,
    /// <summary>Includes diagonals; corner cutting past blocked cells is not allowed.</summary>
    Eight = 8,
}

/// <summary>
/// A walkability/cost grid. Each cell holds a cost byte: 0 = blocked, 1 = normal, higher = more expensive
/// (mud, water). Stored as one flat row-major array so it can be pinned and passed to native code.
/// </summary>
public sealed class NavGrid
{
    public int Width { get; }
    public int Height { get; }
    /// <summary>Cell size in world units, for converting between world and grid space.</summary>
    public float CellSize { get; set; } = 16f;
    /// <summary>Row-major costs; 0 blocks.</summary>
    public byte[] Costs { get; }

    /// <summary>Incremented whenever a cell changes, so caches (flow fields, native copies) can refresh.</summary>
    public int Version { get; private set; }

    public NavGrid(int width, int height, byte defaultCost = 1)
    {
        Width = width; Height = height;
        Costs = new byte[width * height];
        Array.Fill(Costs, defaultCost);
    }

    public bool InBounds(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;
    public bool InBounds(GridPoint p) => InBounds(p.X, p.Y);
    public byte GetCost(int x, int y) => InBounds(x, y) ? Costs[y * Width + x] : (byte)0;
    public bool IsWalkable(int x, int y) => GetCost(x, y) != 0;
    public bool IsWalkable(GridPoint p) => IsWalkable(p.X, p.Y);

    public void SetCost(int x, int y, byte cost)
    {
        if (!InBounds(x, y)) return;
        Costs[y * Width + x] = cost;
        Version++;
    }

    public void SetBlocked(int x, int y, bool blocked = true) => SetCost(x, y, blocked ? (byte)0 : (byte)1);

    public void FillRect(int x, int y, int w, int h, byte cost)
    {
        for (int j = Math.Max(0, y); j < Math.Min(Height, y + h); j++)
        for (int i = Math.Max(0, x); i < Math.Min(Width, x + w); i++)
            Costs[j * Width + i] = cost;
        Version++;
    }

    public GridPoint WorldToCell(System.Numerics.Vector2 world) => new((int)MathF.Floor(world.X / CellSize), (int)MathF.Floor(world.Y / CellSize));
    public System.Numerics.Vector2 CellToWorld(GridPoint cell) => new((cell.X + 0.5f) * CellSize, (cell.Y + 0.5f) * CellSize);
}

/// <summary>
/// Finds a path between two cells of a <see cref="NavGrid"/>. Implemented by the managed A* in
/// <c>Blitz.Net.AI</c> and the Rust A* in <c>Blitz.Net.Native</c>; both must return the same optimal path
/// cost. Diagonal steps cost √2 × the destination cell's cost, straight steps 1 × the cost.
/// </summary>
public interface IGridPathfinder
{
    string Name { get; }

    /// <summary>
    /// Clears <paramref name="path"/> and fills it with cells from <paramref name="start"/> to
    /// <paramref name="goal"/> inclusive. Returns false (and leaves the path empty) when unreachable.
    /// </summary>
    bool FindPath(NavGrid grid, GridPoint start, GridPoint goal, List<GridPoint> path, GridConnectivity connectivity = GridConnectivity.Eight);
}

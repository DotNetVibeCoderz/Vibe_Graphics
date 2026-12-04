using System.Runtime.CompilerServices;
using Blitz.Net.Navigation;

namespace Blitz.Net.AI.Navigation;

/// <summary>Heuristic used by <see cref="AStarPathfinder"/>.</summary>
public enum GridHeuristic : byte
{
    /// <summary>Octile distance for 8-connectivity, Manhattan for 4-connectivity (the tight admissible choice).</summary>
    Auto,
    /// <summary>No heuristic: plain Dijkstra. Slower, but useful as a reference.</summary>
    None,
    /// <summary>Straight-line distance (admissible for both connectivities, weaker than Auto).</summary>
    Euclidean,
}

/// <summary>
/// Min-heap of (priority, node) pairs used by the grid searches. Duplicates are allowed instead of
/// decrease-key ("lazy deletion"): stale entries are skipped when popped. Arrays grow and are reused.
/// </summary>
internal sealed class NodeHeap
{
    private double[] _prio = new double[256];
    private double[] _tie = new double[256];
    private int[] _node = new int[256];
    public int Count;

    public void Clear() => Count = 0;

    public void Push(double priority, double tie, int node)
    {
        if (Count == _node.Length)
        {
            Array.Resize(ref _prio, Count * 2); Array.Resize(ref _tie, Count * 2); Array.Resize(ref _node, Count * 2);
        }
        int i = Count++;
        while (i > 0)
        {
            int parent = (i - 1) >> 1;
            if (!Less(priority, tie, _prio[parent], _tie[parent])) break;
            _prio[i] = _prio[parent]; _tie[i] = _tie[parent]; _node[i] = _node[parent];
            i = parent;
        }
        _prio[i] = priority; _tie[i] = tie; _node[i] = node;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Less(double p1, double t1, double p2, double t2) => p1 < p2 || (p1 == p2 && t1 > t2);

    public int Pop(out double priority)
    {
        int result = _node[0];
        priority = _prio[0];
        int last = --Count;
        if (last > 0)
        {
            double p = _prio[last], t = _tie[last]; int n = _node[last];
            int i = 0;
            while (true)
            {
                int c = 2 * i + 1;
                if (c >= last) break;
                if (c + 1 < last && Less(_prio[c + 1], _tie[c + 1], _prio[c], _tie[c])) c++;
                if (!Less(_prio[c], _tie[c], p, t)) break;
                _prio[i] = _prio[c]; _tie[i] = _tie[c]; _node[i] = _node[c];
                i = c;
            }
            _prio[i] = p; _tie[i] = t; _node[i] = n;
        }
        return result;
    }
}

/// <summary>
/// Shared grid-move rules so A*, flow fields and the brute-force checks agree exactly with
/// <see cref="NavGrid"/>'s contract: cost 0 blocks; a straight step costs the destination cell's cost; a
/// diagonal step costs √2 × the destination cost and is only allowed when both orthogonally adjacent
/// cells are walkable (no corner cutting).
/// </summary>
public static class GridMoves
{
    public const double Sqrt2 = 1.4142135623730951;

    /// <summary>dx for directions 0..7: E, W, S, N, SE, SW, NE, NW (first four are straight).</summary>
    public static ReadOnlySpan<int> Dx => s_dx;
    private static readonly int[] s_dx = [1, -1, 0, 0, 1, -1, 1, -1];
    /// <summary>dy for directions 0..7.</summary>
    public static ReadOnlySpan<int> Dy => s_dy;
    private static readonly int[] s_dy = [0, 0, 1, -1, 1, 1, -1, -1];

    /// <summary>
    /// Cost of stepping from (x,y) in direction <paramref name="dir"/>, or a negative value when the move is illegal.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double StepCost(byte[] costs, int width, int height, int x, int y, int dir)
    {
        int dx = Dx[dir], dy = Dy[dir];
        int nx = x + dx, ny = y + dy;
        if ((uint)nx >= (uint)width || (uint)ny >= (uint)height) return -1;
        byte c = costs[ny * width + nx];
        if (c == 0) return -1;
        if (dir < 4) return c;
        // no corner cutting: both orthogonal neighbours must be open
        if (costs[y * width + nx] == 0 || costs[ny * width + x] == 0) return -1;
        return Sqrt2 * c;
    }

    /// <summary>Total cost of a path under the NavGrid rules, or <see cref="double.NaN"/> if any step is illegal.</summary>
    public static double PathCost(NavGrid grid, IReadOnlyList<GridPoint> path)
    {
        double total = 0;
        for (int i = 1; i < path.Count; i++)
        {
            int dx = path[i].X - path[i - 1].X, dy = path[i].Y - path[i - 1].Y;
            int dir = -1;
            for (int d = 0; d < 8; d++) if (Dx[d] == dx && Dy[d] == dy) { dir = d; break; }
            if (dir < 0) return double.NaN;
            double c = StepCost(grid.Costs, grid.Width, grid.Height, path[i - 1].X, path[i - 1].Y, dir);
            if (c < 0) return double.NaN;
            total += c;
        }
        return total;
    }
}

/// <summary>
/// Managed A* over a <see cref="NavGrid"/>, implementing the engine's <see cref="IGridPathfinder"/> contract
/// (same optimal costs as the Rust implementation). All buffers are owned by the instance and reused:
/// after the first search on a grid size there are no per-call allocations (apart from growing the caller's
/// path list). Not thread-safe: use one instance per thread.
/// </summary>
public sealed class AStarPathfinder : IGridPathfinder
{
    private double[] _g = [];
    private int[] _parent = [];
    private int[] _openStamp = [];   // == _stamp when g/parent are valid for this search
    private int[] _closedStamp = [];
    private int _stamp;
    private readonly NodeHeap _heap = new();
    private NavGrid? _minCostGrid;
    private int _minCostVersion = -1;
    private byte _minCost = 1;

    public string Name => "Managed A*";

    public GridHeuristic Heuristic { get; set; } = GridHeuristic.Auto;

    /// <summary>Cost of the last path found (NaN when none).</summary>
    public double LastPathCost { get; private set; } = double.NaN;
    /// <summary>Cells expanded by the last search (for profiling / heuristic comparison).</summary>
    public int LastExpandedCount { get; private set; }

    public bool FindPath(NavGrid grid, GridPoint start, GridPoint goal, List<GridPoint> path, GridConnectivity connectivity = GridConnectivity.Eight)
    {
        path.Clear();
        LastPathCost = double.NaN;
        LastExpandedCount = 0;
        if (!grid.IsWalkable(start) || !grid.IsWalkable(goal)) return false;

        int w = grid.Width, h = grid.Height, n = w * h;
        EnsureCapacity(n);
        if (++_stamp == int.MaxValue) { Array.Clear(_openStamp); Array.Clear(_closedStamp); _stamp = 1; }
        int stamp = _stamp;

        var costs = grid.Costs;
        int dirs = connectivity == GridConnectivity.Four ? 4 : 8;
        double hScale = MinCost(grid);
        var heuristic = Heuristic;
        int gx = goal.X, gy = goal.Y;
        int startIdx = start.Y * w + start.X, goalIdx = goal.Y * w + goal.X;

        _heap.Clear();
        _g[startIdx] = 0; _parent[startIdx] = -1; _openStamp[startIdx] = stamp;
        _heap.Push(H(start.X, start.Y), 0, startIdx);
        int expanded = 0;

        while (_heap.Count > 0)
        {
            int cur = _heap.Pop(out double f);
            if (_closedStamp[cur] == stamp) continue; // stale duplicate
            _closedStamp[cur] = stamp;
            expanded++;
            if (cur == goalIdx) break;
            int cx = cur % w, cy = cur / w;
            double gCur = _g[cur];
            for (int d = 0; d < dirs; d++)
            {
                double step = GridMoves.StepCost(costs, w, h, cx, cy, d);
                if (step < 0) continue;
                int nx = cx + GridMoves.Dx[d], ny = cy + GridMoves.Dy[d];
                int ni = ny * w + nx;
                if (_closedStamp[ni] == stamp) continue;
                double ng = gCur + step;
                if (_openStamp[ni] == stamp && ng >= _g[ni]) continue;
                _openStamp[ni] = stamp; _g[ni] = ng; _parent[ni] = cur;
                _heap.Push(ng + H(nx, ny), ng, ni);
            }
        }
        LastExpandedCount = expanded;
        if (_closedStamp[goalIdx] != stamp) return false;

        for (int i = goalIdx; i != -1; i = _parent[i]) path.Add(new GridPoint(i % w, i / w));
        path.Reverse();
        LastPathCost = _g[goalIdx];
        return true;

        double H(int x, int y)
        {
            if (heuristic == GridHeuristic.None) return 0;
            int dx = Math.Abs(x - gx), dy = Math.Abs(y - gy);
            if (heuristic == GridHeuristic.Euclidean) return Math.Sqrt(dx * dx + dy * dy) * hScale;
            if (dirs == 4) return (dx + dy) * hScale;
            int mn = Math.Min(dx, dy), mx = Math.Max(dx, dy);
            // octile distance; the tiny factor keeps it strictly admissible despite float rounding
            return ((mx - mn) + GridMoves.Sqrt2 * mn) * hScale * 0.999999;
        }
    }

    private void EnsureCapacity(int n)
    {
        if (_g.Length >= n) return;
        _g = new double[n]; _parent = new int[n]; _openStamp = new int[n]; _closedStamp = new int[n];
        _stamp = 0;
    }

    /// <summary>The cheapest walkable cell cost scales the heuristic so it stays admissible on weighted grids.</summary>
    private double MinCost(NavGrid grid)
    {
        if (!ReferenceEquals(grid, _minCostGrid) || grid.Version != _minCostVersion)
        {
            byte min = 255;
            foreach (var c in grid.Costs) if (c != 0 && c < min) min = c;
            _minCost = min; _minCostGrid = grid; _minCostVersion = grid.Version;
        }
        return _minCost;
    }
}

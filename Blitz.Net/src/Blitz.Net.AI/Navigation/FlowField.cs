using System.Numerics;
using Blitz.Net.Navigation;

namespace Blitz.Net.AI.Navigation;

/// <summary>
/// A flow field for steering many agents to the same goal(s). <see cref="Compute(GridPoint, GridConnectivity)"/>
/// runs one Dijkstra from the goal outward producing an integration field (exact cost-to-goal per cell, using
/// the same move costs as A*) and a direction field (best next step per cell). Agents then just sample
/// <see cref="GetDirection(GridPoint)"/> each frame: O(1) per agent regardless of the crowd size.
/// Recompute when the goal moves or <see cref="NavGrid.Version"/> changes (<see cref="IsStale"/>).
/// </summary>
public sealed class FlowField
{
    /// <summary>Direction value for cells with no way to the goal (or blocked).</summary>
    public const byte NoDirection = 255;
    /// <summary>Direction value at a goal cell.</summary>
    public const byte AtGoal = 254;

    private readonly NodeHeap _heap = new();
    private double[] _integration = [];
    private byte[] _direction = [];
    private int _computedVersion = -1;

    public FlowField(NavGrid grid) => Grid = grid;

    public NavGrid Grid { get; }
    public int Width => Grid.Width;
    public int Height => Grid.Height;
    public GridConnectivity Connectivity { get; private set; } = GridConnectivity.Eight;

    /// <summary>Cost to reach the nearest goal from each cell (row-major); +∞ when unreachable.</summary>
    public ReadOnlySpan<double> Integration => _integration;
    /// <summary>Per cell: index into <see cref="GridMoves.Dx"/>/<see cref="GridMoves.Dy"/>, or <see cref="NoDirection"/>/<see cref="AtGoal"/>.</summary>
    public ReadOnlySpan<byte> Directions => _direction;

    /// <summary>True when the grid changed since the last compute.</summary>
    public bool IsStale => _computedVersion != Grid.Version;

    public void Compute(GridPoint goal, GridConnectivity connectivity = GridConnectivity.Eight) =>
        Compute([goal], connectivity);

    /// <summary>Computes the field towards the nearest of several goals (e.g. any exit). Allocation-free after warm-up.</summary>
    public void Compute(ReadOnlySpan<GridPoint> goals, GridConnectivity connectivity = GridConnectivity.Eight)
    {
        int w = Grid.Width, h = Grid.Height, n = w * h;
        if (_integration.Length != n) { _integration = new double[n]; _direction = new byte[n]; }
        Connectivity = connectivity;
        Array.Fill(_integration, double.PositiveInfinity);
        Array.Fill(_direction, NoDirection);
        var costs = Grid.Costs;
        int dirs = connectivity == GridConnectivity.Four ? 4 : 8;

        _heap.Clear();
        foreach (var g in goals)
        {
            if (!Grid.IsWalkable(g)) continue;
            int gi = g.Y * w + g.X;
            _integration[gi] = 0;
            _heap.Push(0, 0, gi);
        }

        // Reverse Dijkstra: moving X -> N costs StepCost(X, dir). From popped N we relax predecessors X = N - d,
        // whose step into N costs StepCost(X, d) (destination cost and the corner rule are evaluated from X).
        while (_heap.Count > 0)
        {
            int cur = _heap.Pop(out double dist);
            if (dist > _integration[cur]) continue;
            int cx = cur % w, cy = cur / w;
            for (int d = 0; d < dirs; d++)
            {
                int px = cx - GridMoves.Dx[d], py = cy - GridMoves.Dy[d];
                if ((uint)px >= (uint)w || (uint)py >= (uint)h || costs[py * w + px] == 0) continue;
                double step = GridMoves.StepCost(costs, w, h, px, py, d);
                if (step < 0) continue;
                int pi = py * w + px;
                double nd = dist + step;
                if (nd < _integration[pi])
                {
                    _integration[pi] = nd;
                    _heap.Push(nd, 0, pi);
                }
            }
        }

        // Direction field: the move minimising step + remaining cost (consistent with the integration field).
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = y * w + x;
            if (double.IsPositiveInfinity(_integration[i])) continue;
            if (_integration[i] == 0) { _direction[i] = AtGoal; continue; }
            double best = double.PositiveInfinity; byte bestDir = NoDirection;
            for (int d = 0; d < dirs; d++)
            {
                double step = GridMoves.StepCost(costs, w, h, x, y, d);
                if (step < 0) continue;
                double total = step + _integration[(y + GridMoves.Dy[d]) * w + x + GridMoves.Dx[d]];
                if (total < best - 1e-9) { best = total; bestDir = (byte)d; }
            }
            _direction[i] = bestDir;
        }
        _computedVersion = Grid.Version;
    }

    public double CostAt(GridPoint p) => Grid.InBounds(p) ? _integration[p.Y * Width + p.X] : double.PositiveInfinity;

    /// <summary>Unit direction to move from <paramref name="cell"/>; zero at the goal or when unreachable.</summary>
    public Vector2 GetDirection(GridPoint cell)
    {
        if (!Grid.InBounds(cell)) return Vector2.Zero;
        byte d = _direction[cell.Y * Width + cell.X];
        if (d >= AtGoal) return Vector2.Zero;
        return Vector2.Normalize(new Vector2(GridMoves.Dx[d], GridMoves.Dy[d]));
    }

    /// <summary>Next cell from <paramref name="cell"/>, or the cell itself at the goal / when unreachable.</summary>
    public GridPoint NextCell(GridPoint cell)
    {
        if (!Grid.InBounds(cell)) return cell;
        byte d = _direction[cell.Y * Width + cell.X];
        return d >= AtGoal ? cell : new GridPoint(cell.X + GridMoves.Dx[d], cell.Y + GridMoves.Dy[d]);
    }

    /// <summary>Direction for a world position (uses <see cref="NavGrid.CellSize"/>).</summary>
    public Vector2 SampleWorld(Vector2 worldPosition) => GetDirection(Grid.WorldToCell(worldPosition));
}

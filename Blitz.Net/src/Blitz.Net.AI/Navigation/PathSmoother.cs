using System.Numerics;
using Blitz.Net.Navigation;

namespace Blitz.Net.AI.Navigation;

/// <summary>
/// Line-of-sight helpers and "string pulling" for grid paths: removes intermediate waypoints that a
/// straight line can skip, turning a staircase of cells into a few long segments.
/// </summary>
public static class PathSmoother
{
    /// <summary>
    /// True when the segment between the centres of <paramref name="a"/> and <paramref name="b"/> only crosses
    /// cells that are walkable with cost ≤ <paramref name="maxCost"/>. Uses a supercover traversal: every cell the
    /// segment touches is checked, and a segment passing exactly through a cell corner needs both side cells open
    /// (the same "no corner cutting" rule as A*).
    /// </summary>
    public static bool HasLineOfSight(NavGrid grid, GridPoint a, GridPoint b, byte maxCost = 255)
    {
        int x = a.X, y = a.Y;
        int dx = b.X - a.X, dy = b.Y - a.Y;
        int nx = Math.Abs(dx), ny = Math.Abs(dy);
        int sx = Math.Sign(dx), sy = Math.Sign(dy);
        if (!Open(grid, x, y, maxCost)) return false;
        int ix = 0, iy = 0;
        while (ix < nx || iy < ny)
        {
            long decision = (1L + 2 * ix) * ny - (1L + 2 * iy) * nx;
            if (decision == 0)
            {
                if (!Open(grid, x + sx, y, maxCost) || !Open(grid, x, y + sy, maxCost)) return false;
                x += sx; y += sy; ix++; iy++;
            }
            else if (decision < 0) { x += sx; ix++; }
            else { y += sy; iy++; }
            if (!Open(grid, x, y, maxCost)) return false;
        }
        return true;
    }

    private static bool Open(NavGrid g, int x, int y, byte maxCost)
    {
        byte c = g.GetCost(x, y);
        return c != 0 && c <= maxCost;
    }

    /// <summary>
    /// Greedy string pulling: from each anchor, jumps to the farthest later waypoint still in line of sight.
    /// <paramref name="output"/> is cleared and receives the reduced waypoint list (first and last kept).
    /// On weighted grids pass <paramref name="maxCost"/> = 1 to only shortcut across cheap terrain, so smoothing
    /// does not drag the path through mud the planner deliberately avoided.
    /// </summary>
    public static void Smooth(NavGrid grid, IReadOnlyList<GridPoint> path, List<GridPoint> output, byte maxCost = 255)
    {
        output.Clear();
        if (path.Count == 0) return;
        output.Add(path[0]);
        int anchor = 0;
        while (anchor < path.Count - 1)
        {
            int next = anchor + 1;
            for (int j = path.Count - 1; j > anchor + 1; j--)
            {
                if (HasLineOfSight(grid, path[anchor], path[j], maxCost)) { next = j; break; }
            }
            output.Add(path[next]);
            anchor = next;
        }
    }

    /// <summary>Converts cells to world-space cell centres (using <see cref="NavGrid.CellSize"/>).</summary>
    public static void ToWorld(NavGrid grid, IReadOnlyList<GridPoint> cells, List<Vector2> output)
    {
        output.Clear();
        foreach (var c in cells) output.Add(grid.CellToWorld(c));
    }
}

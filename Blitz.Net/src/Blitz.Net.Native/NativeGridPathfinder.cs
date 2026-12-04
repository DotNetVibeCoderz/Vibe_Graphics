using Blitz.Net.Native.Interop;
using Blitz.Net.Navigation;

namespace Blitz.Net.Native;

/// <summary>
/// Grid A* implemented in Rust. The <see cref="NavGrid.Costs"/> array is pinned and read in place (no copy);
/// the path comes back through a reusable buffer. Same semantics as every <see cref="IGridPathfinder"/>:
/// 0 = blocked, straight step = cost of the entered cell, diagonal = √2 × that cost, no corner cutting.
/// Instances are thread-safe (scratch memory is per thread on both sides).
/// </summary>
public sealed class NativeGridPathfinder : IGridPathfinder
{
    [ThreadStatic] private static int[]? t_buffer;

    public string Name => "Rust A* (native)";

    /// <summary>Total cost of the last path found on the calling thread (0 if none).</summary>
    public float LastPathCost => t_lastCost;
    [ThreadStatic] private static float t_lastCost;

    public unsafe bool FindPath(NavGrid grid, GridPoint start, GridPoint goal, List<GridPoint> path, GridConnectivity connectivity = GridConnectivity.Eight)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(path);
        path.Clear();
        var buffer = t_buffer ??= new int[512];
        for (int attempt = 0; attempt < 2; attempt++)
        {
            int result;
            float cost;
            fixed (byte* costs = grid.Costs)
            fixed (int* outXy = buffer)
            {
                result = NativeMethods.blitz_astar_find_path(costs, grid.Width, grid.Height, start.X, start.Y, goal.X, goal.Y,
                    (int)connectivity, outXy, buffer.Length / 2, &cost);
            }
            t_lastCost = cost;
            if (result > 0)
            {
                for (int i = 0; i < result; i++) path.Add(new GridPoint(buffer[i * 2], buffer[i * 2 + 1]));
                return true;
            }
            if (result == 0) return false;
            if (result <= BnConst.AStarErrorBase + 1000) throw new InvalidOperationException($"blitz_astar_find_path failed with code {result - BnConst.AStarErrorBase}.");
            // buffer too small: -result cells needed
            buffer = t_buffer = new int[-result * 2];
        }
        return false;
    }

    /// <summary>Returns a native pathfinder when the library is available, otherwise <paramref name="fallback"/>.</summary>
    public static IGridPathfinder CreateOrFallback(IGridPathfinder fallback) => BlitzNative.IsAvailable ? new NativeGridPathfinder() : fallback;
}

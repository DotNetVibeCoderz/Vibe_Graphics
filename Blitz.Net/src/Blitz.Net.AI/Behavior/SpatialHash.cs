using System.Numerics;
using System.Runtime.CompilerServices;

namespace Blitz.Net.AI.Behavior;

/// <summary>
/// A uniform-grid spatial hash rebuilt from scratch each frame with a counting sort: O(n) build, no
/// per-item allocations, cache-friendly contiguous buckets. Ideal for boids/crowds where every item moves
/// every frame. Cells are hashed into a power-of-two table, so the world is unbounded.
/// </summary>
public sealed class SpatialHash
{
    private int[] _bucketStart = [];   // tableSize + 1 prefix sums
    private int[] _sorted = [];        // item indices grouped by bucket
    private int[] _itemBucket = [];
    private int[] _itemCellX = [], _itemCellY = [];
    private Vector2[] _positions = [];
    private int _mask;

    public SpatialHash(float cellSize, int tableSizeHint = 4096)
    {
        if (cellSize <= 0) throw new ArgumentOutOfRangeException(nameof(cellSize));
        CellSize = cellSize;
        int size = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, tableSizeHint));
        _bucketStart = new int[size + 1];
        _mask = size - 1;
    }

    /// <summary>Cell size; use roughly the typical query radius.</summary>
    public float CellSize { get; }
    public int Count { get; private set; }
    public ReadOnlySpan<Vector2> Positions => _positions.AsSpan(0, Count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Hash(int cx, int cy) => (int)(((uint)cx * 73856093u) ^ ((uint)cy * 19349663u)) & _mask;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int CellCoord(float v) => (int)MathF.Floor(v / CellSize);

    /// <summary>Rebuilds the hash for the given positions (copied). Grows buffers only when the count grows.</summary>
    public void Build(ReadOnlySpan<Vector2> positions)
    {
        int n = positions.Length;
        Count = n;
        if (_positions.Length < n)
        {
            int cap = Math.Max(n, _positions.Length * 2);
            _positions = new Vector2[cap]; _sorted = new int[cap]; _itemBucket = new int[cap];
            _itemCellX = new int[cap]; _itemCellY = new int[cap];
            // grow the table so buckets stay short (~1-2 items each)
            int want = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(16, cap * 2));
            if (want > _mask + 1) { _bucketStart = new int[want + 1]; _mask = want - 1; }
        }
        positions.CopyTo(_positions);
        var start = _bucketStart;
        Array.Clear(start);
        for (int i = 0; i < n; i++)
        {
            int cx = CellCoord(positions[i].X), cy = CellCoord(positions[i].Y);
            _itemCellX[i] = cx; _itemCellY[i] = cy;
            int b = Hash(cx, cy);
            _itemBucket[i] = b;
            start[b + 1]++;
        }
        for (int b = 1; b < start.Length; b++) start[b] += start[b - 1];
        // stable scatter: walk items in order using a cursor per bucket (reuse start shifted by one)
        for (int i = 0; i < n; i++)
        {
            int b = _itemBucket[i];
            _sorted[start[b]++] = i;
        }
        // restore starts (start[b] now equals the end of bucket b == original start[b+1])
        for (int b = start.Length - 1; b > 0; b--) start[b] = start[b - 1];
        start[0] = 0;
    }

    /// <summary>
    /// Writes the indices of items within <paramref name="radius"/> of <paramref name="point"/> into
    /// <paramref name="results"/> and returns how many were written (stops when the span is full).
    /// Pass <paramref name="exclude"/> to skip the querying item itself.
    /// </summary>
    public int Query(Vector2 point, float radius, Span<int> results, int exclude = -1)
    {
        float r2 = radius * radius;
        int x0 = CellCoord(point.X - radius), x1 = CellCoord(point.X + radius);
        int y0 = CellCoord(point.Y - radius), y1 = CellCoord(point.Y + radius);
        int found = 0;
        for (int cy = y0; cy <= y1; cy++)
        for (int cx = x0; cx <= x1; cx++)
        {
            int b = Hash(cx, cy);
            int end = _bucketStart[b + 1];
            for (int k = _bucketStart[b]; k < end; k++)
            {
                int i = _sorted[k];
                // reject hash collisions from other cells (also prevents duplicates)
                if (i == exclude || _itemCellX[i] != cx || _itemCellY[i] != cy) continue;
                if (Vector2.DistanceSquared(_positions[i], point) > r2) continue;
                if (found == results.Length) return found;
                results[found++] = i;
            }
        }
        return found;
    }

    /// <summary>Index of the nearest item within <paramref name="maxRadius"/>, or -1.</summary>
    public int Nearest(Vector2 point, float maxRadius, int exclude = -1)
    {
        Span<int> buf = stackalloc int[256];
        int n = Query(point, maxRadius, buf, exclude);
        int best = -1; float bestD = float.MaxValue;
        for (int k = 0; k < n; k++)
        {
            float d = Vector2.DistanceSquared(_positions[buf[k]], point);
            if (d < bestD) { bestD = d; best = buf[k]; }
        }
        return best;
    }
}

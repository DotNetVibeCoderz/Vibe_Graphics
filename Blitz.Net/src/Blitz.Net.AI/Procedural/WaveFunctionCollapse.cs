using System.Numerics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Procedural;

/// <summary>
/// Simple tiled Wave Function Collapse. Adjacency rules ("tile B may appear to the right of tile A") and tile
/// frequencies are learned from a sample grid; <see cref="Run"/> then fills an output grid where every pair of
/// neighbours is an allowed pair. Uses 64-bit masks, so up to 64 distinct tile ids. On a contradiction it
/// restarts with the next derived seed (up to <see cref="MaxAttempts"/>), so results stay deterministic per seed.
/// </summary>
public sealed class WaveFunctionCollapse
{
    // direction order: +x, -x, +y, -y
    private static readonly int[] Dx = [1, -1, 0, 0];
    private static readonly int[] Dy = [0, 0, 1, -1];
    private static int Opposite(int d) => d ^ 1;

    private readonly int[] _tileIds;          // pattern index -> tile id
    private readonly Dictionary<int, int> _index = new();
    private readonly double[] _weights;
    private readonly ulong[,] _allowed;       // [pattern, dir] -> mask of patterns allowed in that direction

    /// <summary>Learns rules from <paramref name="sample"/> (indexed [x, y]).</summary>
    /// <param name="periodic">Treat the sample as wrapping around when learning adjacencies.</param>
    public WaveFunctionCollapse(int[,] sample, bool periodic = false)
    {
        int w = sample.GetLength(0), h = sample.GetLength(1);
        var counts = new Dictionary<int, int>();
        var order = new List<int>();
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int t = sample[x, y];
            if (!counts.TryAdd(t, 1)) counts[t]++; else order.Add(t);
        }
        if (order.Count > 64) throw new ArgumentException("WaveFunctionCollapse supports at most 64 distinct tiles.");
        _tileIds = order.ToArray();
        for (int i = 0; i < _tileIds.Length; i++) _index[_tileIds[i]] = i;
        _weights = new double[_tileIds.Length];
        for (int i = 0; i < _tileIds.Length; i++) _weights[i] = counts[_tileIds[i]];
        _allowed = new ulong[_tileIds.Length, 4];

        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int a = _index[sample[x, y]];
            for (int d = 0; d < 4; d++)
            {
                int nx = x + Dx[d], ny = y + Dy[d];
                if (periodic) { nx = (nx + w) % w; ny = (ny + h) % h; }
                else if ((uint)nx >= (uint)w || (uint)ny >= (uint)h) continue;
                int b = _index[sample[nx, ny]];
                _allowed[a, d] |= 1UL << b;
                _allowed[b, Opposite(d)] |= 1UL << a;
            }
        }
    }

    public int MaxAttempts { get; set; } = 20;
    /// <summary>Distinct tile ids in the sample.</summary>
    public IReadOnlyList<int> TileIds => _tileIds;
    /// <summary>Number of attempts the last <see cref="Run"/> used.</summary>
    public int LastAttempts { get; private set; }

    /// <summary>True when <paramref name="b"/> may appear at offset (dx, dy) ∈ {(1,0),(-1,0),(0,1),(0,-1)} from <paramref name="a"/>.</summary>
    public bool IsAllowed(int a, int b, int dx, int dy)
    {
        if (!_index.TryGetValue(a, out int ia) || !_index.TryGetValue(b, out int ib)) return false;
        for (int d = 0; d < 4; d++) if (Dx[d] == dx && Dy[d] == dy) return (_allowed[ia, d] & (1UL << ib)) != 0;
        return false;
    }

    /// <summary>
    /// Generates a <paramref name="width"/>×<paramref name="height"/> grid (indexed [x, y]). Optional
    /// <paramref name="constraints"/> pins cells to tile ids before solving (e.g. walls around the border).
    /// Returns null when every attempt hit a contradiction.
    /// </summary>
    public int[,]? Run(int width, int height, int seed, Func<int, int, int?>? constraints = null)
    {
        int n = width * height;
        var wave = new ulong[n];
        var stack = new Stack<int>();
        ulong all = _tileIds.Length == 64 ? ulong.MaxValue : (1UL << _tileIds.Length) - 1;

        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            LastAttempts = attempt + 1;
            var rng = new FastRandom(((ulong)(uint)seed << 8) + (ulong)attempt * 0x9E3779B97F4A7C15UL + 7);
            Array.Fill(wave, all);
            stack.Clear();
            bool ok = true;
            if (constraints != null)
            {
                for (int y = 0; y < height && ok; y++)
                for (int x = 0; x < width && ok; x++)
                {
                    if (constraints(x, y) is not int t) continue;
                    if (!_index.TryGetValue(t, out int ti)) { ok = false; break; }
                    wave[y * width + x] &= 1UL << ti;
                    stack.Push(y * width + x);
                }
                ok = ok && Propagate(wave, stack, width, height);
            }

            while (ok)
            {
                int cell = PickLowestEntropy(wave, ref rng);
                if (cell < 0) break; // all collapsed
                int choice = WeightedChoice(wave[cell], ref rng);
                wave[cell] = 1UL << choice;
                stack.Push(cell);
                ok = Propagate(wave, stack, width, height);
            }
            if (!ok) continue;

            var result = new int[width, height];
            for (int i = 0; i < n; i++) result[i % width, i / width] = _tileIds[BitOperations.TrailingZeroCount(wave[i])];
            return result;
        }
        return null;
    }

    private bool Propagate(ulong[] wave, Stack<int> stack, int width, int height)
    {
        while (stack.Count > 0)
        {
            int cell = stack.Pop();
            int x = cell % width, y = cell / width;
            ulong mask = wave[cell];
            for (int d = 0; d < 4; d++)
            {
                int nx = x + Dx[d], ny = y + Dy[d];
                if ((uint)nx >= (uint)width || (uint)ny >= (uint)height) continue;
                // union of tiles allowed next to any remaining possibility of this cell
                ulong allowed = 0, m = mask;
                while (m != 0)
                {
                    int p = BitOperations.TrailingZeroCount(m);
                    allowed |= _allowed[p, d];
                    m &= m - 1;
                }
                int ni = ny * width + nx;
                ulong before = wave[ni], after = before & allowed;
                if (after == before) continue;
                if (after == 0) return false;
                wave[ni] = after;
                stack.Push(ni);
            }
        }
        return true;
    }

    private int PickLowestEntropy(ulong[] wave, ref FastRandom rng)
    {
        int best = -1; double bestEntropy = double.MaxValue;
        for (int i = 0; i < wave.Length; i++)
        {
            ulong m = wave[i];
            if (BitOperations.PopCount(m) <= 1) continue;
            double sum = 0, sumLog = 0;
            while (m != 0)
            {
                int p = BitOperations.TrailingZeroCount(m);
                double wgt = _weights[p];
                sum += wgt; sumLog += wgt * Math.Log(wgt);
                m &= m - 1;
            }
            double entropy = Math.Log(sum) - sumLog / sum + rng.NextFloat() * 1e-6; // noise breaks ties
            if (entropy < bestEntropy) { bestEntropy = entropy; best = i; }
        }
        return best;
    }

    private int WeightedChoice(ulong mask, ref FastRandom rng)
    {
        double total = 0;
        for (ulong m = mask; m != 0; m &= m - 1) total += _weights[BitOperations.TrailingZeroCount(m)];
        double r = rng.NextFloat() * total;
        int last = 0;
        for (ulong m = mask; m != 0; m &= m - 1)
        {
            last = BitOperations.TrailingZeroCount(m);
            r -= _weights[last];
            if (r <= 0) return last;
        }
        return last;
    }
}

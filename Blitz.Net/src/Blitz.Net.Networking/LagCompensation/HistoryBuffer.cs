using System.Numerics;

namespace Blitz.Net.Networking;

/// <summary>Blends two values; <paramref name="t"/> is in [0, 1].</summary>
public delegate T Interpolator<T>(in T a, in T b, float t);

/// <summary>
/// Fixed-capacity ring of timestamped values with interpolation between samples. The building block for both lag
/// compensation (server keeps each entity's recent positions) and snapshot interpolation (client buffers snapshots).
/// Timestamps must be added in non-decreasing order.
/// </summary>
public sealed class HistoryBuffer<T>
{
    private readonly double[] _times;
    private readonly T[] _values;
    private readonly Interpolator<T> _lerp;
    private int _head; // index of the oldest entry
    private int _count;

    public HistoryBuffer(int capacity, Interpolator<T> interpolator)
    {
        if (capacity < 2) throw new ArgumentOutOfRangeException(nameof(capacity));
        _times = new double[capacity];
        _values = new T[capacity];
        _lerp = interpolator ?? throw new ArgumentNullException(nameof(interpolator));
    }

    public int Capacity => _times.Length;
    public int Count => _count;
    public double OldestTime => _count > 0 ? _times[_head] : double.NaN;
    public double NewestTime => _count > 0 ? _times[(_head + _count - 1) % Capacity] : double.NaN;

    /// <summary>Newest value (default when empty).</summary>
    public T? Latest => _count > 0 ? _values[(_head + _count - 1) % Capacity] : default;

    /// <summary>Appends a sample, overwriting the oldest when full. Out-of-order samples are ignored.</summary>
    public void Add(double time, in T value)
    {
        if (_count > 0)
        {
            double newest = NewestTime;
            if (time < newest) return;
            if (time == newest) { _values[(_head + _count - 1) % Capacity] = value; return; }
        }
        int idx;
        if (_count < Capacity) { idx = (_head + _count) % Capacity; _count++; }
        else { idx = _head; _head = (_head + 1) % Capacity; }
        _times[idx] = time;
        _values[idx] = value;
    }

    /// <summary>Removes everything.</summary>
    public void Clear() { _head = 0; _count = 0; }

    /// <summary>Sample i (0 = oldest).</summary>
    public (double Time, T Value) this[int i]
    {
        get
        {
            if ((uint)i >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(i));
            int idx = (_head + i) % Capacity;
            return (_times[idx], _values[idx]);
        }
    }

    /// <summary>
    /// Interpolated value at <paramref name="time"/>. Times outside the stored range clamp to the oldest/newest sample
    /// (and return false so callers can tell they are extrapolating-by-hold).
    /// </summary>
    public bool TrySample(double time, out T value)
    {
        if (_count == 0) { value = default!; return false; }
        int last = (_head + _count - 1) % Capacity;
        if (time <= _times[_head]) { value = _values[_head]; return time == _times[_head]; }
        if (time >= _times[last]) { value = _values[last]; return time == _times[last]; }
        // Binary search over the logical order for the bracketing pair.
        int lo = 0, hi = _count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (_times[(_head + mid) % Capacity] <= time) lo = mid; else hi = mid;
        }
        int a = (_head + lo) % Capacity, b = (_head + hi) % Capacity;
        double span = _times[b] - _times[a];
        float t = span <= 0 ? 0f : (float)((time - _times[a]) / span);
        value = _lerp(in _values[a], in _values[b], t);
        return true;
    }

    /// <summary>Drops samples older than <paramref name="time"/>, keeping one at/before it for interpolation.</summary>
    public void TrimBefore(double time)
    {
        while (_count > 1 && _times[(_head + 1) % Capacity] <= time)
        {
            _head = (_head + 1) % Capacity;
            _count--;
        }
    }
}

/// <summary>Factories for common history types.</summary>
public static class HistoryBuffer
{
    /// <summary>History of 2D positions with linear interpolation.</summary>
    public static HistoryBuffer<Vector2> ForVector2(int capacity) => new(capacity, static (in Vector2 a, in Vector2 b, float t) => Vector2.Lerp(a, b, t));

    /// <summary>History of floats with linear interpolation.</summary>
    public static HistoryBuffer<float> ForFloat(int capacity) => new(capacity, static (in float a, in float b, float t) => a + (b - a) * t);

    /// <summary>History of angles (radians) interpolated along the shortest arc.</summary>
    public static HistoryBuffer<float> ForAngle(int capacity) => new(capacity, static (in float a, in float b, float t) =>
    {
        float d = MathF.IEEERemainder(b - a, MathF.Tau);
        return a + d * t;
    });
}

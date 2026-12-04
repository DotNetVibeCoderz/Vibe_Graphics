namespace Blitz.Net;

/// <summary>Rolling performance counters, shown by debug overlays and the profiler.</summary>
public sealed class FrameStats
{
    private readonly double[] _frameTimes = new double[120];
    private int _index, _count;

    public double UpdateMs { get; internal set; }
    public double DrawMs { get; internal set; }
    public double FrameMs { get; internal set; }
    public int DrawCalls { get; internal set; }
    public int FixedTicksLastFrame { get; internal set; }

    public double AverageFrameMs
    {
        get
        {
            if (_count == 0) return 0;
            double s = 0; for (int i = 0; i < _count; i++) s += _frameTimes[i];
            return s / _count;
        }
    }

    public double Fps => AverageFrameMs > 0 ? 1000.0 / AverageFrameMs : 0;

    /// <summary>Recent frame times in milliseconds, oldest first.</summary>
    public IEnumerable<double> History
    {
        get { for (int i = 0; i < _count; i++) yield return _frameTimes[(_index - _count + i + _frameTimes.Length) % _frameTimes.Length]; }
    }

    internal void Push(double frameMs)
    {
        FrameMs = frameMs;
        _frameTimes[_index] = frameMs;
        _index = (_index + 1) % _frameTimes.Length;
        if (_count < _frameTimes.Length) _count++;
    }
}

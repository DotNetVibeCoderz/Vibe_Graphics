using System.Diagnostics;

namespace Blitz.Net.Diagnostics;

/// <summary>One timed scope inside a <see cref="ProfilerFrame"/>. Times are <see cref="Stopwatch"/> timestamps.</summary>
public struct ProfilerSample
{
    /// <summary>Scope name as passed to <see cref="Profiler.Scope"/>.</summary>
    public string Name;
    /// <summary>Nesting depth: 0 for top-level phases such as "Update" and "Draw".</summary>
    public int Depth;
    /// <summary>Index of the enclosing sample in the same frame, or -1.</summary>
    public int Parent;
    public long Start, End;

    /// <summary>Duration in milliseconds.</summary>
    public readonly double Milliseconds => (End - Start) * 1000.0 / Stopwatch.Frequency;
}

/// <summary>An aggregated timing row: per node type or per ECS system.</summary>
public struct ProfilerStat
{
    public string Name;
    public double Milliseconds;
    public int Calls;
    internal Type? Key;
}

/// <summary>
/// Everything recorded during one frame. Frames live in a ring buffer owned by <see cref="Profiler"/> and are
/// reused, so copy what you need instead of keeping a reference across frames.
/// </summary>
public sealed class ProfilerFrame
{
    internal ProfilerSample[] SampleArray = new ProfilerSample[Profiler.MaxSamplesPerFrame];
    internal ProfilerStat[] NodeArray = new ProfilerStat[64];
    internal ProfilerStat[] SystemArray = new ProfilerStat[32];
    internal int SampleCount, NodeCount, SystemCount;

    /// <summary>Monotonic frame number since the profiler was enabled.</summary>
    public long Index { get; internal set; }
    public long Start { get; internal set; }
    public long End { get; internal set; }
    /// <summary>Samples dropped because the frame hit <see cref="Profiler.MaxSamplesPerFrame"/>.</summary>
    public int Dropped { get; internal set; }

    public double Milliseconds => (End - Start) * 1000.0 / Stopwatch.Frequency;
    public ReadOnlySpan<ProfilerSample> Samples => SampleArray.AsSpan(0, SampleCount);
    /// <summary>Self time of <c>OnUpdate</c> per node type (only with <see cref="Profiler.NodeTiming"/>).</summary>
    public ReadOnlySpan<ProfilerStat> NodeTypes => NodeArray.AsSpan(0, NodeCount);
    /// <summary>ECS system times (from <c>SystemBase.LastMilliseconds</c>).</summary>
    public ReadOnlySpan<ProfilerStat> Systems => SystemArray.AsSpan(0, SystemCount);

    /// <summary>Milliseconds from the frame start to <paramref name="timestamp"/>.</summary>
    public double ToFrameMs(long timestamp) => (timestamp - Start) * 1000.0 / Stopwatch.Frequency;

    internal void Reset()
    {
        SampleCount = NodeCount = SystemCount = Dropped = 0;
    }

    internal void AddStat(ref ProfilerStat[] array, ref int count, Type? key, string name, double ms)
    {
        for (int i = 0; i < count; i++)
        {
            ref var s = ref array[i];
            if (key != null ? ReferenceEquals(s.Key, key) : ReferenceEquals(s.Name, name) || s.Name == name)
            {
                s.Milliseconds += ms; s.Calls++;
                return;
            }
        }
        if (count == array.Length) Array.Resize(ref array, count * 2); // grows once while warming up
        array[count++] = new ProfilerStat { Name = name, Milliseconds = ms, Calls = 1, Key = key };
    }
}

/// <summary>
/// A hierarchical CPU profiler for the game loop.
/// <code>
/// using var _ = Profiler.Scope("Physics");
/// </code>
/// <see cref="Scope"/> returns a struct: when the profiler is off (the default) it is a single static field
/// check and does not allocate. When on, frames are written into a preallocated ring buffer of
/// <see cref="HistoryLength"/> frames, so recording does not allocate either (after the first frame of each new
/// node type or system name). <c>Game.Tick</c> opens and closes frames and times its phases; the scene tree
/// times its passes and, with <see cref="NodeTiming"/>, each node's <c>OnUpdate</c> aggregated by type.
/// Recording is single threaded: scopes opened on other threads are ignored.
/// </summary>
public static class Profiler
{
    public const int HistoryLength = 300;
    public const int MaxSamplesPerFrame = 512;
    private const int MaxDepth = 64;

    private static ProfilerFrame[]? _frames;
    private static int _head, _count;
    private static ProfilerFrame? _current;
    private static int _ownerThread;
    private static readonly int[] Stack = new int[MaxDepth];
    private static int _depth;
    private static long _frameIndex;
    private static readonly Dictionary<Type, string> TypeNames = [];

    /// <summary>Turns recording on or off. Off costs one branch per scope.</summary>
    public static bool Enabled { get; set; }

    /// <summary>Also time every node's <c>OnUpdate</c> (self time, aggregated by node type). Costs a few hundred ns per node.</summary>
    public static bool NodeTiming { get; set; }

    /// <summary>
    /// When set, only the game (or other owner) passed to <see cref="BeginFrame"/> that matches is recorded. The editor
    /// uses it to profile the Game view and not its own viewport.
    /// </summary>
    public static object? Target { get; set; }

    /// <summary>True between <see cref="BeginFrame"/> and <see cref="EndFrame"/> on the recording thread.</summary>
    public static bool IsRecording => _current != null && Environment.CurrentManagedThreadId == _ownerThread;

    /// <summary>True when per-node timing should be collected for the current frame.</summary>
    public static bool IsNodeTimingActive => NodeTiming && IsRecording;

    /// <summary>Frames currently held in the history (up to <see cref="HistoryLength"/>).</summary>
    public static int FrameCount => _count;

    /// <summary>Raised on the recording thread after each frame closes. Handlers must not keep the frame.</summary>
    public static event Action<ProfilerFrame>? FrameCompleted;

    /// <summary>Opens a frame. Returns false (and records nothing) when disabled, filtered by <see cref="Target"/> or already inside a frame.</summary>
    public static bool BeginFrame(object? owner = null)
    {
        if (!Enabled || _current != null) return false;
        if (Target != null && !ReferenceEquals(Target, owner)) return false;
        _frames ??= CreateFrames();
        var f = _frames[_head];
        f.Reset();
        f.Index = _frameIndex++;
        f.Start = Stopwatch.GetTimestamp();
        _ownerThread = Environment.CurrentManagedThreadId;
        _depth = 0;
        _current = f;
        return true;
    }

    /// <summary>Closes the frame opened by <see cref="BeginFrame"/>, ending any scopes still open.</summary>
    public static void EndFrame()
    {
        var f = _current;
        if (f == null || Environment.CurrentManagedThreadId != _ownerThread) return;
        long now = Stopwatch.GetTimestamp();
        while (_depth > 0) f.SampleArray[Stack[--_depth]].End = now;
        f.End = now;
        _current = null;
        _head = (_head + 1) % HistoryLength;
        if (_count < HistoryLength) _count++;
        FrameCompleted?.Invoke(f);
    }

    /// <summary>Starts a named scope; dispose the result to end it. Use string literals or cached names so nothing allocates.</summary>
    public static ProfilerScope Scope(string name)
    {
        var f = _current;
        if (f == null || Environment.CurrentManagedThreadId != _ownerThread) return default;
        if (f.SampleCount >= MaxSamplesPerFrame || _depth >= MaxDepth) { f.Dropped++; return default; }
        int index = f.SampleCount++;
        ref var s = ref f.SampleArray[index];
        s.Name = name;
        s.Depth = _depth;
        s.Parent = _depth > 0 ? Stack[_depth - 1] : -1;
        s.Start = Stopwatch.GetTimestamp();
        s.End = s.Start;
        Stack[_depth++] = index;
        return new ProfilerScope(index + 1, f.Index);
    }

    internal static void EndScope(int index, long frame)
    {
        var f = _current;
        if (f == null || f.Index != frame || Environment.CurrentManagedThreadId != _ownerThread) return;
        long now = Stopwatch.GetTimestamp();
        // Pop to the matching scope; tolerates scopes disposed out of order.
        while (_depth > 0)
        {
            int top = Stack[--_depth];
            f.SampleArray[top].End = now;
            if (top == index) break;
        }
    }

    /// <summary>Adds <paramref name="elapsedTicks"/> (Stopwatch ticks) of <c>OnUpdate</c> self time for a node type.</summary>
    public static void RecordNode(Type nodeType, long elapsedTicks)
    {
        var f = _current;
        if (f == null || Environment.CurrentManagedThreadId != _ownerThread) return;
        if (!TypeNames.TryGetValue(nodeType, out var name)) TypeNames[nodeType] = name = nodeType.Name;
        f.AddStat(ref f.NodeArray, ref f.NodeCount, nodeType, name, elapsedTicks * 1000.0 / Stopwatch.Frequency);
    }

    /// <summary>Adds a system timing (milliseconds) to the current frame.</summary>
    public static void RecordSystem(string name, double milliseconds)
    {
        var f = _current;
        if (f == null || Environment.CurrentManagedThreadId != _ownerThread) return;
        f.AddStat(ref f.SystemArray, ref f.SystemCount, null, name, milliseconds);
    }

    /// <summary>Returns a recorded frame: 0 is the most recent, <see cref="FrameCount"/> - 1 the oldest.</summary>
    public static ProfilerFrame? GetFrame(int framesAgo)
    {
        if (_frames == null || framesAgo < 0 || framesAgo >= _count) return null;
        return _frames[((_head - 1 - framesAgo) % HistoryLength + HistoryLength) % HistoryLength];
    }

    /// <summary>Forgets the history (keeps the buffers).</summary>
    public static void Clear()
    {
        _count = 0;
        _head = 0;
    }

    private static ProfilerFrame[] CreateFrames()
    {
        var frames = new ProfilerFrame[HistoryLength];
        for (int i = 0; i < frames.Length; i++) frames[i] = new ProfilerFrame();
        return frames;
    }
}

/// <summary>Ends a profiler scope when disposed. The default value (profiler off) does nothing.</summary>
public readonly struct ProfilerScope : IDisposable
{
    private readonly int _token;
    private readonly long _frame;

    internal ProfilerScope(int token, long frame) { _token = token; _frame = frame; }

    public void Dispose()
    {
        if (_token != 0) Profiler.EndScope(_token - 1, _frame);
    }
}

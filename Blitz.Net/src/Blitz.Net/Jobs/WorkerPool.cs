namespace Blitz.Net.Jobs;

/// <summary>
/// A reusable unit of indexed parallel work. Subclass it once, keep the instance, update its fields each frame and
/// pass it to <see cref="JobScheduler.Run(ParallelWork, int)"/>: dispatching allocates nothing, unlike
/// <c>Parallel.For</c> with a capturing lambda.
/// </summary>
public abstract class ParallelWork
{
    /// <summary>Processes item <paramref name="index"/>. Called concurrently for different indices.</summary>
    public abstract void Execute(int index);
}

/// <summary>
/// Persistent background workers for allocation-free per-frame dispatch (rasterizer bands, lighting rows).
/// One dispatch runs at a time; a dispatch issued while another is running (or from a worker) runs inline on the
/// caller, which is always correct and never deadlocks. Every participant finishes before <see cref="Run"/>
/// returns, so no worker can observe a later dispatch's state.
/// </summary>
internal static class WorkerPool
{
    private static readonly object Gate = new();
    // SemaphoreSlim allocates its lock up front; ManualResetEventSlim allocates one lazily the first time
    // a wait actually blocks, which shows up as a stray allocation in the middle of a frame.
    private static readonly SemaphoreSlim Done = new(0);
    private static SemaphoreSlim[]? _signals;
    private static ParallelWork? _work;
    private static int _count, _next, _active;
    private static Exception? _error;

    [ThreadStatic] private static bool _isWorker;

    private static SemaphoreSlim[] Signals => _signals ?? InitWorkers();

    private static SemaphoreSlim[] InitWorkers()
    {
        lock (Gate)
        {
            if (_signals != null) return _signals;
            int n = Math.Max(1, Environment.ProcessorCount - 1);   // the caller is the extra participant
            var signals = new SemaphoreSlim[n];
            for (int i = 0; i < n; i++)
            {
                var go = signals[i] = new SemaphoreSlim(0);
                new Thread(() => WorkerLoop(go)) { IsBackground = true, Name = $"Blitz worker {i}" }.Start();
            }
            return _signals = signals;
        }
    }

    public static void Run(ParallelWork work, int count)
    {
        if (count <= 0) return;
        if (count == 1 || _isWorker || !Monitor.TryEnter(Gate))
        {
            for (int i = 0; i < count; i++) work.Execute(i);
            return;
        }
        try
        {
            var signals = Signals;
            int helpers = Math.Min(signals.Length, count - 1);
            _work = work; _count = count; _error = null;
            Volatile.Write(ref _next, 0);
            Volatile.Write(ref _active, helpers);
            for (int i = 0; i < helpers; i++) signals[i].Release();

            Drain();
            if (helpers > 0) Done.Wait();
            _work = null;
            if (_error is { } e) { _error = null; throw new AggregateException(e); }
        }
        finally
        {
            Monitor.Exit(Gate);
        }
    }

    private static void WorkerLoop(SemaphoreSlim go)
    {
        _isWorker = true;
        while (true)
        {
            go.Wait();
            Drain();
            if (Interlocked.Decrement(ref _active) == 0) Done.Release(); // exactly one release per dispatch
        }
    }

    private static void Drain()
    {
        var work = _work!;
        int count = _count, i;
        while ((i = Interlocked.Increment(ref _next) - 1) < count)
        {
            try { work.Execute(i); }
            catch (Exception e) { Interlocked.CompareExchange(ref _error, e, null); }
        }
    }
}

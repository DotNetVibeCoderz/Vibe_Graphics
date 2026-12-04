namespace Blitz.Net.Jobs;

/// <summary>A unit of data-parallel work over an index range. Implement on a struct so the JIT
/// specialises <see cref="JobScheduler.ParallelFor{TJob}"/> for it and the loop body is inlined.</summary>
public interface IJobParallelFor
{
    void Execute(int index);
}

/// <summary>A job processing a contiguous range; lets the body hoist work out of the per-item loop.</summary>
public interface IJobRange
{
    void Execute(int start, int end);
}

/// <summary>
/// Data-parallel job execution on the thread pool. Work is split into batches so per-item overhead is
/// one virtual-free call; small inputs run inline on the calling thread to avoid scheduling cost.
/// On single-threaded runtimes (Blazor WebAssembly) everything runs inline automatically.
/// </summary>
public static class JobScheduler
{
    /// <summary>Below this many items, jobs run on the calling thread.</summary>
    public static int InlineThreshold { get; set; } = 256;

    /// <summary>Set false to force single-threaded execution (debugging, determinism checks, WebAssembly).</summary>
    public static bool Enabled { get; set; } = !OperatingSystem.IsBrowser();

    public static int WorkerCount => Enabled ? Environment.ProcessorCount : 1;

    public static void ParallelFor<TJob>(int count, ref TJob job, int batchSize = 0) where TJob : struct, IJobParallelFor
    {
        if (count <= 0) return;
        if (!Enabled || count < InlineThreshold || Environment.ProcessorCount == 1)
        {
            for (int i = 0; i < count; i++) job.Execute(i);
            return;
        }
        var range = new ForAdapter<TJob> { Job = job };
        ParallelRange(count, ref range, batchSize);
    }

    public static void ParallelRange<TJob>(int count, ref TJob job, int batchSize = 0) where TJob : struct, IJobRange
    {
        if (count <= 0) return;
        if (!Enabled || count < InlineThreshold || Environment.ProcessorCount == 1)
        {
            job.Execute(0, count);
            return;
        }
        if (batchSize <= 0) batchSize = Math.Max(64, count / (Environment.ProcessorCount * 4));
        int batches = (count + batchSize - 1) / batchSize;
        TJob copy = job; // struct jobs hold references to shared arrays; the copy is what lambdas capture
        Parallel.For(0, batches, b =>
        {
            int start = b * batchSize;
            copy.Execute(start, Math.Min(start + batchSize, count));
        });
    }

    /// <summary>
    /// <c>Parallel.For</c> that degrades to a plain loop when parallelism is disabled (WebAssembly, debugging)
    /// or the range is tiny. Used by the rasterizer, lighting and post effects.
    /// </summary>
    public static void For(int fromInclusive, int toExclusive, Action<int> body)
    {
        if (!Enabled || toExclusive - fromInclusive <= 1)
        {
            for (int i = fromInclusive; i < toExclusive; i++) body(i);
            return;
        }
        Parallel.For(fromInclusive, toExclusive, body);
    }

    /// <summary>
    /// Runs <paramref name="work"/> for indices <c>0..count-1</c> on persistent workers without allocating.
    /// Prefer this over <see cref="For"/> for work dispatched every frame.
    /// </summary>
    public static void Run(ParallelWork work, int count)
    {
        if (!Enabled || count <= 1)
        {
            for (int i = 0; i < count; i++) work.Execute(i);
            return;
        }
        WorkerPool.Run(work, count);
    }

    /// <summary>Runs independent actions concurrently and waits for all of them.</summary>
    public static void Run(params Action[] actions)
    {
        if (!Enabled || actions.Length == 1) { foreach (var a in actions) a(); return; }
        Parallel.Invoke(actions);
    }

    private struct ForAdapter<TJob> : IJobRange where TJob : struct, IJobParallelFor
    {
        public TJob Job;
        public void Execute(int start, int end) { for (int i = start; i < end; i++) Job.Execute(i); }
    }
}

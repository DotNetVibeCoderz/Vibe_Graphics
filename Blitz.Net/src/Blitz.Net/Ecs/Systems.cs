namespace Blitz.Net.Ecs;

/// <summary>A system: logic that runs over the world each tick.</summary>
public interface ISystem
{
    void Update(World world, in GameTime time);
}

/// <summary>
/// Base class declaring which component types a system reads and writes. The
/// <see cref="SystemScheduler"/> uses those declarations to run non-conflicting systems in parallel.
/// A system that declares nothing is treated as touching everything (always runs alone).
/// </summary>
public abstract class SystemBase : ISystem
{
    internal readonly HashSet<Type> ReadSet = [];
    internal readonly HashSet<Type> WriteSet = [];
    internal bool Declared;

    public string Name => GetType().Name;
    public bool Enabled { get; set; } = true;

    protected void Reads<T>() where T : struct { ReadSet.Add(typeof(T)); Declared = true; }
    protected void Writes<T>() where T : struct { WriteSet.Add(typeof(T)); Declared = true; }

    /// <summary>Declares access to a non-component shared resource (e.g. "physics", "audio").</summary>
    protected void Uses(Type resource) { WriteSet.Add(resource); Declared = true; }

    public abstract void Update(World world, in GameTime time);

    internal bool ConflictsWith(SystemBase other)
    {
        if (!Declared || !other.Declared) return true;
        return WriteSet.Overlaps(other.WriteSet) || WriteSet.Overlaps(other.ReadSet) || ReadSet.Overlaps(other.WriteSet);
    }

    /// <summary>Last measured run time, for the profiler.</summary>
    public double LastMilliseconds { get; internal set; }
}

/// <summary>
/// Orders systems into stages. Systems keep their registration order, but consecutive systems whose
/// read/write sets do not conflict share a stage and run concurrently. Commands buffered during a stage
/// are applied before the next one starts.
/// </summary>
public sealed class SystemScheduler
{
    private readonly List<SystemBase> _systems = [];
    private List<List<SystemBase>>? _stages;

    public IReadOnlyList<SystemBase> Systems => _systems;
    public bool Parallel { get; set; } = Jobs.JobScheduler.Enabled;

    public T Add<T>(T system) where T : SystemBase { _systems.Add(system); _stages = null; return system; }

    public void Remove(SystemBase system) { _systems.Remove(system); _stages = null; }

    /// <summary>The computed stages (each inner list runs in parallel).</summary>
    public IReadOnlyList<IReadOnlyList<SystemBase>> Stages => BuildStages();

    private List<List<SystemBase>> BuildStages()
    {
        if (_stages != null) return _stages;
        var stages = new List<List<SystemBase>>();
        foreach (var s in _systems)
        {
            var last = stages.Count > 0 ? stages[^1] : null;
            if (last != null && last.TrueForAll(o => !o.ConflictsWith(s))) last.Add(s);
            else stages.Add([s]);
        }
        return _stages = stages;
    }

    public void Update(World world, in GameTime time)
    {
        var t = time;
        foreach (var stage in BuildStages())
        {
            if (stage.Count == 1 || !Parallel)
            {
                foreach (var s in stage) Run(s, world, t);
            }
            else
            {
                System.Threading.Tasks.Parallel.ForEach(stage, s => Run(s, world, t));
            }
            world.FlushCommands();
        }
    }

    private static void Run(SystemBase s, World world, GameTime time)
    {
        if (!s.Enabled) return;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        s.Update(world, time);
        s.LastMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
}

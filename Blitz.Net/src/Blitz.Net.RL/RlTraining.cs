using System.Diagnostics;
using Blitz.Net.Jobs;
using RLNet.Environments;
using RLNet.Training;

namespace Blitz.Net.RL;

/// <summary>Settings for <see cref="RlTrainingSession"/> and <see cref="RlTrainer"/>.</summary>
public sealed record RlTrainingOptions
{
    /// <summary>Environment copies stepped together (one network pass picks every copy's action).</summary>
    public int Copies { get; init; } = 8;
    /// <summary>Seed for the environments; copy i uses seed + i. Agent seed is <see cref="Seed"/> too.</summary>
    public int Seed { get; init; } = 1;
    /// <summary>
    /// Step copies on worker threads. Only worth it when one environment step is expensive (physics); null means
    /// "when <see cref="JobScheduler.Enabled"/> and copies &gt; 1", so it is off in the browser automatically.
    /// </summary>
    public bool? Parallel { get; init; } = false;
    public BlitzEnvironmentOptions Environment { get; init; } = new();
    /// <summary>Transitions (summed over copies) for <see cref="RlTrainer.Train"/>, and the horizon schedules anneal over.</summary>
    public long MaxSteps { get; init; } = 200_000;
    /// <summary>Stop once the trailing average return reaches this (NaN = never).</summary>
    public float SolveThreshold { get; init; } = float.NaN;
    /// <summary>Episodes in the trailing average.</summary>
    public int WindowSize { get; init; } = 50;
    /// <summary>Checked between batches; true stops <see cref="RlTrainer.Train"/>.</summary>
    public Func<bool>? ShouldStop { get; init; }
}

/// <summary>
/// Incremental training: call <see cref="Step"/> or <see cref="StepFor"/> a little every frame and the agent learns
/// while the game keeps rendering (the "watch it learn" setup), or call it in a loop for headless training.
/// Wraps an RLNet <see cref="DiscreteVectorEnvironment"/> over <see cref="BlitzRlEnvironment"/> copies and follows the
/// same protocol as RLNet's own trainer (observation copied before stepping, terminated and truncated passed
/// separately, progress reported so schedules anneal). The step loop does not allocate.
/// </summary>
public sealed class RlTrainingSession
{
    private readonly float[] _observations;
    private readonly int[] _actions;
    private readonly float[] _episodeReturn;
    private readonly int[] _episodeLength;
    private readonly List<float> _returns = [];
    private readonly Queue<float> _window = new();
    private float _windowSum;

    public RlTrainingSession(Func<IBlitzEnvironment> factory, PolicySpec spec, RlTrainingOptions? options = null)
        : this(factory, RlPolicy.Create(spec, (options ?? new RlTrainingOptions()).Seed), options) { }

    /// <summary>Continues training an existing policy (for example one loaded from a checkpoint).</summary>
    public RlTrainingSession(Func<IBlitzEnvironment> factory, RlPolicy policy, RlTrainingOptions? options = null)
    {
        Options = options ?? new RlTrainingOptions();
        Policy = policy;
        int copies = Math.Max(1, Options.Copies);
        bool parallel = Options.Parallel ?? (JobScheduler.Enabled && copies > 1);
        var envs = new IDiscreteEnvironment[copies];
        for (int i = 0; i < copies; i++) envs[i] = new BlitzRlEnvironment(factory(), Options.Environment);
        Environments = new DiscreteVectorEnvironment(envs, parallel && JobScheduler.Enabled);
        if (Environments.ObservationSize != policy.Spec.ObservationSize || Environments.ActionSpace.Count != policy.Spec.ActionCount)
            throw new ArgumentException("The environment's observation size or action count does not match the policy spec.");
        _observations = new float[copies * Environments.ObservationSize];
        _actions = new int[copies];
        _episodeReturn = new float[copies];
        _episodeLength = new int[copies];
        Environments.Reset(Options.Seed);
    }

    public RlTrainingOptions Options { get; }
    public RlPolicy Policy { get; }
    public DiscreteVectorEnvironment Environments { get; }
    /// <summary>The game environment of copy <paramref name="index"/> (to render what training is doing).</summary>
    public IBlitzEnvironment GetEnvironment(int index) => ((BlitzRlEnvironment)Environments[index]).Inner;
    /// <summary>The action each copy took on the last step.</summary>
    public ReadOnlySpan<int> LastActions => _actions;

    public long TotalSteps { get; private set; }
    public int Episodes { get; private set; }
    /// <summary>Return of every completed episode, in order (for curves).</summary>
    public IReadOnlyList<float> EpisodeReturns => _returns;
    /// <summary>Trailing mean over <see cref="RlTrainingOptions.WindowSize"/> episodes (NaN before the first).</summary>
    public float AverageReturn => _window.Count == 0 ? float.NaN : _windowSum / _window.Count;
    public float BestAverageReturn { get; private set; } = float.NaN;
    /// <summary>True once <see cref="AverageReturn"/> reached the solve threshold over a full window.</summary>
    public bool Solved { get; private set; }
    /// <summary>Wall-clock time spent inside <see cref="Step"/>.</summary>
    public TimeSpan TrainingTime { get; private set; }

    /// <summary>Raised after each completed episode (inside the step loop: keep it cheap).</summary>
    public event Action<EpisodeReport>? EpisodeCompleted;

    /// <summary>Runs at least <paramref name="transitions"/> transitions (whole vector steps). Returns the number run.</summary>
    public int Step(int transitions)
    {
        long start = Stopwatch.GetTimestamp();
        int done = 0, copies = Environments.Count;
        var agent = Policy.Agent;
        while (done < transitions)
        {
            agent.SetProgress(Options.MaxSteps > 0 ? Math.Min(1f, (float)TotalSteps / Options.MaxSteps) : 0f);
            Environments.Observations.CopyTo(_observations);
            agent.SelectActions(_observations, _actions);
            Environments.Step(_actions);
            agent.ObserveBatch(_observations, _actions, Environments.Rewards, Environments.NextObservations, Environments.Terminated, Environments.Truncated);
            Record();
            done += copies;
        }
        TrainingTime += Stopwatch.GetElapsedTime(start);
        return done;
    }

    /// <summary>
    /// Trains in chunks of <paramref name="chunk"/> transitions until <paramref name="budget"/> has elapsed (or
    /// <paramref name="maxTransitions"/>), for a steady frame rate while learning live. Returns transitions run.
    /// </summary>
    public int StepFor(TimeSpan budget, int maxTransitions = int.MaxValue, int chunk = 64)
    {
        long start = Stopwatch.GetTimestamp();
        int done = 0;
        while (done < maxTransitions && Stopwatch.GetElapsedTime(start) < budget) done += Step(Math.Min(chunk, maxTransitions - done));
        return done;
    }

    private void Record()
    {
        var rewards = Environments.Rewards;
        var terminated = Environments.Terminated;
        var truncated = Environments.Truncated;
        for (int i = 0; i < rewards.Length; i++)
        {
            _episodeReturn[i] += rewards[i];
            _episodeLength[i]++;
            TotalSteps++;
            if (!terminated[i] && !truncated[i]) continue;
            Policy.Agent.OnEpisodeEnd();
            float ret = _episodeReturn[i];
            _returns.Add(ret);
            _window.Enqueue(ret); _windowSum += ret;
            if (_window.Count > Math.Max(1, Options.WindowSize)) _windowSum -= _window.Dequeue();
            Episodes++;
            float avg = AverageReturn;
            if (_window.Count >= Math.Min(Options.WindowSize, 10) && (float.IsNaN(BestAverageReturn) || avg > BestAverageReturn)) BestAverageReturn = avg;
            if (!float.IsNaN(Options.SolveThreshold) && _window.Count >= Options.WindowSize && avg >= Options.SolveThreshold) Solved = true;
            EpisodeCompleted?.Invoke(new EpisodeReport(Episodes, _episodeLength[i], ret, avg, TotalSteps, terminated[i]));
            _episodeReturn[i] = 0; _episodeLength[i] = 0;
        }
    }
}

/// <summary>The result of <see cref="RlTrainer.Train"/>.</summary>
public sealed record RlTrainingResult(RlPolicy Policy, long Steps, int Episodes, float FinalAverageReturn, bool Solved, IReadOnlyList<float> Returns, TimeSpan Duration)
{
    public override string ToString() =>
        $"{Episodes} episodes, {Steps:N0} steps in {Duration.TotalSeconds:0.0}s, average return {FinalAverageReturn:0.###}{(Solved ? " (solved)" : "")}";
}

/// <summary>Blocking training and evaluation helpers for headless runs, tests and build scripts.</summary>
public static class RlTrainer
{
    /// <summary>Trains until <see cref="RlTrainingOptions.MaxSteps"/>, the solve threshold, or <see cref="RlTrainingOptions.ShouldStop"/>.</summary>
    public static RlTrainingResult Train(Func<IBlitzEnvironment> factory, PolicySpec spec, RlTrainingOptions? options = null)
    {
        var o = options ?? new RlTrainingOptions();
        var session = new RlTrainingSession(factory, spec, o);
        return Run(session);
    }

    /// <summary>Runs an existing session to completion.</summary>
    public static RlTrainingResult Run(RlTrainingSession session)
    {
        var o = session.Options;
        var sw = Stopwatch.StartNew();
        while (session.TotalSteps < o.MaxSteps && !session.Solved && !(o.ShouldStop?.Invoke() ?? false))
            session.Step(Math.Max(session.Environments.Count, 256));
        return new RlTrainingResult(session.Policy, session.TotalSteps, session.Episodes, session.AverageReturn, session.Solved, session.EpisodeReturns.ToArray(), sw.Elapsed);
    }

    /// <summary>
    /// Mean return of <paramref name="episodes"/> deterministic episodes (no exploration). Each episode is seeded
    /// from <paramref name="seed"/>, so the score is reproducible.
    /// </summary>
    public static float Evaluate(IBlitzEnvironment environment, RlPolicy policy, int episodes = 10, int seed = 1234, BlitzEnvironmentOptions? options = null)
    {
        var env = new BlitzRlEnvironment(environment, options);
        var obs = new float[environment.ObservationSize];
        double total = 0;
        for (int e = 0; e < episodes; e++)
        {
            env.Reset(seed + e);
            while (true)
            {
                env.Observation.CopyTo(obs);
                var r = env.Step(policy.Act(obs));
                total += r.Reward;
                if (r.Done) break;
            }
        }
        return (float)(total / Math.Max(1, episodes));
    }
}

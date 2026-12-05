using System.Numerics;
using Blitz.Net;
using Blitz.Net.Assets;
using Blitz.Net.Mathematics;
using Blitz.Net.RL;
using Blitz.Net.Scene;
using RLNet;

namespace Blitz.Net.RL.Tests;

/// <summary>Reach the target on a 5×5 grid. Optimal return is about 0.97; random play mostly times out near -0.3.</summary>
internal sealed class GridReach : IBlitzEnvironment, IPlaytestProbe
{
    public const int N = 5;
    public int X, Y, TargetX, TargetY;
    private int _pending = -1;
    private float _reward;
    private bool _done;

    public string Name => "GridReach";
    public int ObservationSize => 4;
    public int ActionCount => 4;
    public bool IsTerminal => _done;
    public Vector2 AgentPosition => new(X + 0.5f, Y + 0.5f);
    public bool LevelCompleted => _done;

    public void Reset(int seed)
    {
        var rng = new FastRandom((ulong)seed * 7919 + 3);
        X = rng.Next(N); Y = rng.Next(N);
        do { TargetX = rng.Next(N); TargetY = rng.Next(N); } while (TargetX == X && TargetY == Y);
        _done = false; _reward = 0;
    }

    public void BuildObservation(Span<float> o)
    {
        o[0] = (TargetX - X) / (float)(N - 1); o[1] = (TargetY - Y) / (float)(N - 1);
        o[2] = X / (float)(N - 1) * 2 - 1; o[3] = Y / (float)(N - 1) * 2 - 1;
    }

    public void ApplyAction(int action) => _pending = action;

    public void Advance(float dt)
    {
        if (_pending < 0) return;
        X = Math.Clamp(X + (_pending == 1 ? 1 : _pending == 3 ? -1 : 0), 0, N - 1);
        Y = Math.Clamp(Y + (_pending == 2 ? 1 : _pending == 0 ? -1 : 0), 0, N - 1);
        _pending = -1;
        _reward -= 0.01f;
        if (X == TargetX && Y == TargetY) { _reward += 1f; _done = true; }
    }

    public float CollectReward() { float r = _reward; _reward = 0; return r; }

    public static readonly PolicySpec Spec = new(4, 4) { HiddenSizes = [32, 32], LearningRate = 1e-3f, RolloutLength = 512, MinibatchSize = 64, Epochs = 4 };
    public static readonly BlitzEnvironmentOptions Options = new() { MaxEpisodeSteps = 30 };
}

public class RlTests
{
    private static RlTrainingResult TrainGrid(int seed = 1, long steps = 40_000) =>
        RlTrainer.Train(() => new GridReach(), GridReach.Spec, new RlTrainingOptions
        {
            Copies = 4, Seed = seed, MaxSteps = steps, SolveThreshold = 0.9f, WindowSize = 50, Environment = GridReach.Options,
        });

    [Fact]
    public void TinyGridTrainsToThresholdWithinBudget()
    {
        var result = TrainGrid();
        Assert.True(result.Steps <= 40_000);
        float score = RlTrainer.Evaluate(new GridReach(), result.Policy, episodes: 30, seed: 500, GridReach.Options);
        Assert.True(score >= 0.9f, $"evaluation {score:0.000} after {result}");
    }

    [Fact]
    public void TrainingIsReproducibleForASeed()
    {
        var a = RlTrainer.Train(() => new GridReach(), GridReach.Spec, new RlTrainingOptions { Copies = 2, Seed = 7, MaxSteps = 3000, Environment = GridReach.Options });
        var b = RlTrainer.Train(() => new GridReach(), GridReach.Spec, new RlTrainingOptions { Copies = 2, Seed = 7, MaxSteps = 3000, Environment = GridReach.Options });
        Assert.Equal(a.Returns, b.Returns);
    }

    [Fact]
    public void SaveLoadRoundTripPreservesActions()
    {
        var policy = TrainGrid(steps: 8000).Policy;
        var bytes = policy.ToBytes();
        var loaded = RlPolicy.FromBytes(bytes, GridReach.Spec);

        var rng = new FastRandom(42);
        Span<float> obs = stackalloc float[4];
        for (int i = 0; i < 200; i++)
        {
            for (int k = 0; k < 4; k++) obs[k] = rng.NextFloat(-1, 1);
            Assert.Equal(policy.Act(obs), loaded.Act(obs));
        }
        // Saving the loaded copy reproduces the checkpoint exactly.
        Assert.Equal(bytes, loaded.ToBytes());
    }

    [Fact]
    public void LoadingIntoTheWrongShapeFails()
    {
        var bytes = RlPolicy.Create(GridReach.Spec, 1).ToBytes();
        Assert.Throws<InvalidDataException>(() => RlPolicy.FromBytes(bytes, GridReach.Spec with { HiddenSizes = [16, 16] }));
        Assert.Throws<InvalidDataException>(() => RlPolicy.FromBytes(bytes, new PolicySpec(4, 4, Algorithm.A2C) { HiddenSizes = [32, 32] }));
    }

    [Fact]
    public void InferenceIsDeterministic()
    {
        var policy = TrainGrid(steps: 6000).Policy;
        var obs = new float[] { 0.5f, -0.25f, 0.1f, 0.9f };
        int first = policy.Act(obs);
        for (int i = 0; i < 100; i++) Assert.Equal(first, policy.Act(obs));

        // Two independent loads play the same episode identically.
        var bytes = policy.ToBytes();
        Assert.Equal(Trace(RlPolicy.FromBytes(bytes, GridReach.Spec)), Trace(RlPolicy.FromBytes(bytes, GridReach.Spec)));
    }

    private static List<(int, int)> Trace(RlPolicy policy)
    {
        var env = new BlitzRlEnvironment(new GridReach(), GridReach.Options);
        var game = (GridReach)env.Inner;
        var trace = new List<(int, int)>();
        var obs = new float[4];
        for (int e = 0; e < 5; e++)
        {
            env.Reset(100 + e);
            while (true)
            {
                env.Observation.CopyTo(obs);
                if (env.Step(policy.Act(obs)).Done) break;
                trace.Add((game.X, game.Y));
            }
        }
        return trace;
    }

    [Fact]
    public void TimeLimitTruncatesInsteadOfTerminating()
    {
        var env = new BlitzRlEnvironment(new GridReach(), new BlitzEnvironmentOptions { MaxEpisodeSteps = 3 });
        var game = (GridReach)env.Inner;
        env.Reset(1);
        // Walk away from the target so it is never reached.
        int away = game.TargetX > game.X ? 3 : 1;
        RLNet.Environments.StepResult r = default;
        for (int i = 0; i < 3; i++) r = env.Step(away);
        Assert.True(r.Truncated);
        Assert.False(r.Terminated);
    }

    [Fact]
    public void FrameSkipAccumulatesRewardOverSteps()
    {
        var env = new BlitzRlEnvironment(new CountingEnvironment(), new BlitzEnvironmentOptions { StepsPerDecision = 4, MaxEpisodeSteps = 0 });
        env.Reset(1);
        var r = env.Step(0);
        Assert.Equal(4f, r.Reward);
        Assert.Equal(4, ((CountingEnvironment)env.Inner).Advances);
    }

    private sealed class CountingEnvironment : IBlitzEnvironment
    {
        public int Advances;
        public string Name => "Counting";
        public int ObservationSize => 1;
        public int ActionCount => 2;
        public bool IsTerminal => false;
        public void Reset(int seed) => Advances = 0;
        public void BuildObservation(Span<float> o) => o[0] = Advances;
        public void ApplyAction(int action) { }
        public void Advance(float dt) => Advances++;
        public float CollectReward() => 1f;
    }

    [Fact]
    public void LiveSessionRecordsEpisodesAndReturns()
    {
        var session = new RlTrainingSession(() => new GridReach(), GridReach.Spec, new RlTrainingOptions { Copies = 3, Environment = GridReach.Options });
        int episodes = 0;
        session.EpisodeCompleted += _ => episodes++;
        int done = session.Step(1000);
        Assert.True(done >= 1000 && done % 3 == 0);
        Assert.Equal(done, session.TotalSteps);
        Assert.Equal(episodes, session.Episodes);
        Assert.Equal(episodes, session.EpisodeReturns.Count);
        Assert.False(float.IsNaN(session.AverageReturn));
        Assert.Equal(3, session.Environments.Count);
        Assert.IsType<GridReach>(session.GetEnvironment(2));
    }

    [Fact]
    public void PlaytestReportsCompletionAndCoverage()
    {
        var policy = TrainGrid().Policy;
        var report = PlaytestBot.Run(() => new GridReach(), policy, new PlaytestOptions
        {
            Episodes = 25, Bounds = new Rect(0, 0, GridReach.N, GridReach.N), Environment = GridReach.Options,
        });
        Assert.Equal(25, report.Episodes);
        Assert.True(report.CompletionRate >= 0.9f, report.ToString());
        Assert.True(report.Coverage > 0.5f, report.ToString());
        Assert.True(report.AverageStepsToComplete <= 8, report.ToString());
        var heat = report.RenderHeatmap(4);
        Assert.Equal(GridReach.N * 4, heat.Width);
    }

    [Fact]
    public void PlaytestFindsStuckPointsForABadPolicy()
    {
        // An untrained deterministic policy tends to repeat one action and pin itself against a wall.
        var report = PlaytestBot.Run(() => new GridReach(), RlPolicy.Create(GridReach.Spec, 3), new PlaytestOptions
        {
            Episodes = 10, Bounds = new Rect(0, 0, GridReach.N, GridReach.N), StuckRadius = 0.6f, StuckDecisions = 10,
            Environment = new BlitzEnvironmentOptions { MaxEpisodeSteps = 40 },
        });
        Assert.True(report.CompletionRate < 0.9f, report.ToString());
        Assert.NotEmpty(report.StuckPoints);
    }

    [Fact]
    public void AgentNodeDecidesOnItsIntervalAndRoundTripsThroughAScene()
    {
        var policy = TrainGrid(steps: 6000).Policy;
        var grid = new GridReach();
        grid.Reset(5);
        var node = new RlAgentNode("Brain")
        {
            Policy = policy, DecisionInterval = 0.1f, PolicyPath = "brains/grid.rlnet",
            ObservationBuilder = grid.BuildObservation,
            ActionHandler = a => { grid.ApplyAction(a); grid.Advance(0.1f); },
        };
        var tree = new SceneTree();
        tree.Root.AddChild(node);
        for (int i = 0; i < 60; i++) tree.FixedUpdate(GameTime.Fixed(1f / 60, i / 60.0, i));
        Assert.InRange(node.Decisions, 9, 11); // one decision per 0.1 s over one second

        // Save the scene, load it back with the checkpoint in an asset source, and compare decisions.
        var memory = new MemorySource();
        memory.Add("brains/grid.rlnet", policy.ToBytes());
        var assets = new AssetManager().AddSource(memory);
        var root = PackedScene.Pack(tree.Root).Instantiate(assets);
        var loaded = root.FindChild<RlAgentNode>("Brain")!;
        Assert.NotNull(loaded.Policy);
        Assert.Equal(GridReach.Spec.HiddenSizes, loaded.Spec!.HiddenSizes);
        Assert.Equal(0.1f, loaded.DecisionInterval);
        var obs = new float[] { 0.25f, 0.75f, -0.5f, 0f };
        Assert.Equal(policy.Act(obs), loaded.Policy!.Act(obs));
    }
}

using Blitz.Net;
using Blitz.Net.Scene;
using RLNet.Environments;
using RLNet.Spaces;

namespace Blitz.Net.RL;

/// <summary>
/// The contract a Blitz game or scene implements to be trained on. It is split into the five things every RL
/// environment needs: build an observation, apply an action, advance the simulation, score the step, and say when
/// the episode is over. <see cref="BlitzRlEnvironment"/> adapts it to RLNet and runs it headless at a fixed step.
/// <para>
/// Keep observations roughly in [-1, 1] (positions relative to the agent, divided by the arena size) and use
/// sine/cosine pairs for angles; RLNet's default learning rates assume it.
/// </para>
/// </summary>
public interface IBlitzEnvironment
{
    /// <summary>Display name.</summary>
    string Name { get; }
    /// <summary>Length of the observation vector.</summary>
    int ObservationSize { get; }
    /// <summary>Number of discrete actions.</summary>
    int ActionCount { get; }
    /// <summary>Optional labels for actions (shown in tools); null for none.</summary>
    IReadOnlyList<string>? ActionLabels => null;

    /// <summary>Starts a new episode. Use only <paramref name="seed"/> for randomness, so episodes replay exactly.</summary>
    void Reset(int seed);
    /// <summary>Writes the current observation. Must not allocate: it runs every decision.</summary>
    void BuildObservation(Span<float> observation);
    /// <summary>Applies the agent's chosen action (set velocities, press virtual buttons...).</summary>
    void ApplyAction(int action);
    /// <summary>Advances the simulation by one fixed step of <paramref name="deltaSeconds"/>.</summary>
    void Advance(float deltaSeconds);
    /// <summary>Reward earned since the last call (called once per simulated step).</summary>
    float CollectReward();
    /// <summary>True when the episode reached a real end state (goal, death). Time limits are handled for you.</summary>
    bool IsTerminal { get; }
}

/// <summary>How an <see cref="IBlitzEnvironment"/> is stepped.</summary>
public sealed record BlitzEnvironmentOptions
{
    /// <summary>Simulation step in seconds (default 1/60, the engine's fixed rate).</summary>
    public float FixedStep { get; init; } = 1f / 60f;
    /// <summary>
    /// Simulation steps per decision ("frame skip"). Acting every frame makes credit assignment harder for no gain;
    /// 4 is the usual choice for real-time games, 1 for turn-based grids.
    /// </summary>
    public int StepsPerDecision { get; init; } = 1;
    /// <summary>Decisions per episode before truncation (0 = no limit).</summary>
    public int MaxEpisodeSteps { get; init; } = 500;
}

/// <summary>
/// Adapts an <see cref="IBlitzEnvironment"/> to RLNet's <see cref="IDiscreteEnvironment"/>: headless, fixed-step,
/// with RLNet's terminated / truncated split handled correctly (a time limit truncates, never terminates).
/// </summary>
public sealed class BlitzRlEnvironment : DiscreteEnvironmentBase
{
    private readonly IBlitzEnvironment _env;
    private readonly BlitzEnvironmentOptions _options;

    public BlitzRlEnvironment(IBlitzEnvironment environment, BlitzEnvironmentOptions? options = null)
        : base(BoxSpace.Uniform(environment.ObservationSize, -1f, 1f),
               new DiscreteSpace(environment.ActionCount, environment.ActionLabels),
               (options ?? new BlitzEnvironmentOptions()).MaxEpisodeSteps)
    {
        _env = environment;
        _options = options ?? new BlitzEnvironmentOptions();
        Reset();
    }

    /// <summary>The wrapped game environment (for rendering or inspection).</summary>
    public IBlitzEnvironment Inner => _env;
    public override string Name => _env.Name;

    protected override void OnReset() => _env.Reset(Random.NextInt(int.MaxValue));

    protected override void WriteObservation(Span<float> destination) => _env.BuildObservation(destination);

    protected override StepResult OnStep(int action)
    {
        _env.ApplyAction(action);
        float reward = 0;
        int steps = Math.Max(1, _options.StepsPerDecision);
        for (int i = 0; i < steps; i++)
        {
            _env.Advance(_options.FixedStep);
            reward += _env.CollectReward();
            if (_env.IsTerminal) break;
        }
        return Advance(reward, _env.IsTerminal);
    }
}

/// <summary>
/// Base class for environments built from a <see cref="SceneTree"/>: the scene is rebuilt on reset and advanced with
/// <see cref="SceneTree.FixedUpdate"/> and <see cref="SceneTree.Update"/>, without ever drawing, so a scene that
/// runs in the game trains headless at thousands of steps per second.
/// </summary>
public abstract class SceneTreeEnvironment : IBlitzEnvironment
{
    private long _tick;
    private double _time;

    /// <summary>The scene of the current episode.</summary>
    public SceneTree Tree { get; private set; } = new();

    public abstract string Name { get; }
    public abstract int ObservationSize { get; }
    public abstract int ActionCount { get; }
    public virtual IReadOnlyList<string>? ActionLabels => null;
    public abstract bool IsTerminal { get; }

    /// <summary>Builds the episode's nodes under <paramref name="root"/>.</summary>
    protected abstract void BuildScene(Node root, int seed);

    public void Reset(int seed)
    {
        Tree = new SceneTree();
        _tick = 0; _time = 0;
        BuildScene(Tree.Root, seed);
    }

    public abstract void BuildObservation(Span<float> observation);
    public abstract void ApplyAction(int action);
    public abstract float CollectReward();

    public virtual void Advance(float deltaSeconds)
    {
        var fixedTime = GameTime.Fixed(deltaSeconds, _time, _tick++);
        Tree.FixedUpdate(fixedTime);
        Tree.Update(new GameTime(deltaSeconds, _time, _tick));
        _time += deltaSeconds;
    }
}

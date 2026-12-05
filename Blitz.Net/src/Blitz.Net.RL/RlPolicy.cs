using RLNet;
using RLNet.Agents;
using RLNet.Persistence;
using RLNet.Spaces;

namespace Blitz.Net.RL;

/// <summary>
/// Everything needed to rebuild an agent with the same shape: RLNet checkpoints store weights, not architecture,
/// so loading requires constructing the same network first. Keep the spec next to the checkpoint (in code or a
/// side file) and both stay in sync.
/// </summary>
public sealed record PolicySpec
{
    public PolicySpec(int observationSize, int actionCount, Algorithm algorithm = Algorithm.Ppo)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(observationSize);
        ArgumentOutOfRangeException.ThrowIfLessThan(actionCount, 2);
        if (algorithm is not (Algorithm.Ppo or Algorithm.A2C or Algorithm.Dqn))
            throw new ArgumentException("Blitz.Net.RL supports the batched discrete algorithms: Ppo, A2C and Dqn.", nameof(algorithm));
        ObservationSize = observationSize; ActionCount = actionCount; Algorithm = algorithm;
    }

    public int ObservationSize { get; init; }
    public int ActionCount { get; init; }
    public Algorithm Algorithm { get; init; }
    /// <summary>Hidden layer widths. Small games learn well with [64, 64]; [32, 32] is plenty for grid worlds.</summary>
    public int[] HiddenSizes { get; init; } = [64, 64];
    /// <summary>Learning rate (null = RLNet's default for the algorithm).</summary>
    public float? LearningRate { get; init; }
    /// <summary>Discount factor (null = 0.99).</summary>
    public float? Gamma { get; init; }
    /// <summary>On-policy rollout length in transitions (null = RLNet's default: 2048 for PPO, 32 for A2C).</summary>
    public int? RolloutLength { get; init; }
    /// <summary>PPO minibatch size (null = 64).</summary>
    public int? MinibatchSize { get; init; }
    /// <summary>PPO epochs per update (null = 10).</summary>
    public int? Epochs { get; init; }
    /// <summary>Entropy bonus for PPO / A2C (null = 0.01).</summary>
    public float? EntropyCoefficient { get; init; }

    /// <summary>Builds a fresh agent with this shape.</summary>
    public IVectorDiscreteAgent CreateAgent(int? seed = null)
    {
        var obs = BoxSpace.Uniform(ObservationSize, -1f, 1f);
        var act = new DiscreteSpace(ActionCount);
        switch (Algorithm)
        {
            case Algorithm.Ppo:
            {
                var o = new PpoOptions { HiddenSizes = HiddenSizes };
                if (LearningRate is { } lr) o.LearningRate = lr;
                if (Gamma is { } g) o.Gamma = g;
                if (RolloutLength is { } rl) o.RolloutLength = rl;
                if (MinibatchSize is { } mb) o.MinibatchSize = mb;
                if (Epochs is { } ep) o.Epochs = ep;
                if (EntropyCoefficient is { } ec) o.EntropyCoefficient = ec;
                return new PpoAgent(obs, act, o, seed);
            }
            case Algorithm.A2C:
            {
                var o = new A2COptions { HiddenSizes = HiddenSizes };
                if (LearningRate is { } lr) o.LearningRate = lr;
                if (Gamma is { } g) o.Gamma = g;
                if (RolloutLength is { } rl) o.RolloutLength = rl;
                if (EntropyCoefficient is { } ec) o.EntropyCoefficient = ec;
                return new A2CAgent(obs, act, o, seed);
            }
            default:
            {
                var o = new DqnOptions { HiddenSizes = HiddenSizes };
                if (LearningRate is { } lr) o.LearningRate = lr;
                if (Gamma is { } g) o.Gamma = g;
                return new DqnAgent(obs, act, o, seed: seed);
            }
        }
    }
}

/// <summary>
/// A trained (or training) discrete policy: an RLNet agent plus the <see cref="PolicySpec"/> that rebuilds it.
/// Saves and loads RLNet's checkpoint format (<c>.rlnet</c>), so a policy trained here also opens in the RLNet
/// console and vice versa.
/// <code>
/// var policy = RlPolicy.Load("arena.rlnet", spec);
/// int action = policy.Act(observation);           // deterministic: same observation, same action
/// </code>
/// </summary>
public sealed class RlPolicy
{
    private RlPolicy(PolicySpec spec, IVectorDiscreteAgent agent) { Spec = spec; Agent = agent; }

    public PolicySpec Spec { get; }
    /// <summary>The RLNet agent (for training, metrics, or anything RLNet offers).</summary>
    public IVectorDiscreteAgent Agent { get; }

    /// <summary>A new, untrained policy.</summary>
    public static RlPolicy Create(PolicySpec spec, int? seed = null) => new(spec, spec.CreateAgent(seed));

    /// <summary>Wraps an existing agent that matches <paramref name="spec"/>.</summary>
    public static RlPolicy FromAgent(PolicySpec spec, IVectorDiscreteAgent agent) => new(spec, agent);

    /// <summary>
    /// Chooses an action. Deterministic by default (the most likely action, no exploration, no random draws), which
    /// is what shipping NPCs and reproducible playtests need. Allocation-free.
    /// </summary>
    public int Act(ReadOnlySpan<float> observation, bool deterministic = true)
    {
        if (observation.Length != Spec.ObservationSize)
            throw new ArgumentException($"Expected {Spec.ObservationSize} observation values, got {observation.Length}.", nameof(observation));
        return Agent.SelectAction(observation, deterministic);
    }

    /// <summary>Writes the agent's complete state in RLNet's checkpoint format.</summary>
    public void Save(Stream stream) => Checkpoint.Save(stream, (ICheckpointable)Agent);

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        Checkpoint.Save(path, (ICheckpointable)Agent);
    }

    /// <summary>Rebuilds the agent from <paramref name="spec"/> and restores a checkpoint into it.</summary>
    /// <exception cref="InvalidDataException">The checkpoint's algorithm or network shape does not match the spec.</exception>
    public static RlPolicy Load(Stream stream, PolicySpec spec)
    {
        var agent = spec.CreateAgent(seed: 0);
        Checkpoint.Load(stream, (ICheckpointable)agent);
        return new RlPolicy(spec, agent);
    }

    public static RlPolicy Load(string path, PolicySpec spec)
    {
        using var fs = File.OpenRead(path);
        return Load(fs, spec);
    }

    /// <summary>Checkpoint bytes (for embedding as a resource or sending over the network).</summary>
    public byte[] ToBytes()
    {
        using var ms = new MemoryStream();
        Save(ms);
        return ms.ToArray();
    }

    public static RlPolicy FromBytes(ReadOnlySpan<byte> bytes, PolicySpec spec)
    {
        using var ms = new MemoryStream(bytes.ToArray());
        return Load(ms, spec);
    }
}

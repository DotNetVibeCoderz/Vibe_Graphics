using System.Runtime.CompilerServices;
using Blitz.Net.Scene;
using RLNet;

namespace Blitz.Net.RL;

/// <summary>
/// Runs a trained <see cref="RlPolicy"/> inside a scene: every <see cref="DecisionInterval"/> seconds it builds an
/// observation, asks the policy for an action and applies it. Inference is deterministic by default (same
/// observation, same action, no random draws), so NPC behaviour and replays are reproducible, and allocation-free.
/// <para>
/// Either subclass and override <see cref="BuildObservation"/> / <see cref="ApplyAction"/>, or set the
/// <see cref="ObservationBuilder"/> / <see cref="ActionHandler"/> delegates. Many NPCs can share one policy
/// (<see cref="Policy"/> is only read), which is the usual way to ship an "NPC brain".
/// </para>
/// <code>
/// var brain = RlPolicy.Load("guard.rlnet", GuardEnvironment.Spec);
/// var node = new RlAgentNode { Policy = brain, DecisionInterval = 0.1f,
///     ObservationBuilder = obs => guard.Observe(obs), ActionHandler = a => guard.Act(a) };
/// guard.AddChild(node);
/// </code>
/// Scenes save the policy's asset path and shape (<see cref="PolicyPath"/>, <see cref="Spec"/>) and reload it
/// through the scene's <c>AssetManager</c>.
/// </summary>
public class RlAgentNode : Node
{
    private float[] _observation = [];
    private float _timer;

    public RlAgentNode() : base("RlAgent") { }
    public RlAgentNode(string name) : base(name) { }

    /// <summary>The policy to run (shared between nodes is fine).</summary>
    public RlPolicy? Policy
    {
        get => _policy;
        set { _policy = value; if (value != null) Spec = value.Spec; }
    }
    private RlPolicy? _policy;

    /// <summary>Shape of the policy (saved with the scene so <see cref="PolicyPath"/> can be rebuilt on load).</summary>
    public PolicySpec? Spec { get; set; }
    /// <summary>Asset path of the <c>.rlnet</c> checkpoint (saved with the scene).</summary>
    public string? PolicyPath { get; set; }
    /// <summary>Seconds between decisions (0 = every fixed step). Match what the policy was trained with.</summary>
    public float DecisionInterval { get; set; } = 0.1f;
    /// <summary>Most likely action (true, default) or sampled from the policy (varied NPCs; uses the agent's generator).</summary>
    public bool Deterministic { get; set; } = true;
    /// <summary>Called to fill the observation when not overriding <see cref="BuildObservation"/>.</summary>
    public SpanAction? ObservationBuilder { get; set; }
    /// <summary>Called with each chosen action when not overriding <see cref="ApplyAction"/>.</summary>
    public Action<int>? ActionHandler { get; set; }

    /// <summary>Delegate type for observation builders (a span cannot be a generic argument).</summary>
    public delegate void SpanAction(Span<float> observation);

    public int LastAction { get; private set; } = -1;
    public long Decisions { get; private set; }
    /// <summary>Raised after each decision with the chosen action.</summary>
    public event Action<int>? Decided;

    protected virtual void BuildObservation(Span<float> observation) => ObservationBuilder?.Invoke(observation);
    protected virtual void ApplyAction(int action) => ActionHandler?.Invoke(action);

    /// <summary>Makes a decision now (also called on the interval). Returns the action, or -1 without a policy.</summary>
    public int Decide()
    {
        if (_policy == null) return -1;
        int n = _policy.Spec.ObservationSize;
        if (_observation.Length != n) _observation = new float[n];
        BuildObservation(_observation);
        int action = _policy.Act(_observation, Deterministic);
        LastAction = action; Decisions++;
        ApplyAction(action);
        Decided?.Invoke(action);
        return action;
    }

    protected override void OnFixedUpdate(in GameTime time)
    {
        if (_policy == null) return;
        _timer += time.Delta;
        if (_timer + 1e-5f < DecisionInterval) return;
        _timer = DecisionInterval > 0 ? _timer - DecisionInterval : 0;
        if (_timer > DecisionInterval) _timer = 0; // after a long hitch, do not decide in a burst
        Decide();
    }

    public override void Save(NodeWriter writer)
    {
        base.Save(writer);
        if (PolicyPath != null) writer.Write("policy", PolicyPath);
        writer.Write("interval", DecisionInterval);
        if (!Deterministic) writer.Write("deterministic", false);
        if (Spec is { } s)
        {
            writer.Write("observations", s.ObservationSize);
            writer.Write("actions", s.ActionCount);
            writer.Write("algorithm", s.Algorithm.ToString());
            writer.Write("hidden", s.HiddenSizes.Select(h => (float)h));
        }
    }

    public override void Load(NodeReader reader)
    {
        base.Load(reader);
        PolicyPath = reader.ReadString("policy", PolicyPath);
        DecisionInterval = reader.ReadFloat("interval", DecisionInterval);
        Deterministic = reader.ReadBool("deterministic", true);
        int obs = reader.ReadInt("observations", 0), act = reader.ReadInt("actions", 0);
        if (obs > 0 && act > 1)
        {
            var alg = Enum.TryParse<Algorithm>(reader.ReadString("algorithm", "Ppo"), out var a) ? a : Algorithm.Ppo;
            var hidden = reader.ReadFloats("hidden").Select(h => (int)h).ToArray();
            Spec = new PolicySpec(obs, act, alg) { HiddenSizes = hidden.Length > 0 ? hidden : [64, 64] };
        }
        if (PolicyPath != null && Spec != null && reader.Assets is { } assets)
        {
            var source = assets.Sources.FirstOrDefault(s => s.Exists(PolicyPath));
            if (source != null)
            {
                using var stream = source.Open(PolicyPath);
                _policy = RlPolicy.Load(stream, Spec);
            }
        }
    }
}

internal static class RlNodeRegistration
{
    /// <summary>Registers <see cref="RlAgentNode"/> with the scene serializer when the assembly loads (AOT safe: a factory, no reflection).</summary>
#pragma warning disable CA2255 // deliberate: a library-level registration so scenes with RlAgentNode load without setup
    [ModuleInitializer]
    internal static void Register() => NodeRegistry.Register("RlAgentNode", () => new RlAgentNode());
#pragma warning restore CA2255
}

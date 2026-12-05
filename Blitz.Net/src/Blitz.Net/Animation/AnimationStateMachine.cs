namespace Blitz.Net.Animation;

public enum CompareOp : byte { Greater, Less, Equal, NotEqual, IsTrue, IsFalse, Trigger }

/// <summary>A condition on a parameter: <c>speed &gt; 10</c>, <c>grounded is true</c>, or a trigger.</summary>
public readonly record struct TransitionCondition(string Parameter, CompareOp Op, float Value = 0);

/// <summary>A transition between two states (from = null means "any state").</summary>
public sealed class AnimationTransition
{
    public string? From { get; init; }
    public required string To { get; init; }
    public List<TransitionCondition> Conditions { get; } = [];
    /// <summary>When set, the transition may only fire after the source state's animation reached this normalised time (e.g. 1 = finished).</summary>
    public float? ExitTime { get; init; }
    /// <summary>Carry the normalised time across (keeps walk/run feet in sync).</summary>
    public bool SyncTime { get; init; }
}

/// <summary>Chooses one of several clips by a float parameter — the sprite-animation equivalent of a 1D blend tree.</summary>
public sealed class BlendTree1D
{
    public BlendTree1D(string parameter) => Parameter = parameter;
    public string Parameter { get; }
    public List<(float Threshold, string Clip)> Entries { get; } = [];

    public BlendTree1D Add(float threshold, string clip) { Entries.Add((threshold, clip)); Entries.Sort((a, b) => a.Threshold.CompareTo(b.Threshold)); return this; }

    /// <summary>Clip whose threshold is nearest below or at the value (first clip below the lowest threshold).</summary>
    public string Select(float value)
    {
        string clip = Entries[0].Clip;
        foreach (var (t, c) in Entries) if (value >= t) clip = c;
        return clip;
    }
}

/// <summary>One state: a single clip, or a blend tree selecting a clip from a parameter.</summary>
public sealed class AnimationState
{
    public required string Name { get; init; }
    public string? Clip { get; init; }
    public BlendTree1D? BlendTree { get; init; }
    /// <summary>Optional playback speed driven by a parameter (e.g. walk speed scales with velocity).</summary>
    public string? SpeedParameter { get; init; }
    public float SpeedMultiplier { get; init; } = 1f;
    public Action? OnEnter { get; init; }
    public Action? OnExit { get; init; }
}

/// <summary>
/// Drives a <see cref="SpriteAnimator"/> from game parameters, like Unity's Animator or Godot's
/// AnimationTree: states, parameter conditions, any-state transitions, exit times, triggers and 1D blend
/// trees. Transitions are evaluated in the order added; the first match wins.
/// </summary>
public sealed class AnimationStateMachine
{
    private readonly Dictionary<string, AnimationState> _states = new(StringComparer.Ordinal);
    private readonly List<AnimationTransition> _transitions = [];
    private readonly Dictionary<string, float> _params = new(StringComparer.Ordinal);
    private readonly HashSet<string> _triggers = new(StringComparer.Ordinal);

    public string? CurrentState { get; private set; }
    public string? PreviousState { get; private set; }
    public float TimeInState { get; private set; }
    public event Action<string, string>? StateChanged;

    public AnimationStateMachine AddState(AnimationState state)
    {
        _states[state.Name] = state;
        CurrentState ??= state.Name;
        return this;
    }

    public AnimationStateMachine AddState(string name, string clip) => AddState(new AnimationState { Name = name, Clip = clip });

    public AnimationTransition AddTransition(string? from, string to, float? exitTime = null, bool syncTime = false)
    {
        var t = new AnimationTransition { From = from, To = to, ExitTime = exitTime, SyncTime = syncTime };
        _transitions.Add(t);
        return t;
    }

    /// <summary>States in the order added. The first one is the entry state.</summary>
    public IReadOnlyCollection<AnimationState> States => _states.Values;
    /// <summary>Transitions in evaluation order.</summary>
    public IReadOnlyList<AnimationTransition> Transitions => _transitions;
    /// <summary>Current parameter values (saved as the initial values).</summary>
    public IReadOnlyDictionary<string, float> Parameters => _params;
    /// <summary>The state the machine starts in (the first state added).</summary>
    public string? EntryState => _states.Count > 0 ? _states.Keys.First() : null;

    public AnimationState? GetState(string name) => _states.GetValueOrDefault(name);

    /// <summary>Goes back to the entry state without touching an animator (call <see cref="Update"/> to apply it).</summary>
    public void Reset()
    {
        CurrentState = EntryState;
        PreviousState = null;
        TimeInState = 0;
        _triggers.Clear();
    }

    /// <summary>
    /// Writes the machine as JSON: <c>{"states":[…],"transitions":[…],"params":{…}}</c>. Callbacks
    /// (<see cref="AnimationState.OnEnter"/>/<see cref="AnimationState.OnExit"/>) are code-only and not written.
    /// </summary>
    public void Write(System.Text.Json.Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteStartArray("states");
        foreach (var s in _states.Values)
        {
            w.WriteStartObject();
            w.WriteString("name", s.Name);
            if (s.Clip != null) w.WriteString("clip", s.Clip);
            if (s.BlendTree is { } bt)
            {
                w.WriteStartObject("blend");
                w.WriteString("param", bt.Parameter);
                w.WriteStartArray("entries");
                foreach (var (t, c) in bt.Entries) { w.WriteStartArray(); w.WriteNumberValue(t); w.WriteStringValue(c); w.WriteEndArray(); }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            if (s.SpeedParameter != null) w.WriteString("speedParam", s.SpeedParameter);
            if (s.SpeedMultiplier != 1f) w.WriteNumber("speed", s.SpeedMultiplier);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("transitions");
        foreach (var t in _transitions)
        {
            w.WriteStartObject();
            if (t.From != null) w.WriteString("from", t.From);
            w.WriteString("to", t.To);
            if (t.ExitTime is { } exit) w.WriteNumber("exit", exit);
            if (t.SyncTime) w.WriteBoolean("sync", true);
            if (t.Conditions.Count > 0)
            {
                w.WriteStartArray("when");
                foreach (var c in t.Conditions)
                {
                    w.WriteStartArray(); w.WriteStringValue(c.Parameter); w.WriteStringValue(c.Op.ToString()); w.WriteNumberValue(c.Value); w.WriteEndArray();
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (_params.Count > 0)
        {
            w.WriteStartObject("params");
            foreach (var (k, v) in _params) w.WriteNumber(k, v);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    /// <summary>Builds a machine from JSON written by <see cref="Write"/>. Transitions to unknown states are dropped.</summary>
    public static AnimationStateMachine Read(System.Text.Json.JsonElement e)
    {
        var sm = new AnimationStateMachine();
        if (e.ValueKind != System.Text.Json.JsonValueKind.Object) return sm;
        if (e.TryGetProperty("states", out var states))
            foreach (var s in states.EnumerateArray())
            {
                BlendTree1D? blend = null;
                if (s.TryGetProperty("blend", out var b))
                {
                    blend = new BlendTree1D(b.TryGetProperty("param", out var bp) ? bp.GetString() ?? "" : "");
                    if (b.TryGetProperty("entries", out var entries))
                        foreach (var en in entries.EnumerateArray()) blend.Add(en[0].GetSingle(), en[1].GetString() ?? "");
                }
                string name = s.GetProperty("name").GetString() ?? "State";
                string? clip = s.TryGetProperty("clip", out var c) ? c.GetString() : null;
                if (clip == null && (blend == null || blend.Entries.Count == 0)) clip = name;
                sm.AddState(new AnimationState
                {
                    Name = name,
                    Clip = clip,
                    BlendTree = blend is { Entries.Count: > 0 } ? blend : null,
                    SpeedParameter = s.TryGetProperty("speedParam", out var sp) ? sp.GetString() : null,
                    SpeedMultiplier = s.TryGetProperty("speed", out var sm2) ? sm2.GetSingle() : 1f,
                });
            }
        if (e.TryGetProperty("transitions", out var transitions))
            foreach (var t in transitions.EnumerateArray())
            {
                string to = t.GetProperty("to").GetString() ?? "";
                string? from = t.TryGetProperty("from", out var f) ? f.GetString() : null;
                if (!sm._states.ContainsKey(to) || (from != null && !sm._states.ContainsKey(from))) continue;
                var tr = sm.AddTransition(from, to, t.TryGetProperty("exit", out var ex) ? ex.GetSingle() : null, t.TryGetProperty("sync", out var sy) && sy.GetBoolean());
                if (t.TryGetProperty("when", out var when))
                    foreach (var w in when.EnumerateArray())
                        if (Enum.TryParse<CompareOp>(w[1].GetString(), out var op))
                            tr.Conditions.Add(new TransitionCondition(w[0].GetString() ?? "", op, w.GetArrayLength() > 2 ? w[2].GetSingle() : 0));
            }
        if (e.TryGetProperty("params", out var ps))
            foreach (var p in ps.EnumerateObject()) sm._params[p.Name] = p.Value.GetSingle();
        return sm;
    }

    public void SetFloat(string name, float v) => _params[name] = v;
    public void SetBool(string name, bool v) => _params[name] = v ? 1 : 0;
    public void SetInt(string name, int v) => _params[name] = v;
    public void SetTrigger(string name) => _triggers.Add(name);
    public float GetFloat(string name) => _params.GetValueOrDefault(name);
    public bool GetBool(string name) => _params.GetValueOrDefault(name) != 0;

    public void ForceState(string name, SpriteAnimator animator) => Enter(name, animator, 0, false);

    public void Update(float dt, SpriteAnimator animator)
    {
        if (CurrentState == null) return;
        TimeInState += dt;
        var state = _states[CurrentState];
        if (animator.Current == null) Apply(state, animator, 0, false);

        foreach (var t in _transitions)
        {
            if (t.From != null && t.From != CurrentState) continue;
            if (t.From == null && t.To == CurrentState) continue;
            if (t.ExitTime is { } exit && (animator.Playing ? animator.NormalizedTime : 1f) < exit) continue;
            if (!t.Conditions.TrueForAll(Check)) continue;
            foreach (var c in t.Conditions) if (c.Op == CompareOp.Trigger) _triggers.Remove(c.Parameter);
            Enter(t.To, animator, t.SyncTime ? animator.NormalizedTime : 0, t.SyncTime);
            break;
        }

        state = _states[CurrentState];
        if (state.BlendTree != null)
        {
            // Swap the clip inside the blend tree while keeping the phase.
            string clip = state.BlendTree.Select(GetFloat(state.BlendTree.Parameter));
            if (animator.Current?.Name != clip)
            {
                float phase = animator.NormalizedTime;
                animator.Play(clip);
                animator.NormalizedTime = phase;
            }
        }
        if (state.SpeedParameter != null) animator.Speed = MathF.Abs(GetFloat(state.SpeedParameter)) * state.SpeedMultiplier;
        else animator.Speed = state.SpeedMultiplier;
        _triggers.Clear(); // unconsumed triggers last one update, like Unity
    }

    private bool Check(TransitionCondition c)
    {
        float v = _params.GetValueOrDefault(c.Parameter);
        return c.Op switch
        {
            CompareOp.Greater => v > c.Value,
            CompareOp.Less => v < c.Value,
            CompareOp.Equal => MathF.Abs(v - c.Value) < 1e-5f,
            CompareOp.NotEqual => MathF.Abs(v - c.Value) >= 1e-5f,
            CompareOp.IsTrue => v != 0,
            CompareOp.IsFalse => v == 0,
            CompareOp.Trigger => _triggers.Contains(c.Parameter),
            _ => false,
        };
    }

    private void Enter(string name, SpriteAnimator animator, float phase, bool sync)
    {
        if (!_states.ContainsKey(name)) throw new KeyNotFoundException($"State '{name}' not found.");
        var old = CurrentState;
        if (old != null) _states[old].OnExit?.Invoke();
        PreviousState = old;
        CurrentState = name;
        TimeInState = 0;
        var s = _states[name];
        s.OnEnter?.Invoke();
        Apply(s, animator, phase, sync);
        if (old != null) StateChanged?.Invoke(old, name);
    }

    private void Apply(AnimationState s, SpriteAnimator animator, float phase, bool sync)
    {
        string clip = s.Clip ?? s.BlendTree!.Select(GetFloat(s.BlendTree.Parameter));
        animator.Play(clip, restart: true);
        if (sync) animator.NormalizedTime = phase;
    }
}

public static class TransitionExtensions
{
    public static AnimationTransition When(this AnimationTransition t, string parameter, CompareOp op, float value = 0)
    {
        t.Conditions.Add(new TransitionCondition(parameter, op, value));
        return t;
    }
}

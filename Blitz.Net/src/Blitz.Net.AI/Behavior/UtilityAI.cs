using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Behavior;

/// <summary>Shape of a <see cref="ResponseCurve"/>.</summary>
public enum CurveType : byte
{
    /// <summary>y = m·(x − c) + b</summary>
    Linear,
    /// <summary>y = m·(x − c)^k + b</summary>
    Polynomial,
    /// <summary>y = m / (1 + e^(−k·(x − c))) + b — an S-curve centred on c.</summary>
    Logistic,
    /// <summary>y = (x ≥ c) ? m + b : b</summary>
    Step,
    /// <summary>y = m·sin(π·k·(x − c)) + b</summary>
    Sine,
}

/// <summary>
/// Maps a normalised input (0..1) to a utility (clamped to 0..1). The four parameters follow the common
/// "Dave Mark" convention: slope <see cref="M"/>, exponent/steepness <see cref="K"/>, vertical shift
/// <see cref="B"/> and horizontal shift <see cref="C"/>.
/// </summary>
public readonly record struct ResponseCurve(CurveType Type, float M = 1f, float K = 1f, float B = 0f, float C = 0f)
{
    public static ResponseCurve Linear(float slope = 1f, float intercept = 0f) => new(CurveType.Linear, slope, 1, intercept);
    public static ResponseCurve InverseLinear => new(CurveType.Linear, -1f, 1, 1f);
    public static ResponseCurve Quadratic => new(CurveType.Polynomial, 1, 2);
    public static ResponseCurve InverseQuadratic => new(CurveType.Polynomial, -1, 2, 1);
    public static ResponseCurve Logistic(float steepness = 10f, float midpoint = 0.5f) => new(CurveType.Logistic, 1, steepness, 0, midpoint);
    public static ResponseCurve Threshold(float at) => new(CurveType.Step, 1, 1, 0, at);

    public float Evaluate(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        float y = Type switch
        {
            CurveType.Linear => M * (x - C) + B,
            CurveType.Polynomial => M * MathF.Pow(MathF.Max(0f, x - C), K) + B,
            CurveType.Logistic => M / (1f + MathF.Exp(-K * (x - C))) + B,
            CurveType.Step => (x >= C ? M : 0f) + B,
            CurveType.Sine => M * MathF.Sin(MathF.PI * K * (x - C)) + B,
            _ => x,
        };
        return float.IsNaN(y) ? 0f : Math.Clamp(y, 0f, 1f);
    }
}

/// <summary>One input to a utility decision: reads a 0..1 value from the context and shapes it with a curve.</summary>
public sealed class Consideration<TContext>(string name, Func<TContext, float> input, ResponseCurve curve)
{
    public string Name { get; } = name;
    public ResponseCurve Curve { get; } = curve;
    public float Score(TContext ctx) => Curve.Evaluate(input(ctx));
}

/// <summary>A candidate action, scored by multiplying its considerations.</summary>
public sealed class UtilityAction<TContext>(string name, Action<TContext>? execute = null, float weight = 1f)
{
    private readonly List<Consideration<TContext>> _considerations = new();

    public string Name { get; } = name;
    public float Weight { get; set; } = weight;
    public Action<TContext>? Execute { get; set; } = execute;
    public IReadOnlyList<Consideration<TContext>> Considerations => _considerations;

    public UtilityAction<TContext> Consider(string name, Func<TContext, float> input, ResponseCurve curve)
    {
        _considerations.Add(new Consideration<TContext>(name, input, curve));
        return this;
    }

    /// <summary>
    /// Product of the consideration scores with the compensation factor from "Behavioral Mathematics for Game AI",
    /// so actions with many considerations are not unfairly punished, times <see cref="Weight"/>.
    /// A zero consideration vetoes the action.
    /// </summary>
    public float Score(TContext ctx)
    {
        int n = _considerations.Count;
        if (n == 0) return Weight;
        float score = 1f;
        float modification = 1f - 1f / n;
        foreach (var c in _considerations)
        {
            float s = c.Score(ctx);
            float makeUp = (1f - s) * modification;
            s += makeUp * s;
            score *= s;
            if (score <= 0f) return 0f;
        }
        return score * Weight;
    }
}

/// <summary>How a <see cref="UtilityReasoner{TContext}"/> chooses among scored actions.</summary>
public enum UtilitySelection : byte
{
    /// <summary>Always the best score (ties: first added).</summary>
    Highest,
    /// <summary>Weighted random among the top N, for less predictable agents (seeded, deterministic).</summary>
    WeightedRandomTop,
}

/// <summary>
/// Scores all actions and picks one. Holds the last scores for debug overlays.
/// <code>
/// var ai = new UtilityReasoner&lt;Npc&gt;();
/// ai.Add(new UtilityAction&lt;Npc&gt;("eat", n => n.Eat()).Consider("hunger", n => n.Hunger, ResponseCurve.Quadratic));
/// ai.Add(new UtilityAction&lt;Npc&gt;("sleep", n => n.Sleep()).Consider("tired", n => n.Fatigue, ResponseCurve.Logistic()));
/// ai.Think(npc); // picks and executes
/// </code>
/// </summary>
public sealed class UtilityReasoner<TContext>(UtilitySelection selection = UtilitySelection.Highest, int topN = 3, ulong seed = 1)
{
    private readonly List<UtilityAction<TContext>> _actions = new();
    private float[] _scores = [];
    private int[] _order = [];
    private FastRandom _rng = new(seed);

    public UtilitySelection Selection { get; set; } = selection;
    public int TopN { get; set; } = topN;
    /// <summary>Bonus multiplier for the currently selected action, so the agent does not dither between near-equal actions.</summary>
    public float Inertia { get; set; } = 1.1f;
    /// <summary>Below this score nothing is selected.</summary>
    public float MinimumScore { get; set; } = 0.001f;

    public IReadOnlyList<UtilityAction<TContext>> Actions => _actions;
    public UtilityAction<TContext>? Current { get; private set; }
    /// <summary>Scores from the last <see cref="Select"/>, parallel to <see cref="Actions"/>.</summary>
    public ReadOnlySpan<float> LastScores => _scores.AsSpan(0, _actions.Count);

    public UtilityAction<TContext> Add(UtilityAction<TContext> action) { _actions.Add(action); return action; }

    public UtilityAction<TContext> Add(string name, Action<TContext>? execute = null, float weight = 1f) =>
        Add(new UtilityAction<TContext>(name, execute, weight));

    /// <summary>Scores every action and returns the chosen one (or null). Allocation-free after warm-up.</summary>
    public UtilityAction<TContext>? Select(TContext ctx)
    {
        int n = _actions.Count;
        if (_scores.Length < n) { _scores = new float[n]; _order = new int[n]; }
        for (int i = 0; i < n; i++)
        {
            float s = _actions[i].Score(ctx);
            if (ReferenceEquals(_actions[i], Current)) s *= Inertia;
            _scores[i] = s;
        }

        UtilityAction<TContext>? chosen = null;
        if (Selection == UtilitySelection.Highest || TopN <= 1)
        {
            float best = MinimumScore;
            for (int i = 0; i < n; i++) if (_scores[i] >= best && (chosen == null || _scores[i] > best)) { best = _scores[i]; chosen = _actions[i]; }
        }
        else
        {
            for (int i = 0; i < n; i++) _order[i] = i;
            var scores = _scores;
            // insertion sort, descending; n is small
            for (int i = 1; i < n; i++)
            {
                int v = _order[i]; int j = i - 1;
                while (j >= 0 && scores[_order[j]] < scores[v]) { _order[j + 1] = _order[j]; j--; }
                _order[j + 1] = v;
            }
            int take = Math.Min(TopN, n);
            float total = 0;
            for (int i = 0; i < take; i++) if (scores[_order[i]] >= MinimumScore) total += scores[_order[i]];
            if (total > 0)
            {
                float r = _rng.NextFloat() * total;
                for (int i = 0; i < take; i++)
                {
                    float s = scores[_order[i]];
                    if (s < MinimumScore) continue;
                    if ((r -= s) <= 0 || i == take - 1) { chosen = _actions[_order[i]]; break; }
                }
            }
        }
        Current = chosen;
        return chosen;
    }

    /// <summary>Selects and runs the chosen action's <see cref="UtilityAction{TContext}.Execute"/>.</summary>
    public UtilityAction<TContext>? Think(TContext ctx)
    {
        var a = Select(ctx);
        a?.Execute?.Invoke(ctx);
        return a;
    }
}

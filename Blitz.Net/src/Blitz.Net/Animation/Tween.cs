using System.Numerics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Animation;

/// <summary>
/// A sequence of timed steps (property interpolations, delays, callbacks, parallel groups) played over
/// time. Create tweens through a <see cref="TweenManager"/> (or the scene's <see cref="TweenRunner"/>):
/// <code>
/// tweens.Create()
///       .To(v => sprite.Position = v, sprite.Position, new Vector2(200, 80), 0.6f, Ease.OutBack)
///       .Delay(0.2f)
///       .Call(() => Console.WriteLine("done"))
///       .SetLoops(2, yoyo: true);
/// </code>
/// </summary>
public sealed class Tween
{
    private abstract class Step
    {
        public float Duration;
        public abstract void Apply(float t, bool reversed);
        public virtual void Begin() { }
    }

    private sealed class LerpStep<T>(Action<T> setter, Func<T> from, T to, Func<T, T, float, T> lerp, Ease ease) : Step
    {
        private T _from = default!;
        private bool _captured;
        public override void Begin() { if (!_captured) { _from = from(); _captured = true; } }
        public override void Apply(float t, bool reversed) => setter(lerp(_from, to, Easing.Evaluate(ease, reversed ? 1 - t : t)));
    }

    private sealed class CallStep(Action action) : Step
    {
        public override void Apply(float t, bool reversed) { if (t >= 1f) action(); }
    }

    private sealed class DelayStep : Step
    {
        public override void Apply(float t, bool reversed) { }
    }

    private sealed class ParallelStep(List<Step> steps) : Step
    {
        public override void Begin() { foreach (var s in steps) s.Begin(); }
        public override void Apply(float t, bool reversed)
        {
            foreach (var s in steps)
                s.Apply(s.Duration <= 0 ? 1 : Math.Clamp(t * Duration / s.Duration, 0, 1), reversed);
        }
    }

    private readonly List<Step> _steps = [];
    private List<Step>? _parallel;
    private int _index;
    private float _elapsed;
    private int _loopsDone;
    private bool _reversed, _begun;

    public int Loops { get; private set; } = 1;
    public bool Yoyo { get; private set; }
    public bool IsFinished { get; private set; }
    public bool Paused { get; set; }
    public float Speed { get; set; } = 1f;
    /// <summary>Optional owner; the tween stops when the node leaves the tree.</summary>
    public Node? BoundNode { get; private set; }
    public event Action? Finished;

    private Tween Add(Step s)
    {
        if (_parallel != null) _parallel.Add(s); else _steps.Add(s);
        return this;
    }

    public Tween To(Action<float> setter, float from, float to, float duration, Ease ease = Ease.OutQuad) =>
        Add(new LerpStep<float>(setter, () => from, to, MathB.Lerp, ease) { Duration = duration });

    public Tween To(Action<Vector2> setter, Vector2 from, Vector2 to, float duration, Ease ease = Ease.OutQuad) =>
        Add(new LerpStep<Vector2>(setter, () => from, to, Vector2.Lerp, ease) { Duration = duration });

    public Tween To(Action<Color> setter, Color from, Color to, float duration, Ease ease = Ease.Linear) =>
        Add(new LerpStep<Color>(setter, () => from, to, Color.Lerp, ease) { Duration = duration });

    /// <summary>Tweens from whatever the value is when this step starts (read via <paramref name="getter"/>).</summary>
    public Tween ToFrom(Func<float> getter, Action<float> setter, float to, float duration, Ease ease = Ease.OutQuad) =>
        Add(new LerpStep<float>(setter, getter, to, MathB.Lerp, ease) { Duration = duration });

    public Tween ToFrom(Func<Vector2> getter, Action<Vector2> setter, Vector2 to, float duration, Ease ease = Ease.OutQuad) =>
        Add(new LerpStep<Vector2>(setter, getter, to, Vector2.Lerp, ease) { Duration = duration });

    // Node2D conveniences ----------------------------------------------------
    public Tween MoveTo(Node2D node, Vector2 to, float duration, Ease ease = Ease.OutQuad) =>
        ToFrom(() => node.Position, v => node.Position = v, to, duration, ease);
    public Tween ScaleTo(Node2D node, Vector2 to, float duration, Ease ease = Ease.OutQuad) =>
        ToFrom(() => node.Scale, v => node.Scale = v, to, duration, ease);
    public Tween RotateTo(Node2D node, float to, float duration, Ease ease = Ease.OutQuad) =>
        ToFrom(() => node.Rotation, v => node.Rotation = v, to, duration, ease);
    public Tween FadeTo(Node2D node, float alpha, float duration, Ease ease = Ease.Linear) =>
        ToFrom(() => node.Modulate.A / 255f, v => node.Modulate = node.Modulate.WithAlpha(v), alpha, duration, ease);

    public Tween Delay(float seconds) => Add(new DelayStep { Duration = seconds });
    public Tween Call(Action action) => Add(new CallStep(action));

    /// <summary>Steps added until <see cref="EndParallel"/> run at the same time.</summary>
    public Tween BeginParallel() { _parallel = []; return this; }
    public Tween EndParallel()
    {
        var group = _parallel ?? throw new InvalidOperationException("BeginParallel was not called.");
        _parallel = null;
        _steps.Add(new ParallelStep(group) { Duration = group.Count == 0 ? 0 : group.Max(s => s.Duration) });
        return this;
    }

    /// <summary>Repeats the tween; <paramref name="count"/> ≤ 0 loops forever. With yoyo, every other loop plays backwards.</summary>
    public Tween SetLoops(int count, bool yoyo = false) { Loops = count; Yoyo = yoyo; return this; }
    public Tween Bind(Node node) { BoundNode = node; return this; }
    public Tween OnFinished(Action a) { Finished += a; return this; }

    public float TotalDuration => _steps.Sum(s => s.Duration);

    public void Kill() => IsFinished = true;

    /// <summary>Advances the tween; returns false once finished.</summary>
    public bool Update(float dt)
    {
        if (IsFinished) return false;
        if (BoundNode != null && !BoundNode.IsInsideTree && _begun) { IsFinished = true; return false; }
        if (Paused) return true;
        _begun = true;
        dt *= Speed;
        while (dt >= 0 && !IsFinished)
        {
            if (_index >= _steps.Count)
            {
                _loopsDone++;
                if (Loops > 0 && _loopsDone >= Loops) { IsFinished = true; Finished?.Invoke(); return false; }
                _index = 0; _elapsed = 0;
                if (Yoyo) { _reversed = !_reversed; _steps.Reverse(); }
                if (_steps.Count == 0 || TotalDuration <= 0) { IsFinished = true; return false; }
                continue;
            }
            var step = _steps[_index];
            if (_elapsed == 0) step.Begin();
            float remaining = step.Duration - _elapsed;
            if (dt < remaining)
            {
                _elapsed += dt;
                step.Apply(step.Duration <= 0 ? 1 : _elapsed / step.Duration, _reversed);
                return true;
            }
            step.Apply(1f, _reversed);
            dt -= remaining;
            _index++; _elapsed = 0;
            if (dt == 0 && _index < _steps.Count) return true;
        }
        return !IsFinished;
    }
}

/// <summary>Owns and updates a set of tweens.</summary>
public sealed class TweenManager
{
    private readonly List<Tween> _tweens = [];
    public int Count => _tweens.Count;

    public Tween Create() { var t = new Tween(); _tweens.Add(t); return t; }

    public void Update(float dt)
    {
        for (int i = _tweens.Count - 1; i >= 0; i--)
            if (!_tweens[i].Update(dt)) _tweens.RemoveAt(i);
    }

    public void KillAll() { foreach (var t in _tweens) t.Kill(); _tweens.Clear(); }
}

/// <summary>A node that updates a <see cref="TweenManager"/>; add one to a scene and create tweens from it.</summary>
public class TweenRunner : Node
{
    public TweenRunner() : base(nameof(TweenRunner)) { }
    public TweenManager Tweens { get; } = new();
    public Tween Create() => Tweens.Create();
    protected override void OnUpdate(in GameTime time) => Tweens.Update(time.Delta);
}

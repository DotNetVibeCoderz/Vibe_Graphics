namespace Blitz.Net.AI.Behavior;

/// <summary>
/// A finite state machine over an enum. Configure states with callbacks and conditional transitions, then
/// call <see cref="Update"/> every frame. Transitions are evaluated in the order they were added (state
/// transitions first, then "any state" transitions); the first one whose condition holds fires.
/// <code>
/// var fsm = new StateMachine&lt;Mode&gt;(Mode.Idle);
/// fsm.Configure(Mode.Idle).OnUpdate(dt => ...).Transition(Mode.Chase, () => seesPlayer);
/// fsm.Configure(Mode.Chase).OnEnter(() => speed = 3).Transition(Mode.Idle, () => !seesPlayer, minTime: 0.5f);
/// fsm.Update(dt);
/// </code>
/// </summary>
public sealed class StateMachine<TState> where TState : struct, Enum
{
    /// <summary>Fluent configuration for one state.</summary>
    public sealed class StateConfig
    {
        internal Action? Enter, Exit;
        internal Action<float>? Update;
        internal readonly List<Transition> Transitions = new();
        public TState State { get; }
        internal StateConfig(TState state) => State = state;

        public StateConfig OnEnter(Action action) { Enter += action; return this; }
        public StateConfig OnExit(Action action) { Exit += action; return this; }
        public StateConfig OnUpdate(Action<float> action) { Update += action; return this; }

        /// <summary>
        /// Adds a transition to <paramref name="target"/> taken when <paramref name="condition"/> is true and the
        /// machine has spent at least <paramref name="minTime"/> seconds in this state (debounces flicker).
        /// </summary>
        public StateConfig Transition(TState target, Func<bool> condition, float minTime = 0f)
        {
            Transitions.Add(new Transition(target, condition, minTime));
            return this;
        }
    }

    internal readonly record struct Transition(TState Target, Func<bool> Condition, float MinTime);

    private readonly Dictionary<TState, StateConfig> _states = new();
    private readonly List<Transition> _any = new();
    private readonly TState[] _history;
    private int _historyStart, _historyCount;
    private bool _started;

    public StateMachine(TState initial, int historyCapacity = 16)
    {
        CurrentState = initial;
        _history = new TState[Math.Max(1, historyCapacity)];
    }

    public TState CurrentState { get; private set; }
    /// <summary>The state before the last change (equals the initial state until the first change).</summary>
    public TState PreviousState { get; private set; }
    /// <summary>Seconds spent in the current state.</summary>
    public float TimeInState { get; private set; }
    /// <summary>Number of state changes so far.</summary>
    public int TransitionCount { get; private set; }

    /// <summary>Raised after every state change with (from, to).</summary>
    public event Action<TState, TState>? StateChanged;

    public StateConfig Configure(TState state)
    {
        if (!_states.TryGetValue(state, out var cfg)) _states[state] = cfg = new StateConfig(state);
        return cfg;
    }

    /// <summary>A transition checked from every state (except the target itself).</summary>
    public StateMachine<TState> AnyTransition(TState target, Func<bool> condition, float minTime = 0f)
    {
        _any.Add(new Transition(target, condition, minTime));
        return this;
    }

    /// <summary>Previously visited states, oldest first (bounded by the history capacity).</summary>
    public IEnumerable<TState> History
    {
        get { for (int i = 0; i < _historyCount; i++) yield return _history[(_historyStart + i) % _history.Length]; }
    }

    /// <summary>Evaluates transitions, then runs the current state's update callback.</summary>
    public void Update(float deltaTime)
    {
        if (!_started) Start();
        TimeInState += deltaTime;

        if (_states.TryGetValue(CurrentState, out var cfg))
        {
            foreach (var t in cfg.Transitions)
                if (TimeInState >= t.MinTime && t.Condition()) { ChangeState(t.Target); goto updated; }
        }
        foreach (var t in _any)
            if (!EqualityComparer<TState>.Default.Equals(t.Target, CurrentState) && TimeInState >= t.MinTime && t.Condition()) { ChangeState(t.Target); break; }
        updated:
        if (_states.TryGetValue(CurrentState, out cfg)) cfg.Update?.Invoke(deltaTime);
    }

    /// <summary>Forces a state change (runs exit/enter even if the state is the same).</summary>
    public void ChangeState(TState next)
    {
        if (!_started) Start();
        var from = CurrentState;
        if (_states.TryGetValue(from, out var a)) a.Exit?.Invoke();
        PushHistory(from);
        PreviousState = from;
        CurrentState = next;
        TimeInState = 0;
        TransitionCount++;
        if (_states.TryGetValue(next, out var b)) b.Enter?.Invoke();
        StateChanged?.Invoke(from, next);
    }

    /// <summary>Returns to the most recent history entry (a "back" / resume-after-interrupt helper).</summary>
    public bool RevertToPrevious()
    {
        if (_historyCount == 0) return false;
        int last = (_historyStart + _historyCount - 1) % _history.Length;
        var target = _history[last];
        _historyCount--;
        ChangeState(target);
        _historyCount--; // ChangeState pushed the state we left; reverting should not grow history
        return true;
    }

    private void Start()
    {
        _started = true;
        if (_states.TryGetValue(CurrentState, out var cfg)) cfg.Enter?.Invoke();
    }

    private void PushHistory(TState s)
    {
        if (_historyCount < _history.Length) _history[(_historyStart + _historyCount++) % _history.Length] = s;
        else { _history[_historyStart] = s; _historyStart = (_historyStart + 1) % _history.Length; }
    }
}

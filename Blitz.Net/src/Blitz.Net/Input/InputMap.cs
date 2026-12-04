namespace Blitz.Net.Input;

/// <summary>One physical input bound to an action.</summary>
public readonly record struct InputBinding(Keys Key = Keys.None, MouseButton? Mouse = null, GamepadButton? Pad = null)
{
    public bool IsDown(InputState s) => Key != Keys.None && s.IsDown(Key) || Mouse is { } m && s.IsDown(m) || Pad is { } p && s.IsDown(p);
    public bool IsPressed(InputState s) => Key != Keys.None && s.IsPressed(Key) || Mouse is { } m && s.IsPressed(m) || Pad is { } p && s.IsPressed(p);
    public bool IsReleased(InputState s) => Key != Keys.None && s.IsReleased(Key) || Mouse is { } m && s.IsReleased(m);

    public static implicit operator InputBinding(Keys k) => new(k);
    public static implicit operator InputBinding(GamepadButton b) => new(Pad: b);
    public static implicit operator InputBinding(MouseButton b) => new(Mouse: b);
}

/// <summary>
/// Named actions ("jump", "left") mapped to keys, buttons and pads, so game code never hard-codes keys
/// and players can rebind. Comes pre-populated with sensible defaults (WASD + arrows + gamepad).
/// </summary>
public sealed class InputMap
{
    private readonly Dictionary<string, List<InputBinding>> _actions = new(StringComparer.OrdinalIgnoreCase);

    public InputMap()
    {
        Bind("left", Keys.A, Keys.Left, GamepadButton.DPadLeft);
        Bind("right", Keys.D, Keys.Right, GamepadButton.DPadRight);
        Bind("up", Keys.W, Keys.Up, GamepadButton.DPadUp);
        Bind("down", Keys.S, Keys.Down, GamepadButton.DPadDown);
        Bind("jump", Keys.Space, Keys.Z, GamepadButton.A);
        Bind("action", Keys.X, Keys.J, GamepadButton.X);
        Bind("accept", Keys.Enter, Keys.Space, GamepadButton.A);
        Bind("cancel", Keys.Escape, GamepadButton.B);
        Bind("pause", Keys.P, Keys.Escape, GamepadButton.Start);
    }

    public InputMap Bind(string action, params InputBinding[] bindings)
    {
        if (!_actions.TryGetValue(action, out var list)) _actions[action] = list = [];
        list.AddRange(bindings);
        return this;
    }

    public void Clear(string action) => _actions.Remove(action);

    public IReadOnlyList<InputBinding> GetBindings(string action) =>
        _actions.TryGetValue(action, out var l) ? l : [];

    public IEnumerable<string> Actions => _actions.Keys;

    internal bool Any(string action, InputState state, Func<InputState, InputBinding, bool> test)
    {
        if (!_actions.TryGetValue(action, out var list)) return false;
        foreach (var b in list) if (test(state, b)) return true;
        return false;
    }
}

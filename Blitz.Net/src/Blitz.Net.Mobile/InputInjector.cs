using System.Numerics;
using Blitz.Net.Input;

namespace Blitz.Net.Mobile;

/// <summary>
/// Feeds touch controls into an <see cref="InputState"/> as if a keyboard or gamepad were used, so game code keeps
/// calling <c>IsActionPressed("jump")</c>, <c>Axis("left", "right")</c> or <c>MoveVector()</c>. Each action is pressed
/// through its first key binding (or, failing that, its first gamepad / mouse binding). Several controls can hold the
/// same action; it is released only when none does, and only keys this injector pressed are ever released.
/// </summary>
/// <remarks>
/// Injected state goes through the host-side <c>Set*</c> methods, so it becomes visible at the next
/// <see cref="InputState.BeginFrame"/>: one frame of latency, like any input event that arrives mid-frame. Read the
/// control (for example <see cref="VirtualJoystick.Value"/>) directly when that frame matters.
/// </remarks>
public sealed class InputInjector
{
    private enum TargetKind : byte { Key, Pad, Mouse }

    private struct Target
    {
        public TargetKind Kind;
        public byte Code;
        public bool Want, Applied;
    }

    private readonly InputState _input;
    private Target[] _targets = new Target[16];
    private int _targetCount;
    private Vector2 _stick;
    private bool _stickWanted, _stickApplied;

    /// <summary>Creates an injector writing to <paramref name="input"/>.</summary>
    public InputInjector(InputState input) => _input = input ?? throw new ArgumentNullException(nameof(input));

    /// <summary>The input state being driven.</summary>
    public InputState Input => _input;

    /// <summary>Requests <paramref name="action"/> to be held this frame. Unbound actions are ignored.</summary>
    public void HoldAction(string action)
    {
        var bindings = _input.Map.GetBindings(action);
        for (int i = 0; i < bindings.Count; i++)
            if (bindings[i].Key != Keys.None) { Want(TargetKind.Key, (byte)bindings[i].Key); return; }
        for (int i = 0; i < bindings.Count; i++)
            if (bindings[i].Pad is { } p) { Want(TargetKind.Pad, (byte)p); return; }
        for (int i = 0; i < bindings.Count; i++)
            if (bindings[i].Mouse is { } m) { Want(TargetKind.Mouse, (byte)m); return; }
    }

    /// <summary>Requests <paramref name="key"/> to be held this frame.</summary>
    public void HoldKey(Keys key)
    {
        if (key != Keys.None) Want(TargetKind.Key, (byte)key);
    }

    /// <summary>Requests a left-stick value this frame (summed by <see cref="InputState.MoveVector"/>).</summary>
    public void SetLeftStick(Vector2 value)
    {
        _stick = _stickWanted ? _stick + value : value;
        _stickWanted = true;
    }

    private void Want(TargetKind kind, byte code)
    {
        for (int i = 0; i < _targetCount; i++)
            if (_targets[i].Kind == kind && _targets[i].Code == code) { _targets[i].Want = true; return; }
        if (_targetCount == _targets.Length) Array.Resize(ref _targets, _targets.Length * 2);
        _targets[_targetCount++] = new Target { Kind = kind, Code = code, Want = true };
    }

    /// <summary>Pushes this frame's requests into the input state and resets them for the next frame.</summary>
    public void Apply()
    {
        for (int i = 0; i < _targetCount; i++)
        {
            ref var t = ref _targets[i];
            // Re-assert held state every frame: InputState.ReleaseAll (focus loss) may have cleared it.
            if (t.Want) Push(t, true);
            else if (t.Applied) Push(t, false);
            t.Applied = t.Want;
            t.Want = false;
        }
        if (_stickWanted || _stickApplied)
        {
            var v = _stickWanted ? _stick : Vector2.Zero;
            if (v.LengthSquared() > 1f) v = Vector2.Normalize(v);
            _input.SetSticks(v, _input.RightStick);
            _stickApplied = _stickWanted;
        }
        _stickWanted = false;
        _stick = Vector2.Zero;
    }

    /// <summary>Releases everything this injector pressed (call when the controls are hidden or removed).</summary>
    public void ReleaseAll()
    {
        for (int i = 0; i < _targetCount; i++) _targets[i].Want = false;
        _stickWanted = false;
        Apply();
    }

    private void Push(in Target t, bool down)
    {
        switch (t.Kind)
        {
            case TargetKind.Key: _input.SetKey((Keys)t.Code, down); break;
            case TargetKind.Pad: _input.SetGamepadButton((GamepadButton)t.Code, down); break;
            case TargetKind.Mouse: _input.SetMouseButton((MouseButton)t.Code, down); break;
        }
    }
}

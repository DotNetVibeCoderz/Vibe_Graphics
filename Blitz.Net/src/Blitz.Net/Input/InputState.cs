using System.Numerics;

namespace Blitz.Net.Input;

/// <summary>
/// Keyboard, mouse, touch and gamepad state with per-frame edge detection. Hosts push events with the
/// <c>Set*</c> methods at any time; the engine calls <see cref="BeginFrame"/> once per frame so that
/// "pressed this frame" queries are stable for the whole frame.
/// </summary>
public sealed class InputState
{
    private readonly bool[] _keys = new bool[(int)Keys.Count], _prevKeys = new bool[(int)Keys.Count], _rawKeys = new bool[(int)Keys.Count];
    private readonly bool[] _mouse = new bool[3], _prevMouse = new bool[3], _rawMouse = new bool[3];
    private readonly bool[] _pad = new bool[(int)GamepadButton.Count], _prevPad = new bool[(int)GamepadButton.Count], _rawPad = new bool[(int)GamepadButton.Count];
    private readonly bool[] _pressedLatch = new bool[(int)Keys.Count];
    private readonly bool[] _mousePressedLatch = new bool[3];
    private float _rawWheel;
    private readonly Lock _lock = new();
    private readonly System.Text.StringBuilder _rawText = new();

    public InputMap Map { get; } = new();

    /// <summary>Mouse position in framebuffer pixels.</summary>
    public Vector2 MousePosition { get; private set; }
    public Vector2 MouseDelta { get; private set; }
    public float WheelDelta { get; private set; }
    public Vector2 LeftStick { get; private set; }
    public Vector2 RightStick { get; private set; }
    /// <summary>Characters typed this frame.</summary>
    public string TextInput { get; private set; } = "";

    private Vector2 _rawMousePos;
    private Vector2 _rawLeftStick, _rawRightStick;

    // ------------------------------------------------------------------ host side

    public void SetKey(Keys key, bool down)
    {
        lock (_lock)
        {
            _rawKeys[(int)key] = down;
            if (down) _pressedLatch[(int)key] = true; // a tap shorter than one frame still registers
        }
    }

    public void SetMouseButton(MouseButton b, bool down)
    {
        lock (_lock)
        {
            _rawMouse[(int)b] = down;
            if (down) _mousePressedLatch[(int)b] = true;
        }
    }

    public void SetMousePosition(Vector2 framebufferPosition) { lock (_lock) _rawMousePos = framebufferPosition; }
    public void AddWheel(float delta) { lock (_lock) _rawWheel += delta; }
    public void SetGamepadButton(GamepadButton b, bool down) { lock (_lock) _rawPad[(int)b] = down; }
    public void SetSticks(Vector2 left, Vector2 right) { lock (_lock) { _rawLeftStick = left; _rawRightStick = right; } }
    public void AddText(string text) { lock (_lock) _rawText.Append(text); }

    /// <summary>Releases everything, e.g. when the window loses focus.</summary>
    public void ReleaseAll()
    {
        lock (_lock) { Array.Clear(_rawKeys); Array.Clear(_rawMouse); Array.Clear(_rawPad); }
    }

    // ------------------------------------------------------------------ engine side

    public void BeginFrame()
    {
        lock (_lock)
        {
            Array.Copy(_keys, _prevKeys, _keys.Length);
            Array.Copy(_mouse, _prevMouse, _mouse.Length);
            Array.Copy(_pad, _prevPad, _pad.Length);
            for (int i = 0; i < _keys.Length; i++) { _keys[i] = _rawKeys[i] || _pressedLatch[i]; _pressedLatch[i] = false; }
            for (int i = 0; i < _mouse.Length; i++) { _mouse[i] = _rawMouse[i] || _mousePressedLatch[i]; _mousePressedLatch[i] = false; }
            Array.Copy(_rawPad, _pad, _pad.Length);
            MouseDelta = _rawMousePos - MousePosition;
            MousePosition = _rawMousePos;
            WheelDelta = _rawWheel; _rawWheel = 0;
            LeftStick = _rawLeftStick; RightStick = _rawRightStick;
            TextInput = _rawText.ToString(); _rawText.Clear();
        }
    }

    // ------------------------------------------------------------------ queries

    public bool IsDown(Keys k) => _keys[(int)k];
    public bool IsPressed(Keys k) => _keys[(int)k] && !_prevKeys[(int)k];
    public bool IsReleased(Keys k) => !_keys[(int)k] && _prevKeys[(int)k];
    public bool IsDown(MouseButton b) => _mouse[(int)b];
    public bool IsPressed(MouseButton b) => _mouse[(int)b] && !_prevMouse[(int)b];
    public bool IsReleased(MouseButton b) => !_mouse[(int)b] && _prevMouse[(int)b];
    public bool IsDown(GamepadButton b) => _pad[(int)b];
    public bool IsPressed(GamepadButton b) => _pad[(int)b] && !_prevPad[(int)b];

    /// <summary>True while any binding of the named action is held.</summary>
    public bool IsActionDown(string action) => Map.Any(action, this, static (s, b) => b.IsDown(s));
    public bool IsActionPressed(string action) => Map.Any(action, this, static (s, b) => b.IsPressed(s));
    public bool IsActionReleased(string action) => Map.Any(action, this, static (s, b) => b.IsReleased(s));

    /// <summary>-1..1 from two actions, e.g. <c>Axis("left", "right")</c>; the gamepad stick adds in.</summary>
    public float Axis(string negative, string positive) =>
        Math.Clamp((IsActionDown(positive) ? 1f : 0f) - (IsActionDown(negative) ? 1f : 0f), -1f, 1f);

    /// <summary>Normalised movement vector from the four direction actions and the left stick.</summary>
    public Vector2 MoveVector(string left = "left", string right = "right", string up = "up", string down = "down")
    {
        var v = new Vector2(Axis(left, right), Axis(up, down)) + LeftStick;
        return v.LengthSquared() > 1f ? Vector2.Normalize(v) : v;
    }
}

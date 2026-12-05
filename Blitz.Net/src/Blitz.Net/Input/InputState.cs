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

    /// <summary>Releases everything, e.g. when the window loses focus. Active touches end as <see cref="TouchPhase.Canceled"/>.</summary>
    public void ReleaseAll()
    {
        lock (_lock)
        {
            Array.Clear(_rawKeys); Array.Clear(_rawMouse); Array.Clear(_rawPad);
            for (int i = 0; i < _rawTouches.Length; i++)
                if (_rawTouches[i].Used) _rawTouches[i].Canceled = true;
            _hasPrimaryTouch = false;
        }
    }

    // ------------------------------------------------------------------ touch (host side)

    /// <summary>Maximum simultaneous touches tracked; extra fingers are ignored.</summary>
    public const int MaxTouches = 10;

    private struct RawTouch
    {
        public long Id;
        public Vector2 Position, Start, LastReported;
        public bool Used, Reported, Released, Canceled;
    }

    private readonly RawTouch[] _rawTouches = new RawTouch[MaxTouches];
    private readonly TouchPoint[] _touches = new TouchPoint[MaxTouches];
    private int _touchCount;
    private long _primaryTouchId;
    private bool _hasPrimaryTouch;

    /// <summary>
    /// When true (the default) the first finger down also drives the mouse: position plus the left button. That keeps
    /// mouse-driven games and demos playable on touch screens without any change.
    /// </summary>
    public bool TouchEmulatesMouse { get; set; } = true;

    /// <summary>A finger touched the screen at <paramref name="framebufferPosition"/>. Ids must be unique among active touches.</summary>
    public void TouchDown(long id, Vector2 framebufferPosition)
    {
        lock (_lock)
        {
            if (FindRawTouch(id) >= 0) return; // duplicate down: keep the existing touch
            int slot = -1;
            for (int i = 0; i < _rawTouches.Length; i++) if (!_rawTouches[i].Used) { slot = i; break; }
            if (slot < 0) return; // all slots busy
            _rawTouches[slot] = new RawTouch { Id = id, Position = framebufferPosition, Start = framebufferPosition, LastReported = framebufferPosition, Used = true };
            if (TouchEmulatesMouse && !_hasPrimaryTouch)
            {
                _hasPrimaryTouch = true;
                _primaryTouchId = id;
                _rawMousePos = framebufferPosition;
                _rawMouse[(int)MouseButton.Left] = true;
                _mousePressedLatch[(int)MouseButton.Left] = true;
            }
        }
    }

    /// <summary>An active finger moved.</summary>
    public void TouchMove(long id, Vector2 framebufferPosition)
    {
        lock (_lock)
        {
            int i = FindRawTouch(id);
            if (i < 0) return;
            _rawTouches[i].Position = framebufferPosition;
            if (_hasPrimaryTouch && _primaryTouchId == id) _rawMousePos = framebufferPosition;
        }
    }

    /// <summary>A finger left the screen. A touch released before the next frame still reports <see cref="TouchPhase.Began"/> first.</summary>
    public void TouchUp(long id, Vector2 framebufferPosition)
    {
        lock (_lock)
        {
            int i = FindRawTouch(id);
            if (i < 0) return;
            _rawTouches[i].Position = framebufferPosition;
            _rawTouches[i].Released = true;
            if (_hasPrimaryTouch && _primaryTouchId == id)
            {
                _hasPrimaryTouch = false;
                _rawMousePos = framebufferPosition;
                _rawMouse[(int)MouseButton.Left] = false;
            }
        }
    }

    /// <summary>The system took the touch away (incoming call, gesture navigation, capture lost).</summary>
    public void TouchCancel(long id)
    {
        lock (_lock)
        {
            int i = FindRawTouch(id);
            if (i < 0) return;
            _rawTouches[i].Canceled = true;
            if (_hasPrimaryTouch && _primaryTouchId == id)
            {
                _hasPrimaryTouch = false;
                _rawMouse[(int)MouseButton.Left] = false;
            }
        }
    }

    private int FindRawTouch(long id)
    {
        for (int i = 0; i < _rawTouches.Length; i++)
        {
            ref var t = ref _rawTouches[i];
            if (t.Used && t.Id == id && !t.Released && !t.Canceled) return i;
        }
        return -1;
    }

    // Called from BeginFrame under the lock: turns raw touches into this frame's snapshot. Allocation free.
    private void SnapshotTouches()
    {
        _touchCount = 0;
        for (int i = 0; i < _rawTouches.Length; i++)
        {
            ref var t = ref _rawTouches[i];
            if (!t.Used) continue;
            TouchPhase phase;
            if (!t.Reported)
            {
                // Always report Began first, even for a tap that started and ended between two frames; the end is
                // reported next frame, so every touch is "down" for at least one frame.
                phase = TouchPhase.Began;
                t.Reported = true;
            }
            else if (t.Canceled) phase = TouchPhase.Canceled;
            else if (t.Released) phase = TouchPhase.Ended;
            else phase = t.Position == t.LastReported ? TouchPhase.Stationary : TouchPhase.Moved;

            var delta = phase == TouchPhase.Began ? Vector2.Zero : t.Position - t.LastReported;
            _touches[_touchCount++] = new TouchPoint(t.Id, t.Position, t.Start, delta, phase);
            t.LastReported = t.Position;
            if (phase is TouchPhase.Ended or TouchPhase.Canceled) t = default;
        }
    }

    // ------------------------------------------------------------------ touch (queries)

    /// <summary>Every finger this frame, including those that ended this frame (<see cref="TouchPhase.Ended"/>).</summary>
    public ReadOnlySpan<TouchPoint> Touches => _touches.AsSpan(0, _touchCount);

    /// <summary>Number of entries in <see cref="Touches"/>.</summary>
    public int TouchCount => _touchCount;

    /// <summary>Finds a touch by id in this frame's snapshot.</summary>
    public bool TryGetTouch(long id, out TouchPoint touch)
    {
        for (int i = 0; i < _touchCount; i++)
            if (_touches[i].Id == id) { touch = _touches[i]; return true; }
        touch = default;
        return false;
    }

    /// <summary>True if finger <paramref name="id"/> went down this frame.</summary>
    public bool IsTouchPressed(long id) => TryGetTouch(id, out var t) && t.IsPressed;

    /// <summary>True if finger <paramref name="id"/> lifted (or was canceled) this frame.</summary>
    public bool IsTouchReleased(long id) => TryGetTouch(id, out var t) && t.IsReleased;

    /// <summary>True if any finger went down this frame.</summary>
    public bool AnyTouchPressed
    {
        get
        {
            for (int i = 0; i < _touchCount; i++) if (_touches[i].IsPressed) return true;
            return false;
        }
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
            SnapshotTouches();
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

/// <summary>Where a finger is in its life cycle during the current frame.</summary>
public enum TouchPhase : byte
{
    /// <summary>The finger went down this frame.</summary>
    Began,
    /// <summary>Still down and moved since last frame.</summary>
    Moved,
    /// <summary>Still down, did not move.</summary>
    Stationary,
    /// <summary>Lifted this frame; the touch disappears next frame.</summary>
    Ended,
    /// <summary>Taken away by the system this frame (focus lost, capture lost); treat like a release without action.</summary>
    Canceled,
}

/// <summary>One finger in the current frame, in framebuffer pixels.</summary>
/// <param name="Id">Stable id for the life of the touch (from the host's pointer id).</param>
/// <param name="Position">Current position.</param>
/// <param name="StartPosition">Where the finger went down.</param>
/// <param name="Delta">Movement since the previous frame.</param>
/// <param name="Phase">Life-cycle phase this frame.</param>
public readonly record struct TouchPoint(long Id, Vector2 Position, Vector2 StartPosition, Vector2 Delta, TouchPhase Phase)
{
    /// <summary>Went down this frame.</summary>
    public bool IsPressed => Phase == TouchPhase.Began;
    /// <summary>Lifted or canceled this frame.</summary>
    public bool IsReleased => Phase is TouchPhase.Ended or TouchPhase.Canceled;
    /// <summary>Touching the screen this frame (includes the press frame, excludes the release frame).</summary>
    public bool IsDown => !IsReleased;
}

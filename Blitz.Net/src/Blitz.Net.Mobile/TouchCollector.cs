using System.Numerics;
using Blitz.Net.Input;

namespace Blitz.Net.Mobile;

/// <summary>
/// Gathers this frame's fingers from an <see cref="InputState"/> into a reusable buffer. With
/// <see cref="SimulateWithMouse"/> the left mouse button acts as one finger (id <see cref="MouseTouchId"/>) whenever no
/// real touch is present, so touch-first games can be played and debugged with a mouse on desktop and in the browser.
/// Allocation free after construction.
/// </summary>
public sealed class TouchCollector
{
    /// <summary>The id given to the mouse-simulated finger.</summary>
    public const long MouseTouchId = -1;

    private readonly TouchPoint[] _buffer = new TouchPoint[InputState.MaxTouches + 8];
    private int _count;
    private bool _mouseDown;
    private Vector2 _mouseStart, _mouseLast;

    /// <summary>Use the left mouse button as a finger when no real touch exists. Default true.</summary>
    public bool SimulateWithMouse { get; set; } = true;

    /// <summary>The touches gathered by the last <see cref="Collect"/> call.</summary>
    public ReadOnlySpan<TouchPoint> Touches => _buffer.AsSpan(0, _count);

    /// <summary>Gathers the real (and mouse-simulated) touches plus optional <paramref name="extra"/> synthetic touches.</summary>
    public ReadOnlySpan<TouchPoint> Collect(InputState input, ReadOnlySpan<TouchPoint> extra = default)
    {
        _count = 0;
        var real = input.Touches;
        for (int i = 0; i < real.Length && _count < _buffer.Length; i++) _buffer[_count++] = real[i];

        if (SimulateWithMouse)
        {
            // A real touch also drives the mouse (TouchEmulatesMouse); never report that finger twice.
            if (real.Length > 0)
            {
                if (_mouseDown)
                {
                    _mouseDown = false;
                    Add(new TouchPoint(MouseTouchId, _mouseLast, _mouseStart, Vector2.Zero, TouchPhase.Canceled));
                }
            }
            else
            {
                var pos = input.MousePosition;
                bool down = input.IsDown(MouseButton.Left);
                if (down && !_mouseDown)
                {
                    _mouseDown = true;
                    _mouseStart = _mouseLast = pos;
                    Add(new TouchPoint(MouseTouchId, pos, pos, Vector2.Zero, TouchPhase.Began));
                }
                else if (down)
                {
                    var delta = pos - _mouseLast;
                    _mouseLast = pos;
                    Add(new TouchPoint(MouseTouchId, pos, _mouseStart, delta, delta == Vector2.Zero ? TouchPhase.Stationary : TouchPhase.Moved));
                }
                else if (_mouseDown)
                {
                    _mouseDown = false;
                    Add(new TouchPoint(MouseTouchId, pos, _mouseStart, pos - _mouseLast, TouchPhase.Ended));
                }
            }
        }

        for (int i = 0; i < extra.Length && _count < _buffer.Length; i++) _buffer[_count++] = extra[i];
        return Touches;
    }

    private void Add(in TouchPoint t)
    {
        if (_count < _buffer.Length) _buffer[_count++] = t;
    }
}

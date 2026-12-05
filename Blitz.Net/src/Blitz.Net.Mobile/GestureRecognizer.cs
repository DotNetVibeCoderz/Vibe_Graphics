using System.Numerics;
using Blitz.Net.Input;

namespace Blitz.Net.Mobile;

/// <summary>Kinds of recognised gestures.</summary>
public enum GestureType : byte
{
    /// <summary>A short touch that barely moved. Raised on release.</summary>
    Tap,
    /// <summary>A second tap close in time and space to the previous one (raised after its <see cref="Tap"/>).</summary>
    DoubleTap,
    /// <summary>A finger held still for <see cref="GestureSettings.LongPressSeconds"/>. Raised while still down; suppresses the tap.</summary>
    LongPress,
    /// <summary>A quick flick. Raised on release, with <see cref="GestureEvent.Direction"/> and velocity.</summary>
    Swipe,
    /// <summary>One finger dragging (after leaving the slop radius). Raised every frame it moves, with the frame delta.</summary>
    Pan,
    /// <summary>The pan finger lifted.</summary>
    PanEnded,
    /// <summary>Two fingers changing distance / angle. Raised every frame, with the frame scale and rotation deltas.</summary>
    Pinch,
    /// <summary>The pinch ended (one of the two fingers lifted).</summary>
    PinchEnded,
}

/// <summary>Swipe direction (screen space).</summary>
public enum SwipeDirection : byte { None, Left, Right, Up, Down }

/// <summary>One recognised gesture.</summary>
/// <param name="Type">What happened.</param>
/// <param name="Position">Where (the finger, or the pinch centre), in framebuffer pixels.</param>
/// <param name="Delta">Pan: movement this frame. Swipe: start→end vector. Pinch: centre movement this frame.</param>
/// <param name="Velocity">Swipe: pixels per second.</param>
/// <param name="Direction">Swipe direction.</param>
/// <param name="Scale">Pinch: distance ratio this frame (1 = unchanged, &gt;1 = spreading).</param>
/// <param name="Rotation">Pinch: rotation this frame, radians (screen space, clockwise positive).</param>
/// <param name="TouchId">The finger (first finger for pinches).</param>
public readonly record struct GestureEvent(GestureType Type, Vector2 Position, Vector2 Delta, Vector2 Velocity, SwipeDirection Direction, float Scale, float Rotation, long TouchId);

/// <summary>Thresholds, in dips and seconds, so recognition feels the same on every screen density.</summary>
public sealed class GestureSettings
{
    /// <summary>Movement allowed for taps and long presses before a touch becomes a pan. Default 10 dips.</summary>
    public float SlopDips { get; set; } = 10f;
    /// <summary>Longest touch that still counts as a tap. Default 0.3 s.</summary>
    public float TapMaxSeconds { get; set; } = 0.3f;
    /// <summary>Longest gap between two taps of a double tap. Default 0.3 s.</summary>
    public float DoubleTapSeconds { get; set; } = 0.3f;
    /// <summary>Largest distance between two taps of a double tap. Default 40 dips.</summary>
    public float DoubleTapDips { get; set; } = 40f;
    /// <summary>Hold time for a long press. Default 0.5 s.</summary>
    public float LongPressSeconds { get; set; } = 0.5f;
    /// <summary>Shortest travel for a swipe. Default 50 dips.</summary>
    public float SwipeMinDips { get; set; } = 50f;
    /// <summary>Longest duration for a swipe. Default 0.5 s.</summary>
    public float SwipeMaxSeconds { get; set; } = 0.5f;
}

/// <summary>
/// Turns raw fingers into tap, double-tap, long-press, swipe, pan and pinch gestures. Feed it the touches of each frame
/// (usually the ones no on-screen control captured) with the current time; read <see cref="Events"/> or the per-frame
/// summaries (<see cref="PanDelta"/>, <see cref="PinchScale"/>). Fixed-size buffers: no allocations while running.
/// </summary>
public sealed class GestureRecognizer
{
    /// <summary>Most gesture events kept per frame.</summary>
    public const int MaxEventsPerFrame = 32;

    private struct Tracker
    {
        public long Id;
        public double StartTime;
        public Vector2 Start, Position;
        public bool Used, Moved, LongPressed, Multi, Panning;
    }

    private readonly Tracker[] _trackers = new Tracker[InputState.MaxTouches + 2];
    private readonly GestureEvent[] _events = new GestureEvent[MaxEventsPerFrame];
    private int _eventCount;
    private double _lastTapTime = double.NegativeInfinity;
    private Vector2 _lastTapPos;
    private long _pinchA = long.MinValue, _pinchB = long.MinValue;
    private float _pinchDist, _pinchAngle;
    private Vector2 _pinchCenter;

    /// <summary>Thresholds.</summary>
    public GestureSettings Settings { get; } = new();

    /// <summary>This frame's gestures, in the order recognised.</summary>
    public ReadOnlySpan<GestureEvent> Events => _events.AsSpan(0, _eventCount);

    /// <summary>Summed pan movement this frame (zero if none).</summary>
    public Vector2 PanDelta { get; private set; }

    /// <summary>Pinch distance ratio this frame (1 when not pinching). Multiply a zoom by it.</summary>
    public float PinchScale { get; private set; } = 1f;

    /// <summary>Pinch rotation this frame in radians (0 when not pinching).</summary>
    public float PinchRotation { get; private set; }

    /// <summary>True while two fingers are pinching.</summary>
    public bool IsPinching => _pinchA != long.MinValue;

    /// <summary>Number of fingers currently tracked.</summary>
    public int ActiveTouches
    {
        get
        {
            int n = 0;
            foreach (ref readonly var t in _trackers.AsSpan()) if (t.Used) n++;
            return n;
        }
    }

    /// <summary>True if any event of <paramref name="type"/> happened this frame.</summary>
    public bool Has(GestureType type)
    {
        for (int i = 0; i < _eventCount; i++) if (_events[i].Type == type) return true;
        return false;
    }

    /// <summary>The first event of <paramref name="type"/> this frame.</summary>
    public bool TryGet(GestureType type, out GestureEvent e)
    {
        for (int i = 0; i < _eventCount; i++) if (_events[i].Type == type) { e = _events[i]; return true; }
        e = default;
        return false;
    }

    /// <summary>Forgets every finger (e.g. after the app was backgrounded).</summary>
    public void Reset()
    {
        Array.Clear(_trackers);
        _eventCount = 0;
        _pinchA = _pinchB = long.MinValue;
        PanDelta = Vector2.Zero;
        PinchScale = 1f;
        PinchRotation = 0;
    }

    /// <summary>Processes one frame of touches.</summary>
    /// <param name="touches">This frame's touches (phases as reported by <see cref="InputState.Touches"/>).</param>
    /// <param name="time">Current time in seconds (any monotonic clock, e.g. <c>GameTime.Total</c>).</param>
    /// <param name="pixelsPerDip">Framebuffer pixels per dip, to convert the dip thresholds.</param>
    public void Update(ReadOnlySpan<TouchPoint> touches, double time, float pixelsPerDip = 1f)
    {
        _eventCount = 0;
        PanDelta = Vector2.Zero;
        PinchScale = 1f;
        PinchRotation = 0;
        float px = pixelsPerDip > 0 ? pixelsPerDip : 1f;
        float slop = Settings.SlopDips * px;

        // 1) Begin and move.
        foreach (ref readonly var t in touches)
        {
            if (t.Phase == TouchPhase.Began)
            {
                int slot = Find(t.Id);
                if (slot < 0) slot = FreeSlot();
                if (slot < 0) continue;
                _trackers[slot] = new Tracker { Id = t.Id, StartTime = time, Start = t.Position, Position = t.Position, Used = true };
                if (ActiveTouches >= 2) foreach (ref var tr in _trackers.AsSpan()) if (tr.Used) tr.Multi = true; // second finger: no taps / swipes
            }
            else
            {
                int slot = Find(t.Id);
                if (slot < 0) continue;
                ref var tr = ref _trackers[slot];
                var prev = tr.Position;
                tr.Position = t.Position;
                if (!tr.Moved && Vector2.DistanceSquared(tr.Start, t.Position) > slop * slop) tr.Moved = true;
                if (tr.Moved && !tr.Multi && !t.IsReleased && t.Position != prev)
                {
                    tr.Panning = true;
                    PanDelta += t.Position - prev;
                    Emit(new GestureEvent(GestureType.Pan, t.Position, t.Position - prev, default, SwipeDirection.None, 1f, 0f, t.Id));
                }
            }
        }

        // 2) Pinch with the first two fingers down.
        UpdatePinch(touches);

        // 3) Long press for still fingers.
        foreach (ref var tr in _trackers.AsSpan())
        {
            if (!tr.Used || tr.Moved || tr.Multi || tr.LongPressed) continue;
            if (time - tr.StartTime >= Settings.LongPressSeconds)
            {
                tr.LongPressed = true;
                Emit(new GestureEvent(GestureType.LongPress, tr.Position, default, default, SwipeDirection.None, 1f, 0f, tr.Id));
            }
        }

        // 4) Releases: tap, double tap, swipe, pan end.
        foreach (ref readonly var t in touches)
        {
            if (!t.IsReleased) continue;
            int slot = Find(t.Id);
            if (slot < 0) continue;
            var tr = _trackers[slot];
            _trackers[slot] = default;
            if (t.Phase == TouchPhase.Canceled) continue;
            if (tr.Panning) Emit(new GestureEvent(GestureType.PanEnded, t.Position, default, default, SwipeDirection.None, 1f, 0f, t.Id));
            if (tr.Multi || tr.LongPressed) continue;

            double duration = time - tr.StartTime;
            var travel = t.Position - tr.Start;
            float dist = travel.Length();
            if (!tr.Moved && duration <= Settings.TapMaxSeconds)
            {
                Emit(new GestureEvent(GestureType.Tap, t.Position, default, default, SwipeDirection.None, 1f, 0f, t.Id));
                float dd = Settings.DoubleTapDips * px;
                if (time - _lastTapTime <= Settings.DoubleTapSeconds && Vector2.DistanceSquared(_lastTapPos, t.Position) <= dd * dd)
                {
                    Emit(new GestureEvent(GestureType.DoubleTap, t.Position, default, default, SwipeDirection.None, 1f, 0f, t.Id));
                    _lastTapTime = double.NegativeInfinity; // a third tap starts over
                }
                else
                {
                    _lastTapTime = time;
                    _lastTapPos = t.Position;
                }
            }
            else if (dist >= Settings.SwipeMinDips * px && duration <= Settings.SwipeMaxSeconds)
            {
                var dir = MathF.Abs(travel.X) >= MathF.Abs(travel.Y)
                    ? (travel.X < 0 ? SwipeDirection.Left : SwipeDirection.Right)
                    : (travel.Y < 0 ? SwipeDirection.Up : SwipeDirection.Down);
                var velocity = travel / (float)Math.Max(duration, 1.0 / 240);
                Emit(new GestureEvent(GestureType.Swipe, t.Position, travel, velocity, dir, 1f, 0f, t.Id));
            }
        }
    }

    private void UpdatePinch(ReadOnlySpan<TouchPoint> touches)
    {
        // Find the two pinch fingers: keep the current pair while both are down, otherwise take the first two trackers.
        bool pairAlive = _pinchA != long.MinValue && IsDownIn(touches, _pinchA) && IsDownIn(touches, _pinchB);
        if (!pairAlive)
        {
            if (_pinchA != long.MinValue)
            {
                Emit(new GestureEvent(GestureType.PinchEnded, _pinchCenter, default, default, SwipeDirection.None, 1f, 0f, _pinchA));
                _pinchA = _pinchB = long.MinValue;
            }
            long a = long.MinValue, b = long.MinValue;
            foreach (ref readonly var tr in _trackers.AsSpan())
            {
                if (!tr.Used || !IsDownIn(touches, tr.Id)) continue;
                if (a == long.MinValue) a = tr.Id; else { b = tr.Id; break; }
            }
            if (b == long.MinValue) return;
            _pinchA = a;
            _pinchB = b;
            Measure(a, b, out _pinchDist, out _pinchAngle, out _pinchCenter);
            return; // the pinch starts next frame, from this baseline
        }

        Measure(_pinchA, _pinchB, out float dist, out float angle, out var center);
        float scale = _pinchDist > 1e-3f ? dist / _pinchDist : 1f;
        float rot = angle - _pinchAngle;
        if (rot > MathF.PI) rot -= MathF.Tau; else if (rot < -MathF.PI) rot += MathF.Tau;
        var delta = center - _pinchCenter;
        _pinchDist = dist;
        _pinchAngle = angle;
        _pinchCenter = center;
        if (MathF.Abs(scale - 1f) < 1e-5f && MathF.Abs(rot) < 1e-5f && delta == Vector2.Zero) return;
        PinchScale *= scale;
        PinchRotation += rot;
        Emit(new GestureEvent(GestureType.Pinch, center, delta, default, SwipeDirection.None, scale, rot, _pinchA));
    }

    private void Measure(long a, long b, out float dist, out float angle, out Vector2 center)
    {
        var pa = _trackers[Find(a)].Position;
        var pb = _trackers[Find(b)].Position;
        var d = pb - pa;
        dist = d.Length();
        angle = MathF.Atan2(d.Y, d.X);
        center = (pa + pb) * 0.5f;
    }

    private static bool IsDownIn(ReadOnlySpan<TouchPoint> touches, long id)
    {
        foreach (ref readonly var t in touches) if (t.Id == id) return !t.IsReleased;
        return true; // not reported this frame (another control may own the other phases): assume still down
    }

    private int Find(long id)
    {
        for (int i = 0; i < _trackers.Length; i++) if (_trackers[i].Used && _trackers[i].Id == id) return i;
        return -1;
    }

    private int FreeSlot()
    {
        for (int i = 0; i < _trackers.Length; i++) if (!_trackers[i].Used) return i;
        return -1;
    }

    private void Emit(in GestureEvent e)
    {
        if (_eventCount < _events.Length) _events[_eventCount++] = e;
    }
}

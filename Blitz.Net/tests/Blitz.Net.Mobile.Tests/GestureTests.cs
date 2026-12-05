using System.Numerics;
using Blitz.Net.Audio;
using Blitz.Net.Input;
using Blitz.Net.Mobile;

namespace Blitz.Net.Mobile.Tests;

public class GestureTests
{
    private static TouchPoint T(long id, float x, float y, TouchPhase phase, float sx = float.NaN, float sy = float.NaN) =>
        new(id, new Vector2(x, y), float.IsNaN(sx) ? new Vector2(x, y) : new Vector2(sx, sy), default, phase);

    [Fact]
    public void QuickStillTouchIsATap()
    {
        var g = new GestureRecognizer();
        g.Update([T(1, 100, 100, TouchPhase.Began)], 0.0);
        g.Update([T(1, 102, 101, TouchPhase.Ended)], 0.1);
        Assert.True(g.TryGet(GestureType.Tap, out var tap));
        Assert.Equal(new Vector2(102, 101), tap.Position);
        Assert.False(g.Has(GestureType.Swipe));
    }

    [Fact]
    public void TwoQuickTapsMakeADoubleTap()
    {
        var g = new GestureRecognizer();
        g.Update([T(1, 100, 100, TouchPhase.Began)], 0.0);
        g.Update([T(1, 100, 100, TouchPhase.Ended)], 0.08);
        Assert.False(g.Has(GestureType.DoubleTap));
        g.Update([T(2, 104, 98, TouchPhase.Began)], 0.2);
        g.Update([T(2, 104, 98, TouchPhase.Ended)], 0.27);
        Assert.True(g.Has(GestureType.Tap));
        Assert.True(g.Has(GestureType.DoubleTap));
    }

    [Fact]
    public void SlowTapsAreNotADoubleTap()
    {
        var g = new GestureRecognizer();
        g.Update([T(1, 100, 100, TouchPhase.Began)], 0.0);
        g.Update([T(1, 100, 100, TouchPhase.Ended)], 0.1);
        g.Update([T(2, 100, 100, TouchPhase.Began)], 0.9);
        g.Update([T(2, 100, 100, TouchPhase.Ended)], 1.0);
        Assert.True(g.Has(GestureType.Tap));
        Assert.False(g.Has(GestureType.DoubleTap));
    }

    [Fact]
    public void HoldingStillIsALongPressAndSuppressesTheTap()
    {
        var g = new GestureRecognizer();
        g.Update([T(1, 50, 50, TouchPhase.Began)], 0.0);
        g.Update([T(1, 50, 50, TouchPhase.Stationary)], 0.3);
        Assert.False(g.Has(GestureType.LongPress));
        g.Update([T(1, 51, 50, TouchPhase.Moved)], 0.6);
        Assert.True(g.Has(GestureType.LongPress));
        g.Update([T(1, 51, 50, TouchPhase.Stationary)], 0.7);
        Assert.False(g.Has(GestureType.LongPress)); // only once
        g.Update([T(1, 51, 50, TouchPhase.Ended)], 0.8);
        Assert.False(g.Has(GestureType.Tap));
    }

    [Theory]
    [InlineData(200, 0, SwipeDirection.Right)]
    [InlineData(-200, 10, SwipeDirection.Left)]
    [InlineData(5, -150, SwipeDirection.Up)]
    [InlineData(-20, 120, SwipeDirection.Down)]
    public void FastFlickIsASwipe(float dx, float dy, SwipeDirection expected)
    {
        var g = new GestureRecognizer();
        g.Update([T(1, 300, 200, TouchPhase.Began)], 0.0);
        g.Update([T(1, 300 + dx / 2, 200 + dy / 2, TouchPhase.Moved, 300, 200)], 0.05);
        g.Update([T(1, 300 + dx, 200 + dy, TouchPhase.Ended, 300, 200)], 0.1);
        Assert.True(g.TryGet(GestureType.Swipe, out var s));
        Assert.Equal(expected, s.Direction);
        Assert.Equal(new Vector2(dx, dy), s.Delta);
        Assert.True(s.Velocity.Length() > 1000);
        Assert.False(g.Has(GestureType.Tap));
    }

    [Fact]
    public void SlowDragIsAPanNotASwipe()
    {
        var g = new GestureRecognizer();
        g.Update([T(1, 100, 100, TouchPhase.Began)], 0.0);
        g.Update([T(1, 104, 100, TouchPhase.Moved)], 0.1); // inside the slop: no pan yet
        Assert.False(g.Has(GestureType.Pan));
        g.Update([T(1, 130, 100, TouchPhase.Moved)], 0.2);
        Assert.True(g.TryGet(GestureType.Pan, out var pan));
        Assert.Equal(new Vector2(26, 0), pan.Delta);
        Assert.Equal(new Vector2(26, 0), g.PanDelta);
        g.Update([T(1, 200, 100, TouchPhase.Moved)], 0.9);
        g.Update([T(1, 200, 100, TouchPhase.Ended)], 1.5);
        Assert.True(g.Has(GestureType.PanEnded));
        Assert.False(g.Has(GestureType.Swipe));
        Assert.False(g.Has(GestureType.Tap));
    }

    [Fact]
    public void TwoFingersSpreadingIsAPinch()
    {
        var g = new GestureRecognizer();
        g.Update([T(1, 100, 100, TouchPhase.Began), T(2, 200, 100, TouchPhase.Began)], 0.0);
        Assert.True(g.IsPinching);
        g.Update([T(1, 50, 100, TouchPhase.Moved), T(2, 250, 100, TouchPhase.Moved)], 0.05);
        Assert.True(g.TryGet(GestureType.Pinch, out var p));
        Assert.Equal(2f, p.Scale, 4);
        Assert.Equal(2f, g.PinchScale, 4);
        Assert.Equal(new Vector2(150, 100), p.Position);
        Assert.False(g.Has(GestureType.Pan)); // pinch fingers never pan

        // Rotate the pair by 90 degrees around the centre.
        g.Update([T(1, 150, 0, TouchPhase.Moved), T(2, 150, 200, TouchPhase.Moved)], 0.1);
        Assert.Equal(MathF.PI / 2, MathF.Abs(g.PinchRotation), 3);

        g.Update([T(1, 150, 0, TouchPhase.Ended), T(2, 150, 200, TouchPhase.Stationary)], 0.15);
        Assert.True(g.Has(GestureType.PinchEnded));
        Assert.False(g.IsPinching);
        g.Update([T(2, 150, 200, TouchPhase.Ended)], 0.2);
        Assert.False(g.Has(GestureType.Tap)); // was part of a multi-finger gesture
    }

    [Fact]
    public void CanceledTouchProducesNothing()
    {
        var g = new GestureRecognizer();
        g.Update([T(1, 100, 100, TouchPhase.Began)], 0.0);
        g.Update([T(1, 100, 100, TouchPhase.Canceled)], 0.05);
        Assert.Equal(0, g.Events.Length);
        Assert.Equal(0, g.ActiveTouches);
    }

    [Fact]
    public void ThresholdsScaleWithDensity()
    {
        // 30 px of travel is a pan at 1 px/dip (slop 10 dips) but still a tap at 4 px/dip (slop 40 px).
        var g = new GestureRecognizer();
        g.Update([T(1, 0, 0, TouchPhase.Began)], 0.0, 4f);
        g.Update([T(1, 30, 0, TouchPhase.Ended)], 0.1, 4f);
        Assert.True(g.Has(GestureType.Tap));
    }

    [Fact]
    public void OverlayGivesOnlyUncapturedFingersToGestures()
    {
        var overlay = new TouchControlsOverlay(new ScreenInfo());
        var b = overlay.Add(new TouchButton("A") { Anchor = ControlAnchor.BottomRight, Offset = new Vector2(60, 60) });
        overlay.Layout(640, 360);
        overlay.Update([T(1, b.Center.X, b.Center.Y, TouchPhase.Began), T(2, 300, 100, TouchPhase.Began)], 640, 360, 0, null);
        overlay.Update([T(1, b.Center.X, b.Center.Y, TouchPhase.Ended), T(2, 300, 100, TouchPhase.Ended)], 640, 360, 0.1, null);
        Assert.Equal(1, overlay.Gestures.Events.Length);
        Assert.Equal(2, overlay.Gestures.Events[0].TouchId);
    }

    [Fact]
    public void LifecycleStopsAndRestartsTrackedAudio()
    {
        var life = new AppLifecycle();
        var mixer = new AudioMixer();
        var output = new NullAudioOutput();
        output.Start(mixer);
        life.TrackAudio(output, mixer);
        int bg = 0, fg = 0;
        life.EnteredBackground += () => bg++;
        life.EnteredForeground += () => fg++;

        life.NotifyEnteredBackground();
        life.NotifyEnteredBackground(); // idempotent
        Assert.True(life.IsInBackground);
        Assert.False(output.IsRunning);
        life.NotifyEnteredForeground();
        Assert.True(output.IsRunning);
        Assert.Equal(1, bg);
        Assert.Equal(1, fg);
    }
}

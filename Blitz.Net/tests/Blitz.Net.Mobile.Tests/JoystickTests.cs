using System.Numerics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Mobile;

namespace Blitz.Net.Mobile.Tests;

public class JoystickTests
{
    private static readonly Vector2 C = new(100, 100);

    [Fact]
    public void CentreAndDeadZoneGiveZero()
    {
        Assert.Equal(Vector2.Zero, JoystickMath.Compute(C, C, 50, 0.2f, out var knob));
        Assert.Equal(Vector2.Zero, knob);
        Assert.Equal(Vector2.Zero, JoystickMath.Compute(C, C + new Vector2(9, 0), 50, 0.2f, out knob));
        Assert.Equal(new Vector2(9, 0), knob); // the knob still follows the finger inside the dead zone
    }

    [Fact]
    public void RimGivesOneAndKnobIsClamped()
    {
        var v = JoystickMath.Compute(C, C + new Vector2(0, -200), 50, 0.2f, out var knob);
        Assert.Equal(0f, v.X, 5);
        Assert.Equal(-1f, v.Y, 5);
        Assert.Equal(50f, knob.Length(), 3);
    }

    [Fact]
    public void MagnitudeIsRescaledPastTheDeadZone()
    {
        // Halfway between the dead zone edge (0.2) and the rim: 0.6 of the radius => 0.5.
        var v = JoystickMath.Compute(C, C + new Vector2(30, 0), 50, 0.2f, out _);
        Assert.Equal(0.5f, v.X, 4);
        Assert.Equal(0f, v.Y, 5);
    }

    [Fact]
    public void DiagonalPassesBothDigitalThresholds()
    {
        var v = Vector2.Normalize(new Vector2(-1, 1));
        JoystickMath.ToDigital(v, 0.45f, out bool l, out bool r, out bool u, out bool d);
        Assert.True(l); Assert.False(r); Assert.False(u); Assert.True(d);
    }

    [Theory]
    [InlineData(10, 0, 0)]
    [InlineData(10, -10, 1)]
    [InlineData(0, -10, 2)]
    [InlineData(-10, 0, 4)]
    [InlineData(0, 10, 6)]
    [InlineData(10, 10, 7)]
    [InlineData(1, 1, -1)]
    public void EightWaySectors(float x, float y, int expected) =>
        Assert.Equal(expected, JoystickMath.EightWay(new Vector2(x, y), 3));

    [Fact]
    public void FloatingJoystickAppearsUnderTheFingerAndDrivesInput()
    {
        var input = new InputState();
        var overlay = new TouchControlsOverlay(new ScreenInfo());
        var stick = overlay.Add(new VirtualJoystick { Radius = 50, DeadZone = 0.1f });
        var injector = new InputInjector(input);

        // Finger lands in the left part of a 640x360 screen, then drags right by the full radius.
        overlay.Update([new TouchPoint(1, new Vector2(150, 250), new Vector2(150, 250), default, TouchPhase.Began)], 640, 360, 0, injector);
        Assert.True(stick.IsTouched);
        Assert.Equal(new Vector2(150, 250), stick.Center);

        overlay.Update([new TouchPoint(1, new Vector2(200, 250), new Vector2(150, 250), new Vector2(50, 0), TouchPhase.Moved)], 640, 360, 0.016, injector);
        Assert.Equal(1f, stick.Value.X, 4);

        input.BeginFrame();
        Assert.True(input.IsActionDown("right"));
        Assert.False(input.IsActionDown("left"));
        Assert.Equal(1f, input.Axis("left", "right"));
        Assert.Equal(1f, input.MoveVector().X, 4);

        overlay.Update([new TouchPoint(1, new Vector2(200, 250), new Vector2(150, 250), default, TouchPhase.Ended)], 640, 360, 0.033, injector);
        Assert.False(stick.IsTouched);
        Assert.Equal(Vector2.Zero, stick.Value);
        input.BeginFrame();
        Assert.False(input.IsActionDown("right"));
        Assert.Equal(Vector2.Zero, input.LeftStick);
    }

    [Fact]
    public void FloatingJoystickIgnoresTouchesOutsideItsArea()
    {
        var overlay = new TouchControlsOverlay(new ScreenInfo());
        var stick = overlay.Add(new VirtualJoystick());
        overlay.Update([new TouchPoint(1, new Vector2(600, 300), new Vector2(600, 300), default, TouchPhase.Began)], 640, 360, 0, null);
        Assert.False(stick.IsTouched);
        Assert.Equal(1, overlay.UncapturedTouches.Length);
    }

    [Fact]
    public void FixedJoystickNeedsATouchNearItsBase()
    {
        var overlay = new TouchControlsOverlay(new ScreenInfo());
        var stick = overlay.Add(new VirtualJoystick { Mode = JoystickMode.Fixed, Anchor = ControlAnchor.BottomLeft, Offset = new Vector2(100, 100), Radius = 40 });
        overlay.Layout(640, 360);
        Assert.Equal(new Vector2(100, 260), stick.Center);
        overlay.Update([new TouchPoint(1, new Vector2(300, 260), default, default, TouchPhase.Began)], 640, 360, 0, null);
        Assert.False(stick.IsTouched);
        overlay.Update([new TouchPoint(2, new Vector2(110, 250), default, default, TouchPhase.Began)], 640, 360, 0.016, null);
        Assert.True(stick.IsTouched);
        Assert.Equal(new Vector2(100, 260), stick.Center);
    }

    [Fact]
    public void ButtonPressesItsActionEvenForAQuickTap()
    {
        var input = new InputState();
        var overlay = new TouchControlsOverlay(new ScreenInfo());
        var jump = overlay.Add(new TouchButton("A", "jump") { Anchor = ControlAnchor.BottomRight, Offset = new Vector2(60, 60) });
        var injector = new InputInjector(input);
        overlay.Layout(640, 360);
        var at = jump.Center;

        overlay.Update([new TouchPoint(3, at, at, default, TouchPhase.Began)], 640, 360, 0, injector);
        Assert.True(jump.WasPressed);
        input.BeginFrame();
        Assert.True(input.IsActionPressed("jump"));
        Assert.True(input.IsPressed(Keys.Space)); // first key binding of "jump"

        overlay.Update([new TouchPoint(3, at, at, default, TouchPhase.Ended)], 640, 360, 0.016, injector);
        Assert.True(jump.WasReleased);
        input.BeginFrame();
        Assert.True(input.IsActionReleased("jump"));
        Assert.Equal(1, jump.PressCount);
    }

    [Fact]
    public void ButtonCanPressARawKey()
    {
        var input = new InputState();
        var overlay = new TouchControlsOverlay(new ScreenInfo());
        var b = overlay.Add(new TouchButton("R") { Key = Keys.R, Anchor = ControlAnchor.TopRight, Offset = new Vector2(40, 40) });
        overlay.Layout(640, 360);
        overlay.Update([new TouchPoint(1, b.Center, b.Center, default, TouchPhase.Began)], 640, 360, 0, new InputInjector(input));
        input.BeginFrame();
        Assert.True(input.IsPressed(Keys.R));
    }

    [Fact]
    public void DPadDiagonalHoldsTwoActions()
    {
        var input = new InputState();
        var overlay = new TouchControlsOverlay(new ScreenInfo());
        var pad = overlay.Add(new DPad { Offset = new Vector2(100, 100), Radius = 60 });
        overlay.Layout(640, 360);
        var p = pad.Center + new Vector2(-40, -40);
        overlay.Update([new TouchPoint(1, p, p, default, TouchPhase.Began)], 640, 360, 0, new InputInjector(input));
        Assert.Equal(new Vector2(-1, -1), pad.Direction);
        input.BeginFrame();
        Assert.True(input.IsActionDown("left"));
        Assert.True(input.IsActionDown("up"));
        Assert.False(input.IsActionDown("down"));
    }

    [Fact]
    public void SafeAreaMovesControlsInwards()
    {
        var screen = new ScreenInfo();
        screen.Update(640, 360, new SafeAreaInsets(40, 0, 30, 20), 1f);
        var overlay = new TouchControlsOverlay(screen);
        var b = overlay.Add(new TouchButton("A") { Anchor = ControlAnchor.BottomRight, Offset = new Vector2(50, 50) });
        overlay.Layout(640, 360);
        Assert.Equal(new Vector2(640 - 30 - 50, 360 - 20 - 50), b.Center);
        Assert.Equal(new Rect(40, 0, 570, 340), overlay.SafeRect);
    }

    [Fact]
    public void DensityScalesControls()
    {
        var screen = new ScreenInfo();
        screen.Update(1280, 720, SafeAreaInsets.None, 2f);
        var overlay = new TouchControlsOverlay(screen);
        var b = overlay.Add(new TouchButton("A") { Radius = 30, Anchor = ControlAnchor.TopLeft, Offset = new Vector2(50, 50) });
        overlay.Layout(1280, 720);
        Assert.Equal(60f, b.RadiusPixels, 3);
        Assert.Equal(new Vector2(100, 100), b.Center);
        Assert.Equal(ScreenOrientation.Landscape, screen.Orientation);
        screen.Update(720, 1280, SafeAreaInsets.None, 2f);
        Assert.Equal(ScreenOrientation.Portrait, screen.Orientation);
    }

    [Fact]
    public void SteadyStateUpdateDoesNotAllocate()
    {
        var input = new InputState();
        var overlay = new TouchControlsOverlay(new ScreenInfo());
        overlay.Add(new VirtualJoystick());
        overlay.Add(new TouchButton("A", "jump"));
        overlay.Add(new DPad { Anchor = ControlAnchor.BottomCenter });
        var injector = new InputInjector(input);
        var touches = new TouchPoint[]
        {
            new(1, new Vector2(150, 250), new Vector2(150, 250), default, TouchPhase.Began),
            new(2, new Vector2(400, 100), new Vector2(400, 100), default, TouchPhase.Began),
        };
        overlay.Update(touches, 640, 360, 0, injector);
        touches[0] = touches[0] with { Phase = TouchPhase.Moved };
        touches[1] = touches[1] with { Phase = TouchPhase.Moved };
        for (int i = 0; i < 10; i++) overlay.Update(touches, 640, 360, i * 0.016, injector); // warm up

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            touches[0] = touches[0] with { Position = new Vector2(150 + i % 40, 250) };
            touches[1] = touches[1] with { Position = new Vector2(400 + i % 30, 100) };
            overlay.Update(touches, 640, 360, 1 + i * 0.016, injector);
            input.BeginFrame();
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}

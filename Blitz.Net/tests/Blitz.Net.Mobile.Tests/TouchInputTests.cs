using System.Numerics;
using Blitz.Net.Input;
using Blitz.Net.Mobile;

namespace Blitz.Net.Mobile.Tests;

public class TouchInputTests
{
    [Fact]
    public void TapShorterThanAFrameReportsBeganThenEnded()
    {
        var input = new InputState();
        input.TouchDown(7, new Vector2(10, 20));
        input.TouchUp(7, new Vector2(12, 20));

        input.BeginFrame();
        Assert.Equal(1, input.TouchCount);
        Assert.Equal(TouchPhase.Began, input.Touches[0].Phase);
        Assert.True(input.IsTouchPressed(7));
        Assert.True(input.AnyTouchPressed);

        input.BeginFrame();
        Assert.Equal(TouchPhase.Ended, input.Touches[0].Phase);
        Assert.True(input.IsTouchReleased(7));
        Assert.Equal(new Vector2(12, 20), input.Touches[0].Position);

        input.BeginFrame();
        Assert.Equal(0, input.TouchCount);
    }

    [Fact]
    public void MultipleFingersKeepTheirIdsAndPhases()
    {
        var input = new InputState();
        input.TouchDown(1, new Vector2(10, 10));
        input.TouchDown(2, new Vector2(100, 10));
        input.BeginFrame();
        Assert.Equal(2, input.TouchCount);

        input.TouchMove(2, new Vector2(110, 15));
        input.BeginFrame();
        Assert.True(input.TryGetTouch(1, out var a));
        Assert.True(input.TryGetTouch(2, out var b));
        Assert.Equal(TouchPhase.Stationary, a.Phase);
        Assert.Equal(TouchPhase.Moved, b.Phase);
        Assert.Equal(new Vector2(10, 5), b.Delta);
        Assert.Equal(new Vector2(100, 10), b.StartPosition);
    }

    [Fact]
    public void FirstTouchDrivesTheMouseOnly()
    {
        var input = new InputState();
        input.TouchDown(1, new Vector2(30, 40));
        input.TouchDown(2, new Vector2(300, 200));
        input.BeginFrame();
        Assert.True(input.IsPressed(MouseButton.Left));
        Assert.Equal(new Vector2(30, 40), input.MousePosition);

        input.TouchMove(2, new Vector2(310, 210)); // second finger: mouse unaffected
        input.TouchMove(1, new Vector2(35, 45));
        input.BeginFrame();
        Assert.Equal(new Vector2(35, 45), input.MousePosition);

        input.TouchUp(1, new Vector2(35, 45));
        input.BeginFrame();
        Assert.True(input.IsReleased(MouseButton.Left));
    }

    [Fact]
    public void MouseEmulationCanBeTurnedOff()
    {
        var input = new InputState { TouchEmulatesMouse = false };
        input.TouchDown(1, new Vector2(30, 40));
        input.BeginFrame();
        Assert.False(input.IsDown(MouseButton.Left));
        Assert.Equal(1, input.TouchCount);
    }

    [Fact]
    public void ReleaseAllCancelsTouches()
    {
        var input = new InputState();
        input.TouchDown(1, new Vector2(1, 1));
        input.BeginFrame();
        input.ReleaseAll();
        input.BeginFrame();
        Assert.Equal(TouchPhase.Canceled, input.Touches[0].Phase);
        Assert.False(input.IsDown(MouseButton.Left));
        input.BeginFrame();
        Assert.Equal(0, input.TouchCount);
    }

    [Fact]
    public void ExtraFingersBeyondTheLimitAreIgnored()
    {
        var input = new InputState();
        for (int i = 0; i < InputState.MaxTouches + 3; i++) input.TouchDown(i, new Vector2(i, i));
        input.BeginFrame();
        Assert.Equal(InputState.MaxTouches, input.TouchCount);
    }

    [Fact]
    public void CollectorSimulatesAFingerWithTheMouse()
    {
        var input = new InputState();
        var collector = new TouchCollector();
        input.SetMousePosition(new Vector2(50, 50));
        input.SetMouseButton(MouseButton.Left, true);
        input.BeginFrame();
        var t = collector.Collect(input);
        Assert.Equal(1, t.Length);
        Assert.Equal(TouchCollector.MouseTouchId, t[0].Id);
        Assert.Equal(TouchPhase.Began, t[0].Phase);

        input.SetMousePosition(new Vector2(60, 50));
        input.BeginFrame();
        t = collector.Collect(input);
        Assert.Equal(TouchPhase.Moved, t[0].Phase);
        Assert.Equal(new Vector2(10, 0), t[0].Delta);

        input.SetMouseButton(MouseButton.Left, false);
        input.BeginFrame();
        t = collector.Collect(input);
        Assert.Equal(TouchPhase.Ended, t[0].Phase);
    }

    [Fact]
    public void CollectorDoesNotDoubleCountARealTouch()
    {
        var input = new InputState();
        var collector = new TouchCollector();
        input.TouchDown(4, new Vector2(5, 5)); // also presses the emulated mouse
        input.BeginFrame();
        var t = collector.Collect(input);
        Assert.Equal(1, t.Length);
        Assert.Equal(4, t[0].Id);
    }
}

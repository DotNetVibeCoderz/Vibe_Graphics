namespace Blitz.Net;

/// <summary>Timing for one update or draw.</summary>
/// <param name="Delta">Seconds since the previous call of the same kind.</param>
/// <param name="Total">Seconds since the game started.</param>
/// <param name="Frame">Frames (draws) or ticks (fixed updates) since start.</param>
/// <param name="Alpha">For draws: how far between the last and next fixed tick (0..1), for interpolation.</param>
public readonly record struct GameTime(float Delta, double Total, long Frame, float Alpha = 0f)
{
    public static GameTime Fixed(float step, double total, long tick) => new(step, total, tick);
}

namespace Blitz.Net.Networking;

/// <summary>
/// What a game implements to be driven by <see cref="RollbackSession{TInput}"/> or <see cref="SyncTestSession{TInput}"/>.
/// </summary>
/// <typeparam name="TInput">
/// Per-player, per-frame input: a small unmanaged struct (buttons bitmask, stick direction...). It is sent over the
/// wire as raw bytes and compared bytewise to detect mispredictions, so it must not contain padding with garbage or
/// floating point values that are not bit-identical across peers.
/// </typeparam>
/// <remarks>
/// The simulation must be <b>deterministic</b>: given the same state and inputs, <see cref="AdvanceFrame"/> must produce
/// bit-identical results on every peer. Use fixed-point or carefully ordered float math, <c>FastRandom</c> stored in the
/// state, and never read wall-clock time, <see cref="Random.Shared"/> or dictionary iteration order inside it.
/// </remarks>
public interface IRollbackGame<TInput> where TInput : unmanaged
{
    /// <summary>Serialises the complete simulation state.</summary>
    void SaveState(StateBuffer state);

    /// <summary>Restores state previously produced by <see cref="SaveState"/> (read from the start).</summary>
    void LoadState(StateBuffer state);

    /// <summary>Advances the simulation by one fixed frame using one input per player (indexed by player number).</summary>
    void AdvanceFrame(ReadOnlySpan<TInput> inputs);

    /// <summary>A hash of the simulation state, exchanged between peers to detect desyncs.</summary>
    ulong Checksum();
}

/// <summary>Information about a rollback.</summary>
public readonly record struct RollbackInfo(int FromFrame, int ToFrame)
{
    /// <summary>Frames simulated again.</summary>
    public int ResimulatedFrames => ToFrame - FromFrame;
}

/// <summary>Information about a detected desync.</summary>
public readonly record struct DesyncInfo(int Frame, int Player, ulong LocalChecksum, ulong RemoteChecksum);

/// <summary>Result of <see cref="RollbackSession{TInput}.Tick"/>.</summary>
public enum RollbackTickResult
{
    /// <summary>One frame was simulated.</summary>
    Advanced,
    /// <summary>
    /// Too far ahead of the confirmed inputs (the prediction window is full): the frame was not simulated and the local
    /// input was not consumed. Call Tick again next frame with the same input.
    /// </summary>
    Stalled,
}

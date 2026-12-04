namespace Blitz.Net.Networking;

/// <summary>
/// Determinism checker (GGPO's "sync test"): runs the game locally, and after every frame rolls back
/// <see cref="CheckDistance"/> frames and resimulates them with the same inputs, comparing checksums with the first
/// run. Any difference means the game's SaveState/LoadState/AdvanceFrame are not deterministic (unsaved state, use
/// of wall-clock time, unordered iteration...) and would desync in a real session. Run it in development builds.
/// </summary>
public sealed class SyncTestSession<TInput> where TInput : unmanaged
{
    private readonly IRollbackGame<TInput> _game;
    private readonly int _players;
    private readonly StateBuffer[] _states;
    private readonly int[] _stateFrame;
    private readonly TInput[] _inputs;     // ring: frame * players
    private readonly ulong[] _checksums;   // ring: checksum after frame f
    private readonly int _ring;
    private int _frame;

    /// <summary>Creates a sync test.</summary>
    /// <param name="game">Game under test.</param>
    /// <param name="playerCount">Inputs per frame.</param>
    /// <param name="checkDistance">Frames to roll back every tick (GGPO default is 1–8; more catches more bugs).</param>
    public SyncTestSession(IRollbackGame<TInput> game, int playerCount = 2, int checkDistance = 4)
    {
        _game = game ?? throw new ArgumentNullException(nameof(game));
        if (playerCount < 1) throw new ArgumentOutOfRangeException(nameof(playerCount));
        if (checkDistance < 1) throw new ArgumentOutOfRangeException(nameof(checkDistance));
        _players = playerCount;
        CheckDistance = checkDistance;
        _ring = checkDistance + 2;
        _states = new StateBuffer[_ring];
        for (int i = 0; i < _ring; i++) _states[i] = new StateBuffer();
        _stateFrame = new int[_ring];
        Array.Fill(_stateFrame, -1);
        _inputs = new TInput[_ring * playerCount];
        _checksums = new ulong[_ring];
    }

    /// <summary>Frames rolled back after each tick.</summary>
    public int CheckDistance { get; }

    /// <summary>Next frame to simulate.</summary>
    public int CurrentFrame => _frame;

    /// <summary>True once any mismatch has been seen.</summary>
    public bool DesyncDetected { get; private set; }

    /// <summary>First mismatching frame, or -1.</summary>
    public int FirstDesyncFrame { get; private set; } = -1;

    /// <summary>Raised on each mismatch (Player is -1; checksums are first run vs. resimulation).</summary>
    public event Action<DesyncInfo>? Desync;

    /// <summary>Simulates one frame with the given inputs, then verifies the last frames by rollback. Returns false on desync.</summary>
    public bool Tick(ReadOnlySpan<TInput> inputs)
    {
        if (inputs.Length != _players) throw new ArgumentException($"Expected {_players} inputs.", nameof(inputs));
        int f = _frame;
        int slot = f % _ring;
        var state = _states[slot];
        state.Clear();
        _game.SaveState(state);
        _stateFrame[slot] = f;
        inputs.CopyTo(_inputs.AsSpan(slot * _players, _players));
        _game.AdvanceFrame(inputs);
        _checksums[slot] = _game.Checksum();
        _frame++;

        bool ok = true;
        int from = _frame - CheckDistance;
        if (from < 0) return true;
        int fromSlot = from % _ring;
        var saved = _states[fromSlot];
        saved.Rewind();
        _game.LoadState(saved);
        for (int g = from; g < _frame; g++)
        {
            int s = g % _ring;
            _game.AdvanceFrame(_inputs.AsSpan(s * _players, _players));
            ulong cs = _game.Checksum();
            if (cs != _checksums[s])
            {
                ok = false;
                if (!DesyncDetected) FirstDesyncFrame = g;
                DesyncDetected = true;
                Desync?.Invoke(new DesyncInfo(g, -1, _checksums[s], cs));
                _checksums[s] = cs;
            }
        }
        return ok;
    }
}

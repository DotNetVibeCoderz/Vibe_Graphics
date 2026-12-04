using Blitz.Net.Mathematics;
using Blitz.Net.Networking;

namespace Blitz.Net.Networking.Tests;

/// <summary>One byte of buttons: bit0 left, bit1 right, bit2 up, bit3 down, bit4 fire.</summary>
public struct TestInput
{
    public byte Buttons;
    public TestInput(byte buttons) => Buttons = buttons;
}

/// <summary>Deterministic toy game: integer positions, a score driven by a seeded RNG stored in the state.</summary>
public sealed class TestGame : IRollbackGame<TestInput>
{
    public const int MaxPlayers = 4;
    public readonly int[] X = new int[MaxPlayers], Y = new int[MaxPlayers], Score = new int[MaxPlayers];
    public int Frame;
    public FastRandom Rng = new(99);

    /// <summary>Checksum after each simulated frame (overwritten when a frame is resimulated).</summary>
    public readonly Dictionary<int, ulong> History = [];

    /// <summary>When true, a hidden unsaved counter leaks into the simulation (non-deterministic under rollback).</summary>
    public bool Broken;
    private int _hidden;

    public void SaveState(StateBuffer state)
    {
        state.Write(Frame);
        state.Write(Rng);
        state.WriteSpan<int>(X);
        state.WriteSpan<int>(Y);
        state.WriteSpan<int>(Score);
    }

    public void LoadState(StateBuffer state)
    {
        Frame = state.Read<int>();
        Rng = state.Read<FastRandom>();
        state.ReadSpan<int>(X);
        state.ReadSpan<int>(Y);
        state.ReadSpan<int>(Score);
    }

    public void AdvanceFrame(ReadOnlySpan<TestInput> inputs)
    {
        for (int p = 0; p < inputs.Length; p++)
        {
            byte b = inputs[p].Buttons;
            if ((b & 1) != 0) X[p] -= 3;
            if ((b & 2) != 0) X[p] += 3;
            if ((b & 4) != 0) Y[p] -= 2;
            if ((b & 8) != 0) Y[p] += 2;
            if ((b & 16) != 0) Score[p] += Rng.Next(10);
            X[p] = Math.Clamp(X[p], -500, 500);
            Y[p] = Math.Clamp(Y[p], -500, 500);
        }
        // Players bumping into each other swap scores: makes the state depend on everyone's history.
        if (inputs.Length > 1 && Math.Abs(X[0] - X[1]) < 4 && Math.Abs(Y[0] - Y[1]) < 4) (Score[0], Score[1]) = (Score[1], Score[0]);
        if (Broken) Score[0] += _hidden++; // unsaved state leaks into the simulation
        History[Frame] = Checksum();
        Frame++;
    }

    public ulong Checksum()
    {
        var sb = new StateBuffer(64);
        SaveState(sb);
        return sb.Hash();
    }
}

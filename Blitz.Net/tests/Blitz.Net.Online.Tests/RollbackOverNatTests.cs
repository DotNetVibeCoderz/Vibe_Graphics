using Blitz.Net.Networking;
using Blitz.Net.Online;

namespace Blitz.Net.Online.Tests;

public class RollbackOverNatTests
{
    private struct In { public byte B; }

    private sealed class Counter : IRollbackGame<In>
    {
        public int Frame, Sum;
        public readonly Dictionary<int, ulong> History = [];
        public void SaveState(StateBuffer s) { s.Write(Frame); s.Write(Sum); }
        public void LoadState(StateBuffer s) { Frame = s.Read<int>(); Sum = s.Read<int>(); }
        public void AdvanceFrame(ReadOnlySpan<In> inputs)
        {
            Sum = Sum * 31 + inputs[0].B * 7 + inputs[1].B;
            History[Frame++] = Checksum();
        }
        public ulong Checksum() { var b = new StateBuffer(16); SaveState(b); return b.Hash(); }
    }

    [Theory]
    [InlineData(NatBehavior.RestrictedCone, NatBehavior.RestrictedCone, PeerLinkState.Direct)]
    [InlineData(NatBehavior.Symmetric, NatBehavior.RestrictedCone, PeerLinkState.Relayed)]
    public void Rollback_Session_Runs_Unchanged_Over_Nat_Links(NatBehavior natA, NatBehavior natB, PeerLinkState expected)
    {
        using var w = new World(loss: 0.05f);
        var a = w.AddClient("a", natA);
        var b = w.AddClient("b", natB);
        Assert.True(w.RunUntil(() => a.IsReady && b.IsReady));
        MatchInfo? ma = null, mb = null;
        a.MatchStarted += m => ma = m;
        b.MatchStarted += m => mb = m;
        a.QuickMatch("duel");
        b.QuickMatch("duel");
        Assert.True(w.RunUntil(() => ma is not null && mb is not null && ma.AllLinksReady && mb.AllLinksReady, 8));
        Assert.Equal(expected, ma!.Peers[0].Link!.State);

        var games = new[] { new Counter(), new Counter() };
        var sessions = new RollbackSession<In>[2];
        foreach (var (client, match) in new[] { (a, ma), (b, mb!) })
        {
            int slot = match.LocalSlot;
            var s = new RollbackSession<In>(games[slot], client.Transport, new RollbackOptions { PlayerCount = 2, LocalPlayer = slot, PeerTimeoutTicks = 0 });
            s.AddRemotePlayer(1 - slot, match.Peers[0].Address);
            sessions[slot] = s;
        }
        int frame = 0;
        w.OnStep(_ =>
        {
            frame++;
            for (int p = 0; p < 2; p++) sessions[p].Tick(new In { B = (byte)((frame * (p + 3)) % 5) });
        });
        w.Step(240);
        int confirmed = Math.Min(sessions[0].ConfirmedFrame, sessions[1].ConfirmedFrame);
        Assert.True(confirmed > 150, $"confirmed {confirmed}");
        for (int f = 0; f < confirmed; f++) Assert.Equal(games[0].History[f], games[1].History[f]);
        Assert.Equal(0, sessions[0].DesyncCount + sessions[1].DesyncCount);
    }
}

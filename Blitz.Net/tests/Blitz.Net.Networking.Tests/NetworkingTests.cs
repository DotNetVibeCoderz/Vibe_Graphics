using System.Net;
using System.Numerics;
using System.Text;
using Blitz.Net.Mathematics;
using Blitz.Net.Networking;

namespace Blitz.Net.Networking.Tests;

public class BitPackingTests
{
    [Fact]
    public void RoundTrip_All_Types()
    {
        Span<byte> buf = stackalloc byte[512];
        var w = new BitWriter(buf);
        w.WriteBool(true);
        w.WriteBits(5, 3);
        w.WriteBool(false);
        w.WriteByte(200);
        w.WriteUInt16(65000);
        w.WriteInt32(-123456789);
        w.WriteUInt64(0xDEADBEEFCAFEBABEUL);
        w.WriteVarUInt(0);
        w.WriteVarUInt(127);
        w.WriteVarUInt(128);
        w.WriteVarUInt(ulong.MaxValue);
        w.WriteVarInt(-1);
        w.WriteVarInt(long.MinValue);
        w.WriteVarInt(300);
        w.WriteRangedInt(37, 10, 50);
        w.WriteFloat(3.14159f);
        w.WriteDouble(-2.718281828);
        w.WriteQuantized(123.456f, -1000, 1000, 20);
        w.WriteQuantized(new Vector2(-5.5f, 7.25f), -100, 100, 16);
        w.WriteString("héllo, Blitz.Net ✓");
        w.WriteBytes([1, 2, 3, 250]);
        w.Align();
        w.WriteBlock([9, 8, 7]);
        int len = w.BytesWritten;

        var r = new BitReader(buf[..len]);
        Assert.True(r.ReadBool());
        Assert.Equal(5u, r.ReadBits(3));
        Assert.False(r.ReadBool());
        Assert.Equal(200, r.ReadByte());
        Assert.Equal(65000, r.ReadUInt16());
        Assert.Equal(-123456789, r.ReadInt32());
        Assert.Equal(0xDEADBEEFCAFEBABEUL, r.ReadUInt64());
        Assert.Equal(0UL, r.ReadVarUInt());
        Assert.Equal(127UL, r.ReadVarUInt());
        Assert.Equal(128UL, r.ReadVarUInt());
        Assert.Equal(ulong.MaxValue, r.ReadVarUInt());
        Assert.Equal(-1L, r.ReadVarInt());
        Assert.Equal(long.MinValue, r.ReadVarInt());
        Assert.Equal(300L, r.ReadVarInt());
        Assert.Equal(37, r.ReadRangedInt(10, 50));
        Assert.Equal(3.14159f, r.ReadFloat());
        Assert.Equal(-2.718281828, r.ReadDouble());
        Assert.InRange(r.ReadQuantized(-1000, 1000, 20), 123.456f - 0.002f, 123.456f + 0.002f);
        var v = r.ReadQuantizedVector2(-100, 100, 16);
        Assert.InRange(v.X, -5.51f, -5.49f);
        Assert.InRange(v.Y, 7.24f, 7.26f);
        Assert.Equal("héllo, Blitz.Net ✓", r.ReadString());
        Span<byte> bytes = stackalloc byte[4];
        r.ReadBytes(bytes);
        Assert.Equal(new byte[] { 1, 2, 3, 250 }, bytes.ToArray());
        r.Align();
        Assert.Equal(new byte[] { 9, 8, 7 }, r.ReadBlockSpan().ToArray());
        Assert.False(r.Overflowed);

        r.ReadUInt32();
        Assert.True(r.Overflowed); // reading past the end flags instead of throwing
    }

    [Fact]
    public void Small_Varints_Are_Compact_And_Writer_Overflow_Throws()
    {
        var buf = new byte[4];
        var w = new BitWriter(buf);
        w.WriteVarInt(-3);
        Assert.Equal(1, w.BytesWritten);
        bool threw = false;
        try { w.WriteUInt64(1); } catch (InvalidOperationException) { threw = true; }
        Assert.True(threw);
    }
}

public class LoopbackTests
{
    [Fact]
    public void Delivers_After_Latency_And_Drops_Deterministically()
    {
        int Run(ulong seed)
        {
            var (a, b, net) = LoopbackNetwork.CreatePair(new LoopbackConditions(0.05, 0.01, 0.3f), seed);
            for (int i = 0; i < 100; i++) a.Send(b.LocalAddress, [(byte)i]);
            var buf = new byte[16];
            Assert.False(b.TryReceive(buf, out _, out _)); // nothing before the latency elapses
            net.Advance(0.1);
            int n = 0;
            while (b.TryReceive(buf, out int len, out var from)) { Assert.Equal(a.LocalAddress, from); Assert.Equal(1, len); n++; }
            return n;
        }
        int r1 = Run(7), r2 = Run(7);
        Assert.Equal(r1, r2);
        Assert.InRange(r1, 55, 85);
    }

    [Fact]
    public void Udp_Transport_Sends_On_Localhost()
    {
        using var server = new UdpTransport(0, IPAddress.Loopback);
        using var client = new UdpTransport(0, IPAddress.Loopback);
        var serverAddr = client.Resolve(new IPEndPoint(IPAddress.Loopback, server.LocalEndPoint.Port));
        client.Send(serverAddr, "ping"u8);
        var buf = new byte[1500];
        int len = 0; NetAddress from = default;
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!server.TryReceive(buf, out len, out from) && DateTime.UtcNow < deadline) Thread.Sleep(1);
        Assert.Equal("ping", Encoding.ASCII.GetString(buf, 0, len));
        server.Send(from, "pong"u8);
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (!client.TryReceive(buf, out len, out from) && DateTime.UtcNow < deadline) Thread.Sleep(1);
        Assert.Equal("pong", Encoding.ASCII.GetString(buf, 0, len));
        Assert.Equal(serverAddr, from);
    }
}

public class RollbackTests
{
    private sealed class Peer
    {
        public required TestGame Game;
        public required RollbackSession<TestInput> Session;
        public FastRandom InputRng;
        public TestInput Pending;
        public bool HasPending;
        public readonly List<DesyncInfo> Desyncs = [];
        public int RollbackEvents;

        public TestInput NextInput()
        {
            if (!HasPending)
            {
                // Inputs change at random moments so prediction (repeat last input) is often wrong.
                if (InputRng.NextFloat() < 0.25f) Pending = new TestInput((byte)InputRng.Next(32));
                HasPending = true;
            }
            return Pending;
        }
    }

    private static (Peer[] Peers, LoopbackNetwork Net) CreatePeers(int players, LoopbackConditions conditions, ulong seed, int delay = 2)
    {
        var net = new LoopbackNetwork(conditions, seed);
        var transports = new LoopbackTransport[players];
        for (int i = 0; i < players; i++) transports[i] = net.CreateEndpoint();
        var peers = new Peer[players];
        for (int i = 0; i < players; i++)
        {
            var game = new TestGame();
            var session = new RollbackSession<TestInput>(game, transports[i], new RollbackOptions
            {
                PlayerCount = players, LocalPlayer = i, InputDelay = delay, MaxPredictionFrames = 8, ChecksumInterval = 20,
            });
            for (int j = 0; j < players; j++) if (j != i) session.AddRemotePlayer(j, transports[j].LocalAddress);
            var peer = new Peer { Game = game, Session = session, InputRng = new FastRandom(seed * 31 + (ulong)i) };
            session.DesyncDetected += d => peer.Desyncs.Add(d);
            session.RolledBack += _ => peer.RollbackEvents++;
            peers[i] = peer;
        }
        return (peers, net);
    }

    private static void RunToFrame((Peer[] Peers, LoopbackNetwork Net) setup, int frames)
    {
        var (peers, net) = setup;
        for (int step = 0; step < 50_000; step++)
        {
            foreach (var p in peers)
            {
                if (p.Session.CurrentFrame < frames)
                {
                    var input = p.NextInput();
                    if (p.Session.Tick(input) == RollbackTickResult.Advanced) p.HasPending = false;
                }
                else
                {
                    p.Session.Poll();
                    p.Session.SendKeepAlive();
                }
            }
            net.Advance(1 / 60.0);
            if (peers.All(p => p.Session.CurrentFrame >= frames && p.Session.ConfirmedFrame >= frames - 1)) return;
        }
        Assert.Fail("Sessions did not converge in time.");
    }

    private static void AssertIdenticalHistories(Peer[] peers, int frames)
    {
        for (int f = 0; f < frames; f++)
        {
            ulong expected = peers[0].Game.History[f];
            for (int i = 1; i < peers.Length; i++)
                Assert.True(expected == peers[i].Game.History[f], $"frame {f}: peer 0 and peer {i} differ");
        }
        foreach (var p in peers) Assert.Empty(p.Desyncs);
    }

    [Fact]
    public void Two_Peers_Converge_Under_Latency_Jitter_And_Loss()
    {
        const int frames = 900;
        var setup = CreatePeers(2, new LoopbackConditions(latency: 0.06, jitter: 0.03, lossRate: 0.15f, duplicateRate: 0.02f), seed: 12345);
        var peers = setup.Peers;
        RunToFrame(setup, frames);
        AssertIdenticalHistories(peers, frames);

        // Rollbacks must actually have happened (that is the point of the test)...
        Assert.True(peers.Sum(p => p.Session.RollbackCount) > 20, $"rollbacks: {peers[0].Session.RollbackCount}/{peers[1].Session.RollbackCount}");
        Assert.True(peers.All(p => p.RollbackEvents == p.Session.RollbackCount));
        Assert.True(peers[0].Session.ResimulatedFrames > peers[0].Session.RollbackCount);
        // ...and stayed within the prediction window.
        Assert.True(peers.All(p => p.Session.MaxRollbackLength <= 8));
        // Players actually moved (inputs got through).
        Assert.NotEqual(0, peers[0].Game.X[1] | peers[0].Game.Y[1] | peers[0].Game.Score[1]);
    }

    [Fact]
    public void Same_Seed_Gives_Same_Run()
    {
        int Run()
        {
            var setup = CreatePeers(2, new LoopbackConditions(0.05, 0.02, 0.1f), seed: 77);
        var peers = setup.Peers;
            RunToFrame(setup, 300);
            return peers[0].Session.RollbackCount * 100000 + peers[1].Session.RollbackCount;
        }
        Assert.Equal(Run(), Run());
    }

    [Fact]
    public void Four_Peers_Converge()
    {
        const int frames = 400;
        var setup = CreatePeers(4, new LoopbackConditions(0.04, 0.02, 0.1f), seed: 4242, delay: 1);
        var peers = setup.Peers;
        RunToFrame(setup, frames);
        AssertIdenticalHistories(peers, frames);
        Assert.True(peers.Sum(p => p.Session.RollbackCount) > 0);
    }

    [Fact]
    public void No_Rollbacks_On_Perfect_Link_With_Enough_Delay()
    {
        // With 2 frames of input delay and zero latency every input arrives before it is needed.
        var setup = CreatePeers(2, LoopbackConditions.Perfect, seed: 5, delay: 2);
        var peers = setup.Peers;
        RunToFrame(setup, 200);
        AssertIdenticalHistories(peers, 200);
        Assert.Equal(0, peers[0].Session.RollbackCount + peers[1].Session.RollbackCount);
    }

    [Fact]
    public void Stalls_When_Remote_Is_Silent()
    {
        var net = new LoopbackNetwork();
        var a = net.CreateEndpoint();
        var b = net.CreateEndpoint();
        var session = new RollbackSession<TestInput>(new TestGame(), a, new RollbackOptions { MaxPredictionFrames = 5, InputDelay = 0 });
        session.AddRemotePlayer(1, b.LocalAddress);
        int advanced = 0;
        for (int i = 0; i < 20; i++) if (session.Tick(default) == RollbackTickResult.Advanced) advanced++;
        Assert.Equal(5, advanced); // frames 0..4 may be predicted (nothing confirmed from the remote)
        Assert.Equal(15, session.StallCount);
    }

    [Fact]
    public void Desync_Is_Detected_By_Checksum_Exchange()
    {
        var setup = CreatePeers(2, new LoopbackConditions(0.02), seed: 9);
        var peers = setup.Peers;
        peers[1].Game.Broken = true; // peer 1 simulates differently
        RunToFrame(setup, 200);
        Assert.NotEmpty(peers[0].Desyncs);
        Assert.NotEmpty(peers[1].Desyncs);
        Assert.Equal(1, peers[0].Desyncs[0].Player);
    }

    [Fact]
    public void SyncTest_Passes_Deterministic_Game()
    {
        var game = new TestGame();
        var sync = new SyncTestSession<TestInput>(game, 2, checkDistance: 6);
        var rng = new FastRandom(1);
        Span<TestInput> inputs = stackalloc TestInput[2];
        for (int i = 0; i < 300; i++)
        {
            inputs[0] = new TestInput((byte)rng.Next(32));
            inputs[1] = new TestInput((byte)rng.Next(32));
            Assert.True(sync.Tick(inputs));
        }
        Assert.False(sync.DesyncDetected);
        Assert.Equal(300, sync.CurrentFrame);
    }

    [Fact]
    public void SyncTest_Catches_NonDeterministic_Game()
    {
        var game = new TestGame { Broken = true };
        var sync = new SyncTestSession<TestInput>(game, 2, checkDistance: 3);
        int events = 0;
        sync.Desync += _ => events++;
        Span<TestInput> inputs = stackalloc TestInput[2];
        for (int i = 0; i < 50; i++) sync.Tick(inputs);
        Assert.True(sync.DesyncDetected);
        Assert.True(events > 0);
        Assert.InRange(sync.FirstDesyncFrame, 0, 10);
    }
}

public class ClientServerTests
{
    [Fact]
    public void Reliable_Channel_Delivers_In_Order_Under_Loss()
    {
        var net = new LoopbackNetwork(new LoopbackConditions(latency: 0.03, jitter: 0.03, lossRate: 0.25f, duplicateRate: 0.05f), seed: 2024);
        var server = new NetServer(net.CreateEndpoint(), seed: 1);
        var clientTransport = net.CreateEndpoint();
        var client = new NetClient(clientTransport, seed: 2);

        var received = new List<int>();
        int unreliableReceived = 0;
        server.MessageReceived += (c, msg, delivery) =>
        {
            if (delivery == NetDelivery.ReliableOrdered) received.Add(BitConverter.ToInt32(msg));
            else unreliableReceived++;
        };
        int connectedEvents = 0;
        server.ClientConnected += _ => connectedEvents++;

        client.Connect(new NetAddress(1), 0);
        const int total = 300;
        int sent = 0;
        double t = 0;
        for (int step = 0; step < 20_000 && received.Count < total; step++)
        {
            t += 1 / 60.0;
            net.Advance(1 / 60.0);
            if (client.IsConnected)
            {
                // A burst of 5 reliable messages per frame plus one unreliable one.
                for (int k = 0; k < 5 && sent < total; k++)
                    if (client.Send(BitConverter.GetBytes(sent), NetDelivery.ReliableOrdered)) sent++;
                client.Send([1, 2, 3], NetDelivery.Unreliable);
            }
            client.Update(t);
            server.Update(t);
        }

        Assert.Equal(1, connectedEvents);
        Assert.Equal(Enumerable.Range(0, total), received);
        Assert.True(unreliableReceived > 0);
        Assert.True(client.Connection!.ReliableResends > 0, "loss should have forced resends");
        // RTT estimate is roughly 2 x (latency + jitter/2) plus up to a frame of polling delay.
        Assert.InRange(client.Connection.Rtt, 0.05, 0.2);
        Assert.Single(server.Connections);
    }

    [Fact]
    public void Server_Full_Is_Denied_And_Timeouts_Disconnect()
    {
        var net = new LoopbackNetwork(new LoopbackConditions(0.01));
        var server = new NetServer(net.CreateEndpoint(), new NetConfig { MaxClients = 1, TimeoutSeconds = 1 });
        var clientConfig = new NetConfig { TimeoutSeconds = 1 };
        var c1 = new NetClient(net.CreateEndpoint(), clientConfig);
        var c2 = new NetClient(net.CreateEndpoint(), clientConfig);
        DisconnectReason? c2Reason = null, c1Reason = null;
        c2.Disconnected += r => c2Reason = r;
        c1.Disconnected += r => c1Reason = r;
        var serverLost = new List<DisconnectReason>();
        server.ClientDisconnected += (_, r) => serverLost.Add(r);

        double t = 0;
        c1.Connect(new NetAddress(1), t);
        void Step(bool includeServer = true)
        {
            t += 1 / 30.0; net.Advance(1 / 30.0);
            c1.Update(t); c2.Update(t);
            if (includeServer) server.Update(t);
        }
        for (int i = 0; i < 10; i++) Step();
        Assert.True(c1.IsConnected);
        c2.Connect(new NetAddress(1), t);
        for (int i = 0; i < 10; i++) Step();
        Assert.Equal(DisconnectReason.ServerFull, c2Reason);

        // Server goes silent: client times out after 1 s; then the server times the client out too.
        for (int i = 0; i < 45; i++) Step(includeServer: false);
        Assert.Equal(DisconnectReason.Timeout, c1Reason);
        server.Update(t);       // drains packets that were sent before the client gave up
        Assert.Empty(serverLost);
        t += 2; net.Advance(2); // the dead client sends nothing more
        server.Update(t);
        Assert.Equal([DisconnectReason.Timeout], serverLost);
    }

    [Fact]
    public void Graceful_Disconnect_Notifies_Server()
    {
        var net = new LoopbackNetwork(new LoopbackConditions(0.01));
        var server = new NetServer(net.CreateEndpoint());
        var client = new NetClient(net.CreateEndpoint());
        DisconnectReason? reason = null;
        server.ClientDisconnected += (_, r) => reason = r;
        double t = 0;
        client.Connect(new NetAddress(1), t);
        for (int i = 0; i < 10; i++) { t += 0.02; net.Advance(0.02); client.Update(t); server.Update(t); }
        Assert.True(client.IsConnected);
        client.Disconnect();
        for (int i = 0; i < 5; i++) { t += 0.02; net.Advance(0.02); server.Update(t); }
        Assert.Equal(DisconnectReason.RemoteRequest, reason);
        Assert.Empty(server.Connections);
    }

    [Fact]
    public void DedicatedServerHost_Runs_Fixed_Ticks()
    {
        var net = new LoopbackNetwork();
        using var host = new DedicatedServerHost(new NetServer(net.CreateEndpoint()), tickRate: 20, log: _ => { });
        int ticks = 0;
        host.Tick += _ => ticks++;
        for (double t = 0; t <= 1.0001; t += 0.01) host.Step(t);
        Assert.InRange(ticks, 20, 21);
    }
}

public class LagCompensationTests
{
    [Fact]
    public void HistoryBuffer_Interpolates_And_Clamps()
    {
        var h = HistoryBuffer.ForVector2(4);
        h.Add(0.0, new Vector2(0, 0));
        h.Add(1.0, new Vector2(10, 0));
        h.Add(2.0, new Vector2(10, 20));
        Assert.True(h.TrySample(0.25, out var v));
        Assert.Equal(new Vector2(2.5f, 0), v);
        Assert.True(h.TrySample(1.5, out v));
        Assert.Equal(new Vector2(10, 10), v);
        Assert.False(h.TrySample(5, out v)); // beyond newest: held
        Assert.Equal(new Vector2(10, 20), v);
        Assert.False(h.TrySample(-1, out v));
        Assert.Equal(Vector2.Zero, v);

        // Ring overwrite keeps the newest samples.
        h.Add(3.0, new Vector2(0, 0));
        h.Add(4.0, new Vector2(4, 4));
        Assert.Equal(4, h.Count);
        Assert.Equal(1.0, h.OldestTime);
        Assert.True(h.TrySample(3.5, out v));
        Assert.Equal(new Vector2(2, 2), v);
    }

    [Fact]
    public void Angle_History_Takes_Shortest_Arc()
    {
        var h = HistoryBuffer.ForAngle(4);
        h.Add(0, 3.0f);
        h.Add(1, -3.0f); // ~0.28 rad apart across +-pi
        h.TrySample(0.5, out float a);
        Assert.True(MathF.Abs(MathF.Abs(a) - MathF.PI) < 0.05f, $"{a}");
    }

    [Fact]
    public void LagCompensator_Rewinds_For_Hit_Checks()
    {
        var lag = new LagCompensator(historySeconds: 1, tickRate: 20);
        for (int tick = 0; tick <= 20; tick++)
        {
            double t = tick / 20.0;
            lag.Record(t, 1, new Vector2(tick * 10, 0));  // target moving right at 200 u/s
            lag.Record(t, 2, new Vector2(0, 500));        // bystander
        }
        // Server time 1.0, client RTT 100 ms, interpolation 100 ms: client saw t = 0.85 -> x = 170.
        double view = LagCompensator.ComputeViewTime(1.0, 0.1, 0.1);
        Assert.Equal(0.85, view, 6);
        Assert.True(lag.TryGetPosition(1, view, out var p));
        Assert.Equal(170f, p.X, 3);
        Assert.True(lag.CheckHit(1, view, new Vector2(172, 0), 5));
        Assert.False(lag.CheckHit(1, 1.0, new Vector2(172, 0), 5)); // without rewinding it would miss

        Assert.True(lag.Raycast(view, new Vector2(170, -100), new Vector2(0, 1), 1000, 8, out int id, out float dist));
        Assert.Equal(1, id);
        Assert.Equal(92f, dist, 3);
        Assert.False(lag.Raycast(view, new Vector2(170, -100), new Vector2(0, 1), 1000, 8, out _, out _, ignoreId: 1));

        Span<RewoundEntity> all = stackalloc RewoundEntity[4];
        Assert.Equal(2, lag.Rewind(view, all));
        // Rewind is capped by MaxRewindSeconds.
        Assert.True(lag.TryGetPosition(1, -50, out p));
        Assert.Equal(0f, p.X, 3);
    }

    [Fact]
    public void SnapshotInterpolator_Renders_Smoothly_Behind_Newest()
    {
        var interp = new SnapshotInterpolator<Vector2>(32, static (in Vector2 a, in Vector2 b, float t) => Vector2.Lerp(a, b, t), 0.1);
        // Server sends 20 Hz snapshots of an object moving at 100 u/s; client renders at 60 Hz.
        double serverTime = 0, clientTime = 0, nextSnapshot = 0;
        float lastX = float.NaN, maxStep = 0;
        for (int frame = 0; frame < 300; frame++)
        {
            clientTime += 1 / 60.0;
            while (nextSnapshot <= clientTime)
            {
                serverTime = nextSnapshot;
                interp.AddSnapshot(serverTime, new Vector2((float)(serverTime * 100), 0));
                nextSnapshot += 0.05;
            }
            interp.Update(1 / 60.0);
            Assert.True(interp.TrySample(out var v));
            if (frame > 30)
            {
                maxStep = MathF.Max(maxStep, MathF.Abs(v.X - lastX));
                Assert.InRange(serverTime - interp.RenderTime, 0.03, 0.2);
            }
            lastX = v.X;
        }
        Assert.InRange(maxStep, 1.4f, 2.0f); // ~100/60 per frame, no jumps
    }
}

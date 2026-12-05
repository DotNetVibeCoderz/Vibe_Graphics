using System.Net;
using System.Net.Sockets;
using System.Text;
using Blitz.Net.Networking;
using Blitz.Net.Online;

namespace Blitz.Net.Online.Tests;

/// <summary>An in-process master server and clients behind simulated NATs on one loopback network.</summary>
internal sealed class World : IDisposable
{
    public readonly LoopbackNetwork Net;
    public readonly LoopbackTransport MasterEnd;
    public readonly MasterServer Master;
    public readonly List<OnlineClient> Clients = [];
    public readonly List<string> Events = [];
    public double Time;
    private readonly List<Action<double>> _extra = [];

    public World(MasterServerOptions? options = null, double latency = 0.01, float loss = 0)
    {
        Net = new LoopbackNetwork(new LoopbackConditions(latency, 0.004, loss), seed: 5);
        MasterEnd = Net.CreateEndpoint();
        Master = new MasterServer(MasterEnd, new LoopbackEndpointCodec(MasterEnd), options);
        Master.Event += Events.Add;
    }

    public OnlineClient AddClient(string name, NatBehavior nat = NatBehavior.RestrictedCone, NetSecurity? security = null, NatOptions? natOptions = null)
    {
        var t = new SimulatedNatTransport(Net, nat);
        var c = new OnlineClient(t, new LoopbackEndpointCodec(t), MasterEnd.LocalAddress,
            new OnlineClientOptions { PlayerId = "id-" + name, DisplayName = name, Security = security, Nat = natOptions ?? new NatOptions() },
            seed: (ulong)(Clients.Count + 100));
        Clients.Add(c);
        c.Connect(Time);
        return c;
    }

    public void OnStep(Action<double> a) => _extra.Add(a);

    public void Step(int frames = 1, IEnumerable<OnlineClient>? only = null)
    {
        for (int i = 0; i < frames; i++)
        {
            Time += 1 / 60.0;
            Net.Advance(1 / 60.0);
            foreach (var c in only ?? Clients) c.Update(Time);
            Master.Update(Time);
            foreach (var a in _extra) a(Time);
        }
    }

    public bool RunUntil(Func<bool> condition, double maxSeconds = 10)
    {
        double end = Time + maxSeconds;
        while (Time < end)
        {
            if (condition()) return true;
            Step();
        }
        return condition();
    }

    public void Dispose()
    {
        foreach (var c in Clients) c.Dispose();
        Master.Dispose();
    }
}

public class LobbyTests
{
    [Fact]
    public void Lobby_Lifecycle_Create_List_Join_Chat_Ready_Start()
    {
        using var w = new World();
        var a = w.AddClient("Ada");
        var b = w.AddClient("Bob");
        var c = w.AddClient("Cyd");
        Assert.True(w.RunUntil(() => w.Clients.TrueForAll(x => x.IsReady)));
        Assert.Equal(EloRating.Default, a.Rating);

        a.CreateLobby(new LobbyCreateOptions { Name = "Ada's arena", GameMode = "duel", Region = "eu", MaxPlayers = 3, Data = { ["map"] = "canyon" } });
        // a private lobby and a lobby for another mode must not show up in b's search
        Assert.True(w.RunUntil(() => a.CurrentLobby is not null));
        var other = w.AddClient("Zed");
        Assert.True(w.RunUntil(() => other.IsReady));
        other.CreateLobby(new LobbyCreateOptions { Name = "secret", GameMode = "duel", Region = "eu", IsPublic = false });
        var other2 = w.AddClient("Yan");
        Assert.True(w.RunUntil(() => other2.IsReady));
        other2.CreateLobby(new LobbyCreateOptions { Name = "co-op", GameMode = "coop", Region = "eu" });
        w.Step(20);

        b.ListLobbies(new LobbyFilter { GameMode = "duel", Region = "eu", Data = { ["map"] = "canyon" } });
        Assert.True(w.RunUntil(() => b.LastLobbyList.Count > 0));
        var found = Assert.Single(b.LastLobbyList);
        Assert.Equal("Ada's arena", found.Name);
        Assert.Equal("Ada", found.HostName);
        Assert.Equal(2, found.FreeSlots);

        b.ListLobbies(new LobbyFilter { GameMode = "duel", Data = { ["map"] = "jungle" } });
        w.Step(20);
        Assert.Empty(b.LastLobbyList);

        b.JoinLobby(found.Id);
        c.JoinLobby(found.Id);
        Assert.True(w.RunUntil(() => a.CurrentLobby?.Members.Count == 3 && c.CurrentLobby?.Members.Count == 3));
        Assert.Equal(a.SessionId, b.CurrentLobby!.HostSessionId);

        // full now
        b.ListLobbies(new LobbyFilter { GameMode = "duel" });
        w.Step(20);
        Assert.Empty(b.LastLobbyList);

        var chat = new List<string>();
        c.ChatReceived += (_, name, text) => chat.Add($"{name}: {text}");
        b.Chat("gl hf");
        Assert.True(w.RunUntil(() => chat.Count == 1));
        Assert.Equal("Bob: gl hf", chat[0]);

        var errors = new List<OnlineError>();
        a.Error += (e, _) => errors.Add(e);
        a.StartGame();
        Assert.True(w.RunUntil(() => errors.Count == 1));
        Assert.Equal(OnlineError.NotAllReady, errors[0]);

        var errB = new List<OnlineError>();
        b.Error += (e, _) => errB.Add(e);
        b.StartGame();
        Assert.True(w.RunUntil(() => errB.Count == 1));
        Assert.Equal(OnlineError.NotHost, errB[0]);

        b.SetReady(true);
        c.SetReady(true);
        Assert.True(w.RunUntil(() => a.CurrentLobby!.Members.Count(m => m.Ready) == 2));
        var matches = new List<MatchInfo>();
        foreach (var x in new[] { a, b, c }) x.MatchStarted += matches.Add;
        a.StartGame();
        Assert.True(w.RunUntil(() => matches.Count == 3));
        Assert.All(matches, m => Assert.Equal(2, m.Peers.Count));
        Assert.Equal([0, 1, 2], matches.Select(m => m.LocalSlot).Order());
        Assert.Equal(LobbyState.InGame, a.CurrentLobby!.State);

        // all three are behind cone NATs: every pairwise link punches through directly
        Assert.True(w.RunUntil(() => matches.TrueForAll(m => m.AllLinksReady)));
        Assert.All(matches.SelectMany(m => m.Peers), p => Assert.Equal(PeerLinkState.Direct, p.Link!.State));

        // in-game lobbies are no longer listed
        w.AddClient("Late").ListLobbies();
        w.Step(60);
        Assert.Empty(w.Clients[^1].LastLobbyList);
    }

    [Fact]
    public void Host_Migrates_When_Host_Leaves_Or_Drops()
    {
        using var w = new World(new MasterServerOptions { HeartbeatTimeout = 3 });
        var a = w.AddClient("Ada");
        var b = w.AddClient("Bob");
        var c = w.AddClient("Cyd");
        Assert.True(w.RunUntil(() => w.Clients.TrueForAll(x => x.IsReady)));
        a.CreateLobby(new LobbyCreateOptions { Name = "mig", MaxPlayers = 4 });
        Assert.True(w.RunUntil(() => a.CurrentLobby is not null));
        uint id = a.CurrentLobby!.Id;
        b.JoinLobby(id);
        w.Step(10);
        c.JoinLobby(id);
        Assert.True(w.RunUntil(() => c.CurrentLobby?.Members.Count == 3));

        var migrations = new List<(uint, uint)>();
        c.HostMigrated += (o, n) => migrations.Add((o, n));
        a.LeaveLobby();
        Assert.True(w.RunUntil(() => c.CurrentLobby?.Members.Count == 2 && a.CurrentLobby is null));
        Assert.Equal(b.SessionId, c.CurrentLobby!.HostSessionId);
        Assert.Equal((a.SessionId, b.SessionId), Assert.Single(migrations));

        // The new host now drops off the network entirely (stops updating): heartbeat/timeout migrates again.
        var alive = new[] { a, c };
        for (int i = 0; i < 60 * 20 && c.CurrentLobby?.HostSessionId != c.SessionId; i++) w.Step(1, alive);
        Assert.Equal(c.SessionId, c.CurrentLobby?.HostSessionId);
        Assert.Single(c.CurrentLobby!.Members);
        Assert.Contains(w.Events, e => e.Contains("migrated to Cyd"));
    }

    [Fact]
    public void Lobby_Data_Is_Host_Only_And_Searchable()
    {
        using var w = new World();
        var a = w.AddClient("Ada");
        var b = w.AddClient("Bob");
        Assert.True(w.RunUntil(() => a.IsReady && b.IsReady));
        a.CreateLobby(new LobbyCreateOptions { Name = "kv", GameMode = "ctf" });
        Assert.True(w.RunUntil(() => a.CurrentLobby is not null));
        a.SetLobbyData("map", "dunes");
        Assert.True(w.RunUntil(() => a.CurrentLobby!.Data.GetValueOrDefault("map") == "dunes"));
        b.JoinLobby(a.CurrentLobby!.Id);
        Assert.True(w.RunUntil(() => b.CurrentLobby is not null));
        var errs = new List<OnlineError>();
        b.Error += (e, _) => errs.Add(e);
        b.SetLobbyData("map", "hacked");
        Assert.True(w.RunUntil(() => errs.Count == 1));
        Assert.Equal(OnlineError.NotHost, errs[0]);
        Assert.Equal("dunes", a.CurrentLobby!.Data["map"]);
    }
}

public class QuickMatchTests
{
    [Fact]
    public void Quick_Match_Pairs_Closest_Ratings()
    {
        using var w = new World();
        w.Master.SetRating("id-low1", 1000);
        w.Master.SetRating("id-low2", 1030);
        w.Master.SetRating("id-high1", 1800);
        w.Master.SetRating("id-high2", 1840);
        var clients = new[] { w.AddClient("low1"), w.AddClient("high1"), w.AddClient("low2"), w.AddClient("high2") };
        Assert.True(w.RunUntil(() => clients.All(x => x.IsReady)));
        Assert.Equal(1840, clients[3].Rating);

        var matched = new Dictionary<OnlineClient, MatchInfo>();
        foreach (var c in clients) { var cc = c; c.MatchStarted += m => matched[cc] = m; }
        foreach (var c in clients) c.QuickMatch("duel", "eu");
        Assert.True(w.RunUntil(() => matched.Count == 4, 5));

        Assert.Equal("low2", Assert.Single(matched[clients[0]].Peers).Name);
        Assert.Equal("high2", Assert.Single(matched[clients[1]].Peers).Name);
        Assert.True(matched[clients[0]].FromQuickMatch);
        Assert.True(w.RunUntil(() => matched.Values.All(m => m.AllLinksReady)));
    }

    [Fact]
    public void Quick_Match_Window_Widens_Over_Time()
    {
        using var w = new World(new MasterServerOptions { Matchmaking = new MatchmakerOptions { InitialWindow = 50, WidenPerSecond = 50 } });
        w.Master.SetRating("id-a", 1500);
        w.Master.SetRating("id-b", 1700);
        var a = w.AddClient("a");
        var b = w.AddClient("b");
        Assert.True(w.RunUntil(() => a.IsReady && b.IsReady));
        MatchInfo? m = null;
        a.MatchStarted += x => m = x;
        double start = w.Time;
        a.QuickMatch("duel");
        b.QuickMatch("duel");
        w.Step(60);
        Assert.Null(m); // 200 apart, window 50 at first
        Assert.True(a.QuickMatchState.Searching);
        Assert.True(w.RunUntil(() => m is not null, 10));
        // the window must have grown to 200: (200 - 50) / 50 = 3 s
        Assert.InRange(w.Time - start, 2.9, 4.5);
    }

    [Fact]
    public void Matchmaker_Requires_Both_Windows()
    {
        var mm = new Matchmaker(new MatchmakerOptions { InitialWindow = 50, WidenPerSecond = 100, MaxWindow = 1000 });
        mm.Add(new MatchTicket(1, 1500, "duel", "", 2, enqueuedAt: 0));    // waited long: wide window
        mm.Add(new MatchTicket(2, 1800, "duel", "", 2, enqueuedAt: 9.9)); // just arrived: narrow window
        Assert.Empty(mm.FormMatches(10));
        Assert.Single(mm.FormMatches(13)); // newcomer's window is 50 + 310 >= 300
    }

    [Fact]
    public void Matchmaker_Forms_Groups_Of_Four()
    {
        var mm = new Matchmaker();
        for (uint i = 1; i <= 9; i++) mm.Add(new MatchTicket(i, 1500 + (int)i * 5, "ffa", "us", 4, 0));
        var groups = mm.FormMatches(1);
        Assert.Equal(2, groups.Count);
        Assert.All(groups, g => Assert.Equal(4, g.Count));
        Assert.Single(mm.Tickets);
    }

    [Fact]
    public void Elo_Is_Zero_Sum_And_Favours_Upsets()
    {
        var (a, b) = EloRating.Update(1500, 1500, 1);
        Assert.Equal(1516, a);
        Assert.Equal(1484, b);
        var (u, f) = EloRating.Update(1200, 1800, 1);
        Assert.True(u - 1200 > 30);
        Assert.Equal(3000, u + f);
    }

    [Fact]
    public void Reported_Result_Updates_Ratings_Once()
    {
        using var w = new World();
        var a = w.AddClient("a");
        var b = w.AddClient("b");
        Assert.True(w.RunUntil(() => a.IsReady && b.IsReady));
        MatchInfo? m = null;
        a.MatchStarted += x => m = x;
        a.QuickMatch("duel");
        b.QuickMatch("duel");
        Assert.True(w.RunUntil(() => m is not null));
        var deltas = new List<int>();
        b.RatingChanged += (_, d) => deltas.Add(d);
        a.ReportResult(m!.MatchId, [a.SessionId, b.SessionId]);
        Assert.True(w.RunUntil(() => deltas.Count == 1));
        Assert.Equal(-16, deltas[0]);
        Assert.Equal(1516, a.Rating);
        Assert.Equal(1516, w.Master.GetRating("id-a"));
        var errs = new List<OnlineError>();
        b.Error += (e, _) => errs.Add(e);
        b.ReportResult(m.MatchId, [b.SessionId, a.SessionId]);
        Assert.True(w.RunUntil(() => errs.Count == 1));
        Assert.Equal(1484, w.Master.GetRating("id-b"));
    }

    [Fact]
    public void Cancelled_Ticket_Leaves_The_Queue()
    {
        using var w = new World();
        var a = w.AddClient("a");
        Assert.True(w.RunUntil(() => a.IsReady));
        a.QuickMatch("duel");
        Assert.True(w.RunUntil(() => w.Master.Stats.QueuedTickets == 1));
        a.CancelQuickMatch();
        Assert.True(w.RunUntil(() => w.Master.Stats.QueuedTickets == 0 && !a.QuickMatchState.Searching));
    }
}

public class NatTests
{
    private static (MatchInfo A, MatchInfo B) Pair(World w, OnlineClient a, OnlineClient b)
    {
        Assert.True(w.RunUntil(() => a.IsReady && b.IsReady));
        MatchInfo? ma = null, mb = null;
        a.MatchStarted += m => ma = m;
        b.MatchStarted += m => mb = m;
        a.QuickMatch("duel");
        b.QuickMatch("duel");
        Assert.True(w.RunUntil(() => ma is not null && mb is not null));
        return (ma!, mb!);
    }

    [Fact]
    public void Cone_Nats_Punch_Through_And_Carry_A_Reliable_Session()
    {
        using var w = new World();
        var a = w.AddClient("a", NatBehavior.RestrictedCone);
        var b = w.AddClient("b", NatBehavior.RestrictedCone);
        var (ma, mb) = Pair(w, a, b);
        Assert.True(w.RunUntil(() => ma.AllLinksReady && mb.AllLinksReady));
        var la = ma.Peers[0].Link!;
        Assert.Equal(PeerLinkState.Direct, la.State);
        Assert.Equal(PeerLinkState.Direct, mb.Peers[0].Link!.State);
        Assert.True(la.ResolvedAt - la.StartedAt < 1.0);

        // A game-level client/server pair runs over the NAT transports unchanged - encrypted, for good measure.
        int hostSlot = ma.LocalSlot == 0 ? 0 : 1;
        var (hostC, guestC, guestMatch) = hostSlot == 0 ? (a, b, mb) : (b, a, ma);
        var server = new NetServer(hostC.Transport, new NetConfig { Security = new NetSecurity() }, ownsTransport: false);
        var client = new NetClient(guestC.Transport, new NetConfig { Security = new NetSecurity() }, ownsTransport: false);
        var got = new List<string>();
        server.MessageReceived += (_, msg, _) => got.Add(Encoding.UTF8.GetString(msg));
        w.OnStep(t => { server.Update(t); client.Update(t); });
        client.Connect(guestMatch.Peers[0].Address, w.Time);
        Assert.True(w.RunUntil(() => client.IsConnected));
        client.Send("hello through the NAT"u8, NetDelivery.ReliableOrdered);
        Assert.True(w.RunUntil(() => got.Count == 1));
        Assert.Equal(0, a.Transport.RelayPacketsSent + b.Transport.RelayPacketsSent);
        Assert.True(client.Connection!.IsEncrypted);
    }

    [Fact]
    public void Symmetric_Nat_Falls_Back_To_Relay()
    {
        using var w = new World();
        var a = w.AddClient("sym", NatBehavior.Symmetric);
        var b = w.AddClient("cone", NatBehavior.RestrictedCone);
        var (ma, mb) = Pair(w, a, b);
        Assert.True(w.RunUntil(() => ma.AllLinksReady && mb.AllLinksReady, 6));
        Assert.Equal(PeerLinkState.Relayed, ma.Peers[0].Link!.State);
        Assert.Equal(PeerLinkState.Relayed, mb.Peers[0].Link!.State);
        Assert.True(((SimulatedNatTransport)a.Transport.Inner).DroppedUnsolicited > 0);

        var server = new NetServer(a.Transport, ownsTransport: false);
        var client = new NetClient(b.Transport, ownsTransport: false);
        var got = new List<string>();
        server.MessageReceived += (_, msg, _) => got.Add(Encoding.UTF8.GetString(msg));
        w.OnStep(t => { server.Update(t); client.Update(t); });
        client.Connect(mb.Peers[0].Address, w.Time);
        Assert.True(w.RunUntil(() => client.IsConnected));
        for (int i = 0; i < 20; i++) client.Send(Encoding.UTF8.GetBytes("relayed " + i), NetDelivery.ReliableOrdered);
        Assert.True(w.RunUntil(() => got.Count == 20));
        Assert.True(w.Master.Stats.RelayedPackets > 5);
        Assert.True(b.Transport.RelayPacketsSent > 0);
    }

    [Fact]
    public void Open_Host_And_Symmetric_Peer_Connect_Directly()
    {
        using var w = new World();
        var a = w.AddClient("open", NatBehavior.Open);
        var b = w.AddClient("sym", NatBehavior.Symmetric);
        var (ma, mb) = Pair(w, a, b);
        Assert.True(w.RunUntil(() => ma.AllLinksReady && mb.AllLinksReady));
        // the open host answers the symmetric peer's punch from wherever it came: the peer-reflexive path works
        Assert.Equal(PeerLinkState.Direct, mb.Peers[0].Link!.State);
    }

    [Fact]
    public void Relay_Disabled_Means_Failed_Link()
    {
        using var w = new World();
        var a = w.AddClient("s1", NatBehavior.Symmetric, natOptions: new NatOptions { AllowRelay = false, PunchTimeout = 1 });
        var b = w.AddClient("s2", NatBehavior.Symmetric, natOptions: new NatOptions { AllowRelay = false, PunchTimeout = 1 });
        var (ma, _) = Pair(w, a, b);
        Assert.True(w.RunUntil(() => ma.Peers[0].Link!.State != PeerLinkState.Punching));
        Assert.Equal(PeerLinkState.Failed, ma.Peers[0].Link!.State);
    }

    [Fact]
    public void Relay_Rejects_Strangers()
    {
        using var w = new World();
        var stranger = w.Net.CreateEndpoint();
        Span<byte> pkt = stackalloc byte[32];
        int n = NatProtocol.WriteRelay(pkt, 12345, "spam"u8);
        stranger.Send(w.MasterEnd.LocalAddress, pkt[..n]);
        w.Step(5);
        Assert.Equal(1, w.Master.Stats.RelayDropped);
        Assert.Equal(0, w.Master.Stats.RelayedPackets);
    }

    [Fact]
    public void Encrypted_Lobby_Connection_With_Pinned_Master_Key()
    {
        using var id = NetSecurity.CreateIdentity();
        using var w = new World(new MasterServerOptions { Security = new NetSecurity { ServerIdentity = id } });
        var good = w.AddClient("good", security: new NetSecurity { PinnedServerKey = NetSecurity.ExportPublicKey(id) });
        using var wrong = NetSecurity.CreateIdentity();
        var bad = w.AddClient("bad", security: new NetSecurity { PinnedServerKey = NetSecurity.ExportPublicKey(wrong) });
        DisconnectReason? reason = null;
        bad.Disconnected += r => reason = r;
        Assert.True(w.RunUntil(() => good.IsReady && reason is not null));
        Assert.True(good.Net.Connection!.IsEncrypted);
        Assert.Equal(DisconnectReason.HandshakeFailed, reason);
        Assert.False(bad.IsReady);
    }

    [Fact]
    public void Wire_Endpoint_Round_Trips()
    {
        var v4 = WireEndpoint.FromIPEndPoint(new IPEndPoint(IPAddress.Parse("203.0.113.7"), 27900));
        var v6 = WireEndpoint.FromIPEndPoint(new IPEndPoint(IPAddress.Parse("2001:db8::1"), 443));
        var mapped = WireEndpoint.FromIPEndPoint(new IPEndPoint(IPAddress.Parse("198.51.100.2").MapToIPv6(), 1));
        Span<byte> buf = stackalloc byte[64];
        var bw = new BitWriter(buf);
        v4.Write(ref bw); v6.Write(ref bw); mapped.Write(ref bw); WireEndpoint.FromOpaque(-5).Write(ref bw);
        var br = new BitReader(buf[..bw.BytesWritten]);
        Assert.Equal("203.0.113.7:27900", WireEndpoint.Read(ref br).ToString());
        Assert.Equal(v6, WireEndpoint.Read(ref br));
        Assert.Equal(WireEndpointKind.IPv4, WireEndpoint.Read(ref br).Kind);
        Assert.Equal(-5, (long)WireEndpoint.Read(ref br).Lo);
    }

    [Fact]
    public void Real_Udp_Sockets_On_Localhost()
    {
        UdpTransport masterUdp;
        try { masterUdp = new UdpTransport(0, IPAddress.Loopback); }
        catch (SocketException) { return; } // no sockets in this environment: skip
        var master = new MasterServer(masterUdp, new UdpEndpointCodec(masterUdp, IPAddress.Loopback));
        var clients = new List<OnlineClient>();
        for (int i = 0; i < 2; i++)
        {
            var udp = new UdpTransport(0, IPAddress.Loopback);
            var addr = udp.Resolve(new IPEndPoint(IPAddress.Loopback, masterUdp.LocalEndPoint.Port));
            var c = new OnlineClient(udp, new UdpEndpointCodec(udp, IPAddress.Loopback), addr, new OnlineClientOptions { DisplayName = "udp" + i });
            clients.Add(c);
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        double Now() => sw.Elapsed.TotalSeconds;
        foreach (var c in clients) c.Connect(Now());
        var matches = new List<MatchInfo>();
        foreach (var c in clients) { c.Welcomed += () => c.QuickMatch("udp-duel"); c.MatchStarted += matches.Add; }
        while (Now() < 8 && !(matches.Count == 2 && matches.TrueForAll(m => m.AllLinksReady)))
        {
            foreach (var c in clients) c.Update(Now());
            master.Update(Now());
            Thread.Sleep(2);
        }
        Assert.Equal(2, matches.Count);
        Assert.All(matches, m => Assert.Equal(PeerLinkState.Direct, m.Peers[0].Link!.State));
        foreach (var c in clients) c.Dispose();
        master.Dispose();
        masterUdp.Dispose();
    }
}

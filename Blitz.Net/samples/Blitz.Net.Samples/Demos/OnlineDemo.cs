using System.Globalization;
using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Networking;
using Blitz.Net.Online;
using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Online services, end to end, in one process: an in-process <see cref="MasterServer"/> plus three players behind
/// simulated home routers. Ada and Bob sit behind cone NATs, Cyd behind a symmetric NAT. Ada hosts a lobby, the others
/// find it with a filtered search and join; when Ada starts, the master introduces every pair of peers. Ada and Bob
/// punch a direct hole, while Cyd's symmetric NAT defeats punching, so Cyd's links fall back to the master's relay.
/// The game session itself is a <see cref="NetServer"/>/<see cref="NetClient"/> pair with ECDH + AES-GCM encryption, and
/// an "attacker" on Bob's wire injects tampered and replayed packets that the server rejects. On the right, four bots
/// use Elo quick-match: their search windows widen until compatible ratings meet.
/// </summary>
public sealed class OnlineDemo : DemoGame
{
    private readonly Vector2[] _relayPts = new Vector2[4]; // relay route scratch, reused every frame

    // ------------------------------------------------------------------ palette (gallery design tokens)

    private static readonly Color Ink = new(0x16, 0x13, 0x2E);
    private static readonly Color Panel = new(0x22, 0x1E, 0x44, 236);
    private static readonly Color PanelHi = new(0x2C, 0x27, 0x57);
    private static readonly Color Line = new(0x3A, 0x34, 0x68);
    private static readonly Color Amber = new(0xFF, 0xC4, 0x00);
    private static readonly Color Cyan = new(0x5E, 0xE6, 0xD0);
    private static readonly Color Text = new(0xEC, 0xEA, 0xF7);
    private static readonly Color Muted = new(0x9C, 0x97, 0xC4);
    private static readonly Color Direct = new(0x4A, 0xE0, 0x8A);
    private static readonly Color Relay = new(0xFF, 0x8A, 0x3D);
    private static readonly Color Danger = new(0xFF, 0x4D, 0x6A);

    private const double PunchTimeout = 1.2;

    // ------------------------------------------------------------------ simulation

    /// <summary>Wraps Bob's wire: when attacking, injects bit-flipped copies and replays of his game packets.</summary>
    private sealed class AttackerTap(ITransport inner) : ITransport
    {
        private readonly byte[] _copy = new byte[2048];
        private readonly byte[] _captured = new byte[2048];
        private int _capturedLength, _counter;
        private NetAddress _capturedTo;
        public bool Enabled;
        public NetAddress Master;
        public int Tampered, Replayed;

        public NetAddress LocalAddress => inner.LocalAddress;
        public int MaxPacketSize => inner.MaxPacketSize;

        public void Send(NetAddress to, ReadOnlySpan<byte> payload)
        {
            inner.Send(to, payload);
            // Only game packets (NetHost data, protocol 0xB17E) on the peer path, never the lobby connection.
            if (!Enabled || to == Master || payload.Length < 30 || payload[0] != 0x7E || payload[1] != 0xB1 || payload[2] != 5) return;
            _counter++;
            if (_counter % 9 == 0)
            {
                payload.CopyTo(_copy);
                _copy[payload.Length - 20] ^= 0x5A; // flip bits inside the ciphertext
                inner.Send(to, _copy.AsSpan(0, payload.Length));
                Tampered++;
            }
            else if (_counter % 9 == 4 && _capturedLength > 0)
            {
                inner.Send(_capturedTo, _captured.AsSpan(0, _capturedLength)); // an old, valid packet
                Replayed++;
            }
            else if (_counter % 9 == 1)
            {
                payload.CopyTo(_captured);
                _capturedLength = payload.Length;
                _capturedTo = to;
            }
        }

        public bool TryReceive(Span<byte> buffer, out int length, out NetAddress from) => inner.TryReceive(buffer, out length, out from);
        public void Dispose() => inner.Dispose();
    }

    private sealed class Player
    {
        public required string Name;
        public required NatBehavior Nat;
        public required Vector2 Pos;
        public required Color Color;
        public SimulatedNatTransport NatTransport = null!;
        public AttackerTap? Tap;
        public OnlineClient Client = null!;
        public MatchInfo? Match;
        public NetServer? Server;
        public NetClient? Game;
        public float Pulse;
    }

    private sealed class Bot
    {
        public required string Name;
        public int Rating;
        public OnlineClient Client = null!;
        public double QueuedAt = -1, MatchedAt = -1;
        public string Opponent = "";
        public PeerLinkState LinkState;
        public MatchInfo? Match;
    }

    private struct Dot
    {
        public int Path;      // pair index 0..2
        public bool Reverse;
        public float T;
        public Color Color;
        public bool Alive;
    }

    private static readonly (int A, int B)[] Pairs = [(0, 1), (0, 2), (1, 2)];

    private LoopbackNetwork _net = null!;
    private LoopbackTransport _masterEnd = null!;
    private MasterServer _master = null!;
    private Player[] _players = null!;
    private Bot[] _bots = null!;
    private readonly MatchmakerOptions _mm = new() { InitialWindow = 30, WidenPerSecond = 45, MaxWindow = 600 };
    private readonly List<(string Text, Color Color)> _log = [];
    private readonly List<string> _chat = [];
    private readonly Dot[] _dots = new Dot[160];
    private readonly long[,] _lastSent = new long[3, 2];
    private double _time;
    private int _step;
    private bool _attack = true, _lossy;
    private FastRandom _rng = new(7);
    private double _nextGameSend;
    private readonly byte[] _msg = new byte[64];
    private readonly char[] _text = new char[128];
    private int _len;

    public OnlineDemo() : base("Online Services") { }

    protected override void Initialize() => Restart();

    private void Restart()
    {
        if (_players is not null) Shutdown();
        _net = new LoopbackNetwork(new LoopbackConditions(0.012, 0.006, _lossy ? 0.05f : 0f), seed: 11);
        _masterEnd = _net.CreateEndpoint();
        _master = new MasterServer(_masterEnd, new LoopbackEndpointCodec(_masterEnd), new MasterServerOptions { Matchmaking = _mm, Name = "demo-master" });
        _time = 0;
        _step = 0;
        _log.Clear();
        _chat.Clear();
        Array.Clear(_dots);
        Array.Clear(_lastSent);
        _players =
        [
            new Player { Name = "Ada", Nat = NatBehavior.RestrictedCone, Pos = new(64, 194), Color = new(0x7C, 0xA8, 0xFF) },
            new Player { Name = "Bob", Nat = NatBehavior.RestrictedCone, Pos = new(194, 150), Color = new(0xC7, 0x8B, 0xFF) },
            new Player { Name = "Cyd", Nat = NatBehavior.Symmetric, Pos = new(324, 194), Color = new(0xFF, 0x8F, 0xB3) },
        ];
        var natOptions = new NatOptions { PunchTimeout = PunchTimeout, PunchInterval = 0.08 };
        foreach (var p in _players)
        {
            p.NatTransport = new SimulatedNatTransport(_net, p.Nat);
            ITransport wire = p.NatTransport;
            if (p.Name == "Bob") wire = p.Tap = new AttackerTap(p.NatTransport) { Enabled = _attack, Master = _masterEnd.LocalAddress };
            p.Client = new OnlineClient(wire, new LoopbackEndpointCodec(p.NatTransport), _masterEnd.LocalAddress,
                new OnlineClientOptions { PlayerId = "demo-" + p.Name, DisplayName = p.Name, Nat = natOptions }, seed: (ulong)p.Name[0]);
            var player = p;
            p.Client.MatchStarted += m => OnMatch(player, m);
            p.Client.ChatReceived += (_, name, text) => { if (player.Name == "Ada") AddChat($"{name}: {text}"); };
            p.Client.Connect(_time);
        }
        _players[0].Client.HostMigrated += (_, _) => Log("host migrated", Amber);

        _master.SetRating("demo-Kai", 1120);
        _master.SetRating("demo-Lin", 1195);
        _master.SetRating("demo-Max", 1640);
        _master.SetRating("demo-Noa", 1705);
        _bots = [new Bot { Name = "Kai", Rating = 1120 }, new Bot { Name = "Max", Rating = 1640 }, new Bot { Name = "Lin", Rating = 1195 }, new Bot { Name = "Noa", Rating = 1705 }];
        foreach (var b in _bots)
        {
            var t = new SimulatedNatTransport(_net, NatBehavior.RestrictedCone);
            b.Client = new OnlineClient(t, new LoopbackEndpointCodec(t), _masterEnd.LocalAddress,
                new OnlineClientOptions { PlayerId = "demo-" + b.Name, DisplayName = b.Name, Nat = natOptions });
            var bot = b;
            b.Client.MatchStarted += m => OnBotMatch(bot, m);
            b.Client.RatingChanged += (r, _) => bot.Rating = r;
            b.Client.Connect(_time);
        }
        Log("master server up; 3 players + 4 bots connecting", Cyan);
    }

    private void Shutdown()
    {
        foreach (var p in _players) { p.Server?.Dispose(); p.Game?.Dispose(); p.Client.Dispose(); }
        foreach (var b in _bots) b.Client.Dispose();
        _master.Dispose();
    }

    // ------------------------------------------------------------------ the scripted story

    private void Story()
    {
        var ada = _players[0].Client; var bob = _players[1].Client; var cyd = _players[2].Client;
        bool ready = ada.IsReady && bob.IsReady && cyd.IsReady;
        switch (_step)
        {
            case 0 when ready && _time > 0.3:
                ada.CreateLobby(new LobbyCreateOptions { Name = "Ada's Arena", GameMode = "duel", Region = "eu", MaxPlayers = 3, Data = { ["map"] = "canyon" } });
                Log("Ada created lobby 'Ada's Arena' (duel/eu)", Amber);
                _step++;
                break;
            case 1 when _time > 0.7:
                bob.LobbyListReceived += OnBobSearch;
                bob.ListLobbies(new LobbyFilter { GameMode = "duel", Region = "eu", Data = { ["map"] = "canyon" } });
                _step++;
                break;
            case 2 when bob.LastLobbyList.Count > 0 && _time > 1.0:
                bob.JoinLobby(bob.LastLobbyList[0].Id);
                cyd.JoinLobby(bob.LastLobbyList[0].Id);
                _step++;
                break;
            case 3 when ada.CurrentLobby?.Members.Count == 3:
                Log("Bob and Cyd joined (3/3)", Text);
                bob.Chat("gl hf!");
                _step++;
                break;
            case 4 when _time > 1.5:
                cyd.Chat("ready when you are");
                bob.SetReady(true);
                cyd.SetReady(true);
                _step++;
                break;
            case 5 when ada.CurrentLobby?.Members.Count(m => m.Ready) == 2:
                ada.StartGame();
                Log("Ada started the match: introducing peers", Amber);
                _step++;
                break;
            case 0 or 1 or 2 or 3 or 4 or 5:
                break;
        }

        // Quick-match bots queue in a staggered way so the widening windows are visible.
        var queueAt = QueueTimes;
        for (int i = 0; i < _bots.Length; i++)
        {
            var b = _bots[i];
            if (b.QueuedAt < 0 && b.Match is null && b.Client.IsReady && _time >= queueAt[i])
            {
                b.Client.QuickMatch("duel", "eu");
                b.QueuedAt = _time;
                Log($"{b.Name} ({b.Rating}) entered quick-match", Muted);
            }
            // Played a short game: report the result (Elo update) and queue again.
            if (b.Match is { } m && b.MatchedAt > 0 && _time - b.MatchedAt > 7 && m.LocalSlot == 0)
            {
                var opp = _bots.First(o => o.Match?.MatchId == m.MatchId && o != b);
                bool win = _rng.NextFloat() < 0.5f;
                b.Client.ReportResult(m.MatchId, win ? [b.Client.SessionId, opp.Client.SessionId] : [opp.Client.SessionId, b.Client.SessionId]);
                Log($"{(win ? b.Name : opp.Name)} won: ratings updated", Muted);
                foreach (var x in new[] { b, opp }) { x.Client.LeaveLobby(); x.Match = null; x.MatchedAt = -1; x.QueuedAt = -1; x.Opponent = ""; x.Client.Transport.ClearLinks(); }
            }
        }
    }

    private static readonly double[] QueueTimes = [0.4, 0.8, 1.5, 2.2];

    private void OnBobSearch(IReadOnlyList<LobbySummary> list)
    {
        _players[1].Client.LobbyListReceived -= OnBobSearch;
        var l = list.Count > 0 ? list[0] : null;
        Log(l is null ? "Bob searched: nothing" : $"Bob searched duel/eu/canyon: {list.Count} hit '{l.Name}' {l.Players}/{l.MaxPlayers}", Cyan);
    }

    private void OnMatch(Player p, MatchInfo m)
    {
        p.Match = m;
        if (p.Name == "Ada") Log($"match #{m.MatchId}: punching through NATs...", Cyan);
    }

    private void OnBotMatch(Bot b, MatchInfo m)
    {
        b.Match = m;
        b.MatchedAt = _time;
        b.Opponent = m.Peers[0].Name;
        if (m.LocalSlot == 0) Log($"quick-match: {b.Name} {b.Rating} vs {m.Peers[0].Name} {m.Peers[0].Rating} ({_time - b.QueuedAt:0.0}s)", Direct);
    }

    /// <summary>Starts the encrypted game session once a player's link to the host is usable.</summary>
    private void DriveGameSession()
    {
        var ada = _players[0];
        if (ada.Match is null) return;
        if (ada.Server is null)
        {
            ada.Server = new NetServer(ada.Client.Transport, new NetConfig { Security = new NetSecurity() }, ownsTransport: false);
            ada.Server.ClientConnected += c => Log($"encrypted session up: {(c.Address == HostLinkAddress(1) ? "Bob" : "Cyd")} (ECDH P-256)", Direct);
        }
        for (int i = 1; i < 3; i++)
        {
            var p = _players[i];
            if (p.Game is not null || p.Match is null) continue;
            var host = p.Match.Peers.FirstOrDefault(x => x.Slot == 0);
            if (host?.Link is not { IsReady: true }) continue;
            p.Game = new NetClient(p.Client.Transport, new NetConfig { Security = new NetSecurity() }, ownsTransport: false, seed: (ulong)(i + 40));
            p.Game.Connect(host.Address, _time);
        }
        if (_time >= _nextGameSend)
        {
            _nextGameSend = _time + 0.1;
            for (int i = 1; i < 3; i++)
                if (_players[i].Game is { IsConnected: true } g) { _msg[0] = (byte)i; g.Send(_msg.AsSpan(0, 24), NetDelivery.Unreliable); }
            ada.Server.Broadcast(_msg.AsSpan(0, 40), NetDelivery.Unreliable);
        }
    }

    private NetAddress HostLinkAddress(int player)
    {
        var ada = _players[0];
        var peer = ada.Match?.Peers.FirstOrDefault(x => x.SessionId == _players[player].Client.SessionId);
        return peer?.Address ?? NetAddress.None;
    }

    private PeerLink? LinkBetween(int from, int to)
    {
        var m = _players[from].Match;
        if (m is null) return null;
        uint sid = _players[to].Client.SessionId;
        foreach (var p in m.Peers) if (p.SessionId == sid) return p.Link;
        return null;
    }

    protected override void FixedUpdate(in GameTime time)
    {
        double dt = time.Delta;
        _time += dt;
        _net.Advance(dt);
        Story();
        foreach (var p in _players) p.Client.Update(_time);
        foreach (var b in _bots) b.Client.Update(_time);
        DriveGameSession();
        foreach (var p in _players) { p.Server?.Update(_time); p.Game?.Update(_time); }
        _master.Update(_time);

        foreach (var b in _bots)
            if (b.Match is { } m && m.Peers[0].Link is { } l) b.LinkState = l.State;

        // Packet dots: one per packet that crossed a peer-to-peer link this step (capped).
        for (int pi = 0; pi < Pairs.Length; pi++)
        {
            for (int dir = 0; dir < 2; dir++)
            {
                int from = dir == 0 ? Pairs[pi].A : Pairs[pi].B, to = dir == 0 ? Pairs[pi].B : Pairs[pi].A;
                var link = LinkBetween(from, to);
                if (link is null) continue;
                long sent = link.PacketsSent;
                long delta = sent - _lastSent[pi, dir];
                _lastSent[pi, dir] = sent;
                if (delta > 0 && _rng.NextFloat() < 0.5f)
                    Spawn(pi, dir == 1, link.State == PeerLinkState.Direct ? Direct : Relay);
            }
        }
        if (_players[1].Tap is { } tap && _players[1].Game is { IsConnected: true })
        {
            if (tap.Tampered + tap.Replayed > _shownAttacks) { _shownAttacks = tap.Tampered + tap.Replayed; Spawn(0, false, Danger); }
        }
        for (int i = 0; i < _dots.Length; i++)
        {
            ref var d = ref _dots[i];
            if (!d.Alive) continue;
            var link = LinkBetween(Pairs[d.Path].A, Pairs[d.Path].B);
            float speed = link?.State == PeerLinkState.Relayed ? 0.75f : 1.3f;
            d.T += (float)dt * speed;
            if (d.T >= 1) d.Alive = false;
        }
        foreach (var p in _players) p.Pulse = MathF.Max(0, p.Pulse - (float)dt * 2);
    }

    private int _shownAttacks;

    private void Spawn(int path, bool reverse, Color color)
    {
        for (int i = 0; i < _dots.Length; i++)
        {
            if (_dots[i].Alive) continue;
            _dots[i] = new Dot { Path = path, Reverse = reverse, T = 0, Color = color, Alive = true };
            return;
        }
    }

    protected override void Update(in GameTime time)
    {
        if (Input.IsPressed(Keys.R)) Restart();
        if (Input.IsPressed(Keys.T))
        {
            _attack = !_attack;
            if (_players[1].Tap is { } tap) tap.Enabled = _attack;
            Log(_attack ? "attacker on Bob's wire: ON" : "attacker: OFF", _attack ? Danger : Muted);
        }
        if (Input.IsPressed(Keys.L))
        {
            _lossy = !_lossy;
            _net.Conditions = new LoopbackConditions(0.012, 0.006, _lossy ? 0.05f : 0f);
            Log(_lossy ? "network loss 5%" : "network loss 0%", Muted);
        }
        if (Input.IsPressed(Keys.C)) _players[0].Client.Chat("nice shot!");
    }

    private void Log(string text, Color color)
    {
        _log.Add((text, color));
        if (_log.Count > 4) _log.RemoveAt(0);
    }

    private void AddChat(string line)
    {
        _chat.Add(line);
        if (_chat.Count > 1) _chat.RemoveAt(0);
    }

    // ------------------------------------------------------------------ drawing

    private static readonly Vector2 MasterPos = new(194, 70);

    protected override void Draw(in GameTime time)
    {
        var b = Batch;
        float t = (float)time.Total;
        b.Begin(Framebuffer);
        b.FillRect(new Rect(0, 0, Width, Height), Ink);
        for (int x = 0; x < Width; x += 20) b.FillRect(new Rect(x, 0, 1, Height), new Color(255, 255, 255, 5));
        for (int y = 0; y < Height; y += 20) b.FillRect(new Rect(0, y, Width, 1), new Color(255, 255, 255, 5));

        DrawTopology(b, new Rect(8, 34, 372, 214), t);
        DrawLobby(b, new Rect(388, 34, 244, 120));
        DrawQuickMatch(b, new Rect(388, 158, 244, 90));
        DrawSecurity(b, new Rect(8, 254, 624, 82));

        b.FillRect(new Rect(0, 341, Width, 19), new Color(10, 8, 24, 240));
        b.FillRect(new Rect(0, 341, Width, 1), Line);
        b.DrawString("T: attacker   L: 5% loss   C: chat   R: replay story", new Vector2(12, 342), Muted);
        b.DrawString("Gravicode Studios", new Vector2(Width - 12 - 17 * 8, 342), Line * 1.6f);
        b.End();

        HudLines.Clear();
        DrawHud();
    }

    private static void PanelFrame(SpriteBatch b, Rect r, string title, Color accent, ReadOnlySpan<char> badge = default)
    {
        b.FillRect(r, Panel);
        b.DrawRect(r, Line);
        b.FillRect(new Rect(r.X, r.Y, r.Width, 18), PanelHi);
        b.FillRect(new Rect(r.X, r.Y, 3, 18), accent);
        b.DrawString(title, new Vector2(r.X + 9, r.Y + 1), accent);
        if (!badge.IsEmpty) b.DrawString(badge, new Vector2(r.Right - 8 - badge.Length * 8, r.Y + 1), Muted);
    }

    private Vector2 NatPos(int i) => _players[i].Pos + new Vector2(0, i == 1 ? -44 : -60);

    private void DrawTopology(SpriteBatch b, Rect r, float time)
    {
        PanelFrame(b, r, "TOPOLOGY", Amber, T("match ").T(_players[0].Match is { } m ? (int)m.MatchId : 0).Flush());

        // Lobby connections: peer -> its NAT -> master (thin, dashed cyan).
        for (int i = 0; i < 3; i++)
        {
            Dashed(b, _players[i].Pos + new Vector2(0, -12), NatPos(i) + new Vector2(0, 9), Cyan.WithAlpha((byte)90), 4, time * 20);
            Dashed(b, NatPos(i) + new Vector2(0, -9), MasterPos + new Vector2((i - 1) * 22, 16), Cyan.WithAlpha((byte)90), 4, time * 20);
        }

        // Peer-to-peer paths.
        for (int pi = 0; pi < Pairs.Length; pi++)
        {
            var (a, c) = Pairs[pi];
            var link = LinkBetween(a, c);
            var back = LinkBetween(c, a);
            if (link is null) continue;
            var state = Worst(link.State, back?.State ?? PeerLinkState.Punching);
            var color = state switch { PeerLinkState.Direct => Direct, PeerLinkState.Relayed => Relay, PeerLinkState.Failed => Danger, _ => Amber };
            if (state == PeerLinkState.Punching)
            {
                var (p0, p1) = DirectSegment(pi);
                Dashed(b, p0, p1, color, 6, time * 40);
                Label(b, "PUNCHING", (p0 + p1) / 2, Amber, Ink);
            }
            else if (state == PeerLinkState.Direct)
            {
                var (p0, p1) = DirectSegment(pi);
                b.DrawLine(p0, p1, color.WithAlpha((byte)70), 5f);
                b.DrawLine(p0, p1, color, 1.5f);
                Label(b, "DIRECT", (p0 + p1) / 2, Direct, Ink);
            }
            else
            {
                Span<Vector2> pts = _relayPts;
                RelayRoute(pi, pts);
                for (int k = 1; k < pts.Length; k++)
                {
                    b.DrawLine(pts[k - 1], pts[k], color.WithAlpha((byte)55), 4f);
                    b.DrawLine(pts[k - 1], pts[k], color, 1.2f);
                }
            }
        }

        // Packets in flight.
        b.Blend = BlendMode.Additive;
        foreach (ref readonly var d in _dots.AsSpan())
        {
            if (!d.Alive) continue;
            var pos = DotPosition(d);
            b.FillCircle(pos, 4.5f, d.Color.WithAlpha((byte)70));
            b.FillCircle(pos, 2f, d.Color);
        }
        b.Blend = BlendMode.Alpha;

        // Master server.
        var mr = new Rect(MasterPos.X - 46, MasterPos.Y - 16, 92, 32);
        b.FillRect(mr, PanelHi);
        b.DrawRect(mr, Cyan);
        for (int i = 0; i < 3; i++) b.FillRect(new Rect(mr.X + 6, mr.Y + 6 + i * 7, 10, 3), i == (int)(time * 4) % 3 ? Cyan : Line);
        b.DrawString("MASTER", new Vector2(mr.X + 24, mr.Y + 1), Text);
        var s = _master.Stats;
        b.DrawString(T("relay ").T((int)Math.Min(9999, s.RelayedPackets)).Flush(), new Vector2(mr.X + 22, mr.Y + 15), s.RelaySessions > 0 ? Relay : Muted);

        // NAT boxes and peers.
        for (int i = 0; i < 3; i++)
        {
            var p = _players[i];
            var np = NatPos(i);
            var nr = new Rect(np.X - 40, np.Y - 9, 80, 18);
            bool sym = p.Nat == NatBehavior.Symmetric;
            b.FillRect(nr, Ink);
            b.DrawRect(nr, sym ? Relay : Muted);
            b.DrawString(sym ? "SYM NAT" : "CONE NAT", new Vector2(nr.X + (sym ? 12 : 8), nr.Y + 1), sym ? Relay : Muted);
            int mappings = p.NatTransport.MappingCount;
            if (sym && mappings > 1) b.DrawString(T("x").T(mappings).Flush(), new Vector2(nr.Right + 3, nr.Y + 1), Relay);

            b.FillCircle(p.Pos, 15, p.Color.WithAlpha((byte)50));
            b.FillCircle(p.Pos, 11, p.Color);
            b.FillCircle(p.Pos, 4, Ink);
            b.DrawString(p.Name, new Vector2(p.Pos.X - 12, p.Pos.Y + 15), Text);
            bool host = _players[0].Client.CurrentLobby?.HostSessionId == p.Client.SessionId && p.Client.SessionId != 0;
            if (host) Crown(b, p.Pos + new Vector2(0, -21));
            bool secure = i == 0 ? _players[0].Server?.Connections.Any(c => c.IsEncrypted) == true : p.Game?.Connection?.IsEncrypted == true;
            if (secure) Padlock(b, p.Pos + new Vector2(17, -14), Direct);
        }

        // Legend.
        float ly = r.Bottom - 17;
        LegendItem(b, r.X + 8, ly, Direct, "direct");
        LegendItem(b, r.X + 84, ly, Relay, "relay");
        LegendItem(b, r.X + 150, ly, Amber, "punching");
        LegendItem(b, r.X + 240, ly, Cyan, "lobby");
        Padlock(b, new Vector2(r.X + 314, ly + 8), Direct);
        b.DrawString("aes", new Vector2(r.X + 324, ly), Muted);
    }

    private static PeerLinkState Worst(PeerLinkState a, PeerLinkState b)
    {
        int Rank(PeerLinkState s) => s switch { PeerLinkState.Direct => 0, PeerLinkState.Relayed => 1, PeerLinkState.Punching => 2, _ => 3 };
        return Rank(a) >= Rank(b) ? a : b;
    }

    private (Vector2, Vector2) DirectSegment(int pi)
    {
        var (a, c) = Pairs[pi];
        var pa = _players[a].Pos; var pc = _players[c].Pos;
        var dir = Vector2.Normalize(pc - pa);
        return (pa + dir * 16, pc - dir * 16);
    }

    /// <summary>Relay route of a pair: peer, into the master on its side, out on the other side, peer.</summary>
    private void RelayRoute(int pi, Span<Vector2> pts)
    {
        var (a, c) = Pairs[pi];
        float lane = pi == 1 ? -6 : 8; // two relays share Cyd's side: give each its own lane
        pts[0] = _players[a].Pos + new Vector2(a == 0 ? -8 : 10, -13);
        pts[1] = MasterPos + (a == 0 ? new Vector2(-46, lane) : new Vector2(10, 16));
        pts[2] = MasterPos + new Vector2(46, lane);
        pts[3] = _players[c].Pos + new Vector2(pi == 1 ? 6 : -4, -14);
    }

    private static Vector2 AlongPolyline(ReadOnlySpan<Vector2> pts, float t)
    {
        float total = 0;
        for (int i = 1; i < pts.Length; i++) total += Vector2.Distance(pts[i - 1], pts[i]);
        float target = t * total;
        for (int i = 1; i < pts.Length; i++)
        {
            float seg = Vector2.Distance(pts[i - 1], pts[i]);
            if (target <= seg || i == pts.Length - 1) return Vector2.Lerp(pts[i - 1], pts[i], seg <= 0 ? 0 : Math.Clamp(target / seg, 0, 1));
            target -= seg;
        }
        return pts[^1];
    }

    private Vector2 DotPosition(in Dot d)
    {
        var link = LinkBetween(Pairs[d.Path].A, Pairs[d.Path].B);
        float t = d.Reverse ? 1 - d.T : d.T;
        if (link?.State == PeerLinkState.Relayed)
        {
            Span<Vector2> pts = stackalloc Vector2[4];
            RelayRoute(d.Path, pts);
            return AlongPolyline(pts, t);
        }
        var (q0, q1) = DirectSegment(d.Path);
        return Vector2.Lerp(q0, q1, t);
    }

    private void DrawLobby(SpriteBatch b, Rect r)
    {
        var lobby = _players[0].Client.CurrentLobby;
        PanelFrame(b, r, "LOBBY", Amber, lobby is null ? "" : lobby.State == LobbyState.InGame ? "IN GAME" : "OPEN");
        float x = r.X + 8, y = r.Y + 21;
        if (lobby is null)
        {
            b.DrawString("waiting for host...", new Vector2(x, y), Muted);
            return;
        }
        b.DrawString(lobby.Name, new Vector2(x, y), Text);
        b.DrawString(T(lobby.GameMode).T("/").T(lobby.Region).T(" ").T(lobby.Members.Count).T("/").T(lobby.MaxPlayers).Flush(),
            new Vector2(r.Right - 8 - _lastLen * 8, y), Cyan);
        y += 18;
        foreach (var mbr in lobby.Members)
        {
            bool host = mbr.SessionId == lobby.HostSessionId;
            if (host) Crown(b, new Vector2(x + 4, y + 9));
            else b.FillCircle(new Vector2(x + 4, y + 9), 2.5f, Muted);
            b.DrawString(mbr.Name, new Vector2(x + 14, y), Text);
            b.DrawString(T(mbr.Rating).Flush(), new Vector2(x + 52, y), Muted);
            var tag = host ? "HOST" : mbr.Ready ? "READY" : "...";
            var tc = host ? Amber : mbr.Ready ? Direct : Muted;
            var tr = new Rect(r.Right - 8 - 52, y + 1, 52, 15);
            b.FillRect(tr, tc.WithAlpha((byte)30));
            b.DrawRect(tr, tc * 0.8f);
            b.DrawString(tag, new Vector2(tr.X + (52 - tag.Length * 8) / 2f, y), tc);
            y += 16;
        }
        y = r.Bottom - 2 - 16 * Math.Max(1, _chat.Count);
        b.FillRect(new Rect(r.X + 4, y - 2, r.Width - 8, 1), Line);
        foreach (var c in _chat)
        {
            int colon = c.IndexOf(':');
            b.DrawString(c.AsSpan(0, colon + 1), new Vector2(x, y), Cyan);
            var rest = c.AsSpan(colon + 1);
            if (rest.Length > 24) rest = rest[..24];
            b.DrawString(rest, new Vector2(x + (colon + 1) * 8, y), Text);
            y += 16;
        }
    }

    private void DrawQuickMatch(SpriteBatch b, Rect r)
    {
        PanelFrame(b, r, "QUICK-MATCH", Cyan, "ELO");
        float ax = r.X + 40, aw = r.Width - 48;
        const float lo = 1000, hi = 1900;
        float Px(float rating) => ax + (Math.Clamp(rating, lo, hi) - lo) / (hi - lo) * aw;
        float y = r.Y + 24;
        // axis ticks
        for (int v = 1000; v <= 1900; v += 300)
        {
            float px = Px(v);
            b.FillRect(new Rect(px, r.Y + 21, 1, 4 * 14 + 2), Line);
        }
        for (int i = 0; i < _bots.Length; i++)
        {
            var bot = _bots[i];
            float rowY = y + i * 14;
            b.DrawString(bot.Name, new Vector2(r.X + 8, rowY - 5), Text);
            float cx = Px(bot.Rating);
            if (bot.Match is not null)
            {
                var col = bot.LinkState == PeerLinkState.Direct ? Direct : bot.LinkState == PeerLinkState.Relayed ? Relay : Amber;
                b.FillCircle(new Vector2(cx, rowY + 3), 4, col);
            }
            else if (bot.QueuedAt >= 0)
            {
                double waited = _time - bot.QueuedAt;
                float w = (float)Math.Min(_mm.MaxWindow, _mm.InitialWindow + _mm.WidenPerSecond * waited);
                float x0 = Px(bot.Rating - w), x1 = Px(bot.Rating + w);
                b.FillRect(new Rect(x0, rowY, x1 - x0, 7), Cyan.WithAlpha((byte)45));
                b.DrawRect(new Rect(x0, rowY, x1 - x0, 7), Cyan.WithAlpha((byte)140));
                b.FillCircle(new Vector2(cx, rowY + 3), 3.5f, Cyan);
            }
            else b.FillCircle(new Vector2(cx, rowY + 3), 3, Muted);
        }
        // matched pairs: connect their dots
        for (int i = 0; i < _bots.Length; i++)
            for (int j = i + 1; j < _bots.Length; j++)
                if (_bots[i].Match is { } mi && _bots[j].Match is { } mj && mi.MatchId == mj.MatchId)
                    b.DrawLine(new Vector2(Px(_bots[i].Rating), y + i * 14 + 3), new Vector2(Px(_bots[j].Rating), y + j * 14 + 3), Direct, 1.5f);
        b.DrawString(T("1000").Flush(), new Vector2(ax - 4, r.Bottom - 17), Muted);
        b.DrawString(T("1900").Flush(), new Vector2(ax + aw - 28, r.Bottom - 17), Muted);
        int queued = _bots.Count(x => x.QueuedAt >= 0 && x.Match is null);
        b.DrawString(T("queue ").T(queued).Flush(), new Vector2(ax + aw / 2 - 28, r.Bottom - 17), queued > 0 ? Cyan : Muted);
    }

    private void DrawSecurity(SpriteBatch b, Rect r)
    {
        var server = _players[0].Server;
        var st = server?.SecurityStats ?? default;
        long sealedTotal = st.PacketsSealed;
        for (int i = 1; i < 3; i++) if (_players[i].Game is { } g) sealedTotal += g.SecurityStats.PacketsSealed;
        PanelFrame(b, r, "ENCRYPTED SESSION", Direct, "ECDH P-256 + AES-GCM");
        float x = r.X + 8, y = r.Y + 21;
        Counter(b, x, y, "sealed", sealedTotal, Text);
        Counter(b, x + 128, y, "opened", st.PacketsOpened, Direct);
        Counter(b, x, y + 18, "tampered", st.PacketsRejected, st.PacketsRejected > 0 ? Danger : Muted);
        Counter(b, x + 128, y + 18, "replays", st.PacketsReplayed, st.PacketsReplayed > 0 ? Danger : Muted);
        var tap = _players[1].Tap;
        b.DrawString(_attack ? "attacker: " : "attacker: off", new Vector2(x, y + 38), _attack ? Danger : Muted);
        if (_attack && tap is not null)
            b.DrawString(T("+").T(tap.Tampered).T(" flip +").T(tap.Replayed).T(" replay").Flush(), new Vector2(x + 80, y + 38), Muted);

        // event log
        float lx = r.X + 268;
        b.FillRect(new Rect(lx - 8, r.Y + 22, 1, r.Height - 26), Line);
        for (int i = 0; i < _log.Count; i++)
        {
            var (text, color) = _log[i];
            var span = text.AsSpan();
            if (span.Length > 42) span = span[..42];
            float fade = 0.55f + 0.45f * (i + 1) / _log.Count;
            b.DrawString(span, new Vector2(lx, r.Y + 20 + i * 15), color * fade);
        }
    }

    private void Counter(SpriteBatch b, float x, float y, string label, long value, Color valueColor)
    {
        b.DrawString(label, new Vector2(x, y), Muted);
        var v = T((int)Math.Min(int.MaxValue, value)).Flush();
        b.DrawString(v, new Vector2(x + 120 - v.Length * 8 - 8, y), valueColor);
    }

    private static void LegendItem(SpriteBatch b, float x, float y, Color c, string label)
    {
        b.FillRect(new Rect(x, y + 7, 12, 3), c);
        b.DrawString(label, new Vector2(x + 16, y), Muted);
    }

    private static void Label(SpriteBatch b, string text, Vector2 center, Color color, Color bg)
    {
        float w = text.Length * 8 + 6;
        var rr = new Rect(center.X - w / 2, center.Y - 8, w, 16);
        b.FillRect(rr, bg.WithAlpha((byte)220));
        b.DrawString(text, new Vector2(rr.X + 3, rr.Y - 1), color);
    }

    private static void Dashed(SpriteBatch b, Vector2 a, Vector2 c, Color color, float dash, float phase)
    {
        float len = Vector2.Distance(a, c);
        if (len < 1) return;
        var dir = (c - a) / len;
        float start = -(phase % (dash * 2));
        for (float s = start; s < len; s += dash * 2)
        {
            float s0 = MathF.Max(0, s), s1 = MathF.Min(len, s + dash);
            if (s1 > s0) b.DrawLine(a + dir * s0, a + dir * s1, color, 1.2f);
        }
    }

    private static void Crown(SpriteBatch b, Vector2 c)
    {
        b.FillTriangle(c + new Vector2(-6, 3), c + new Vector2(-4, -4), c + new Vector2(-1, 3), Amber);
        b.FillTriangle(c + new Vector2(-3, 3), c + new Vector2(0, -5), c + new Vector2(3, 3), Amber);
        b.FillTriangle(c + new Vector2(1, 3), c + new Vector2(4, -4), c + new Vector2(6, 3), Amber);
        b.FillRect(new Rect(c.X - 6, c.Y + 2, 12, 3), Amber);
    }

    private static void Padlock(SpriteBatch b, Vector2 c, Color color)
    {
        b.DrawCircle(c + new Vector2(0, -3), 3, color, 1.5f);
        b.FillRect(new Rect(c.X - 4.5f, c.Y - 2, 9, 7), color);
        b.FillRect(new Rect(c.X - 0.5f, c.Y, 1, 3), Ink);
    }

    // Allocation-free text: append into a reused buffer; Flush() returns a span valid until the next append.
    private int _lastLen;
    private OnlineDemo T(string s) { s.AsSpan().CopyTo(_text.AsSpan(_len)); _len += s.Length; return this; }
    private OnlineDemo T(int v) { v.TryFormat(_text.AsSpan(_len), out int n, default, CultureInfo.InvariantCulture); _len += n; return this; }
    private ReadOnlySpan<char> Flush() { var s = _text.AsSpan(0, _len); _lastLen = _len; _len = 0; return s; }
}

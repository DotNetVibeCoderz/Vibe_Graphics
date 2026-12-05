using System.Buffers.Binary;
using System.Security.Cryptography;
using Blitz.Net.Networking;

namespace Blitz.Net.Online;

/// <summary>Configuration of a <see cref="MasterServer"/>.</summary>
public sealed class MasterServerOptions
{
    /// <summary>Shown to clients in the welcome message.</summary>
    public string Name { get; init; } = "Blitz.Net Master";
    /// <summary>Concurrent client connections.</summary>
    public int MaxClients { get; init; } = 1024;
    /// <summary>Clients that send no application heartbeat for this long are dropped.</summary>
    public double HeartbeatTimeout { get; init; } = 15;
    /// <summary>Transport-level silence timeout.</summary>
    public double ConnectionTimeout { get; init; } = 10;
    /// <summary>Relay sessions with no traffic for this long are closed.</summary>
    public double RelayIdleTimeout { get; init; } = 120;
    /// <summary>Per relay session bandwidth cap in bytes per second (0 = unlimited). Protects the server from abuse.</summary>
    public int RelayBytesPerSecond { get; init; } = 256 * 1024;
    /// <summary>When true (default) the host can only start once every other member is ready.</summary>
    public bool RequireAllReady { get; init; } = true;
    /// <summary>Upper bound on lobbies.</summary>
    public int MaxLobbies { get; init; } = 4096;
    /// <summary>Optional transport encryption for lobby traffic (relay traffic is end-to-end and untouched).</summary>
    public NetSecurity? Security { get; init; }
    /// <summary>Quick-match tuning.</summary>
    public MatchmakerOptions Matchmaking { get; init; } = new();
    /// <summary>Elo K-factor.</summary>
    public double RatingK { get; init; } = 32;
}

/// <summary>Counters exposed by <see cref="MasterServer"/>.</summary>
public readonly record struct MasterServerStats(
    int Clients, int Lobbies, int OpenLobbies, int QueuedTickets, int RelaySessions, long RelayedPackets, long RelayedBytes,
    long RelayDropped, long MatchesStarted, long QuickMatchesMade, long MessagesReceived);

/// <summary>
/// The rendezvous, relay, lobby and quick-match server. Embed it (tests, the gallery demo, a listen server) or run the
/// <c>Blitz.Net.MasterServer</c> console app. One UDP socket carries three kinds of traffic: lobby protocol messages
/// over a <see cref="NetServer"/> reliable channel, relay envelopes that are forwarded between paired peers, and nothing
/// else (punch packets go peer to peer). Single-threaded: call <see cref="Update"/> regularly.
/// </summary>
public sealed class MasterServer : IDisposable
{
    private sealed class Session
    {
        public required NetConnection Connection;
        public uint Id;
        public string PlayerId = "", Name = "";
        public int Rating = EloRating.Default;
        public WireEndpoint Public, Private;
        public Lobby? Lobby;
        public bool Ready, Welcomed;
        public double LastHeartbeat;
    }

    private sealed class Lobby
    {
        public uint Id;
        public string Name = "", Mode = "", Region = "";
        public int Max;
        public bool Public;
        public LobbyState State;
        public Session Host = null!;
        public readonly List<Session> Members = [];
        public readonly Dictionary<string, string> Data = [];
        public bool QuickMatch;
    }

    private sealed class Relay
    {
        public NetAddress A, B;
        public uint SessionA, SessionB;
        public double LastActivity, BudgetTime;
        public long Budget;
    }

    private sealed class Match
    {
        public uint Id;
        public readonly List<(uint Session, string PlayerId)> Players = [];
        public bool Reported;
    }

    private readonly ITransport _raw;
    private readonly IEndpointCodec _codec;
    private readonly RelayDemux _demux;
    private readonly NetServer _server;
    private readonly Action<string> _log;
    private readonly Dictionary<NetConnection, Session> _sessions = [];
    private readonly Dictionary<uint, Session> _byId = [];
    private readonly Dictionary<uint, Lobby> _lobbies = [];
    private readonly Dictionary<uint, Relay> _relays = [];
    private readonly Dictionary<uint, Match> _matches = [];
    private readonly Dictionary<string, int> _ratings = new(StringComparer.Ordinal);
    private readonly Matchmaker _matchmaker;
    private readonly byte[] _out = new byte[1400];
    private uint _nextSession, _nextLobby, _nextMatch;
    private double _now, _lastMatchmake, _lastQueueStatus, _lastSweep;
    private long _matchesStarted, _quickMatches, _messages;

    /// <param name="transport">The server socket (or a loopback endpoint).</param>
    /// <param name="codec">Encodes client addresses for introductions.</param>
    /// <param name="options">Tuning.</param>
    /// <param name="log">Log sink (default: none).</param>
    public MasterServer(ITransport transport, IEndpointCodec codec, MasterServerOptions? options = null, Action<string>? log = null)
    {
        _raw = transport ?? throw new ArgumentNullException(nameof(transport));
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        Options = options ?? new MasterServerOptions();
        _log = log ?? (_ => { });
        _matchmaker = new Matchmaker(Options.Matchmaking);
        _demux = new RelayDemux(this, transport);
        _server = new NetServer(_demux, new NetConfig
        {
            ProtocolId = OnlineProtocol.NetProtocolId,
            MaxClients = Options.MaxClients,
            TimeoutSeconds = Options.ConnectionTimeout,
            Security = Options.Security,
            KeepAliveInterval = 0.25,
        }, ownsTransport: false);
        _server.ClientConnected += OnConnected;
        _server.ClientDisconnected += OnDisconnected;
        _server.MessageReceived += OnMessage;
    }

    public MasterServerOptions Options { get; }

    /// <summary>The underlying lobby server.</summary>
    public NetServer Net => _server;

    /// <summary>Raised for notable events (connects, lobbies, matches) - handy for dashboards.</summary>
    public event Action<string>? Event;

    public MasterServerStats Stats => new(
        _sessions.Count, _lobbies.Count, _lobbies.Values.Count(l => l.State == LobbyState.Open), _matchmaker.Tickets.Count,
        _relays.Count, _demux.RelayedPackets, _demux.RelayedBytes, _demux.Dropped, _matchesStarted, _quickMatches, _messages);

    /// <summary>Known rating for a player id (default if unknown).</summary>
    public int GetRating(string playerId) => _ratings.GetValueOrDefault(playerId, EloRating.Default);

    /// <summary>Seeds or overrides a rating (e.g. loaded from your database).</summary>
    public void SetRating(string playerId, int rating) => _ratings[playerId] = rating;

    /// <summary>Snapshot of all ratings (persist it if you need ratings to survive restarts).</summary>
    public IReadOnlyDictionary<string, int> Ratings => _ratings;

    /// <summary>Pumps the network, runs matchmaking and expires stale sessions.</summary>
    public void Update(double now)
    {
        _now = now;
        _server.Update(now);
        if (now - _lastMatchmake >= 0.25)
        {
            _lastMatchmake = now;
            foreach (var group in _matchmaker.FormMatches(now)) StartQuickMatch(group);
        }
        if (now - _lastQueueStatus >= 1)
        {
            _lastQueueStatus = now;
            foreach (var t in _matchmaker.Tickets)
                if (_byId.TryGetValue(t.SessionId, out var s)) SendQuickStatus(s, t, true);
        }
        if (now - _lastSweep >= 1)
        {
            _lastSweep = now;
            foreach (var s in _sessions.Values.ToList())
                if (now - s.LastHeartbeat > Options.HeartbeatTimeout) { _log($"session {s.Id} heartbeat timeout"); s.Connection.Disconnect(); }
            foreach (var (id, r) in _relays.ToList())
                if (now - r.LastActivity > Options.RelayIdleTimeout) _relays.Remove(id);
        }
        _server.Update(now); // flush replies queued above
    }

    // ------------------------------------------------------------------ connections

    private void OnConnected(NetConnection c)
    {
        var s = new Session { Connection = c, Id = ++_nextSession, Public = _codec.Encode(c.Address), LastHeartbeat = _now };
        _sessions[c] = s;
        _byId[s.Id] = s;
    }

    private void OnDisconnected(NetConnection c, DisconnectReason reason)
    {
        if (!_sessions.Remove(c, out var s)) return;
        _byId.Remove(s.Id);
        _matchmaker.Remove(s.Id);
        if (s.Lobby is not null) LeaveLobby(s, notify: false);
        foreach (var (id, r) in _relays.ToList())
            if (r.SessionA == s.Id || r.SessionB == s.Id) _relays.Remove(id);
        Raise($"{(s.Name.Length > 0 ? s.Name : "session " + s.Id)} left ({reason})");
    }

    private void Raise(string message)
    {
        _log(message);
        Event?.Invoke(message);
    }

    // ------------------------------------------------------------------ messages

    private void OnMessage(NetConnection c, ReadOnlySpan<byte> msg, NetDelivery delivery)
    {
        if (!_sessions.TryGetValue(c, out var s) || msg.Length == 0) return;
        _messages++;
        var r = new BitReader(msg);
        byte type = r.ReadByte();
        if (!s.Welcomed && type != OnlineProtocol.Hello) return;
        switch (type)
        {
            case OnlineProtocol.Hello:
            {
                byte version = r.ReadByte();
                string playerId = OnlineProtocol.Clamp(r.ReadString(), 64);
                string name = OnlineProtocol.Clamp(r.ReadString(), OnlineProtocol.MaxName);
                var priv = WireEndpoint.Read(ref r);
                if (r.Overflowed || version != OnlineProtocol.Version) { SendError(s, OnlineError.InvalidRequest, "protocol version mismatch"); return; }
                s.PlayerId = playerId.Length > 0 ? playerId : "guest-" + s.Id;
                s.Name = name.Length > 0 ? name : "Player " + s.Id;
                s.Private = priv;
                s.Rating = GetRating(s.PlayerId);
                s.Welcomed = true;
                s.LastHeartbeat = _now;
                var w = Begin(OnlineProtocol.Welcome);
                w.WriteVarUInt(s.Id);
                w.WriteVarInt(s.Rating);
                w.WriteString(Options.Name);
                s.Public.Write(ref w);
                Send(s, ref w);
                Raise($"{s.Name} connected from {s.Public}");
                return;
            }
            case OnlineProtocol.Heartbeat:
            {
                s.LastHeartbeat = _now;
                double clientTime = r.ReadDouble();
                var w = Begin(OnlineProtocol.HeartbeatAck);
                w.WriteDouble(clientTime);
                w.WriteVarUInt((ulong)_sessions.Count);
                w.WriteVarUInt((ulong)_lobbies.Count);
                Send(s, ref w);
                return;
            }
            case OnlineProtocol.CreateLobby:
            {
                string name = OnlineProtocol.Clamp(r.ReadString(), OnlineProtocol.MaxName);
                string mode = OnlineProtocol.Clamp(r.ReadString(), OnlineProtocol.MaxName);
                string region = OnlineProtocol.Clamp(r.ReadString(), OnlineProtocol.MaxName);
                int max = r.ReadByte();
                bool pub = r.ReadBool();
                var data = OnlineProtocol.ReadData(ref r);
                if (r.Overflowed || max < 1 || max > OnlineProtocol.MaxPlayers) { SendError(s, OnlineError.InvalidRequest, "bad lobby options"); return; }
                if (s.Lobby is not null) { SendError(s, OnlineError.AlreadyInLobby, "leave your lobby first"); return; }
                if (_lobbies.Count >= Options.MaxLobbies) { SendError(s, OnlineError.InvalidRequest, "server lobby limit reached"); return; }
                _matchmaker.Remove(s.Id);
                var lobby = new Lobby { Id = ++_nextLobby, Name = name.Length > 0 ? name : s.Name + "'s lobby", Mode = mode, Region = region, Max = max, Public = pub, Host = s };
                foreach (var (k, v) in data) lobby.Data[k] = v;
                _lobbies[lobby.Id] = lobby;
                AddMember(lobby, s);
                Raise($"{s.Name} created lobby '{lobby.Name}' (#{lobby.Id}, {mode}, {region})");
                return;
            }
            case OnlineProtocol.ListLobbies:
            {
                var filter = OnlineProtocol.ReadFilter(ref r);
                if (r.Overflowed) { SendError(s, OnlineError.InvalidRequest, "bad filter"); return; }
                SendLobbyList(s, filter);
                return;
            }
            case OnlineProtocol.JoinLobby:
            {
                uint id = (uint)r.ReadVarUInt();
                if (s.Lobby is not null) { SendError(s, OnlineError.AlreadyInLobby, "leave your lobby first"); return; }
                if (!_lobbies.TryGetValue(id, out var lobby)) { SendError(s, OnlineError.LobbyNotFound, "no such lobby"); return; }
                if (lobby.State != LobbyState.Open) { SendError(s, OnlineError.LobbyInGame, "game already started"); return; }
                if (lobby.Members.Count >= lobby.Max) { SendError(s, OnlineError.LobbyFull, "lobby is full"); return; }
                _matchmaker.Remove(s.Id);
                AddMember(lobby, s);
                Raise($"{s.Name} joined '{lobby.Name}' ({lobby.Members.Count}/{lobby.Max})");
                return;
            }
            case OnlineProtocol.LeaveLobby:
                if (s.Lobby is null) { SendError(s, OnlineError.NotInLobby, "not in a lobby"); return; }
                LeaveLobby(s, notify: true);
                return;
            case OnlineProtocol.Chat:
            {
                string text = OnlineProtocol.Clamp(r.ReadString(), OnlineProtocol.MaxText);
                if (s.Lobby is not { } lobby) { SendError(s, OnlineError.NotInLobby, "not in a lobby"); return; }
                foreach (var m in lobby.Members)
                {
                    var w = Begin(OnlineProtocol.ChatMessage);
                    w.WriteVarUInt(lobby.Id);
                    w.WriteVarUInt(s.Id);
                    w.WriteString(s.Name);
                    w.WriteString(text);
                    Send(m, ref w);
                }
                return;
            }
            case OnlineProtocol.SetReady:
            {
                bool ready = r.ReadBool();
                if (s.Lobby is not { } lobby) { SendError(s, OnlineError.NotInLobby, "not in a lobby"); return; }
                s.Ready = ready;
                BroadcastLobby(lobby);
                return;
            }
            case OnlineProtocol.SetLobbyData:
            {
                var data = OnlineProtocol.ReadData(ref r);
                if (s.Lobby is not { } lobby) { SendError(s, OnlineError.NotInLobby, "not in a lobby"); return; }
                if (lobby.Host != s) { SendError(s, OnlineError.NotHost, "only the host can change lobby data"); return; }
                foreach (var (k, v) in data)
                {
                    if (v.Length == 0) lobby.Data.Remove(k);
                    else if (lobby.Data.Count < OnlineProtocol.MaxPairs || lobby.Data.ContainsKey(k)) lobby.Data[k] = v;
                }
                BroadcastLobby(lobby);
                return;
            }
            case OnlineProtocol.StartGame:
            {
                var topology = (MatchTopology)r.ReadByte();
                WireEndpoint dedicated = default;
                string host = "";
                int port = 0;
                if (topology == MatchTopology.DedicatedServer)
                {
                    dedicated = WireEndpoint.Read(ref r);
                    host = OnlineProtocol.Clamp(r.ReadString(), 255);
                    port = (int)r.ReadVarUInt();
                }
                if (r.Overflowed) { SendError(s, OnlineError.InvalidRequest, "bad start request"); return; }
                if (s.Lobby is not { } lobby) { SendError(s, OnlineError.NotInLobby, "not in a lobby"); return; }
                if (lobby.Host != s) { SendError(s, OnlineError.NotHost, "only the host can start"); return; }
                if (lobby.State != LobbyState.Open) { SendError(s, OnlineError.LobbyInGame, "already started"); return; }
                if (topology == MatchTopology.PeerToPeer && lobby.Members.Count < 2) { SendError(s, OnlineError.TooFewPlayers, "need at least two players"); return; }
                if (Options.RequireAllReady && lobby.Members.Exists(m => m != lobby.Host && !m.Ready)) { SendError(s, OnlineError.NotAllReady, "not everyone is ready"); return; }
                StartMatch(lobby, topology, dedicated, host, port, quick: false);
                return;
            }
            case OnlineProtocol.QuickMatch:
            {
                string mode = OnlineProtocol.Clamp(r.ReadString(), OnlineProtocol.MaxName);
                string region = OnlineProtocol.Clamp(r.ReadString(), OnlineProtocol.MaxName);
                int size = r.ReadByte();
                if (r.Overflowed || size < 2 || size > OnlineProtocol.MaxPlayers) { SendError(s, OnlineError.InvalidRequest, "bad quick-match request"); return; }
                if (s.Lobby is not null) { SendError(s, OnlineError.AlreadyInLobby, "leave your lobby first"); return; }
                var ticket = new MatchTicket(s.Id, s.Rating, mode, region, size, _now);
                _matchmaker.Add(ticket);
                SendQuickStatus(s, ticket, true);
                Raise($"{s.Name} queued for {mode} (rating {s.Rating})");
                return;
            }
            case OnlineProtocol.CancelQuickMatch:
                if (_matchmaker.Remove(s.Id)) SendQuickStatus(s, null, false);
                return;
            case OnlineProtocol.ReportResult:
            {
                uint matchId = (uint)r.ReadVarUInt();
                ulong n = r.ReadVarUInt();
                if (r.Overflowed || n > OnlineProtocol.MaxPlayers) { SendError(s, OnlineError.InvalidRequest, "bad result"); return; }
                var order = new List<uint>();
                for (ulong i = 0; i < n; i++) order.Add((uint)r.ReadVarUInt());
                if (r.Overflowed) return;
                ApplyResult(s, matchId, order);
                return;
            }
        }
    }

    // ------------------------------------------------------------------ lobbies

    private void AddMember(Lobby lobby, Session s)
    {
        lobby.Members.Add(s);
        s.Lobby = lobby;
        s.Ready = false;
        BroadcastLobby(lobby);
    }

    private void LeaveLobby(Session s, bool notify)
    {
        var lobby = s.Lobby!;
        lobby.Members.Remove(s);
        s.Lobby = null;
        s.Ready = false;
        if (notify)
        {
            var w = Begin(OnlineProtocol.LobbyLeft);
            w.WriteVarUInt(lobby.Id);
            Send(s, ref w);
        }
        if (lobby.Members.Count == 0)
        {
            _lobbies.Remove(lobby.Id);
            Raise($"lobby '{lobby.Name}' closed");
            return;
        }
        if (lobby.Host == s)
        {
            // Host migration: the longest-standing remaining member takes over.
            lobby.Host = lobby.Members[0];
            lobby.Host.Ready = false;
            Raise($"host of '{lobby.Name}' migrated to {lobby.Host.Name}");
        }
        BroadcastLobby(lobby);
    }

    private LobbyInfo Snapshot(Lobby l) => new(l.Id, l.Name, l.Mode, l.Region, l.Max, l.Public, l.State, l.Host.Id,
        l.Members.Select(m => new LobbyMember(m.Id, m.Name, m.Ready, m.Rating)).ToList(), new Dictionary<string, string>(l.Data));

    private void BroadcastLobby(Lobby lobby)
    {
        var info = Snapshot(lobby);
        foreach (var m in lobby.Members)
        {
            var w = Begin(OnlineProtocol.LobbyUpdate);
            OnlineProtocol.WriteLobby(ref w, info);
            Send(m, ref w);
        }
    }

    private void SendLobbyList(Session s, LobbyFilter filter)
    {
        var matches = _lobbies.Values
            .Where(l => l.Public && l.State == LobbyState.Open && !l.QuickMatch && filter.Matches(l.Name, l.Mode, l.Region, l.Max - l.Members.Count, l.Data))
            .OrderByDescending(l => l.Members.Count).ThenBy(l => l.Id)
            .ToList();
        var w = Begin(OnlineProtocol.LobbyList);
        w.WriteVarUInt((ulong)matches.Count);
        w.WriteVarUInt((ulong)filter.Offset);
        // Encode entries into a scratch buffer first so the list never overflows one message.
        Span<byte> scratch = stackalloc byte[1024];
        int budget = s.Connection.MaxMessageSize - 32 - w.BytesWritten;
        var picked = new List<LobbySummary>();
        int used = 0;
        foreach (var l in matches.Skip(filter.Offset).Take(Math.Clamp(filter.MaxResults, 1, 100)))
        {
            var summary = new LobbySummary(l.Id, l.Name, l.Mode, l.Region, l.Members.Count, l.Max, l.Host.Name, l.Data);
            var tw = new BitWriter(scratch);
            OnlineProtocol.WriteSummary(ref tw, summary);
            if (used + tw.BytesWritten > budget) break;
            used += tw.BytesWritten;
            picked.Add(summary);
        }
        w.WriteVarUInt((ulong)picked.Count);
        foreach (var p in picked) OnlineProtocol.WriteSummary(ref w, p);
        Send(s, ref w);
    }

    // ------------------------------------------------------------------ matches

    private void StartQuickMatch(List<MatchTicket> group)
    {
        var sessions = new List<Session>();
        foreach (var t in group) if (_byId.TryGetValue(t.SessionId, out var s) && s.Lobby is null) sessions.Add(s);
        if (sessions.Count < 2) return;
        var lobby = new Lobby
        {
            Id = ++_nextLobby, Name = "Quick match", Mode = group[0].GameMode, Region = group[0].Region, Max = sessions.Count,
            Public = false, Host = sessions[0], QuickMatch = true,
        };
        _lobbies[lobby.Id] = lobby;
        foreach (var s in sessions) { lobby.Members.Add(s); s.Lobby = lobby; s.Ready = true; }
        _quickMatches++;
        Raise($"quick-match: {string.Join(" vs ", sessions.Select(x => $"{x.Name} ({x.Rating})"))}");
        StartMatch(lobby, MatchTopology.PeerToPeer, default, "", 0, quick: true);
    }

    private void StartMatch(Lobby lobby, MatchTopology topology, WireEndpoint dedicated, string host, int port, bool quick)
    {
        lobby.State = LobbyState.InGame;
        var match = new Match { Id = ++_nextMatch };
        foreach (var m in lobby.Members) match.Players.Add((m.Id, m.PlayerId));
        _matches[match.Id] = match;
        _matchesStarted++;
        // Slot 0 = host, then join order.
        var order = new List<Session> { lobby.Host };
        order.AddRange(lobby.Members.Where(m => m != lobby.Host));

        // One relay session and punch token per pair of players.
        int n = order.Count;
        var intro = new PeerIntroduction[n, n];
        if (topology == MatchTopology.PeerToPeer)
        {
            for (int i = 0; i < n; i++)
                for (int j = i + 1; j < n; j++)
                {
                    uint relayId = NewRelayId();
                    ulong token = BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8));
                    _relays[relayId] = new Relay
                    {
                        A = order[i].Connection.Address, B = order[j].Connection.Address, SessionA = order[i].Id, SessionB = order[j].Id,
                        LastActivity = _now, BudgetTime = _now, Budget = Options.RelayBytesPerSecond,
                    };
                    // what i is told about j, and vice versa
                    intro[i, j] = new PeerIntroduction(relayId, token, order[j].Public, order[j].Private, 0);
                    intro[j, i] = new PeerIntroduction(relayId, token, order[i].Public, order[i].Private, 1);
                }
        }
        for (int i = 0; i < n; i++)
        {
            var w = Begin(OnlineProtocol.GameStarting);
            w.WriteVarUInt(match.Id);
            w.WriteVarUInt(lobby.Id);
            w.WriteByte((byte)i);
            w.WriteByte((byte)topology);
            w.WriteString(lobby.Mode);
            w.WriteBool(quick);
            if (topology == MatchTopology.DedicatedServer)
            {
                dedicated.Write(ref w);
                w.WriteString(host);
                w.WriteVarUInt((ulong)port);
                w.WriteVarUInt(0);
            }
            else
            {
                w.WriteVarUInt((ulong)(n - 1));
                for (int j = 0; j < n; j++)
                {
                    if (j == i) continue;
                    w.WriteByte((byte)j);
                    w.WriteVarUInt(order[j].Id);
                    w.WriteString(order[j].Name);
                    w.WriteVarInt(order[j].Rating);
                    OnlineProtocol.WriteIntroduction(ref w, intro[i, j]);
                }
            }
            Send(order[i], ref w);
        }
        BroadcastLobby(lobby);
        Raise($"match #{match.Id} started in '{lobby.Name}' ({n} players, {topology})");
    }

    private uint NewRelayId()
    {
        Span<byte> b = stackalloc byte[4];
        uint id;
        do { RandomNumberGenerator.Fill(b); id = BinaryPrimitives.ReadUInt32LittleEndian(b); } while (id == 0 || _relays.ContainsKey(id));
        return id;
    }

    private void ApplyResult(Session reporter, uint matchId, List<uint> order)
    {
        if (!_matches.TryGetValue(matchId, out var match) || match.Reported) { SendError(reporter, OnlineError.NotInMatch, "unknown or already reported match"); return; }
        if (!match.Players.Exists(p => p.Session == reporter.Id)) { SendError(reporter, OnlineError.NotInMatch, "not a participant"); return; }
        var ranked = order.Select(id => match.Players.FirstOrDefault(p => p.Session == id)).Where(p => p.PlayerId is not null).ToList();
        if (ranked.Count < 2) { SendError(reporter, OnlineError.InvalidRequest, "need at least two ranked players"); return; }
        match.Reported = true;
        // Pairwise Elo: everyone beat everyone ranked below them. K is split so a 4-player game moves ratings about as much as a duel.
        var before = ranked.Select(p => GetRating(p.PlayerId)).ToArray();
        var after = (int[])before.Clone();
        double k = Options.RatingK / (ranked.Count - 1);
        for (int i = 0; i < ranked.Count; i++)
            for (int j = i + 1; j < ranked.Count; j++)
            {
                var (a, b) = EloRating.Update(before[i], before[j], 1, k);
                after[i] += a - before[i];
                after[j] += b - before[j];
            }
        for (int i = 0; i < ranked.Count; i++)
        {
            _ratings[ranked[i].PlayerId] = after[i];
            if (_byId.TryGetValue(ranked[i].Session, out var s))
            {
                s.Rating = after[i];
                var w = Begin(OnlineProtocol.RatingUpdate);
                w.WriteVarUInt(matchId);
                w.WriteVarInt(after[i]);
                w.WriteVarInt(after[i] - before[i]);
                Send(s, ref w);
            }
        }
        Raise($"match #{matchId} result: {string.Join(", ", ranked.Select((p, i) => $"{p.PlayerId} {before[i]}->{after[i]}"))}");
    }

    private void SendQuickStatus(Session s, MatchTicket? t, bool searching)
    {
        var w = Begin(OnlineProtocol.QuickMatchUpdate);
        w.WriteBool(searching);
        w.WriteVarInt(s.Rating);
        w.WriteVarInt(t is null ? 0 : _matchmaker.Window(t, _now));
        w.WriteFloat(t is null ? 0 : (float)(_now - t.EnqueuedAt));
        w.WriteVarUInt((ulong)_matchmaker.Tickets.Count);
        Send(s, ref w);
    }

    private void SendError(Session s, OnlineError code, string message)
    {
        var w = Begin(OnlineProtocol.Error);
        w.WriteByte((byte)code);
        w.WriteString(message);
        Send(s, ref w);
    }

    private BitWriter Begin(byte type)
    {
        var w = new BitWriter(_out);
        w.WriteByte(type);
        return w;
    }

    private static void Send(Session s, ref BitWriter w) => s.Connection.Send(w.WrittenSpan, NetDelivery.ReliableOrdered);

    // ------------------------------------------------------------------ relay

    /// <summary>Handles relay envelopes before the <see cref="NetServer"/> sees the socket.</summary>
    private void OnRelay(Span<byte> packet, NetAddress from)
    {
        if (packet.Length < NatProtocol.RelayHeader || packet[4] != NatProtocol.Relay) { _demux.Dropped++; return; }
        uint id = BinaryPrimitives.ReadUInt32LittleEndian(packet[5..]);
        if (!_relays.TryGetValue(id, out var relay)) { _demux.Dropped++; return; }
        NetAddress to;
        if (from == relay.A) to = relay.B;
        else if (from == relay.B) to = relay.A;
        else { _demux.Dropped++; return; }
        // token bucket
        if (Options.RelayBytesPerSecond > 0)
        {
            relay.Budget = Math.Min(Options.RelayBytesPerSecond, relay.Budget + (long)((_now - relay.BudgetTime) * Options.RelayBytesPerSecond));
            relay.BudgetTime = _now;
            if (relay.Budget < packet.Length) { _demux.Dropped++; return; }
            relay.Budget -= packet.Length;
        }
        relay.LastActivity = _now;
        _raw.Send(to, packet); // same envelope: the receiver identifies the link by relay id
        _demux.RelayedPackets++;
        _demux.RelayedBytes += packet.Length - NatProtocol.RelayHeader;
    }

    public void Dispose()
    {
        foreach (var c in _server.Connections.ToArray()) _server.Disconnect(c);
        _server.Dispose();
    }

    private sealed class RelayDemux(MasterServer owner, ITransport inner) : ITransport
    {
        public long RelayedPackets, RelayedBytes, Dropped;
        public NetAddress LocalAddress => inner.LocalAddress;
        public int MaxPacketSize => inner.MaxPacketSize;
        public void Send(NetAddress to, ReadOnlySpan<byte> payload) => inner.Send(to, payload);
        public bool TryReceive(Span<byte> buffer, out int length, out NetAddress from)
        {
            while (inner.TryReceive(buffer, out length, out from))
            {
                if (NatProtocol.IsControl(buffer[..length])) { owner.OnRelay(buffer[..length], from); continue; }
                return true;
            }
            return false;
        }
        public void Dispose() { }
    }
}

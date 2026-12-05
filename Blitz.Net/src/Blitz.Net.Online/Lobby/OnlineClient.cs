using Blitz.Net.Networking;

namespace Blitz.Net.Online;

/// <summary>Configuration of an <see cref="OnlineClient"/>.</summary>
public sealed class OnlineClientOptions
{
    /// <summary>Stable account id (ratings are keyed by it). Empty = guest.</summary>
    public string PlayerId { get; init; } = "";
    /// <summary>Display name.</summary>
    public string DisplayName { get; init; } = "Player";
    /// <summary>Application heartbeat interval.</summary>
    public double HeartbeatInterval { get; init; } = 2;
    /// <summary>Encryption for the lobby connection (pin the master server's key here).</summary>
    public NetSecurity? Security { get; init; }
    /// <summary>NAT punch tuning.</summary>
    public NatOptions Nat { get; init; } = new();
    /// <summary>Start punching automatically when a peer-to-peer match starts (default true).</summary>
    public bool AutoPunch { get; init; } = true;
}

/// <summary>
/// Client for <see cref="MasterServer"/>: lobbies, chat, ready state, quick-match and match hand-off with NAT
/// punch-through. Wraps your transport in a <see cref="NatTransport"/>; run your game session over
/// <see cref="Transport"/> using the addresses in <see cref="MatchInfo.Peers"/>.
/// </summary>
/// <example>
/// <code>
/// var udp = new UdpTransport();
/// var online = new OnlineClient(udp, new UdpEndpointCodec(udp), udp.Resolve("master.example.com", 27900),
///     new OnlineClientOptions { PlayerId = "steam:123", DisplayName = "Ada" });
/// online.Connect(clock.Seconds);
/// online.MatchStarted += m => StartRollback(online.Transport, m);
/// online.QuickMatch("duel", "eu");
/// // every frame:
/// online.Update(clock.Seconds);
/// </code>
/// </example>
public sealed class OnlineClient : IDisposable
{
    private readonly NetClient _net;
    private readonly byte[] _out = new byte[1200];
    private double _now, _lastHeartbeat;

    public OnlineClient(ITransport transport, IEndpointCodec codec, NetAddress masterServer, OnlineClientOptions? options = null, ulong seed = 0)
    {
        Options = options ?? new OnlineClientOptions();
        Transport = new NatTransport(transport, codec, Options.Nat) { MasterAddress = masterServer };
        MasterAddress = masterServer;
        _net = new NetClient(Transport.ServerChannel, new NetConfig
        {
            ProtocolId = OnlineProtocol.NetProtocolId,
            Security = Options.Security,
            KeepAliveInterval = 0.25,
            TimeoutSeconds = 10,
        }, ownsTransport: false, seed: seed);
        _net.Connected += _ => SendHello();
        _net.Disconnected += r => { CurrentLobby = null; Disconnected?.Invoke(r); };
        _net.MessageReceived += OnMessage;
    }

    public OnlineClientOptions Options { get; }

    /// <summary>The NAT-aware transport: run game sessions over it.</summary>
    public NatTransport Transport { get; }

    /// <summary>The lobby connection.</summary>
    public NetClient Net => _net;

    public NetAddress MasterAddress { get; }

    /// <summary>True after the master server welcomed us.</summary>
    public bool IsReady { get; private set; }
    public uint SessionId { get; private set; }
    public int Rating { get; private set; } = EloRating.Default;
    public string ServerName { get; private set; } = "";
    /// <summary>Our endpoint as the master server sees it (the NAT's public mapping).</summary>
    public WireEndpoint PublicEndpoint { get; private set; }
    /// <summary>The lobby we are in, if any.</summary>
    public LobbyInfo? CurrentLobby { get; private set; }
    /// <summary>Result of the last <see cref="ListLobbies"/>.</summary>
    public IReadOnlyList<LobbySummary> LastLobbyList { get; private set; } = [];
    /// <summary>Total matches for the last search (may exceed the returned page).</summary>
    public int LastLobbyListTotal { get; private set; }
    /// <summary>The last match handed to us.</summary>
    public MatchInfo? CurrentMatch { get; private set; }
    public QuickMatchStatus QuickMatchState { get; private set; }
    /// <summary>Round trip of the last heartbeat (seconds).</summary>
    public double HeartbeatRtt { get; private set; }
    public int OnlinePlayers { get; private set; }
    public int OnlineLobbies { get; private set; }

    public event Action? Welcomed;
    public event Action<DisconnectReason>? Disconnected;
    public event Action<LobbyInfo>? LobbyChanged;
    /// <summary>Raised when we leave a lobby (or are removed).</summary>
    public event Action<uint>? LobbyLeft;
    /// <summary>Raised when the lobby host changes (old host id, new host id).</summary>
    public event Action<uint, uint>? HostMigrated;
    public event Action<IReadOnlyList<LobbySummary>>? LobbyListReceived;
    /// <summary>(sender session, sender name, text)</summary>
    public event Action<uint, string, string>? ChatReceived;
    public event Action<MatchInfo>? MatchStarted;
    public event Action<QuickMatchStatus>? QuickMatchUpdated;
    /// <summary>(new rating, delta)</summary>
    public event Action<int, int>? RatingChanged;
    public event Action<OnlineError, string>? Error;

    /// <summary>Connects to the master server.</summary>
    public void Connect(double now) => _net.Connect(MasterAddress, now);

    /// <summary>Pumps the lobby connection, NAT punching and heartbeats. Call every frame.</summary>
    public void Update(double now)
    {
        _now = now;
        Transport.Update(now);
        if (IsReady && now - _lastHeartbeat >= Options.HeartbeatInterval)
        {
            _lastHeartbeat = now;
            var w = Begin(OnlineProtocol.Heartbeat);
            w.WriteDouble(now);
            Send(ref w);
        }
        _net.Update(now);
    }

    public void Disconnect() { _net.Disconnect(); IsReady = false; }

    // ------------------------------------------------------------------ requests

    public void CreateLobby(LobbyCreateOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var w = Begin(OnlineProtocol.CreateLobby);
        w.WriteString(OnlineProtocol.Clamp(options.Name, OnlineProtocol.MaxName));
        w.WriteString(OnlineProtocol.Clamp(options.GameMode, OnlineProtocol.MaxName));
        w.WriteString(OnlineProtocol.Clamp(options.Region, OnlineProtocol.MaxName));
        w.WriteByte((byte)Math.Clamp(options.MaxPlayers, 1, OnlineProtocol.MaxPlayers));
        w.WriteBool(options.IsPublic);
        OnlineProtocol.WriteData(ref w, options.Data);
        Send(ref w);
    }

    public void ListLobbies(LobbyFilter? filter = null)
    {
        var w = Begin(OnlineProtocol.ListLobbies);
        OnlineProtocol.WriteFilter(ref w, filter ?? new LobbyFilter());
        Send(ref w);
    }

    public void JoinLobby(uint lobbyId)
    {
        var w = Begin(OnlineProtocol.JoinLobby);
        w.WriteVarUInt(lobbyId);
        Send(ref w);
    }

    public void LeaveLobby() { var w = Begin(OnlineProtocol.LeaveLobby); Send(ref w); }

    public void Chat(string text)
    {
        var w = Begin(OnlineProtocol.Chat);
        w.WriteString(OnlineProtocol.Clamp(text, OnlineProtocol.MaxText));
        Send(ref w);
    }

    public void SetReady(bool ready)
    {
        var w = Begin(OnlineProtocol.SetReady);
        w.WriteBool(ready);
        Send(ref w);
    }

    /// <summary>Host only: sets (or, with an empty value, removes) lobby key/value data.</summary>
    public void SetLobbyData(string key, string value)
    {
        var w = Begin(OnlineProtocol.SetLobbyData);
        OnlineProtocol.WriteData(ref w, new Dictionary<string, string> { [key] = value });
        Send(ref w);
    }

    /// <summary>Host only: starts a peer-to-peer match (every member gets punch-through introductions).</summary>
    public void StartGame()
    {
        var w = Begin(OnlineProtocol.StartGame);
        w.WriteByte((byte)MatchTopology.PeerToPeer);
        Send(ref w);
    }

    /// <summary>Host only: starts a match on a dedicated server reachable at <paramref name="host"/>:<paramref name="port"/>.</summary>
    public void StartGameOnDedicatedServer(string host, int port, WireEndpoint endpoint = default)
    {
        var w = Begin(OnlineProtocol.StartGame);
        w.WriteByte((byte)MatchTopology.DedicatedServer);
        endpoint.Write(ref w);
        w.WriteString(host ?? "");
        w.WriteVarUInt((ulong)port);
        Send(ref w);
    }

    /// <summary>Enters the quick-match queue.</summary>
    public void QuickMatch(string gameMode, string region = "", int playersPerMatch = 2)
    {
        var w = Begin(OnlineProtocol.QuickMatch);
        w.WriteString(OnlineProtocol.Clamp(gameMode, OnlineProtocol.MaxName));
        w.WriteString(OnlineProtocol.Clamp(region, OnlineProtocol.MaxName));
        w.WriteByte((byte)Math.Clamp(playersPerMatch, 2, OnlineProtocol.MaxPlayers));
        Send(ref w);
    }

    public void CancelQuickMatch() { var w = Begin(OnlineProtocol.CancelQuickMatch); Send(ref w); }

    /// <summary>Reports the finishing order (session ids, winner first) of a match; the server updates Elo ratings.</summary>
    public void ReportResult(uint matchId, IReadOnlyList<uint> finishingOrder)
    {
        var w = Begin(OnlineProtocol.ReportResult);
        w.WriteVarUInt(matchId);
        w.WriteVarUInt((ulong)finishingOrder.Count);
        foreach (var id in finishingOrder) w.WriteVarUInt(id);
        Send(ref w);
    }

    // ------------------------------------------------------------------ plumbing

    private void SendHello()
    {
        var w = Begin(OnlineProtocol.Hello);
        w.WriteByte(OnlineProtocol.Version);
        w.WriteString(OnlineProtocol.Clamp(Options.PlayerId, 64));
        w.WriteString(OnlineProtocol.Clamp(Options.DisplayName, OnlineProtocol.MaxName));
        Transport.Codec.LocalEndpoint.Write(ref w);
        Send(ref w);
    }

    private BitWriter Begin(byte type)
    {
        var w = new BitWriter(_out);
        w.WriteByte(type);
        return w;
    }

    private void Send(ref BitWriter w) => _net.Send(w.WrittenSpan, NetDelivery.ReliableOrdered);

    private void OnMessage(NetConnection c, ReadOnlySpan<byte> msg, NetDelivery delivery)
    {
        if (msg.Length == 0) return;
        var r = new BitReader(msg);
        switch (r.ReadByte())
        {
            case OnlineProtocol.Welcome:
                SessionId = (uint)r.ReadVarUInt();
                Rating = (int)r.ReadVarInt();
                ServerName = r.ReadString();
                PublicEndpoint = WireEndpoint.Read(ref r);
                IsReady = true;
                _lastHeartbeat = _now;
                Welcomed?.Invoke();
                break;
            case OnlineProtocol.HeartbeatAck:
                HeartbeatRtt = _now - r.ReadDouble();
                OnlinePlayers = (int)r.ReadVarUInt();
                OnlineLobbies = (int)r.ReadVarUInt();
                break;
            case OnlineProtocol.LobbyUpdate:
            {
                var lobby = OnlineProtocol.ReadLobby(ref r);
                if (lobby is null) break;
                var old = CurrentLobby;
                CurrentLobby = lobby;
                if (old is not null && old.Id == lobby.Id && old.HostSessionId != lobby.HostSessionId)
                    HostMigrated?.Invoke(old.HostSessionId, lobby.HostSessionId);
                LobbyChanged?.Invoke(lobby);
                break;
            }
            case OnlineProtocol.LobbyLeft:
            {
                uint id = (uint)r.ReadVarUInt();
                if (CurrentLobby?.Id == id) CurrentLobby = null;
                LobbyLeft?.Invoke(id);
                break;
            }
            case OnlineProtocol.LobbyList:
            {
                LastLobbyListTotal = (int)r.ReadVarUInt();
                r.ReadVarUInt(); // offset echo
                ulong n = r.ReadVarUInt();
                var list = new List<LobbySummary>();
                for (ulong i = 0; i < n && !r.Overflowed; i++) list.Add(OnlineProtocol.ReadSummary(ref r));
                LastLobbyList = list;
                LobbyListReceived?.Invoke(list);
                break;
            }
            case OnlineProtocol.ChatMessage:
            {
                r.ReadVarUInt();
                uint from = (uint)r.ReadVarUInt();
                string name = r.ReadString();
                string text = r.ReadString();
                ChatReceived?.Invoke(from, name, text);
                break;
            }
            case OnlineProtocol.GameStarting:
                OnGameStarting(ref r);
                break;
            case OnlineProtocol.QuickMatchUpdate:
                QuickMatchState = new QuickMatchStatus(r.ReadBool(), (int)r.ReadVarInt(), (int)r.ReadVarInt(), r.ReadFloat(), (int)r.ReadVarUInt());
                Rating = QuickMatchState.Rating;
                QuickMatchUpdated?.Invoke(QuickMatchState);
                break;
            case OnlineProtocol.RatingUpdate:
            {
                r.ReadVarUInt();
                Rating = (int)r.ReadVarInt();
                int delta = (int)r.ReadVarInt();
                RatingChanged?.Invoke(Rating, delta);
                break;
            }
            case OnlineProtocol.Error:
            {
                var code = (OnlineError)r.ReadByte();
                Error?.Invoke(code, r.ReadString());
                break;
            }
        }
    }

    private void OnGameStarting(ref BitReader r)
    {
        uint matchId = (uint)r.ReadVarUInt();
        uint lobbyId = (uint)r.ReadVarUInt();
        int slot = r.ReadByte();
        var topology = (MatchTopology)r.ReadByte();
        string mode = r.ReadString();
        bool quick = r.ReadBool();
        WireEndpoint dedicated = default;
        string host = "";
        int port = 0;
        var peers = new List<MatchPeer>();
        if (topology == MatchTopology.DedicatedServer)
        {
            dedicated = WireEndpoint.Read(ref r);
            host = r.ReadString();
            port = (int)r.ReadVarUInt();
            r.ReadVarUInt();
        }
        else
        {
            ulong n = r.ReadVarUInt();
            for (ulong i = 0; i < n && !r.Overflowed; i++)
            {
                int ps = r.ReadByte();
                uint sid = (uint)r.ReadVarUInt();
                string name = r.ReadString();
                int rating = (int)r.ReadVarInt();
                var intro = OnlineProtocol.ReadIntroduction(ref r);
                peers.Add(new MatchPeer(ps, sid, name, rating, intro));
            }
        }
        if (r.Overflowed) return;
        QuickMatchState = default;
        var match = new MatchInfo(matchId, lobbyId, slot, topology, mode, peers, dedicated, host, port, quick);
        CurrentMatch = match;
        if (topology == MatchTopology.PeerToPeer && Options.AutoPunch)
            foreach (var p in peers) p.Link = Transport.Introduce(p.Introduction, _now);
        MatchStarted?.Invoke(match);
    }

    public void Dispose()
    {
        _net.Dispose();
        Transport.Dispose();
    }
}

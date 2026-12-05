using Blitz.Net.Networking;

namespace Blitz.Net.Online;

/// <summary>What the master server tells a client about one peer it should connect to.</summary>
/// <param name="RelayId">Relay session id on the master server (0 = no relay allowed).</param>
/// <param name="PunchToken">Random secret shared by the two peers; punch packets must carry it.</param>
/// <param name="Public">The peer's endpoint as the master server saw it (its NAT's public mapping).</param>
/// <param name="Private">The peer's self-reported LAN endpoint (works when both are behind the same NAT).</param>
/// <param name="Side">0 or 1: which end of the pairing this client is (used to tell the two punch streams apart).</param>
public readonly record struct PeerIntroduction(uint RelayId, ulong PunchToken, WireEndpoint Public, WireEndpoint Private, byte Side);

/// <summary>State of a <see cref="PeerLink"/>.</summary>
public enum PeerLinkState
{
    /// <summary>Sending punch packets to the peer's candidates; game packets to the link are dropped meanwhile.</summary>
    Punching,
    /// <summary>A direct UDP path is confirmed in both directions.</summary>
    Direct,
    /// <summary>Punching timed out; packets go through the master server's relay.</summary>
    Relayed,
    /// <summary>Punching timed out and no relay was available.</summary>
    Failed,
}

/// <summary>A path to one peer through a <see cref="NatTransport"/>. Use <see cref="Address"/> with any game layer.</summary>
public sealed class PeerLink
{
    internal PeerLink(NetAddress address, in PeerIntroduction intro, double now)
    {
        Address = address;
        Introduction = intro;
        StartedAt = now;
        LastAttempt = double.NegativeInfinity;
    }

    /// <summary>
    /// Stable virtual address for this peer on the <see cref="NatTransport"/>. It stays the same when the path switches
    /// from punching to direct or relayed, so <see cref="NetClient"/> and <see cref="RollbackSession{TInput}"/> never notice.
    /// </summary>
    public NetAddress Address { get; }

    /// <summary>What the master server sent.</summary>
    public PeerIntroduction Introduction { get; }

    /// <summary>Current path.</summary>
    public PeerLinkState State { get; internal set; }

    /// <summary>True once the link can carry traffic (direct or relayed).</summary>
    public bool IsReady => State is PeerLinkState.Direct or PeerLinkState.Relayed;

    /// <summary>The confirmed direct address on the inner transport (when <see cref="State"/> is Direct).</summary>
    public NetAddress DirectAddress { get; internal set; }

    /// <summary>When punching started.</summary>
    public double StartedAt { get; }

    /// <summary>When the link left <see cref="PeerLinkState.Punching"/> (NaN while punching).</summary>
    public double ResolvedAt { get; internal set; } = double.NaN;

    /// <summary>Punch rounds sent.</summary>
    public int PunchAttempts { get; internal set; }

    /// <summary>Packets sent and received over this link.</summary>
    public long PacketsSent { get; internal set; }
    public long PacketsReceived { get; internal set; }

    internal double LastAttempt;
    internal NetAddress PublicCandidate, PrivateCandidate, ReflexiveCandidate;

    public override string ToString() => $"PeerLink {Address} {State}";
}

/// <summary>Tunables for <see cref="NatTransport"/>.</summary>
public sealed class NatOptions
{
    /// <summary>Interval between punch rounds.</summary>
    public double PunchInterval { get; init; } = 0.1;
    /// <summary>Give up punching after this long and fall back to the relay.</summary>
    public double PunchTimeout { get; init; } = 2.5;
    /// <summary>Allow relaying through the master server when punching fails.</summary>
    public bool AllowRelay { get; init; } = true;
    /// <summary>Queue capacity (packets) per receive view.</summary>
    public int QueueCapacity { get; init; } = 256;
}

/// <summary>
/// An <see cref="ITransport"/> decorator that adds UDP hole punching with relay fallback, so game layers run over NAT
/// unchanged:
/// <list type="bullet">
/// <item>The master server introduces two peers (<see cref="PeerIntroduction"/>); <see cref="Introduce"/> returns a
/// <see cref="PeerLink"/> whose virtual <see cref="PeerLink.Address"/> you hand to <see cref="NetClient.Connect"/> or
/// <see cref="RollbackSession{TInput}.AddRemotePlayer"/>.</item>
/// <item>Both peers fire punch packets at each other's public and private endpoints at the same time; each NAT sees
/// outbound traffic and opens a mapping, so the other side's packets get in. A punch ack confirms the path.</item>
/// <item>If no ack arrives within <see cref="NatOptions.PunchTimeout"/> (symmetric NATs, strict firewalls), traffic for
/// that peer is wrapped and sent through the master server's relay instead.</item>
/// </list>
/// Traffic from <see cref="MasterAddress"/> is split off into <see cref="ServerChannel"/>, a second
/// <see cref="ITransport"/> view used by the lobby client, so the lobby connection and the game share one socket (and
/// therefore one NAT mapping, which is what makes the master's view of our public endpoint correct).
/// Single-threaded like the rest of the module: call <see cref="Update"/> from the game loop.
/// </summary>
public sealed class NatTransport : ITransport
{
    private readonly ITransport _inner;
    private readonly IEndpointCodec _codec;
    private readonly NatOptions _options;
    private readonly bool _ownsInner;
    private readonly List<PeerLink> _links = [];
    private readonly Dictionary<NetAddress, PeerLink> _byDirect = [];
    private readonly Dictionary<uint, PeerLink> _byRelay = [];
    private readonly Dictionary<ulong, PeerLink> _byToken = [];
    private readonly PacketQueue _gameQueue, _serverQueue;
    private readonly byte[] _rx, _tx;
    private readonly ServerView _serverView;
    private bool _pumping;

    public NatTransport(ITransport inner, IEndpointCodec codec, NatOptions? options = null, bool ownsInner = true)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _codec = codec ?? throw new ArgumentNullException(nameof(codec));
        _options = options ?? new NatOptions();
        _ownsInner = ownsInner;
        _rx = new byte[Math.Max(2048, inner.MaxPacketSize)];
        _tx = new byte[inner.MaxPacketSize];
        _gameQueue = new PacketQueue(_options.QueueCapacity, inner.MaxPacketSize);
        _serverQueue = new PacketQueue(_options.QueueCapacity, inner.MaxPacketSize);
        _serverView = new ServerView(this);
    }

    /// <summary>The wrapped transport.</summary>
    public ITransport Inner => _inner;

    /// <summary>The endpoint codec of the inner transport.</summary>
    public IEndpointCodec Codec => _codec;

    /// <summary>Address of the master server on the inner transport. Its traffic is routed to <see cref="ServerChannel"/>.</summary>
    public NetAddress MasterAddress { get; set; }

    /// <summary>A transport view that only sees traffic from/to <see cref="MasterAddress"/> (for the lobby <see cref="NetClient"/>).</summary>
    public ITransport ServerChannel => _serverView;

    /// <summary>Links created by <see cref="Introduce"/>.</summary>
    public IReadOnlyList<PeerLink> Links => _links;

    public NetAddress LocalAddress => _inner.LocalAddress;

    /// <summary>Inner MTU minus the relay envelope, so a packet always fits whichever path it takes.</summary>
    public int MaxPacketSize => _inner.MaxPacketSize - NatProtocol.RelayHeader;

    public long PunchPacketsSent { get; private set; }
    public long RelayPacketsSent { get; private set; }
    public long RelayPacketsReceived { get; private set; }
    public long DirectPacketsSent { get; private set; }
    /// <summary>Game packets dropped because their link was still punching or had failed.</summary>
    public long PacketsDroppedWhilePunching { get; private set; }

    /// <summary>Raised when a link leaves the punching state.</summary>
    public event Action<PeerLink>? LinkResolved;

    /// <summary>Starts punching towards a peer and returns its link (idempotent per punch token).</summary>
    public PeerLink Introduce(in PeerIntroduction intro, double now)
    {
        if (_byToken.TryGetValue(intro.PunchToken, out var existing)) return existing;
        var link = new PeerLink(new NetAddress(-(long)(_links.Count + 1)), intro, now)
        {
            PublicCandidate = intro.Public.IsValid ? _codec.Decode(intro.Public) : NetAddress.None,
            PrivateCandidate = intro.Private.IsValid && intro.Private != intro.Public ? _codec.Decode(intro.Private) : NetAddress.None,
        };
        _links.Add(link);
        _byToken[intro.PunchToken] = link;
        if (intro.RelayId != 0) _byRelay[intro.RelayId] = link;
        return link;
    }

    /// <summary>Finds the link behind a virtual address.</summary>
    public PeerLink? GetLink(NetAddress address)
    {
        long i = -address.Value - 1;
        return i >= 0 && i < _links.Count ? _links[(int)i] : null;
    }

    /// <summary>Forgets every link (e.g. when a match ends).</summary>
    public void ClearLinks()
    {
        _links.Clear(); _byDirect.Clear(); _byRelay.Clear(); _byToken.Clear();
    }

    /// <summary>Drives punching: sends punch rounds and resolves timeouts. Call every frame.</summary>
    public void Update(double now)
    {
        Pump();
        Span<byte> punch = stackalloc byte[NatProtocol.PunchSize];
        foreach (var link in _links)
        {
            if (link.State != PeerLinkState.Punching) continue;
            if (now - link.StartedAt > _options.PunchTimeout)
            {
                bool relay = _options.AllowRelay && link.Introduction.RelayId != 0 && MasterAddress.IsValid;
                Resolve(link, relay ? PeerLinkState.Relayed : PeerLinkState.Failed, NetAddress.None, now);
                continue;
            }
            if (now - link.LastAttempt < _options.PunchInterval) continue;
            link.LastAttempt = now;
            link.PunchAttempts++;
            int n = NatProtocol.WritePunch(punch, NatProtocol.Punch, link.Introduction.PunchToken, link.Introduction.Side);
            SendPunch(link.PublicCandidate, punch[..n]);
            SendPunch(link.PrivateCandidate, punch[..n]);
            if (link.ReflexiveCandidate != link.PublicCandidate) SendPunch(link.ReflexiveCandidate, punch[..n]);
        }
    }

    private void SendPunch(NetAddress to, ReadOnlySpan<byte> packet)
    {
        if (!to.IsValid) return;
        _inner.Send(to, packet);
        PunchPacketsSent++;
    }

    private void Resolve(PeerLink link, PeerLinkState state, NetAddress direct, double now)
    {
        link.State = state;
        link.DirectAddress = direct;
        link.ResolvedAt = now;
        if (direct.IsValid) _byDirect[direct] = link;
        LinkResolved?.Invoke(link);
    }

    public void Send(NetAddress to, ReadOnlySpan<byte> payload)
    {
        if (to.Value >= 0) { _inner.Send(to, payload); return; }
        var link = GetLink(to);
        if (link is null) return;
        switch (link.State)
        {
            case PeerLinkState.Direct:
                _inner.Send(link.DirectAddress, payload);
                DirectPacketsSent++;
                link.PacketsSent++;
                break;
            case PeerLinkState.Relayed:
                if (payload.Length > MaxPacketSize) throw new ArgumentException($"Packet of {payload.Length} bytes exceeds MaxPacketSize {MaxPacketSize}.");
                int n = NatProtocol.WriteRelay(_tx, link.Introduction.RelayId, payload);
                _inner.Send(MasterAddress, _tx.AsSpan(0, n));
                RelayPacketsSent++;
                link.PacketsSent++;
                break;
            default:
                PacketsDroppedWhilePunching++;
                break;
        }
    }

    public bool TryReceive(Span<byte> buffer, out int length, out NetAddress from)
    {
        Pump();
        return _gameQueue.TryDequeue(buffer, out length, out from);
    }

    /// <summary>Drains the inner transport into the game and server queues, handling control packets on the way.</summary>
    private void Pump()
    {
        if (_pumping) return;
        _pumping = true;
        try
        {
            while (_inner.TryReceive(_rx, out int len, out var from))
            {
                var p = _rx.AsSpan(0, len);
                if (NatProtocol.IsControl(p)) { OnControl(p, from); continue; }
                if (from == MasterAddress && MasterAddress.IsValid) { _serverQueue.Enqueue(p, from); continue; }
                if (_byDirect.TryGetValue(from, out var link))
                {
                    link.PacketsReceived++;
                    _gameQueue.Enqueue(p, link.Address);
                    continue;
                }
                _gameQueue.Enqueue(p, from); // e.g. a dedicated server reached directly
            }
        }
        finally { _pumping = false; }
    }

    private void OnControl(ReadOnlySpan<byte> p, NetAddress from)
    {
        byte type = p[4];
        if (type == NatProtocol.Relay)
        {
            if (from != MasterAddress || p.Length < NatProtocol.RelayHeader) return;
            uint relayId = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(p[5..]);
            if (!_byRelay.TryGetValue(relayId, out var rl)) return;
            RelayPacketsReceived++;
            rl.PacketsReceived++;
            _gameQueue.Enqueue(p[NatProtocol.RelayHeader..], rl.Address);
            return;
        }
        if (p.Length < NatProtocol.PunchSize) return;
        ulong token = System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(p[5..]);
        byte side = p[13];
        if (!_byToken.TryGetValue(token, out var link) || side == link.Introduction.Side) return; // our own echo or unknown
        if (type == NatProtocol.Punch)
        {
            // The peer reached us from 'from': answer there, and also punch it (it may be a mapping we were not told about).
            Span<byte> ack = stackalloc byte[NatProtocol.PunchSize];
            int n = NatProtocol.WritePunch(ack, NatProtocol.PunchAck, token, link.Introduction.Side);
            _inner.Send(from, ack[..n]);
            PunchPacketsSent++;
            if (link.State == PeerLinkState.Punching) link.ReflexiveCandidate = from;
            _byDirect.TryAdd(from, link); // recognise this peer's direct packets even if our side ends up relayed
        }
        else if (type == NatProtocol.PunchAck && link.State == PeerLinkState.Punching)
        {
            // Our punch got through and their answer got back: the path works both ways.
            Resolve(link, PeerLinkState.Direct, from, _lastNow(link));
        }
    }

    // Control packets arrive inside Pump without a clock; stamp resolution with the last punch time (close enough
    // for statistics: within one punch interval).
    private static double _lastNow(PeerLink link) => link.LastAttempt;

    public void Dispose()
    {
        if (_ownsInner) _inner.Dispose();
    }

    private sealed class ServerView(NatTransport owner) : ITransport
    {
        public NetAddress LocalAddress => owner._inner.LocalAddress;
        public int MaxPacketSize => owner._inner.MaxPacketSize;
        public void Send(NetAddress to, ReadOnlySpan<byte> payload) => owner._inner.Send(to, payload);
        public bool TryReceive(Span<byte> buffer, out int length, out NetAddress from)
        {
            owner.Pump();
            return owner._serverQueue.TryDequeue(buffer, out length, out from);
        }
        public void Dispose() { }
    }
}

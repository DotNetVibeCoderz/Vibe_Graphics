using Blitz.Net.Networking;

namespace Blitz.Net.Steam;

/// <summary>
/// An <see cref="ITransport"/> over Steam's session-less P2P messages (<c>ISteamNetworkingMessages</c>, part of the
/// SteamNetworkingSockets library). Traffic is routed through Steam Datagram Relay, so players never see each other's
/// IP addresses and NAT traversal is Steam's job. Peers are addressed by SteamID: <see cref="AddressOf"/> turns one
/// into a <see cref="NetAddress"/> for <see cref="RollbackSession{TInput}"/> or <see cref="NetClient"/>.
/// </summary>
/// <example>
/// <code>
/// var transport = new SteamRelayTransport(steam.P2P);
/// var session = new RollbackSession&lt;Input&gt;(game, transport, new RollbackOptions { LocalPlayer = 0 });
/// session.AddRemotePlayer(1, SteamRelayTransport.AddressOf(friendSteamId));
/// // each frame: steam.RunCallbacks(); session.Tick(input);
/// </code>
/// </example>
public sealed class SteamRelayTransport : ITransport
{
    private readonly ISteamP2P _p2p;
    private readonly HashSet<ulong> _allowed = [];

    /// <param name="p2p">Usually <c>platform.P2P</c>.</param>
    /// <param name="channel">Steam channel used for this transport (lets several transports share one user pair).</param>
    /// <param name="sendFlags">Defaults to unreliable, no-delay: the higher layers do their own reliability.</param>
    public SteamRelayTransport(ISteamP2P p2p, int channel = 0, SteamSendFlags sendFlags = SteamSendFlags.UnreliableNoDelay | SteamSendFlags.AutoRestartBrokenSession)
    {
        _p2p = p2p ?? throw new ArgumentNullException(nameof(p2p));
        Channel = channel;
        SendFlags = sendFlags;
        _p2p.SessionRequested += OnSessionRequested;
    }

    /// <summary>Steam channel.</summary>
    public int Channel { get; }

    /// <summary>Flags used for every send.</summary>
    public SteamSendFlags SendFlags { get; set; }

    /// <summary>
    /// Which unknown users may open a session with us. Default: anyone we have already sent to or added with
    /// <see cref="Allow"/>; set <see cref="AcceptAnyone"/> for open lobbies.
    /// </summary>
    public bool AcceptAnyone { get; set; }

    /// <summary>Our SteamID as an address.</summary>
    public NetAddress LocalAddress => AddressOf(_p2p.LocalSteamId);

    /// <summary>Messages up to this size are sent as one unfragmented datagram over the relay.</summary>
    public int MaxPacketSize { get; set; } = 1200;

    public long PacketsSent { get; private set; }
    public long PacketsReceived { get; private set; }
    public long SendFailures { get; private set; }

    /// <summary>Address of a SteamID (the 64-bit id itself; never zero for a valid user).</summary>
    public static NetAddress AddressOf(ulong steamId) => new((long)steamId);

    /// <summary>SteamID of an address.</summary>
    public static ulong SteamIdOf(NetAddress address) => (ulong)address.Value;

    /// <summary>Lets <paramref name="steamId"/> open a session with us (e.g. lobby members).</summary>
    public void Allow(ulong steamId) => _allowed.Add(steamId);

    private void OnSessionRequested(ulong steamId)
    {
        if (AcceptAnyone || _allowed.Contains(steamId)) _p2p.AcceptSession(steamId);
    }

    public void Send(NetAddress to, ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxPacketSize) throw new ArgumentException($"Packet of {payload.Length} bytes exceeds MaxPacketSize {MaxPacketSize}.");
        ulong id = SteamIdOf(to);
        _allowed.Add(id);
        if (_p2p.SendTo(id, payload, SendFlags, Channel)) PacketsSent++;
        else SendFailures++;
    }

    public bool TryReceive(Span<byte> buffer, out int length, out NetAddress from)
    {
        if (_p2p.TryReceive(Channel, buffer, out length, out ulong steamId))
        {
            from = AddressOf(steamId);
            PacketsReceived++;
            return true;
        }
        from = default;
        return false;
    }

    public void Dispose() => _p2p.SessionRequested -= OnSessionRequested;
}

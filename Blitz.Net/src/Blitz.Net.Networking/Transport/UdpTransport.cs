using System.Net;
using System.Net.Sockets;

namespace Blitz.Net.Networking;

/// <summary>
/// Non-blocking UDP transport over <see cref="Socket"/>. Remote endpoints are mapped to <see cref="NetAddress"/> values
/// the first time they are seen (or resolved), after which sends and receives use cached <see cref="SocketAddress"/>
/// instances and the span-based socket APIs, so steady-state traffic does not allocate.
/// </summary>
public sealed class UdpTransport : ITransport
{
    private readonly Socket _socket;
    private readonly Dictionary<SocketAddress, NetAddress> _byAddress = [];
    private readonly Dictionary<NetAddress, (SocketAddress Socket, IPEndPoint EndPoint)> _byId = [];
    private readonly SocketAddress _receiveAddress;
    private long _nextId;

    /// <summary>Binds a UDP socket.</summary>
    /// <param name="port">Local port (0 = any free port, typical for clients).</param>
    /// <param name="bindAddress">Local interface (default: IPv6 any with dual-mode, falling back to IPv4 any).</param>
    public UdpTransport(int port = 0, IPAddress? bindAddress = null)
    {
        bindAddress ??= Socket.OSSupportsIPv6 ? IPAddress.IPv6Any : IPAddress.Any;
        _socket = new Socket(bindAddress.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        if (bindAddress.AddressFamily == AddressFamily.InterNetworkV6) _socket.DualMode = true;
        _socket.Blocking = false;
        _socket.ReceiveBufferSize = 1 << 20;
        _socket.SendBufferSize = 1 << 20;
        if (OperatingSystem.IsWindows())
        {
            // Without this, an ICMP "port unreachable" from one peer makes the next ReceiveFrom throw
            // ConnectionReset on Windows, which would break a server serving many clients.
            const int SioUdpConnReset = -1744830452;
            try { _socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null); } catch (SocketException) { }
        }
        _socket.Bind(new IPEndPoint(bindAddress, port));
        LocalEndPoint = (IPEndPoint)_socket.LocalEndPoint!;
        _receiveAddress = new SocketAddress(_socket.AddressFamily);
    }

    /// <summary>The bound local endpoint (read the port from here when binding to 0).</summary>
    public IPEndPoint LocalEndPoint { get; }

    /// <summary>Always <see cref="NetAddress.None"/>: a socket has no address in its own table.</summary>
    public NetAddress LocalAddress => NetAddress.None;

    public int MaxPacketSize { get; set; } = 1200;

    /// <summary>Maps a remote endpoint to an address usable with <see cref="Send"/>.</summary>
    public NetAddress Resolve(IPEndPoint endPoint)
    {
        ArgumentNullException.ThrowIfNull(endPoint);
        if (_socket.AddressFamily == AddressFamily.InterNetworkV6 && endPoint.AddressFamily == AddressFamily.InterNetwork)
            endPoint = new IPEndPoint(endPoint.Address.MapToIPv6(), endPoint.Port);
        var sa = endPoint.Serialize();
        if (_byAddress.TryGetValue(sa, out var existing)) return existing;
        var id = new NetAddress(++_nextId);
        _byAddress[sa] = id;
        _byId[id] = (sa, endPoint);
        return id;
    }

    /// <summary>Resolves a host name or IP literal and port.</summary>
    public NetAddress Resolve(string host, int port)
    {
        if (!IPAddress.TryParse(host, out var ip))
        {
            var addresses = Dns.GetHostAddresses(host);
            ip = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses[0];
        }
        return Resolve(new IPEndPoint(ip, port));
    }

    /// <summary>Returns the IP endpoint behind an address, if known.</summary>
    public IPEndPoint? GetEndPoint(NetAddress address) => _byId.TryGetValue(address, out var e) ? e.EndPoint : null;

    public void Send(NetAddress to, ReadOnlySpan<byte> payload)
    {
        if (!_byId.TryGetValue(to, out var entry)) return;
        if (payload.Length > MaxPacketSize) throw new ArgumentException($"Packet of {payload.Length} bytes exceeds MaxPacketSize {MaxPacketSize}.");
        try { _socket.SendTo(payload, SocketFlags.None, entry.Socket); }
        catch (SocketException) { /* unreliable transport: drop */ }
    }

    public bool TryReceive(Span<byte> buffer, out int length, out NetAddress from)
    {
        length = 0; from = default;
        while (true)
        {
            try
            {
                if (_socket.Available <= 0) return false;
                length = _socket.ReceiveFrom(buffer, SocketFlags.None, _receiveAddress);
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize or SocketError.WouldBlock)
            {
                continue; // skip bad datagram
            }
            if (!_byAddress.TryGetValue(_receiveAddress, out from))
            {
                // First packet from this endpoint: clone the address so the receive buffer can be reused.
                var clone = new SocketAddress(_receiveAddress.Family, _receiveAddress.Size);
                _receiveAddress.Buffer.Span[.._receiveAddress.Size].CopyTo(clone.Buffer.Span);
                var template = new IPEndPoint(clone.Family == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
                var ep = (IPEndPoint)template.Create(clone);
                from = new NetAddress(++_nextId);
                _byAddress[clone] = from;
                _byId[from] = (clone, ep);
            }
            return true;
        }
    }

    /// <summary>Forgets a remote address (e.g. after a client disconnects) to bound memory on long-running servers.</summary>
    public void Forget(NetAddress address)
    {
        if (_byId.Remove(address, out var e)) _byAddress.Remove(e.Socket);
    }

    public void Dispose() => _socket.Dispose();
}

using System.Net;
using System.Net.Sockets;
using Blitz.Net.Networking;

namespace Blitz.Net.Online;

/// <summary>Kind of a <see cref="WireEndpoint"/>.</summary>
public enum WireEndpointKind : byte
{
    /// <summary>No endpoint.</summary>
    None = 0,
    /// <summary>An opaque 64-bit address (loopback/simulated networks, where addresses are global).</summary>
    Opaque = 1,
    /// <summary>IPv4 address and port.</summary>
    IPv4 = 4,
    /// <summary>IPv6 address and port.</summary>
    IPv6 = 6,
}

/// <summary>
/// A transport-neutral endpoint as it travels in the online protocol. <see cref="NetAddress"/> values are local to one
/// transport (a UDP socket numbers peers in the order it meets them), so the master server converts the address it sees
/// into a <see cref="WireEndpoint"/> and each client converts it back with its own <see cref="IEndpointCodec"/>.
/// </summary>
public readonly record struct WireEndpoint(WireEndpointKind Kind, ulong Hi, ulong Lo, ushort Port)
{
    /// <summary>No endpoint.</summary>
    public static WireEndpoint None => default;

    /// <summary>True for anything but <see cref="None"/>.</summary>
    public bool IsValid => Kind != WireEndpointKind.None;

    /// <summary>An opaque endpoint (simulated networks).</summary>
    public static WireEndpoint FromOpaque(long value) => new(WireEndpointKind.Opaque, 0, (ulong)value, 0);

    /// <summary>Converts an IP endpoint (IPv4-mapped IPv6 addresses are stored as IPv4).</summary>
    public static WireEndpoint FromIPEndPoint(IPEndPoint endPoint)
    {
        ArgumentNullException.ThrowIfNull(endPoint);
        var ip = endPoint.Address.IsIPv4MappedToIPv6 ? endPoint.Address.MapToIPv4() : endPoint.Address;
        Span<byte> b = stackalloc byte[16];
        ip.TryWriteBytes(b, out int n);
        if (ip.AddressFamily == AddressFamily.InterNetwork)
            return new(WireEndpointKind.IPv4, 0, System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(b), (ushort)endPoint.Port);
        return new(WireEndpointKind.IPv6, System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(b),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(b[8..]), (ushort)endPoint.Port);
    }

    /// <summary>Converts back to an IP endpoint, or null for opaque/none.</summary>
    public IPEndPoint? ToIPEndPoint()
    {
        Span<byte> b = stackalloc byte[16];
        switch (Kind)
        {
            case WireEndpointKind.IPv4:
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b, (uint)Lo);
                return new IPEndPoint(new IPAddress(b[..4]), Port);
            case WireEndpointKind.IPv6:
                System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(b, Hi);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(b[8..], Lo);
                return new IPEndPoint(new IPAddress(b), Port);
            default:
                return null;
        }
    }

    /// <summary>Writes the endpoint compactly.</summary>
    public void Write(ref BitWriter w)
    {
        w.WriteByte((byte)Kind);
        switch (Kind)
        {
            case WireEndpointKind.Opaque: w.WriteVarInt((long)Lo); break;
            case WireEndpointKind.IPv4: w.WriteUInt32((uint)Lo); w.WriteUInt16(Port); break;
            case WireEndpointKind.IPv6: w.WriteUInt64(Hi); w.WriteUInt64(Lo); w.WriteUInt16(Port); break;
        }
    }

    /// <summary>Reads an endpoint written by <see cref="Write"/>.</summary>
    public static WireEndpoint Read(ref BitReader r)
    {
        var kind = (WireEndpointKind)r.ReadByte();
        return kind switch
        {
            WireEndpointKind.Opaque => new(kind, 0, (ulong)r.ReadVarInt(), 0),
            WireEndpointKind.IPv4 => new(kind, 0, r.ReadUInt32(), r.ReadUInt16()),
            WireEndpointKind.IPv6 => new(kind, r.ReadUInt64(), r.ReadUInt64(), r.ReadUInt16()),
            _ => None,
        };
    }

    public override string ToString() => Kind switch
    {
        WireEndpointKind.Opaque => $"#{(long)Lo}",
        WireEndpointKind.IPv4 or WireEndpointKind.IPv6 => ToIPEndPoint()!.ToString(),
        _ => "none",
    };
}

/// <summary>Maps between a transport's <see cref="NetAddress"/> space and <see cref="WireEndpoint"/>s.</summary>
public interface IEndpointCodec
{
    /// <summary>Describes an address of this transport so another machine can reach it.</summary>
    WireEndpoint Encode(NetAddress address);

    /// <summary>Turns a received endpoint into an address usable with this transport's <see cref="ITransport.Send"/>.</summary>
    NetAddress Decode(in WireEndpoint endpoint);

    /// <summary>This machine's own private (LAN) endpoint, offered to peers as a punch candidate, if known.</summary>
    WireEndpoint LocalEndpoint { get; }
}

/// <summary>Codec for <see cref="LoopbackNetwork"/>-based transports, whose addresses are global to the network.</summary>
public sealed class LoopbackEndpointCodec(ITransport transport) : IEndpointCodec
{
    public WireEndpoint Encode(NetAddress address) => address.IsValid ? WireEndpoint.FromOpaque(address.Value) : WireEndpoint.None;
    public NetAddress Decode(in WireEndpoint endpoint) => endpoint.Kind == WireEndpointKind.Opaque ? new NetAddress((long)endpoint.Lo) : NetAddress.None;
    public WireEndpoint LocalEndpoint => Encode(transport.LocalAddress);
}

/// <summary>Codec for <see cref="UdpTransport"/>.</summary>
public sealed class UdpEndpointCodec : IEndpointCodec
{
    private readonly UdpTransport _udp;

    public UdpEndpointCodec(UdpTransport udp, IPAddress? lanAddress = null)
    {
        _udp = udp ?? throw new ArgumentNullException(nameof(udp));
        var ip = lanAddress ?? GuessLanAddress();
        LocalEndpoint = ip is null ? WireEndpoint.None : WireEndpoint.FromIPEndPoint(new IPEndPoint(ip, udp.LocalEndPoint.Port));
    }

    public WireEndpoint LocalEndpoint { get; }

    public WireEndpoint Encode(NetAddress address) => _udp.GetEndPoint(address) is { } ep ? WireEndpoint.FromIPEndPoint(ep) : WireEndpoint.None;

    public NetAddress Decode(in WireEndpoint endpoint) => endpoint.ToIPEndPoint() is { } ep ? _udp.Resolve(ep) : NetAddress.None;

    /// <summary>
    /// Finds the address of the interface used for outbound traffic by "connecting" a UDP socket (no packet is sent).
    /// Returns null when there is no route.
    /// </summary>
    public static IPAddress? GuessLanAddress()
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 9)); // TEST-NET-1: never actually contacted
            return (s.LocalEndPoint as IPEndPoint)?.Address;
        }
        catch (SocketException)
        {
            return null;
        }
    }
}

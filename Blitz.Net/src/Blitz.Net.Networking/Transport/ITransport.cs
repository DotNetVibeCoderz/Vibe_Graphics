namespace Blitz.Net.Networking;

/// <summary>
/// Opaque peer address assigned by a transport. Using a small value type instead of <c>EndPoint</c> keeps the hot path
/// allocation free and lets loopback, UDP and future transports (WebRTC, Steam) share the same higher layers.
/// </summary>
public readonly record struct NetAddress(long Value)
{
    /// <summary>The "no address" value.</summary>
    public static NetAddress None => default;

    /// <summary>True for any address other than <see cref="None"/>.</summary>
    public bool IsValid => Value != 0;

    public override string ToString() => $"#{Value}";
}

/// <summary>
/// Unreliable, unordered datagram transport. Packets may be lost, duplicated or reordered — reliability and ordering are
/// built on top (see <see cref="NetConnection"/>), and rollback netcode deliberately does without them.
/// </summary>
public interface ITransport : IDisposable
{
    /// <summary>This endpoint's own address (as other peers on the same transport family see it, when meaningful).</summary>
    NetAddress LocalAddress { get; }

    /// <summary>Largest payload that is safe to send (stay under the path MTU; 1200 bytes is a conservative default).</summary>
    int MaxPacketSize { get; }

    /// <summary>Sends one datagram. Never blocks; may silently drop.</summary>
    void Send(NetAddress to, ReadOnlySpan<byte> payload);

    /// <summary>Pops one received datagram if available.</summary>
    bool TryReceive(Span<byte> buffer, out int length, out NetAddress from);
}

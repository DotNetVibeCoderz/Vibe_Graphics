using System.Buffers.Binary;
using Blitz.Net.Networking;

namespace Blitz.Net.Online;

/// <summary>
/// Raw (non-<see cref="NetHost"/>) packets used for hole punching and relaying. They start with a 4-byte magic that
/// cannot be confused with <see cref="NetHost"/> packets (which start with the 16-bit protocol id) in practice, and are
/// only acted on when their token or relay id matches a pairing made by the master server.
/// </summary>
internal static class NatProtocol
{
    public const uint Magic = 0x504E_1AB7; // bytes B7 1A 4E 50
    public const byte Punch = 1, PunchAck = 2, Relay = 3;
    public const int PunchSize = 4 + 1 + 8 + 1;
    public const int RelayHeader = 4 + 1 + 4;

    public static bool IsControl(ReadOnlySpan<byte> p) => p.Length >= 5 && BinaryPrimitives.ReadUInt32LittleEndian(p) == Magic;

    public static int WritePunch(Span<byte> d, byte type, ulong token, byte side)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(d, Magic);
        d[4] = type;
        BinaryPrimitives.WriteUInt64LittleEndian(d[5..], token);
        d[13] = side;
        return PunchSize;
    }

    public static int WriteRelay(Span<byte> d, uint relayId, ReadOnlySpan<byte> payload)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(d, Magic);
        d[4] = Relay;
        BinaryPrimitives.WriteUInt32LittleEndian(d[5..], relayId);
        payload.CopyTo(d[RelayHeader..]);
        return RelayHeader + payload.Length;
    }
}

/// <summary>Fixed-capacity FIFO of datagrams with preallocated slots (no allocation once constructed).</summary>
internal sealed class PacketQueue
{
    private readonly byte[][] _data;
    private readonly int[] _length;
    private readonly NetAddress[] _from;
    private int _head, _count;

    public PacketQueue(int capacity, int maxPacket)
    {
        _data = new byte[capacity][];
        for (int i = 0; i < capacity; i++) _data[i] = new byte[maxPacket];
        _length = new int[capacity];
        _from = new NetAddress[capacity];
    }

    public int Count => _count;
    public long Overflows { get; private set; }

    public void Enqueue(ReadOnlySpan<byte> packet, NetAddress from)
    {
        if (_count == _data.Length || packet.Length > _data[0].Length) { Overflows++; return; }
        int slot = (_head + _count) % _data.Length;
        packet.CopyTo(_data[slot]);
        _length[slot] = packet.Length;
        _from[slot] = from;
        _count++;
    }

    public bool TryDequeue(Span<byte> buffer, out int length, out NetAddress from)
    {
        if (_count == 0) { length = 0; from = default; return false; }
        length = Math.Min(_length[_head], buffer.Length);
        _data[_head].AsSpan(0, length).CopyTo(buffer);
        from = _from[_head];
        _head = (_head + 1) % _data.Length;
        _count--;
        return true;
    }
}

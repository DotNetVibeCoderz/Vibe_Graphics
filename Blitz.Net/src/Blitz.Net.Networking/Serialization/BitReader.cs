using System.Numerics;
using System.Text;

namespace Blitz.Net.Networking;

/// <summary>
/// Counterpart of <see cref="BitWriter"/>. Reading past the end does not throw: it sets <see cref="Overflowed"/> and
/// returns zeros, so a malformed or malicious packet costs a flag check rather than an exception.
/// </summary>
public ref struct BitReader
{
    private readonly ReadOnlySpan<byte> _buffer;
    private ulong _scratch;
    private int _scratchBits;
    private int _byteIndex;

    public BitReader(ReadOnlySpan<byte> buffer)
    {
        _buffer = buffer;
        _scratch = 0;
        _scratchBits = 0;
        _byteIndex = 0;
        Overflowed = false;
    }

    /// <summary>True once a read went past the end of the buffer (the packet should be discarded).</summary>
    public bool Overflowed { get; private set; }

    /// <summary>Bits consumed.</summary>
    public readonly int BitsRead => _byteIndex * 8 - _scratchBits;

    /// <summary>Bits left.</summary>
    public readonly int BitsRemaining => _buffer.Length * 8 - BitsRead;

    /// <summary>Reads <paramref name="bits"/> (1..32) bits.</summary>
    public uint ReadBits(int bits)
    {
        if ((uint)(bits - 1) > 31) throw new ArgumentOutOfRangeException(nameof(bits));
        if (bits > BitsRemaining) { Overflowed = true; _byteIndex = _buffer.Length; _scratchBits = 0; return 0; }
        while (_scratchBits < bits)
        {
            _scratch |= (ulong)_buffer[_byteIndex++] << _scratchBits;
            _scratchBits += 8;
        }
        ulong mask = bits == 32 ? 0xFFFFFFFFUL : (1UL << bits) - 1;
        uint value = (uint)(_scratch & mask);
        _scratch >>= bits;
        _scratchBits -= bits;
        return value;
    }

    public bool ReadBool() => ReadBits(1) != 0;
    public byte ReadByte() => (byte)ReadBits(8);
    public ushort ReadUInt16() => (ushort)ReadBits(16);
    public short ReadInt16() => (short)ReadBits(16);
    public uint ReadUInt32() => ReadBits(32);
    public int ReadInt32() => (int)ReadBits(32);
    public ulong ReadUInt64() { ulong lo = ReadBits(32); ulong hi = ReadBits(32); return lo | (hi << 32); }
    public long ReadInt64() => (long)ReadUInt64();
    public float ReadFloat() => BitConverter.UInt32BitsToSingle(ReadUInt32());
    public double ReadDouble() => BitConverter.UInt64BitsToDouble(ReadUInt64());

    /// <summary>Reads a varint written by <see cref="BitWriter.WriteVarUInt"/>.</summary>
    public ulong ReadVarUInt()
    {
        ulong result = 0;
        for (int shift = 0; shift < 70; shift += 7)
        {
            uint b = ReadBits(8);
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0 || Overflowed) return result;
        }
        Overflowed = true;
        return 0;
    }

    /// <summary>Reads a zig-zag varint.</summary>
    public long ReadVarInt()
    {
        ulong v = ReadVarUInt();
        return (long)(v >> 1) ^ -(long)(v & 1);
    }

    /// <summary>Reads an integer written with <see cref="BitWriter.WriteRangedInt"/>.</summary>
    public int ReadRangedInt(int min, int max)
    {
        int bits = BitWriter.BitsRequired((uint)(max - min));
        return bits == 0 ? min : (int)(min + ReadBits(bits));
    }

    /// <summary>Reads a float written with <see cref="BitWriter.WriteQuantized(float, float, float, int)"/>.</summary>
    public float ReadQuantized(float min, float max, int bits)
    {
        uint steps = bits == 32 ? uint.MaxValue : (1u << bits) - 1;
        return min + (max - min) * (ReadBits(bits) / (float)steps);
    }

    /// <summary>Reads a quantized 2D vector.</summary>
    public Vector2 ReadQuantizedVector2(float min, float max, int bitsPerComponent)
        => new(ReadQuantized(min, max, bitsPerComponent), ReadQuantized(min, max, bitsPerComponent));

    /// <summary>Reads raw bytes into <paramref name="destination"/>.</summary>
    public void ReadBytes(scoped Span<byte> destination)
    {
        if (_scratchBits == 0)
        {
            if (destination.Length > _buffer.Length - _byteIndex) { Overflowed = true; destination.Clear(); return; }
            _buffer.Slice(_byteIndex, destination.Length).CopyTo(destination);
            _byteIndex += destination.Length;
            return;
        }
        for (int i = 0; i < destination.Length; i++) destination[i] = (byte)ReadBits(8);
    }

    /// <summary>
    /// Reads a length-prefixed block, returning a slice of the underlying buffer when aligned (zero copy).
    /// Returns an empty span and sets <see cref="Overflowed"/> when the block is truncated or unaligned.
    /// </summary>
    public ReadOnlySpan<byte> ReadBlockSpan()
    {
        ulong len = ReadVarUInt();
        if (Overflowed) return default;
        if (_scratchBits != 0 && _scratchBits % 8 != 0) { Overflowed = true; return default; }
        // Re-sync any whole bytes buffered in the scratch register back to the byte cursor.
        _byteIndex -= _scratchBits / 8;
        _scratch = 0; _scratchBits = 0;
        if (len > (ulong)(_buffer.Length - _byteIndex)) { Overflowed = true; return default; }
        var slice = _buffer.Slice(_byteIndex, (int)len);
        _byteIndex += (int)len;
        return slice;
    }

    /// <summary>Reads a string written by <see cref="BitWriter.WriteString"/>.</summary>
    public string ReadString()
    {
        ulong len = ReadVarUInt();
        if (Overflowed || len > (ulong)(BitsRemaining / 8)) { Overflowed = true; return string.Empty; }
        if (_scratchBits % 8 == 0)
        {
            _byteIndex -= _scratchBits / 8;
            _scratch = 0; _scratchBits = 0;
            var s = Encoding.UTF8.GetString(_buffer.Slice(_byteIndex, (int)len));
            _byteIndex += (int)len;
            return s;
        }
        var tmp = new byte[(int)len];
        ReadBytes(tmp);
        return Encoding.UTF8.GetString(tmp);
    }

    /// <summary>Skips to the next byte boundary.</summary>
    public void Align()
    {
        int r = BitsRead % 8;
        if (r != 0) ReadBits(8 - r);
    }
}

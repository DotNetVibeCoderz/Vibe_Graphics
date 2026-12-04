using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;

namespace Blitz.Net.Networking;

/// <summary>
/// Allocation-free bit packer over a caller-supplied span. Bits are written LSB first. The partially filled last byte is
/// always mirrored into the buffer, so there is no Flush step: <see cref="BytesWritten"/> is valid at any time.
/// </summary>
/// <example>
/// <code>
/// Span&lt;byte&gt; buf = stackalloc byte[256];
/// var w = new BitWriter(buf);
/// w.WriteBool(jumping);
/// w.WriteQuantized(pos.X, -1000, 1000, 18);
/// transport.Send(peer, buf[..w.BytesWritten]);
/// </code>
/// </example>
public ref struct BitWriter
{
    private readonly Span<byte> _buffer;
    private ulong _scratch;
    private int _scratchBits;
    private int _byteIndex;

    public BitWriter(Span<byte> buffer)
    {
        _buffer = buffer;
        _scratch = 0;
        _scratchBits = 0;
        _byteIndex = 0;
    }

    /// <summary>Total bits written.</summary>
    public readonly int BitsWritten => _byteIndex * 8 + _scratchBits;

    /// <summary>Bytes needed to hold everything written so far.</summary>
    public readonly int BytesWritten => _byteIndex + (_scratchBits > 0 ? 1 : 0);

    /// <summary>Remaining capacity in bits.</summary>
    public readonly int BitsAvailable => _buffer.Length * 8 - BitsWritten;

    /// <summary>The written bytes.</summary>
    public readonly ReadOnlySpan<byte> WrittenSpan => _buffer[..BytesWritten];

    /// <summary>Writes the low <paramref name="bits"/> bits (1..32) of <paramref name="value"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBits(uint value, int bits)
    {
        if ((uint)(bits - 1) > 31) throw new ArgumentOutOfRangeException(nameof(bits));
        if (bits > BitsAvailable) ThrowOverflow();
        ulong mask = bits == 32 ? 0xFFFFFFFFUL : (1UL << bits) - 1;
        _scratch |= (value & mask) << _scratchBits;
        _scratchBits += bits;
        while (_scratchBits >= 8)
        {
            _buffer[_byteIndex++] = (byte)_scratch;
            _scratch >>= 8;
            _scratchBits -= 8;
        }
        if (_scratchBits > 0) _buffer[_byteIndex] = (byte)_scratch;
    }

    private static void ThrowOverflow() => throw new InvalidOperationException("BitWriter buffer overflow.");

    public void WriteBool(bool value) => WriteBits(value ? 1u : 0u, 1);
    public void WriteByte(byte value) => WriteBits(value, 8);
    public void WriteUInt16(ushort value) => WriteBits(value, 16);
    public void WriteInt16(short value) => WriteBits((ushort)value, 16);
    public void WriteUInt32(uint value) => WriteBits(value, 32);
    public void WriteInt32(int value) => WriteBits((uint)value, 32);
    public void WriteUInt64(ulong value) { WriteBits((uint)value, 32); WriteBits((uint)(value >> 32), 32); }
    public void WriteInt64(long value) => WriteUInt64((ulong)value);
    public void WriteFloat(float value) => WriteUInt32(BitConverter.SingleToUInt32Bits(value));
    public void WriteDouble(double value) => WriteUInt64(BitConverter.DoubleToUInt64Bits(value));

    /// <summary>LEB128-style variable length unsigned integer: 7 data bits + 1 continuation bit per group.</summary>
    public void WriteVarUInt(ulong value)
    {
        while (value >= 0x80)
        {
            WriteBits((uint)(value & 0x7F) | 0x80u, 8);
            value >>= 7;
        }
        WriteBits((uint)value, 8);
    }

    /// <summary>Zig-zag encoded signed varint: small magnitudes (positive or negative) take few bytes.</summary>
    public void WriteVarInt(long value) => WriteVarUInt((ulong)((value << 1) ^ (value >> 63)));

    /// <summary>Writes an integer known to lie in [min, max] using the minimum number of bits.</summary>
    public void WriteRangedInt(int value, int min, int max)
    {
        if (value < min || value > max) throw new ArgumentOutOfRangeException(nameof(value));
        int bits = BitsRequired((uint)(max - min));
        if (bits > 0) WriteBits((uint)(value - min), bits);
    }

    /// <summary>
    /// Writes a float quantized to <paramref name="bits"/> bits over [min, max] (clamped). Precision is
    /// (max - min) / (2^bits - 1); e.g. a 2048-unit range in 16 bits gives ~0.03 unit steps.
    /// </summary>
    public void WriteQuantized(float value, float min, float max, int bits)
    {
        if ((uint)(bits - 1) > 31) throw new ArgumentOutOfRangeException(nameof(bits));
        uint steps = bits == 32 ? uint.MaxValue : (1u << bits) - 1;
        float t = Math.Clamp((value - min) / (max - min), 0f, 1f);
        WriteBits((uint)MathF.Round(t * steps), bits);
    }

    /// <summary>Writes a quantized 2D vector.</summary>
    public void WriteQuantized(Vector2 value, float min, float max, int bitsPerComponent)
    {
        WriteQuantized(value.X, min, max, bitsPerComponent);
        WriteQuantized(value.Y, min, max, bitsPerComponent);
    }

    /// <summary>Writes raw bytes (byte-at-a-time; fast path when aligned).</summary>
    public void WriteBytes(scoped ReadOnlySpan<byte> bytes)
    {
        if (_scratchBits == 0)
        {
            if (bytes.Length > _buffer.Length - _byteIndex) ThrowOverflow();
            bytes.CopyTo(_buffer[_byteIndex..]);
            _byteIndex += bytes.Length;
            return;
        }
        foreach (byte b in bytes) WriteBits(b, 8);
    }

    /// <summary>Writes a length-prefixed byte block.</summary>
    public void WriteBlock(scoped ReadOnlySpan<byte> bytes)
    {
        WriteVarUInt((ulong)bytes.Length);
        WriteBytes(bytes);
    }

    /// <summary>Writes a UTF-8 string with a varint length prefix.</summary>
    public void WriteString(string? value)
    {
        value ??= string.Empty;
        int max = Encoding.UTF8.GetMaxByteCount(value.Length);
        byte[]? rented = null;
        Span<byte> tmp = max <= 256 ? stackalloc byte[256] : (rented = ArrayPool<byte>.Shared.Rent(max));
        int n = Encoding.UTF8.GetBytes(value, tmp);
        WriteBlock(tmp[..n]);
        if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
    }

    /// <summary>Pads with zero bits to the next byte boundary.</summary>
    public void Align()
    {
        if (_scratchBits > 0) WriteBits(0, 8 - _scratchBits);
    }

    /// <summary>Number of bits needed to represent values 0..<paramref name="maxValue"/>.</summary>
    public static int BitsRequired(uint maxValue) => maxValue == 0 ? 0 : 32 - BitOperations.LeadingZeroCount(maxValue);
}

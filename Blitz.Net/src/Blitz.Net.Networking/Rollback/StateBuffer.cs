using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Blitz.Net.Networking;

/// <summary>
/// Reusable byte buffer a rollback game serialises its state into. Sessions keep one per saved frame and reuse them,
/// so after the first few frames saving state never allocates. Write and read in the same order.
/// </summary>
public sealed class StateBuffer
{
    private byte[] _data;
    private int _length;
    private int _readPos;

    public StateBuffer(int initialCapacity = 256) => _data = new byte[Math.Max(16, initialCapacity)];

    /// <summary>Bytes written.</summary>
    public int Length => _length;

    /// <summary>The written bytes.</summary>
    public ReadOnlySpan<byte> Span => _data.AsSpan(0, _length);

    /// <summary>Clears the buffer for writing (keeps capacity).</summary>
    public void Clear() { _length = 0; _readPos = 0; }

    /// <summary>Restarts reading from the beginning.</summary>
    public void Rewind() => _readPos = 0;

    private Span<byte> Grow(int bytes)
    {
        if (_length + bytes > _data.Length) Array.Resize(ref _data, Math.Max(_data.Length * 2, _length + bytes));
        var s = _data.AsSpan(_length, bytes);
        _length += bytes;
        return s;
    }

    /// <summary>Writes an unmanaged value (raw bytes; deterministic on same-endianness machines).</summary>
    public void Write<T>(in T value) where T : unmanaged
        => MemoryMarshal.Write(Grow(Unsafe.SizeOf<T>()), in value);

    /// <summary>Writes a span of unmanaged values with a length prefix.</summary>
    public void WriteSpan<T>(ReadOnlySpan<T> values) where T : unmanaged
    {
        Write(values.Length);
        MemoryMarshal.AsBytes(values).CopyTo(Grow(values.Length * Unsafe.SizeOf<T>()));
    }

    /// <summary>Reads an unmanaged value.</summary>
    public T Read<T>() where T : unmanaged
    {
        int size = Unsafe.SizeOf<T>();
        if (_readPos + size > _length) throw new InvalidOperationException("StateBuffer read past end.");
        var v = MemoryMarshal.Read<T>(_data.AsSpan(_readPos, size));
        _readPos += size;
        return v;
    }

    /// <summary>Reads a span written by <see cref="WriteSpan{T}"/> into <paramref name="destination"/>; returns the count.</summary>
    public int ReadSpan<T>(Span<T> destination) where T : unmanaged
    {
        int count = Read<int>();
        if (count > destination.Length) throw new ArgumentException("Destination too small.", nameof(destination));
        int bytes = count * Unsafe.SizeOf<T>();
        if (_readPos + bytes > _length) throw new InvalidOperationException("StateBuffer read past end.");
        _data.AsSpan(_readPos, bytes).CopyTo(MemoryMarshal.AsBytes(destination[..count]));
        _readPos += bytes;
        return count;
    }

    /// <summary>Reads a span written by <see cref="WriteSpan{T}"/> into a list (cleared first).</summary>
    public void ReadList<T>(List<T> destination) where T : unmanaged
    {
        int count = Read<int>();
        destination.Clear();
        for (int i = 0; i < count; i++) destination.Add(Read<T>());
    }

    /// <summary>64-bit FNV-1a hash of the written bytes — a convenient default <c>Checksum()</c>.</summary>
    public ulong Hash() => Fnv1a(Span);

    /// <summary>64-bit FNV-1a hash.</summary>
    public static ulong Fnv1a(ReadOnlySpan<byte> data)
    {
        ulong h = 14695981039346656037UL;
        foreach (byte b in data) { h ^= b; h *= 1099511628211UL; }
        return h;
    }

    /// <summary>Copies contents from another buffer.</summary>
    public void CopyFrom(StateBuffer other)
    {
        Clear();
        other.Span.CopyTo(Grow(other.Length));
    }
}

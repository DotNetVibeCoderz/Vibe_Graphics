namespace Blitz.Net.Audio;

/// <summary>
/// Lock-free single-producer ring buffer of recent mono output (L+R)/2. The audio thread writes, UI code reads a
/// snapshot with <see cref="CopyLatest"/>. A read racing a write can see a few samples from the next block, which is
/// invisible in a visualiser and avoids any synchronisation on the audio thread.
/// </summary>
public sealed class AudioScope
{
    private readonly float[] _ring;
    private readonly int _mask;
    private long _written;

    /// <summary>Creates a scope; capacity is rounded up to a power of two.</summary>
    public AudioScope(int capacity)
    {
        int size = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(capacity, 16));
        _ring = new float[size];
        _mask = size - 1;
    }

    /// <summary>Number of samples retained.</summary>
    public int Capacity => _ring.Length;

    /// <summary>Total mono samples written since creation.</summary>
    public long TotalWritten => Interlocked.Read(ref _written);

    internal void Write(ReadOnlySpan<float> interleavedStereo)
    {
        long w = _written;
        for (int i = 0; i + 1 < interleavedStereo.Length; i += 2)
        {
            _ring[(int)(w & _mask)] = 0.5f * (interleavedStereo[i] + interleavedStereo[i + 1]);
            w++;
        }
        Interlocked.Exchange(ref _written, w);
    }

    /// <summary>Copies the most recent <c>destination.Length</c> samples (oldest first). Returns samples copied.</summary>
    public int CopyLatest(Span<float> destination)
    {
        long end = TotalWritten;
        int n = (int)Math.Min(Math.Min(destination.Length, _ring.Length), end);
        long start = end - n;
        for (int i = 0; i < n; i++) destination[i] = _ring[(int)((start + i) & _mask)];
        if (n < destination.Length) destination[n..].Clear();
        return n;
    }
}

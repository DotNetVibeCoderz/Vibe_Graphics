using System.Buffers;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Networking;

/// <summary>Simulated link quality for <see cref="LoopbackNetwork"/>.</summary>
public struct LoopbackConditions
{
    /// <summary>One-way base latency in seconds.</summary>
    public double Latency;
    /// <summary>Uniform random extra latency in [0, Jitter] seconds (can reorder packets, like the real internet).</summary>
    public double Jitter;
    /// <summary>Probability (0..1) that a packet is dropped.</summary>
    public float LossRate;
    /// <summary>Probability (0..1) that a delivered packet arrives twice.</summary>
    public float DuplicateRate;

    /// <summary>A perfect link.</summary>
    public static LoopbackConditions Perfect => default;

    public LoopbackConditions(double latency, double jitter = 0, float lossRate = 0, float duplicateRate = 0)
    {
        Latency = latency; Jitter = jitter; LossRate = lossRate; DuplicateRate = duplicateRate;
    }
}

/// <summary>
/// An in-process "internet" for tests, samples and local multiplayer: endpoints created from the same network can
/// send each other packets with simulated latency, jitter, loss and duplication. All randomness comes from a seeded
/// <see cref="FastRandom"/> and time is advanced explicitly with <see cref="Advance"/>, so a test run is exactly
/// reproducible.
/// </summary>
public sealed class LoopbackNetwork
{
    private readonly List<LoopbackTransport> _endpoints = [];
    private FastRandom _rng;
    private long _sequence;
    private readonly Func<double>? _clock;
    private double _time;

    /// <summary>Creates a network.</summary>
    /// <param name="conditions">Link conditions applied to every packet.</param>
    /// <param name="seed">Seed for loss/jitter decisions.</param>
    /// <param name="clock">Optional real clock (seconds); when null, time only moves with <see cref="Advance"/>.</param>
    public LoopbackNetwork(LoopbackConditions conditions = default, ulong seed = 1, Func<double>? clock = null)
    {
        Conditions = conditions;
        _rng = new FastRandom(seed);
        _clock = clock;
    }

    /// <summary>Link conditions (may be changed at any time).</summary>
    public LoopbackConditions Conditions { get; set; }

    /// <summary>Current simulated time in seconds.</summary>
    public double Time => _clock?.Invoke() ?? _time;

    /// <summary>Packets handed to the network.</summary>
    public long PacketsSent { get; private set; }
    /// <summary>Packets dropped by simulated loss.</summary>
    public long PacketsDropped { get; private set; }
    /// <summary>Packets received by endpoints.</summary>
    public long PacketsDelivered { get; internal set; }

    /// <summary>Advances simulated time (ignored when a real clock is used).</summary>
    public void Advance(double seconds) => _time += seconds;

    /// <summary>Creates a new endpoint with a unique address.</summary>
    public LoopbackTransport CreateEndpoint()
    {
        var t = new LoopbackTransport(this, new NetAddress(_endpoints.Count + 1));
        _endpoints.Add(t);
        return t;
    }

    /// <summary>Convenience: a network with two endpoints.</summary>
    public static (LoopbackTransport A, LoopbackTransport B, LoopbackNetwork Network) CreatePair(LoopbackConditions conditions = default, ulong seed = 1)
    {
        var net = new LoopbackNetwork(conditions, seed);
        return (net.CreateEndpoint(), net.CreateEndpoint(), net);
    }

    internal void Route(NetAddress from, NetAddress to, ReadOnlySpan<byte> payload)
    {
        PacketsSent++;
        int index = (int)to.Value - 1;
        if ((uint)index >= (uint)_endpoints.Count) return;
        var target = _endpoints[index];
        if (target.Disposed) return;
        var c = Conditions;
        if (c.LossRate > 0 && _rng.NextFloat() < c.LossRate) { PacketsDropped++; return; }
        int copies = c.DuplicateRate > 0 && _rng.NextFloat() < c.DuplicateRate ? 2 : 1;
        for (int i = 0; i < copies; i++)
        {
            double delay = c.Latency + (c.Jitter > 0 ? _rng.NextFloat() * c.Jitter : 0);
            var data = ArrayPool<byte>.Shared.Rent(Math.Max(1, payload.Length));
            payload.CopyTo(data);
            target.Enqueue(new LoopbackTransport.Packet(Time + delay, ++_sequence, from, data, payload.Length));
        }
    }
}

/// <summary>An endpoint of a <see cref="LoopbackNetwork"/>.</summary>
public sealed class LoopbackTransport : ITransport
{
    internal readonly record struct Packet(double DeliverAt, long Sequence, NetAddress From, byte[] Data, int Length);

    private readonly LoopbackNetwork _network;
    private readonly List<Packet> _inbox = [];

    internal LoopbackTransport(LoopbackNetwork network, NetAddress address)
    {
        _network = network;
        LocalAddress = address;
    }

    public NetAddress LocalAddress { get; }
    public int MaxPacketSize { get; set; } = 1200;
    internal bool Disposed { get; private set; }

    /// <summary>The network this endpoint belongs to.</summary>
    public LoopbackNetwork Network => _network;

    internal void Enqueue(in Packet p) => _inbox.Add(p);

    public void Send(NetAddress to, ReadOnlySpan<byte> payload)
    {
        if (Disposed) return;
        if (payload.Length > MaxPacketSize) throw new ArgumentException($"Packet of {payload.Length} bytes exceeds MaxPacketSize {MaxPacketSize}.");
        _network.Route(LocalAddress, to, payload);
    }

    public bool TryReceive(Span<byte> buffer, out int length, out NetAddress from)
    {
        double now = _network.Time;
        int best = -1;
        for (int i = 0; i < _inbox.Count; i++)
        {
            var p = _inbox[i];
            if (p.DeliverAt > now) continue;
            if (best < 0 || p.DeliverAt < _inbox[best].DeliverAt || (p.DeliverAt == _inbox[best].DeliverAt && p.Sequence < _inbox[best].Sequence)) best = i;
        }
        if (best < 0) { length = 0; from = default; return false; }
        var pkt = _inbox[best];
        _inbox[best] = _inbox[^1];
        _inbox.RemoveAt(_inbox.Count - 1);
        length = Math.Min(pkt.Length, buffer.Length);
        pkt.Data.AsSpan(0, length).CopyTo(buffer);
        from = pkt.From;
        ArrayPool<byte>.Shared.Return(pkt.Data);
        _network.PacketsDelivered++;
        return true;
    }

    public void Dispose()
    {
        Disposed = true;
        foreach (var p in _inbox) ArrayPool<byte>.Shared.Return(p.Data);
        _inbox.Clear();
    }
}

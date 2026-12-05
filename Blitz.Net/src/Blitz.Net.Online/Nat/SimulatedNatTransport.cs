using Blitz.Net.Networking;

namespace Blitz.Net.Online;

/// <summary>NAT behaviours modelled by <see cref="SimulatedNatTransport"/>.</summary>
public enum NatBehavior
{
    /// <summary>No NAT: a public host. Accepts packets from anyone.</summary>
    Open,
    /// <summary>
    /// Endpoint-independent mapping with endpoint-dependent filtering ("port restricted cone"): one public address for
    /// all destinations, but inbound packets are dropped unless we have sent to that sender first. Hole punching works.
    /// </summary>
    RestrictedCone,
    /// <summary>
    /// Endpoint-dependent mapping ("symmetric"): every new destination gets a new public address, and each mapping
    /// only accepts packets from its own destination. Punching against another restricted NAT fails; relays work.
    /// </summary>
    Symmetric,
}

/// <summary>
/// A NAT router in front of a <see cref="LoopbackNetwork"/> endpoint, for testing punch-through and relay fallback on
/// one machine. The peer's real (public) addresses are loopback endpoints created on demand; <see cref="LocalAddress"/>
/// is a synthetic private address that is unreachable from the network, like a LAN address behind a home router.
/// </summary>
public sealed class SimulatedNatTransport : ITransport
{
    private static long s_nextPrivate = 1_000_000;

    private readonly LoopbackNetwork _network;
    private readonly List<LoopbackTransport> _mappings = [];
    private readonly Dictionary<NetAddress, LoopbackTransport> _byDestination = [];
    private readonly Dictionary<LoopbackTransport, NetAddress> _destinationOf = [];
    private readonly HashSet<NetAddress> _contacted = [];
    private int _poll;

    public SimulatedNatTransport(LoopbackNetwork network, NatBehavior behavior)
    {
        _network = network ?? throw new ArgumentNullException(nameof(network));
        Behavior = behavior;
        LocalAddress = new NetAddress(Interlocked.Increment(ref s_nextPrivate));
        if (behavior != NatBehavior.Symmetric) _mappings.Add(network.CreateEndpoint());
    }

    /// <summary>How this NAT maps and filters.</summary>
    public NatBehavior Behavior { get; }

    /// <summary>Synthetic private address (unroutable on the loopback network).</summary>
    public NetAddress LocalAddress { get; }

    /// <summary>The public address of the first mapping (for cone NATs, the only one).</summary>
    public NetAddress PublicAddress => _mappings.Count > 0 ? _mappings[0].LocalAddress : NetAddress.None;

    /// <summary>Number of public mappings opened (symmetric NATs open one per destination).</summary>
    public int MappingCount => _mappings.Count;

    /// <summary>Inbound packets dropped by filtering.</summary>
    public long DroppedUnsolicited { get; private set; }

    public int MaxPacketSize { get; set; } = 1200;

    public void Send(NetAddress to, ReadOnlySpan<byte> payload)
    {
        if (!to.IsValid) return;
        LoopbackTransport mapping;
        if (Behavior == NatBehavior.Symmetric)
        {
            if (!_byDestination.TryGetValue(to, out mapping!))
            {
                mapping = _network.CreateEndpoint();
                _mappings.Add(mapping);
                _byDestination[to] = mapping;
                _destinationOf[mapping] = to;
            }
        }
        else
        {
            mapping = _mappings[0];
            _contacted.Add(to);
        }
        mapping.Send(to, payload);
    }

    public bool TryReceive(Span<byte> buffer, out int length, out NetAddress from)
    {
        // Round-robin over mappings so a busy one cannot starve the others.
        for (int pass = 0; pass < _mappings.Count; pass++)
        {
            var m = _mappings[(_poll + pass) % _mappings.Count];
            while (m.TryReceive(buffer, out length, out from))
            {
                if (Allowed(m, from)) { _poll = (_poll + pass + 1) % Math.Max(1, _mappings.Count); return true; }
                DroppedUnsolicited++;
            }
        }
        length = 0; from = default;
        return false;
    }

    private bool Allowed(LoopbackTransport mapping, NetAddress from) => Behavior switch
    {
        NatBehavior.Open => true,
        NatBehavior.RestrictedCone => _contacted.Contains(from),
        _ => _destinationOf.TryGetValue(mapping, out var d) && d == from,
    };

    public void Dispose()
    {
        foreach (var m in _mappings) m.Dispose();
    }
}

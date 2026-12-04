using Blitz.Net.Mathematics;

namespace Blitz.Net.Networking;

/// <summary>
/// Shared plumbing of <see cref="NetServer"/> and <see cref="NetClient"/>: packet framing, the receive loop, timeouts
/// and flushing. Single-threaded by design — call <see cref="Update"/> from the game (or server) loop.
/// </summary>
public abstract class NetHost : IDisposable
{
    internal const byte PacketConnectRequest = 1, PacketConnectAccept = 2, PacketConnectDenied = 3, PacketDisconnect = 4, PacketData = 5;

    private readonly byte[] _receiveBuffer;
    private readonly byte[] _sendBuffer;
    private readonly bool _ownsTransport;
    private protected FastRandom Random;

    private protected NetHost(ITransport transport, NetConfig? config, bool ownsTransport, ulong seed)
    {
        Transport = transport ?? throw new ArgumentNullException(nameof(transport));
        Config = config ?? new NetConfig();
        _ownsTransport = ownsTransport;
        _receiveBuffer = new byte[Math.Max(2048, transport.MaxPacketSize)];
        _sendBuffer = new byte[transport.MaxPacketSize];
        Random = new FastRandom(seed == 0 ? (ulong)Environment.TickCount64 ^ 0x9E3779B97F4A7C15UL : seed);
    }

    /// <summary>The underlying transport.</summary>
    public ITransport Transport { get; }

    /// <summary>Configuration.</summary>
    public NetConfig Config { get; }

    /// <summary>Time passed to the last <see cref="Update"/>.</summary>
    public double Time { get; private set; }

    internal int MaxPayload => _sendBuffer.Length;

    /// <summary>Raised for every delivered message (during <see cref="Update"/>).</summary>
    public event NetMessageHandler? MessageReceived;

    /// <summary>Receives packets, delivers messages, handles timeouts and sends queued messages.</summary>
    /// <param name="now">Monotonic time in seconds (e.g. Stopwatch seconds, or a simulated clock in tests).</param>
    public void Update(double now)
    {
        Time = now;
        while (Transport.TryReceive(_receiveBuffer, out int len, out var from))
        {
            var r = new BitReader(_receiveBuffer.AsSpan(0, len));
            if (r.ReadUInt16() != Config.ProtocolId) continue;
            byte type = r.ReadByte();
            if (r.Overflowed) continue;
            OnPacket(type, ref r, from, now);
        }
        OnUpdate(now);
    }

    private protected abstract void OnPacket(byte type, ref BitReader reader, NetAddress from, double now);

    private protected abstract void OnUpdate(double now);

    internal abstract void DisconnectConnection(NetConnection connection, DisconnectReason reason, bool notifyRemote);

    internal void WriteHeader(ref BitWriter w, byte type)
    {
        w.WriteUInt16(Config.ProtocolId);
        w.WriteByte(type);
    }

    internal void SendRaw(NetAddress to, ReadOnlySpan<byte> packet) => Transport.Send(to, packet);

    internal void Deliver(NetConnection c, ReadOnlySpan<byte> payload, NetDelivery delivery) => MessageReceived?.Invoke(c, payload, delivery);

    private protected void FlushConnection(NetConnection c, double now) => c.Flush(now, _sendBuffer);

    private protected void SendControl(NetAddress to, byte type, ulong salt, long extra = -1)
    {
        var w = new BitWriter(_sendBuffer);
        WriteHeader(ref w, type);
        w.WriteUInt64(salt);
        if (extra >= 0) w.WriteVarUInt((ulong)extra);
        Transport.Send(to, _sendBuffer.AsSpan(0, w.BytesWritten));
    }

    /// <summary>True when the connection has been silent longer than the timeout.</summary>
    private protected bool TimedOut(NetConnection c, double now) => now - c.LastReceiveTime > Config.TimeoutSeconds;

    public virtual void Dispose()
    {
        if (_ownsTransport) Transport.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// Server side of the message layer: accepts up to <see cref="NetConfig.MaxClients"/> clients, tracks their
/// connections and times them out.
/// </summary>
/// <example>
/// <code>
/// var server = new NetServer(new UdpTransport(7777));
/// server.ClientConnected += c => Console.WriteLine($"hello {c.Id}");
/// server.MessageReceived += (c, msg, delivery) => server.Broadcast(msg, delivery);
/// while (running) { server.Update(clock.Seconds); Thread.Sleep(15); }
/// </code>
/// </example>
public sealed class NetServer : NetHost
{
    private readonly Dictionary<NetAddress, NetConnection> _byAddress = [];
    private readonly List<NetConnection> _connections = [];
    private readonly List<NetConnection> _scratch = [];
    private int _nextClientId;

    public NetServer(ITransport transport, NetConfig? config = null, bool ownsTransport = true, ulong seed = 0)
        : base(transport, config, ownsTransport, seed) { }

    /// <summary>Raised when a client completes the handshake.</summary>
    public event Action<NetConnection>? ClientConnected;

    /// <summary>Raised when a client leaves or times out.</summary>
    public event Action<NetConnection, DisconnectReason>? ClientDisconnected;

    /// <summary>Connected clients.</summary>
    public IReadOnlyList<NetConnection> Connections => _connections;

    /// <summary>Sends to one client.</summary>
    public bool Send(NetConnection client, ReadOnlySpan<byte> message, NetDelivery delivery = NetDelivery.Unreliable)
        => client.Send(message, delivery);

    /// <summary>Sends to every client, optionally skipping one.</summary>
    public void Broadcast(ReadOnlySpan<byte> message, NetDelivery delivery = NetDelivery.Unreliable, NetConnection? except = null)
    {
        foreach (var c in _connections) if (c != except) c.Send(message, delivery);
    }

    /// <summary>Kicks a client.</summary>
    public void Disconnect(NetConnection client) => DisconnectConnection(client, DisconnectReason.LocalRequest, true);

    private protected override void OnPacket(byte type, ref BitReader r, NetAddress from, double now)
    {
        _byAddress.TryGetValue(from, out var conn);
        switch (type)
        {
            case PacketConnectRequest:
            {
                ulong salt = r.ReadUInt64();
                if (r.Overflowed) return;
                if (conn is not null)
                {
                    if (conn.Salt == salt) SendControl(from, PacketConnectAccept, salt, conn.Id); // lost accept: resend
                    return;
                }
                if (_connections.Count >= Config.MaxClients)
                {
                    SendControl(from, PacketConnectDenied, salt, (long)DisconnectReason.ServerFull);
                    return;
                }
                conn = new NetConnection(this, from, ++_nextClientId)
                {
                    Salt = salt, State = NetConnectionState.Connected, LastReceiveTime = now,
                };
                _byAddress[from] = conn;
                _connections.Add(conn);
                SendControl(from, PacketConnectAccept, salt, conn.Id);
                ClientConnected?.Invoke(conn);
                return;
            }
            case PacketDisconnect:
                if (conn is not null && r.ReadUInt64() == conn.Salt) DisconnectConnection(conn, DisconnectReason.RemoteRequest, false);
                return;
            case PacketData:
                conn?.OnDataPacket(ref r, now);
                return;
        }
    }

    private protected override void OnUpdate(double now)
    {
        _scratch.Clear();
        _scratch.AddRange(_connections);
        foreach (var c in _scratch)
        {
            if (TimedOut(c, now)) { DisconnectConnection(c, DisconnectReason.Timeout, false); continue; }
            FlushConnection(c, now);
        }
    }

    internal override void DisconnectConnection(NetConnection c, DisconnectReason reason, bool notifyRemote)
    {
        if (c.State == NetConnectionState.Disconnected) return;
        if (notifyRemote) for (int i = 0; i < 3; i++) SendControl(c.Address, PacketDisconnect, c.Salt);
        c.State = NetConnectionState.Disconnected;
        c.DisconnectReason = reason;
        _byAddress.Remove(c.Address);
        _connections.Remove(c);
        c.ReleaseBuffers();
        if (Transport is UdpTransport udp) udp.Forget(c.Address);
        ClientDisconnected?.Invoke(c, reason);
    }
}

/// <summary>Client side of the message layer.</summary>
public sealed class NetClient : NetHost
{
    private NetConnection? _connection;

    public NetClient(ITransport transport, NetConfig? config = null, bool ownsTransport = true, ulong seed = 0)
        : base(transport, config, ownsTransport, seed) { }

    /// <summary>Raised when the server accepts the connection.</summary>
    public event Action<NetConnection>? Connected;

    /// <summary>Raised when the connection ends (or fails to start).</summary>
    public event Action<DisconnectReason>? Disconnected;

    /// <summary>The connection to the server (null before <see cref="Connect"/>).</summary>
    public NetConnection? Connection => _connection;

    /// <summary>Current state.</summary>
    public NetConnectionState State => _connection?.State ?? NetConnectionState.Disconnected;

    /// <summary>True once connected.</summary>
    public bool IsConnected => State == NetConnectionState.Connected;

    /// <summary>Starts connecting; the handshake proceeds during <see cref="NetHost.Update"/>.</summary>
    public void Connect(NetAddress server, double now)
    {
        if (_connection is { State: not NetConnectionState.Disconnected }) throw new InvalidOperationException("Already connected or connecting.");
        _connection = new NetConnection(this, server, 0)
        {
            State = NetConnectionState.Connecting,
            Salt = Random.NextUInt() | ((ulong)Random.NextUInt() << 32) | 1,
            ConnectStart = now,
            LastConnectAttempt = double.NegativeInfinity,
            LastReceiveTime = now,
        };
    }

    /// <summary>Sends a message to the server.</summary>
    public bool Send(ReadOnlySpan<byte> message, NetDelivery delivery = NetDelivery.Unreliable)
        => _connection is { State: NetConnectionState.Connected } c && c.Send(message, delivery);

    /// <summary>Disconnects gracefully.</summary>
    public void Disconnect()
    {
        if (_connection is not null) DisconnectConnection(_connection, DisconnectReason.LocalRequest, true);
    }

    private protected override void OnPacket(byte type, ref BitReader r, NetAddress from, double now)
    {
        var c = _connection;
        if (c is null || from != c.Address || c.State == NetConnectionState.Disconnected) return;
        switch (type)
        {
            case PacketConnectAccept:
            {
                ulong salt = r.ReadUInt64();
                int id = (int)r.ReadVarUInt();
                if (r.Overflowed || salt != c.Salt || c.State != NetConnectionState.Connecting) return;
                c.Id = id;
                c.State = NetConnectionState.Connected;
                c.LastReceiveTime = now;
                Connected?.Invoke(c);
                return;
            }
            case PacketConnectDenied:
            {
                ulong salt = r.ReadUInt64();
                var reason = (DisconnectReason)r.ReadVarUInt();
                if (salt == c.Salt) DisconnectConnection(c, reason, false);
                return;
            }
            case PacketDisconnect:
                if (r.ReadUInt64() == c.Salt) DisconnectConnection(c, DisconnectReason.RemoteRequest, false);
                return;
            case PacketData:
                if (c.State == NetConnectionState.Connected) c.OnDataPacket(ref r, now);
                return;
        }
    }

    private protected override void OnUpdate(double now)
    {
        var c = _connection;
        if (c is null) return;
        if (c.State == NetConnectionState.Connecting)
        {
            if (now - c.ConnectStart > Config.ConnectTimeoutSeconds) { DisconnectConnection(c, DisconnectReason.ConnectTimeout, false); return; }
            if (now - c.LastConnectAttempt >= Config.ConnectRetryInterval)
            {
                c.LastConnectAttempt = now;
                SendControl(c.Address, PacketConnectRequest, c.Salt);
            }
            return;
        }
        if (c.State != NetConnectionState.Connected) return;
        if (TimedOut(c, now)) { DisconnectConnection(c, DisconnectReason.Timeout, false); return; }
        FlushConnection(c, now);
    }

    internal override void DisconnectConnection(NetConnection c, DisconnectReason reason, bool notifyRemote)
    {
        if (c.State == NetConnectionState.Disconnected) return;
        if (notifyRemote && c.State == NetConnectionState.Connected)
            for (int i = 0; i < 3; i++) SendControl(c.Address, PacketDisconnect, c.Salt);
        c.State = NetConnectionState.Disconnected;
        c.DisconnectReason = reason;
        c.ReleaseBuffers();
        Disconnected?.Invoke(reason);
    }
}

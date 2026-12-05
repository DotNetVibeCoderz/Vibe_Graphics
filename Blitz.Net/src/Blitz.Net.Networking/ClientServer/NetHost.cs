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
    private readonly byte[]? _cipherBuffer;
    private readonly byte[]? _plainBuffer;
    private long _sealed, _opened, _rejected, _replayed, _handshakesFailed;
    private readonly bool _ownsTransport;
    private protected FastRandom Random;

    private protected NetHost(ITransport transport, NetConfig? config, bool ownsTransport, ulong seed)
    {
        Transport = transport ?? throw new ArgumentNullException(nameof(transport));
        Config = config ?? new NetConfig();
        _ownsTransport = ownsTransport;
        _receiveBuffer = new byte[Math.Max(2048, transport.MaxPacketSize)];
        if (Config.Security is not null)
        {
            if (!NetSecurity.IsSupported) throw new PlatformNotSupportedException("AES-GCM is not available on this platform, so NetConfig.Security cannot be used.");
            // Plaintext packets leave room for the counter and tag added by sealing.
            _sendBuffer = new byte[transport.MaxPacketSize - SecureChannel.Overhead];
            _cipherBuffer = new byte[transport.MaxPacketSize];
            _plainBuffer = new byte[_receiveBuffer.Length];
        }
        else _sendBuffer = new byte[transport.MaxPacketSize];
        Random = new FastRandom(seed == 0 ? (ulong)Environment.TickCount64 ^ 0x9E3779B97F4A7C15UL : seed);
    }

    /// <summary>The underlying transport.</summary>
    public ITransport Transport { get; }

    /// <summary>Configuration.</summary>
    public NetConfig Config { get; }

    /// <summary>Time passed to the last <see cref="Update"/>.</summary>
    public double Time { get; private set; }

    internal int MaxPayload => _sendBuffer.Length;

    /// <summary>True when <see cref="NetConfig.Security"/> is set.</summary>
    public bool IsSecure => Config.Security is not null;

    /// <summary>Encryption counters (all zero when <see cref="NetConfig.Security"/> is not set).</summary>
    public NetSecurityStats SecurityStats => new(_sealed, _opened, _rejected, _replayed, _handshakesFailed);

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
            if (_plainBuffer is not null && (type == PacketData || type == PacketDisconnect))
            {
                // Secure mode: data and disconnect packets must authenticate before anything reads them.
                var conn = FindConnection(from);
                if (conn?.Secure is null) continue;
                var result = conn.Secure.Open(_receiveBuffer.AsSpan(0, len), _plainBuffer, out int plain);
                if (result != SecureChannel.OpenResult.Ok)
                {
                    conn.PacketsRejected++;
                    if (result == SecureChannel.OpenResult.Replay) _replayed++; else _rejected++;
                    continue;
                }
                _opened++;
                var pr = new BitReader(_plainBuffer.AsSpan(0, plain));
                OnPacket(type, ref pr, from, now);
                continue;
            }
            OnPacket(type, ref r, from, now);
        }
        OnUpdate(now);
    }

    private protected abstract void OnPacket(byte type, ref BitReader reader, NetAddress from, double now);

    private protected abstract void OnUpdate(double now);

    internal abstract void DisconnectConnection(NetConnection connection, DisconnectReason reason, bool notifyRemote);

    /// <summary>The connection (any state) bound to a remote address, if any.</summary>
    private protected abstract NetConnection? FindConnection(NetAddress from);

    /// <summary>Sends a connection-bound packet (data or disconnect), sealing it when the connection is secure.</summary>
    internal void SendConnectionPacket(NetConnection c, ReadOnlySpan<byte> packet)
    {
        if (c.Secure is { } secure && _cipherBuffer is not null)
        {
            int n = secure.Seal(packet, _cipherBuffer);
            _sealed++;
            Transport.Send(c.Address, _cipherBuffer.AsSpan(0, n));
        }
        else Transport.Send(c.Address, packet);
    }

    /// <summary>Sends a disconnect notification (sealed when secure) three times, since it is unacknowledged.</summary>
    private protected void SendDisconnect(NetConnection c)
    {
        Span<byte> buf = stackalloc byte[16];
        var w = new BitWriter(buf);
        WriteHeader(ref w, PacketDisconnect);
        w.WriteUInt64(c.Salt);
        int n = w.BytesWritten;
        for (int i = 0; i < 3; i++) SendConnectionPacket(c, buf[..n]);
    }

    private protected void CountHandshakeFailure() => _handshakesFailed++;

    private protected Span<byte> SendBuffer => _sendBuffer;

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

    private protected override NetConnection? FindConnection(NetAddress from) => _byAddress.GetValueOrDefault(from);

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
                    if (conn.Salt == salt) SendAccept(conn); // lost accept: resend
                    return;
                }
                if (_connections.Count >= Config.MaxClients)
                {
                    SendControl(from, PacketConnectDenied, salt, (long)DisconnectReason.ServerFull);
                    return;
                }
                SecureChannel? secure = null;
                byte[]? acceptExtras = null;
                if (Config.Security is { } security)
                {
                    if (!TryServerHandshake(security, ref r, salt, out secure, out acceptExtras))
                    {
                        CountHandshakeFailure();
                        SendControl(from, PacketConnectDenied, salt, (long)DisconnectReason.HandshakeFailed);
                        return;
                    }
                }
                conn = new NetConnection(this, from, ++_nextClientId)
                {
                    Salt = salt, State = NetConnectionState.Connected, LastReceiveTime = now,
                    Secure = secure, HandshakeData = acceptExtras,
                };
                _byAddress[from] = conn;
                _connections.Add(conn);
                SendAccept(conn);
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

    private bool TryServerHandshake(NetSecurity security, ref BitReader r, ulong salt, out SecureChannel? secure, out byte[]? extras)
    {
        secure = null; extras = null;
        byte version = r.ReadByte();
        Span<byte> clientPublic = stackalloc byte[SecureHandshake.PublicKeySize];
        r.ReadBytes(clientPublic);
        if (r.Overflowed || version != SecureHandshake.Version) return false;
        using var ephemeral = SecureHandshake.CreateEphemeral();
        Span<byte> serverPublic = stackalloc byte[SecureHandshake.PublicKeySize];
        SecureHandshake.ExportPublic(ephemeral, serverPublic);
        Span<byte> transcript = stackalloc byte[32];
        SecureHandshake.Transcript(Config.ProtocolId, salt, clientPublic, serverPublic, transcript);
        secure = SecureHandshake.Derive(ephemeral, clientPublic, transcript, isServer: true);
        if (secure is null) return false;
        // extras = version, server public key, signature flag, [signature]
        bool signed = security.ServerIdentity is not null;
        extras = new byte[1 + SecureHandshake.PublicKeySize + 1 + (signed ? SecureHandshake.SignatureSize : 0)];
        extras[0] = SecureHandshake.Version;
        serverPublic.CopyTo(extras.AsSpan(1));
        extras[1 + SecureHandshake.PublicKeySize] = signed ? (byte)1 : (byte)0;
        if (signed)
        {
            int written = security.ServerIdentity!.SignHash(transcript, extras.AsSpan(2 + SecureHandshake.PublicKeySize), System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            if (written != SecureHandshake.SignatureSize) { secure.Dispose(); secure = null; return false; }
        }
        return true;
    }

    private void SendAccept(NetConnection conn)
    {
        var buffer = SendBuffer;
        var w = new BitWriter(buffer);
        WriteHeader(ref w, PacketConnectAccept);
        w.WriteUInt64(conn.Salt);
        w.WriteVarUInt((ulong)conn.Id);
        if (conn.HandshakeData is { } extras) w.WriteBytes(extras);
        Transport.Send(conn.Address, buffer[..w.BytesWritten]);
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
        if (notifyRemote) SendDisconnect(c);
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
        _connection?.ReleaseBuffers();
        _connection = new NetConnection(this, server, 0)
        {
            State = NetConnectionState.Connecting,
            Salt = Random.NextUInt() | ((ulong)Random.NextUInt() << 32) | 1,
            ConnectStart = now,
            LastConnectAttempt = double.NegativeInfinity,
            LastReceiveTime = now,
        };
        if (Config.Security is not null)
        {
            var key = SecureHandshake.CreateEphemeral();
            _connection.HandshakeKey = key;
            _connection.HandshakeData = new byte[SecureHandshake.PublicKeySize];
            SecureHandshake.ExportPublic(key, _connection.HandshakeData);
        }
    }

    private protected override NetConnection? FindConnection(NetAddress from)
        => _connection is { } c && c.Address == from ? c : null;

    private void SendConnectRequest(NetConnection c)
    {
        var buffer = SendBuffer;
        var w = new BitWriter(buffer);
        WriteHeader(ref w, PacketConnectRequest);
        w.WriteUInt64(c.Salt);
        if (c.HandshakeData is { } pub)
        {
            w.WriteByte(SecureHandshake.Version);
            w.WriteBytes(pub);
        }
        Transport.Send(c.Address, buffer[..w.BytesWritten]);
    }

    /// <summary>Validates the server's half of the secure handshake and derives the channel.</summary>
    private bool TryClientHandshake(NetSecurity security, NetConnection c, ref BitReader r)
    {
        byte version = r.ReadByte();
        Span<byte> serverPublic = stackalloc byte[SecureHandshake.PublicKeySize];
        r.ReadBytes(serverPublic);
        bool signed = r.ReadByte() == 1;
        Span<byte> signature = stackalloc byte[SecureHandshake.SignatureSize];
        if (signed) r.ReadBytes(signature);
        if (r.Overflowed || version != SecureHandshake.Version || c.HandshakeKey is null || c.HandshakeData is null) return false;
        Span<byte> transcript = stackalloc byte[32];
        SecureHandshake.Transcript(Config.ProtocolId, c.Salt, c.HandshakeData, serverPublic, transcript);
        if (security.GetPinnedVerifier() is { } pinned)
        {
            if (!signed) return false;
            if (!pinned.VerifyHash(transcript, signature, System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return false;
        }
        var channel = SecureHandshake.Derive(c.HandshakeKey, serverPublic, transcript, isServer: false);
        if (channel is null) return false;
        c.Secure = channel;
        c.HandshakeKey.Dispose();
        c.HandshakeKey = null;
        return true;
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
                if (Config.Security is { } security && !TryClientHandshake(security, c, ref r))
                {
                    CountHandshakeFailure();
                    DisconnectConnection(c, DisconnectReason.HandshakeFailed, false);
                    return;
                }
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
                SendConnectRequest(c);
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
        if (notifyRemote && c.State == NetConnectionState.Connected) SendDisconnect(c);
        c.State = NetConnectionState.Disconnected;
        c.DisconnectReason = reason;
        c.ReleaseBuffers();
        Disconnected?.Invoke(reason);
    }
}

using System.Buffers;

namespace Blitz.Net.Networking;

/// <summary>How a message is delivered.</summary>
public enum NetDelivery : byte
{
    /// <summary>Fire and forget: may be lost, duplicated packets are filtered. Use for state snapshots and inputs.</summary>
    Unreliable = 0,
    /// <summary>Resent until acknowledged and delivered exactly once, in send order. Use for chat, RPCs, spawns.</summary>
    ReliableOrdered = 1,
}

/// <summary>Connection lifecycle state.</summary>
public enum NetConnectionState { Connecting, Connected, Disconnected }

/// <summary>Why a connection ended.</summary>
public enum DisconnectReason { None, Timeout, LocalRequest, RemoteRequest, ServerFull, ConnectTimeout, HandshakeFailed }

/// <summary>Callback for received messages. The span is only valid during the call.</summary>
public delegate void NetMessageHandler(NetConnection connection, ReadOnlySpan<byte> message, NetDelivery delivery);

/// <summary>Tunables shared by <see cref="NetServer"/> and <see cref="NetClient"/>.</summary>
public sealed class NetConfig
{
    /// <summary>Packets not starting with this id are ignored (different game/version).</summary>
    public ushort ProtocolId { get; init; } = 0xB17E;
    /// <summary>Silence after which a connection is dropped.</summary>
    public double TimeoutSeconds { get; init; } = 5;
    /// <summary>Send an empty packet if nothing was sent for this long (keeps acks and RTT flowing).</summary>
    public double KeepAliveInterval { get; init; } = 0.1;
    /// <summary>Client connect request resend interval.</summary>
    public double ConnectRetryInterval { get; init; } = 0.2;
    /// <summary>Give up connecting after this long.</summary>
    public double ConnectTimeoutSeconds { get; init; } = 5;
    /// <summary>Server capacity.</summary>
    public int MaxClients { get; init; } = 16;
    /// <summary>
    /// Opt-in encryption (ECDH handshake + AES-GCM per packet). Both ends must agree: a secure client cannot talk to a
    /// plain server or vice versa (the handshake fails with <see cref="DisconnectReason.HandshakeFailed"/>).
    /// </summary>
    public NetSecurity? Security { get; init; }
}

/// <summary>
/// One end of a client/server link: packet sequence numbers, ack bitfields (each packet acknowledges the last 33
/// received packets, so acks survive loss without dedicated ack packets), RTT estimation, keep-alives and a
/// reliable-ordered channel layered on the packet acks (a reliable message is resent in later packets until a packet
/// carrying it is acked).
/// </summary>
public sealed class NetConnection
{
    internal const int MaxReliablePerPacket = 16;
    private const int SentRing = 256;
    private const int RecvRing = 256;
    private const int ReliableWindow = 256;
    private const byte MsgUnreliable = 0, MsgReliable = 1, MsgEnd = 0xFF;

    private readonly NetHost _host;
    // packet sequencing
    private ushort _localSeq;
    private ushort _remoteSeq;
    private bool _hasRemoteSeq;
    private readonly ushort[] _recvSeq = new ushort[RecvRing];
    private readonly bool[] _recvValid = new bool[RecvRing];
    private readonly SentPacket[] _sent = new SentPacket[SentRing];
    private readonly ushort[] _sentReliable = new ushort[SentRing * MaxReliablePerPacket];
    // reliable out
    private readonly OutMessage[] _relOut = new OutMessage[ReliableWindow];
    private ushort _relNextId, _relOldest;
    // reliable in
    private readonly InMessage[] _relIn = new InMessage[ReliableWindow];
    private ushort _relExpected;
    // unreliable out queue
    private byte[] _unrel = new byte[1024];
    private int _unrelLength, _unrelRead;

    internal NetConnection(NetHost host, NetAddress address, int id)
    {
        _host = host;
        Address = address;
        Id = id;
    }

    /// <summary>Remote address.</summary>
    public NetAddress Address { get; }
    /// <summary>Server-assigned client id (0 until connected on the client side).</summary>
    public int Id { get; internal set; }
    /// <summary>Lifecycle state.</summary>
    public NetConnectionState State { get; internal set; }
    /// <summary>Why the connection ended.</summary>
    public DisconnectReason DisconnectReason { get; internal set; }
    /// <summary>Smoothed round-trip time in seconds (0 until the first ack).</summary>
    public double Rtt { get; private set; }
    /// <summary>Time of the last packet received.</summary>
    public double LastReceiveTime { get; internal set; }
    /// <summary>Time of the last packet sent.</summary>
    public double LastSendTime { get; private set; }
    /// <summary>Free slot for game data (player object...).</summary>
    public object? UserData { get; set; }
    public long PacketsSent { get; private set; }
    public long PacketsReceived { get; private set; }
    public long PacketsAcked { get; private set; }
    /// <summary>Reliable messages sent more than once.</summary>
    public long ReliableResends { get; private set; }
    /// <summary>Reliable messages waiting for acknowledgement.</summary>
    public int PendingReliable => (ushort)(_relNextId - _relOldest);

    internal ulong Salt;
    internal SecureChannel? Secure;
    internal System.Security.Cryptography.ECDiffieHellman? HandshakeKey;
    internal byte[]? HandshakeData; // client: own public key; server: accept extras (public key + signature)

    /// <summary>True once the handshake established AES-GCM keys for this connection.</summary>
    public bool IsEncrypted => Secure is not null;

    /// <summary>Packets from this peer dropped because they failed authentication or were replays.</summary>
    public long PacketsRejected { get; internal set; }
    internal double ConnectStart, LastConnectAttempt;

    /// <summary>Largest single message.</summary>
    public int MaxMessageSize => _host.MaxPayload - 24;

    /// <summary>Queues a message; it goes out on the next <see cref="NetHost.Update"/>. Returns false if it cannot be queued.</summary>
    public bool Send(ReadOnlySpan<byte> message, NetDelivery delivery)
    {
        if (State == NetConnectionState.Disconnected || message.Length > MaxMessageSize) return false;
        if (delivery == NetDelivery.ReliableOrdered)
        {
            if (PendingReliable >= ReliableWindow - 1) return false; // window full: caller should slow down
            ushort id = _relNextId++;
            ref var m = ref _relOut[id % ReliableWindow];
            if (m.Data is null || m.Data.Length < message.Length)
            {
                if (m.Data is not null) ArrayPool<byte>.Shared.Return(m.Data);
                m.Data = ArrayPool<byte>.Shared.Rent(Math.Max(64, message.Length));
            }
            message.CopyTo(m.Data);
            m.Length = message.Length;
            m.Id = id;
            m.Used = true;
            m.Acked = false;
            m.LastSent = double.NegativeInfinity;
            m.SendCount = 0;
            return true;
        }
        int need = _unrelLength + 3 + message.Length;
        if (need > _unrel.Length) Array.Resize(ref _unrel, Math.Max(need, _unrel.Length * 2));
        _unrel[_unrelLength++] = (byte)message.Length;
        _unrel[_unrelLength++] = (byte)(message.Length >> 8);
        message.CopyTo(_unrel.AsSpan(_unrelLength));
        _unrelLength += message.Length;
        return true;
    }

    /// <summary>Requests a graceful disconnect.</summary>
    public void Disconnect() => _host.DisconnectConnection(this, DisconnectReason.LocalRequest, notifyRemote: true);

    internal static bool SeqGreater(ushort a, ushort b) => (a > b && a - b <= 32768) || (a < b && b - a > 32768);

    internal void Flush(double now, Span<byte> buffer)
    {
        double resend = Math.Max(0.03, (Rtt > 0 ? Rtt : 0.1) * 1.25);
        for (int packets = 0; packets < 8; packets++)
        {
            var w = new BitWriter(buffer);
            _host.WriteHeader(ref w, NetHost.PacketData);
            ushort seq = _localSeq++;
            w.WriteUInt16(seq);
            w.WriteUInt16(_remoteSeq);
            w.WriteUInt32(BuildAckBits());

            ref var sent = ref _sent[seq % SentRing];
            sent = new SentPacket { Seq = seq, Valid = true, Time = now, ReliableCount = 0 };
            int messages = 0;
            bool moreWaiting = false;

            for (ushort id = _relOldest; id != _relNextId; id++)
            {
                ref var m = ref _relOut[id % ReliableWindow];
                if (!m.Used || m.Acked || now - m.LastSent < resend) continue;
                if (sent.ReliableCount >= MaxReliablePerPacket || w.BitsAvailable / 8 < m.Length + 8) { moreWaiting = true; break; }
                w.WriteByte(MsgReliable);
                w.WriteUInt16(m.Id);
                w.WriteBlock(m.Data.AsSpan(0, m.Length));
                if (m.SendCount++ > 0) ReliableResends++;
                m.LastSent = now;
                _sentReliable[(seq % SentRing) * MaxReliablePerPacket + sent.ReliableCount++] = m.Id;
                messages++;
            }
            while (_unrelRead < _unrelLength)
            {
                int len = _unrel[_unrelRead] | (_unrel[_unrelRead + 1] << 8);
                if (w.BitsAvailable / 8 < len + 8) { moreWaiting = true; break; }
                w.WriteByte(MsgUnreliable);
                w.WriteBlock(_unrel.AsSpan(_unrelRead + 2, len));
                _unrelRead += 2 + len;
                messages++;
            }
            if (_unrelRead >= _unrelLength) _unrelRead = _unrelLength = 0;
            w.WriteByte(MsgEnd);

            if (messages == 0 && now - LastSendTime < _host.Config.KeepAliveInterval)
            {
                sent.Valid = false;
                _localSeq--; // nothing to send: give the sequence number back
                return;
            }
            _host.SendConnectionPacket(this, buffer[..w.BytesWritten]);
            LastSendTime = now;
            PacketsSent++;
            if (!moreWaiting) return;
        }
    }

    private uint BuildAckBits()
    {
        if (!_hasRemoteSeq) return 0;
        uint bits = 0;
        for (int i = 1; i <= 32; i++)
        {
            ushort s = (ushort)(_remoteSeq - i);
            int slot = s % RecvRing;
            if (_recvValid[slot] && _recvSeq[slot] == s) bits |= 1u << (i - 1);
        }
        return bits;
    }

    internal void OnDataPacket(ref BitReader r, double now)
    {
        ushort seq = r.ReadUInt16();
        ushort ack = r.ReadUInt16();
        uint ackBits = r.ReadUInt32();
        if (r.Overflowed) return;

        int slot = seq % RecvRing;
        if (_recvValid[slot] && _recvSeq[slot] == seq) return; // duplicate packet
        if (_hasRemoteSeq && SeqGreater(_remoteSeq, seq) && (ushort)(_remoteSeq - seq) >= RecvRing) return; // too old
        if (!_hasRemoteSeq || SeqGreater(seq, _remoteSeq))
        {
            // Invalidate slots skipped over so stale entries from 256 packets ago are not acked by mistake.
            if (_hasRemoteSeq)
            {
                if ((ushort)(seq - _remoteSeq) >= RecvRing) Array.Clear(_recvValid);
                else for (ushort s = (ushort)(_remoteSeq + 1); s != seq; s++) _recvValid[s % RecvRing] = false;
            }
            _remoteSeq = seq;
            _hasRemoteSeq = true;
        }
        _recvValid[slot] = true;
        _recvSeq[slot] = seq;
        LastReceiveTime = now;
        PacketsReceived++;

        ProcessAck(ack, now);
        for (int i = 1; i <= 32; i++)
            if ((ackBits & (1u << (i - 1))) != 0) ProcessAck((ushort)(ack - i), now);

        while (true)
        {
            byte kind = r.ReadByte();
            if (r.Overflowed || kind == MsgEnd) break;
            if (kind == MsgUnreliable)
            {
                var payload = r.ReadBlockSpan();
                if (r.Overflowed) break;
                _host.Deliver(this, payload, NetDelivery.Unreliable);
            }
            else if (kind == MsgReliable)
            {
                ushort id = r.ReadUInt16();
                var payload = r.ReadBlockSpan();
                if (r.Overflowed) break;
                ReceiveReliable(id, payload);
            }
            else break;
            if (State == NetConnectionState.Disconnected) break;
        }
    }

    private void ProcessAck(ushort seq, double now)
    {
        ref var p = ref _sent[seq % SentRing];
        if (!p.Valid || p.Seq != seq || p.Acked) return;
        p.Acked = true;
        PacketsAcked++;
        double sample = now - p.Time;
        Rtt = Rtt <= 0 ? sample : Rtt + (sample - Rtt) * 0.1;
        int baseIndex = (seq % SentRing) * MaxReliablePerPacket;
        for (int i = 0; i < p.ReliableCount; i++)
        {
            ushort id = _sentReliable[baseIndex + i];
            ref var m = ref _relOut[id % ReliableWindow];
            if (m.Used && m.Id == id) m.Acked = true;
        }
        while (_relOldest != _relNextId)
        {
            ref var m = ref _relOut[_relOldest % ReliableWindow];
            if (!m.Acked) break;
            m.Used = false;
            _relOldest++;
        }
    }

    private void ReceiveReliable(ushort id, ReadOnlySpan<byte> payload)
    {
        if (id == _relExpected)
        {
            _relExpected++;
            _host.Deliver(this, payload, NetDelivery.ReliableOrdered);
            // Drain buffered successors.
            while (State != NetConnectionState.Disconnected)
            {
                ref var next = ref _relIn[_relExpected % ReliableWindow];
                if (!next.Has || next.Id != _relExpected) break;
                next.Has = false;
                _relExpected++;
                _host.Deliver(this, next.Data.AsSpan(0, next.Length), NetDelivery.ReliableOrdered);
            }
            return;
        }
        if (!SeqGreater(id, _relExpected) || (ushort)(id - _relExpected) >= ReliableWindow) return; // old duplicate
        ref var m = ref _relIn[id % ReliableWindow];
        if (m.Has && m.Id == id) return;
        if (m.Data is null || m.Data.Length < payload.Length)
        {
            if (m.Data is not null) ArrayPool<byte>.Shared.Return(m.Data);
            m.Data = ArrayPool<byte>.Shared.Rent(Math.Max(64, payload.Length));
        }
        payload.CopyTo(m.Data);
        m.Length = payload.Length;
        m.Id = id;
        m.Has = true;
    }

    internal void ReleaseBuffers()
    {
        for (int i = 0; i < _relOut.Length; i++)
            if (_relOut[i].Data is { } d) { ArrayPool<byte>.Shared.Return(d); _relOut[i].Data = null!; }
        for (int i = 0; i < _relIn.Length; i++)
            if (_relIn[i].Data is { } d) { ArrayPool<byte>.Shared.Return(d); _relIn[i].Data = null!; }
        Secure?.Dispose();
        Secure = null;
        HandshakeKey?.Dispose();
        HandshakeKey = null;
    }

    public override string ToString() => $"NetConnection #{Id} {Address} {State} rtt={Rtt * 1000:0}ms";

    private struct SentPacket
    {
        public ushort Seq;
        public bool Valid, Acked;
        public double Time;
        public int ReliableCount;
    }

    private struct OutMessage
    {
        public bool Used, Acked;
        public ushort Id;
        public byte[] Data;
        public int Length, SendCount;
        public double LastSent;
    }

    private struct InMessage
    {
        public bool Has;
        public ushort Id;
        public byte[] Data;
        public int Length;
    }
}

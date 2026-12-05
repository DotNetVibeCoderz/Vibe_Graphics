using System.Text;
using Blitz.Net.Networking;

namespace Blitz.Net.Networking.Tests;

/// <summary>A transport decorator that lets a test tamper with, record or replay outgoing packets.</summary>
internal sealed class InterceptTransport(ITransport inner) : ITransport
{
    public delegate void Mutator(Span<byte> packet);

    public Mutator? OnSend { get; set; }
    public List<(NetAddress To, byte[] Data)> Recorded { get; } = [];
    public bool Record { get; set; }

    public NetAddress LocalAddress => inner.LocalAddress;
    public int MaxPacketSize => inner.MaxPacketSize;

    public void Send(NetAddress to, ReadOnlySpan<byte> payload)
    {
        if (Record) Recorded.Add((to, payload.ToArray()));
        if (OnSend is null) { inner.Send(to, payload); return; }
        Span<byte> copy = stackalloc byte[payload.Length];
        payload.CopyTo(copy);
        OnSend(copy);
        inner.Send(to, copy);
    }

    /// <summary>Sends raw bytes unchanged (used to replay a recorded packet).</summary>
    public void Inject(NetAddress to, ReadOnlySpan<byte> payload) => inner.Send(to, payload);

    public bool TryReceive(Span<byte> buffer, out int length, out NetAddress from) => inner.TryReceive(buffer, out length, out from);
    public void Dispose() => inner.Dispose();
}

public class SecurityTests
{
    private const byte PacketData = 5;

    private static (NetServer Server, NetClient Client, InterceptTransport ClientWire, LoopbackNetwork Net, LoopbackTransport ServerEnd) Pair(
        NetConfig serverConfig, NetConfig clientConfig, LoopbackConditions conditions = default, ulong seed = 3)
    {
        var net = new LoopbackNetwork(conditions, seed);
        var s = net.CreateEndpoint();
        var c = new InterceptTransport(net.CreateEndpoint());
        var server = new NetServer(s, serverConfig, seed: 11);
        var client = new NetClient(c, clientConfig, seed: 12);
        return (server, client, c, net, s);
    }

    private static void Pump(LoopbackNetwork net, NetServer server, NetClient client, ref double t, int steps)
    {
        for (int i = 0; i < steps; i++)
        {
            t += 1 / 60.0;
            net.Advance(1 / 60.0);
            client.Update(t);
            server.Update(t);
        }
    }

    private static NetConfig Secure(NetSecurity? s = null) => new() { Security = s ?? new NetSecurity() };

    [Fact]
    public void Encrypted_Reliable_Channel_Survives_Loss_And_Delivers_In_Order()
    {
        using var identity = NetSecurity.CreateIdentity();
        var (server, client, _, net, _) = Pair(
            Secure(new NetSecurity { ServerIdentity = identity }),
            Secure(new NetSecurity { PinnedServerKey = NetSecurity.ExportPublicKey(identity) }),
            new LoopbackConditions(0.02, 0.01, lossRate: 0.2f, duplicateRate: 0.05f));
        var received = new List<string>();
        server.MessageReceived += (c, msg, d) => { if (d == NetDelivery.ReliableOrdered) received.Add(Encoding.UTF8.GetString(msg)); };
        double t = 0;
        client.Connect(new NetAddress(1), t);
        Pump(net, server, client, ref t, 120);
        Assert.True(client.IsConnected);
        Assert.True(client.Connection!.IsEncrypted);
        Assert.True(server.Connections[0].IsEncrypted);

        for (int i = 0; i < 150; i++)
        {
            Assert.True(client.Send(Encoding.UTF8.GetBytes($"msg {i}"), NetDelivery.ReliableOrdered));
            Pump(net, server, client, ref t, 1);
        }
        Pump(net, server, client, ref t, 300);
        Assert.Equal(150, received.Count);
        for (int i = 0; i < 150; i++) Assert.Equal($"msg {i}", received[i]);
        Assert.True(client.SecurityStats.PacketsSealed > 150);
        Assert.True(server.SecurityStats.PacketsOpened > 100);
        Assert.Equal(0, server.SecurityStats.PacketsRejected);
    }

    [Fact]
    public void Wire_Does_Not_Contain_Plaintext()
    {
        var (server, client, wire, net, _) = Pair(Secure(), Secure());
        double t = 0;
        client.Connect(new NetAddress(1), t);
        Pump(net, server, client, ref t, 30);
        wire.Record = true;
        client.Send("TOP-SECRET-PAYLOAD"u8, NetDelivery.ReliableOrdered);
        Pump(net, server, client, ref t, 5);
        Assert.NotEmpty(wire.Recorded);
        var needle = "TOP-SECRET"u8.ToArray();
        foreach (var (_, data) in wire.Recorded) Assert.True(data.AsSpan().IndexOf(needle) < 0);
    }

    [Fact]
    public void Tampered_Packet_Is_Dropped_And_Counted()
    {
        var (server, client, wire, net, _) = Pair(Secure(), Secure());
        var got = new List<string>();
        server.MessageReceived += (c, msg, d) => got.Add(Encoding.UTF8.GetString(msg));
        double t = 0;
        client.Connect(new NetAddress(1), t);
        Pump(net, server, client, ref t, 30);
        Assert.True(client.IsConnected);

        // Flip one ciphertext bit in every data packet.
        wire.OnSend = p => { if (p.Length > 20 && p[2] == PacketData) p[^20] ^= 0x01; };
        client.Send("hello"u8, NetDelivery.ReliableOrdered);
        Pump(net, server, client, ref t, 20);
        Assert.Empty(got);
        Assert.True(server.SecurityStats.PacketsRejected > 0);
        Assert.True(server.Connections[0].PacketsRejected > 0);

        // Stop tampering: the reliable channel resends and the message gets through exactly once.
        wire.OnSend = null;
        Pump(net, server, client, ref t, 30);
        Assert.Equal(["hello"], got);
    }

    [Fact]
    public void Tampered_Header_Is_Dropped()
    {
        var (server, client, wire, net, _) = Pair(Secure(), Secure());
        double t = 0;
        client.Connect(new NetAddress(1), t);
        Pump(net, server, client, ref t, 30);
        // The counter is authenticated as associated data: changing it must fail authentication.
        wire.OnSend = p => { if (p[2] == PacketData) p[3] ^= 0x40; };
        long before = server.SecurityStats.PacketsRejected;
        client.Send("x"u8, NetDelivery.Unreliable);
        Pump(net, server, client, ref t, 3);
        Assert.True(server.SecurityStats.PacketsRejected > before);
    }

    [Fact]
    public void Replayed_Packet_Is_Dropped()
    {
        var (server, client, wire, net, _) = Pair(Secure(), Secure());
        int delivered = 0;
        server.MessageReceived += (c, msg, d) => { if (msg.SequenceEqual("buy 1 sword"u8)) delivered++; };
        double t = 0;
        client.Connect(new NetAddress(1), t);
        Pump(net, server, client, ref t, 30);
        wire.Record = true;
        client.Send("buy 1 sword"u8, NetDelivery.Unreliable);
        Pump(net, server, client, ref t, 2);
        wire.Record = false;
        Assert.Equal(1, delivered);
        var captured = wire.Recorded.First(r => r.Data[2] == PacketData);

        for (int i = 0; i < 3; i++) wire.Inject(captured.To, captured.Data);
        Pump(net, server, client, ref t, 3);
        Assert.Equal(1, delivered);
        Assert.True(server.SecurityStats.PacketsReplayed >= 3);
    }

    [Fact]
    public void Wrong_Server_Key_Fails_Handshake()
    {
        using var real = NetSecurity.CreateIdentity();
        using var impostor = NetSecurity.CreateIdentity();
        var (server, client, _, net, _) = Pair(
            Secure(new NetSecurity { ServerIdentity = impostor }),
            Secure(new NetSecurity { PinnedServerKey = NetSecurity.ExportPublicKey(real) }));
        DisconnectReason? reason = null;
        client.Disconnected += r => reason = r;
        double t = 0;
        client.Connect(new NetAddress(1), t);
        Pump(net, server, client, ref t, 30);
        Assert.False(client.IsConnected);
        Assert.Equal(DisconnectReason.HandshakeFailed, reason);
        Assert.Equal(1, client.SecurityStats.HandshakesFailed);
    }

    [Fact]
    public void Unsigned_Server_Fails_When_Client_Pins_A_Key()
    {
        using var real = NetSecurity.CreateIdentity();
        var (server, client, _, net, _) = Pair(Secure(), Secure(new NetSecurity { PinnedServerKey = NetSecurity.ExportPublicKey(real) }));
        DisconnectReason? reason = null;
        client.Disconnected += r => reason = r;
        double t = 0;
        client.Connect(new NetAddress(1), t);
        Pump(net, server, client, ref t, 30);
        Assert.Equal(DisconnectReason.HandshakeFailed, reason);
    }

    [Fact]
    public void Plain_Client_Cannot_Join_Secure_Server()
    {
        var (server, client, _, net, _) = Pair(Secure(), new NetConfig());
        DisconnectReason? reason = null;
        client.Disconnected += r => reason = r;
        double t = 0;
        client.Connect(new NetAddress(1), t);
        Pump(net, server, client, ref t, 30);
        Assert.Equal(DisconnectReason.HandshakeFailed, reason);
        Assert.Empty(server.Connections);
    }

    [Fact]
    public void Secure_Disconnect_Is_Authenticated()
    {
        var (server, client, wire, net, serverEnd) = Pair(Secure(), Secure());
        double t = 0;
        client.Connect(new NetAddress(1), t);
        Pump(net, server, client, ref t, 30);
        Assert.Single(server.Connections);
        // A spoofed plaintext disconnect from the client's address, carrying the (observable) salt, is ignored.
        Span<byte> fake = stackalloc byte[11];
        var w = new BitWriter(fake);
        w.WriteUInt16(0xB17E); w.WriteByte(4); w.WriteUInt64(server.Connections[0].Salt);
        wire.Inject(serverEnd.LocalAddress, fake);
        Pump(net, server, client, ref t, 3);
        Assert.Single(server.Connections);
        client.Disconnect();
        Pump(net, server, client, ref t, 3);
        Assert.Empty(server.Connections);
    }

    [Fact]
    public void Seal_And_Open_Do_Not_Allocate_When_Warm()
    {
        Span<byte> key1 = stackalloc byte[32], key2 = stackalloc byte[32];
        key1.Fill(1); key2.Fill(2);
        using var a = new SecureChannel(key1, key2, isServer: false);
        using var b = new SecureChannel(key2, key1, isServer: true);
        var packet = new byte[600];
        packet[0] = 0x7E; packet[1] = 0xB1; packet[2] = PacketData;
        var sealedBuf = new byte[700];
        var plain = new byte[700];
        for (int i = 0; i < 50; i++)
        {
            int n = a.Seal(packet, sealedBuf);
            Assert.Equal(SecureChannel.OpenResult.Ok, b.Open(sealedBuf.AsSpan(0, n), plain, out _));
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2000; i++)
        {
            int n = a.Seal(packet, sealedBuf);
            b.Open(sealedBuf.AsSpan(0, n), plain, out _);
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Replay_Window_Accepts_Reordered_But_Rejects_Duplicates_And_Ancient()
    {
        Span<byte> k = stackalloc byte[32];
        k.Fill(9);
        using var a = new SecureChannel(k, k, isServer: false);
        using var b = new SecureChannel(k, k, isServer: true);
        var pkt = new byte[16];
        var sealedPackets = new List<byte[]>();
        var buf = new byte[64];
        for (int i = 0; i < 1100; i++) { int n = a.Seal(pkt, buf); sealedPackets.Add(buf[..n]); }
        var plain = new byte[64];
        // nonce direction differs between a(client) and b(server): b expects direction 0 = client sends. OK.
        Assert.Equal(SecureChannel.OpenResult.Ok, b.Open(sealedPackets[5], plain, out _));
        Assert.Equal(SecureChannel.OpenResult.Ok, b.Open(sealedPackets[2], plain, out _));   // late but in window
        Assert.Equal(SecureChannel.OpenResult.Replay, b.Open(sealedPackets[2], plain, out _));
        Assert.Equal(SecureChannel.OpenResult.Ok, b.Open(sealedPackets[1099], plain, out _));
        Assert.Equal(SecureChannel.OpenResult.Replay, b.Open(sealedPackets[10], plain, out _)); // older than the window
    }
}

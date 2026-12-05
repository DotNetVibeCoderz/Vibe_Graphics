using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Blitz.Net.Networking;

/// <summary>
/// Per-connection AEAD state: one AES-256-GCM key per direction, a monotonically increasing 64-bit send counter and a
/// sliding replay window for the receive side. Seal/Open work on caller-provided spans and use stackalloc'd nonces, so
/// once constructed a channel never allocates.
/// </summary>
/// <remarks>
/// Packet layout (secure): <c>[header 3 bytes][counter u64 LE][ciphertext][tag 16]</c>. The header and counter are
/// authenticated as associated data. Nonce = <c>direction (u32 LE) || counter (u64 LE)</c>; because the keys are
/// already per-direction, the direction word is defence in depth against reflection.
/// </remarks>
internal sealed class SecureChannel : IDisposable
{
    public const int HeaderSize = 3;
    public const int CounterSize = 8;
    public const int TagSize = 16;
    /// <summary>Bytes added to a packet by sealing.</summary>
    public const int Overhead = CounterSize + TagSize;
    private const int WindowBits = 1024;

    private readonly AesGcm _send, _recv;
    private readonly uint _sendDirection, _recvDirection;
    private ulong _sendCounter;
    private ulong _highest;
    private readonly ulong[] _window = new ulong[WindowBits / 64];

    public SecureChannel(ReadOnlySpan<byte> sendKey, ReadOnlySpan<byte> receiveKey, bool isServer)
    {
        _send = new AesGcm(sendKey, TagSize);
        _recv = new AesGcm(receiveKey, TagSize);
        _sendDirection = isServer ? 1u : 0u;
        _recvDirection = isServer ? 0u : 1u;
    }

    /// <summary>Packets sealed so far.</summary>
    public ulong SendCounter => _sendCounter;

    /// <summary>
    /// Seals <paramref name="packet"/> (a full plaintext packet: 3-byte header followed by the body) into
    /// <paramref name="output"/>. Returns the sealed length.
    /// </summary>
    public int Seal(ReadOnlySpan<byte> packet, Span<byte> output)
    {
        int bodyLength = packet.Length - HeaderSize;
        int total = packet.Length + Overhead;
        if (bodyLength < 0 || output.Length < total) throw new ArgumentException("Output buffer too small for sealed packet.");
        ulong counter = ++_sendCounter;
        packet[..HeaderSize].CopyTo(output);
        BinaryPrimitives.WriteUInt64LittleEndian(output.Slice(HeaderSize, CounterSize), counter);
        Span<byte> nonce = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(nonce, _sendDirection);
        BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], counter);
        const int bodyStart = HeaderSize + CounterSize;
        _send.Encrypt(nonce, packet[HeaderSize..], output.Slice(bodyStart, bodyLength),
            output.Slice(bodyStart + bodyLength, TagSize), output[..bodyStart]);
        return total;
    }

    /// <summary>Result of <see cref="Open"/>.</summary>
    public enum OpenResult { Ok, Malformed, Replay, AuthFailed }

    /// <summary>
    /// Verifies and decrypts a sealed packet. On success the plaintext body (without the header) is written to
    /// <paramref name="body"/>. The replay window only advances for packets that authenticate.
    /// </summary>
    public OpenResult Open(ReadOnlySpan<byte> sealedPacket, Span<byte> body, out int bodyLength)
    {
        bodyLength = 0;
        const int bodyStart = HeaderSize + CounterSize;
        int length = sealedPacket.Length - bodyStart - TagSize;
        if (length < 0 || body.Length < length) return OpenResult.Malformed;
        ulong counter = BinaryPrimitives.ReadUInt64LittleEndian(sealedPacket.Slice(HeaderSize, CounterSize));
        if (!ReplayCheck(counter)) return OpenResult.Replay;
        Span<byte> nonce = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(nonce, _recvDirection);
        BinaryPrimitives.WriteUInt64LittleEndian(nonce[4..], counter);
        try
        {
            _recv.Decrypt(nonce, sealedPacket.Slice(bodyStart, length), sealedPacket.Slice(bodyStart + length, TagSize),
                body[..length], sealedPacket[..bodyStart]);
        }
        catch (AuthenticationTagMismatchException)
        {
            body[..length].Clear();
            return OpenResult.AuthFailed;
        }
        ReplayCommit(counter);
        bodyLength = length;
        return OpenResult.Ok;
    }

    private bool ReplayCheck(ulong counter)
    {
        if (counter == 0) return false;
        if (counter > _highest) return true;
        if (_highest - counter >= WindowBits) return false; // too old to tell: reject
        int bit = (int)(counter % WindowBits);
        return (_window[bit >> 6] & (1UL << (bit & 63))) == 0;
    }

    private void ReplayCommit(ulong counter)
    {
        if (counter > _highest)
        {
            ulong advance = counter - _highest;
            if (advance >= WindowBits) Array.Clear(_window);
            else
                for (ulong c = _highest + 1; c < counter; c++)
                {
                    int b = (int)(c % WindowBits);
                    _window[b >> 6] &= ~(1UL << (b & 63));
                }
            _highest = counter;
        }
        int bit = (int)(counter % WindowBits);
        _window[bit >> 6] |= 1UL << (bit & 63);
    }

    public void Dispose()
    {
        _send.Dispose();
        _recv.Dispose();
    }
}

/// <summary>Key agreement helpers for the secure handshake.</summary>
internal static class SecureHandshake
{
    /// <summary>Uncompressed P-256 point: 0x04 || X || Y.</summary>
    public const int PublicKeySize = 65;
    /// <summary>IEEE P1363 ECDSA P-256 signature: r || s.</summary>
    public const int SignatureSize = 64;
    public const byte Version = 1;

    private static ReadOnlySpan<byte> Label => "BLITZ-NET-SEC1"u8;
    private static ReadOnlySpan<byte> KeyInfo => "blitz-net aes-gcm keys v1"u8;

    public static ECDiffieHellman CreateEphemeral() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public static void ExportPublic(ECDiffieHellman key, Span<byte> destination)
    {
        var p = key.ExportParameters(false);
        destination[0] = 4;
        p.Q.X.AsSpan().CopyTo(destination[1..33]);
        p.Q.Y.AsSpan().CopyTo(destination[33..65]);
    }

    /// <summary>SHA-256 over the handshake transcript; used as HKDF salt and as the signed message.</summary>
    public static void Transcript(ushort protocolId, ulong salt, ReadOnlySpan<byte> clientPublic, ReadOnlySpan<byte> serverPublic, Span<byte> hash)
    {
        Span<byte> buf = stackalloc byte[14 + 2 + 8 + PublicKeySize * 2];
        Label.CopyTo(buf);
        BinaryPrimitives.WriteUInt16LittleEndian(buf[14..], protocolId);
        BinaryPrimitives.WriteUInt64LittleEndian(buf[16..], salt);
        clientPublic.CopyTo(buf[24..]);
        serverPublic.CopyTo(buf[(24 + PublicKeySize)..]);
        SHA256.HashData(buf, hash);
    }

    /// <summary>Derives the per-direction channel. Returns null if the peer's point is invalid.</summary>
    public static SecureChannel? Derive(ECDiffieHellman local, ReadOnlySpan<byte> peerPublic, ReadOnlySpan<byte> transcript, bool isServer)
    {
        if (peerPublic.Length != PublicKeySize || peerPublic[0] != 4) return null;
        byte[] secret;
        try
        {
            using var peer = ECDiffieHellman.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = peerPublic[1..33].ToArray(), Y = peerPublic[33..65].ToArray() },
            });
            secret = local.DeriveRawSecretAgreement(peer.PublicKey);
        }
        catch (CryptographicException)
        {
            return null; // not a point on the curve
        }
        Span<byte> keys = stackalloc byte[64];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, keys, transcript, KeyInfo);
        CryptographicOperations.ZeroMemory(secret);
        // keys[0..32] = client->server, keys[32..64] = server->client
        var channel = isServer ? new SecureChannel(keys[32..], keys[..32], true) : new SecureChannel(keys[..32], keys[32..], false);
        CryptographicOperations.ZeroMemory(keys);
        return channel;
    }
}

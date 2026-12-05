using System.Security.Cryptography;

namespace Blitz.Net.Networking;

/// <summary>
/// Opt-in transport encryption for <see cref="NetServer"/>/<see cref="NetClient"/> (set <see cref="NetConfig.Security"/>
/// on both sides).
/// <para>
/// The handshake is an ephemeral ECDH P-256 exchange carried inside the existing connect request/accept packets. Both
/// sides derive two AES-256-GCM keys (one per direction) with HKDF-SHA256 over the shared secret, salted with a hash of
/// the handshake transcript. Every data and disconnect packet is then sealed with AES-GCM: a 64-bit packet counter
/// travels in clear, the nonce is built from the direction and that counter, the packet header is authenticated as
/// associated data, and a 1024-packet sliding replay window rejects duplicates. Packets that fail to authenticate are
/// dropped and counted.
/// </para>
/// <para>
/// Without a server identity, the exchange is encrypted but unauthenticated (an active man-in-the-middle could sit in
/// between). Give the server an <see cref="ServerIdentity"/> ECDSA key and pin its public key on clients with
/// <see cref="PinnedServerKey"/>: the server then signs the transcript, and a client whose pinned key does not verify
/// the signature aborts with <see cref="DisconnectReason.HandshakeFailed"/>.
/// </para>
/// </summary>
/// <example>
/// <code>
/// // once, offline: create the server identity and ship its public key with the game
/// using var identity = NetSecurity.CreateIdentity();
/// File.WriteAllBytes("server.key", identity.ExportPkcs8PrivateKey());
/// byte[] pin = NetSecurity.ExportPublicKey(identity);
///
/// var server = new NetServer(udp, new NetConfig { Security = new NetSecurity { ServerIdentity = identity } });
/// var client = new NetClient(udp2, new NetConfig { Security = new NetSecurity { PinnedServerKey = pin } });
/// </code>
/// </example>
public sealed class NetSecurity
{
    /// <summary>Server side: ECDSA P-256 private key used to sign the handshake (optional).</summary>
    public ECDsa? ServerIdentity { get; init; }

    /// <summary>
    /// Client side: the server's ECDSA P-256 public key as SubjectPublicKeyInfo bytes (see <see cref="ExportPublicKey"/>).
    /// When set, the client refuses any server that cannot prove possession of the matching private key.
    /// </summary>
    public byte[]? PinnedServerKey { get; init; }

    /// <summary>True when AES-GCM is usable on this platform (false in the browser, for example).</summary>
    public static bool IsSupported => AesGcm.IsSupported;

    /// <summary>Creates a new ECDSA P-256 server identity key.</summary>
    public static ECDsa CreateIdentity() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>Exports the public half of an identity as SubjectPublicKeyInfo bytes, for pinning on clients.</summary>
    public static byte[] ExportPublicKey(ECDsa identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return identity.ExportSubjectPublicKeyInfo();
    }

    /// <summary>Loads an identity from PKCS#8 private key bytes.</summary>
    public static ECDsa ImportIdentity(ReadOnlySpan<byte> pkcs8)
    {
        var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(pkcs8, out _);
        return key;
    }

    private ECDsa? _pinned;

    internal ECDsa? GetPinnedVerifier()
    {
        if (PinnedServerKey is null) return null;
        if (_pinned is null)
        {
            var k = ECDsa.Create();
            k.ImportSubjectPublicKeyInfo(PinnedServerKey, out _);
            _pinned = k;
        }
        return _pinned;
    }
}

/// <summary>Counters for an encrypted <see cref="NetHost"/>.</summary>
public readonly record struct NetSecurityStats(long PacketsSealed, long PacketsOpened, long PacketsRejected, long PacketsReplayed, long HandshakesFailed);

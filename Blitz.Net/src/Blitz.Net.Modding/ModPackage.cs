using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Blitz.Net.Modding;

/// <summary>
/// An ECDSA P-256 key for signing mods. Keep the private PEM secret (a CI secret, not the repository); games ship
/// only <see cref="PublicKey"/> (or its <see cref="Fingerprint"/>) in their trusted list.
/// </summary>
public sealed class ModSigningKey : IDisposable
{
    private readonly ECDsa _ecdsa;
    private ModSigningKey(ECDsa ecdsa) { _ecdsa = ecdsa; }

    /// <summary>Generates a new key.</summary>
    public static ModSigningKey Create() => new(ECDsa.Create(ECCurve.NamedCurves.nistP256));

    /// <summary>Loads a private key from PEM (<c>-----BEGIN EC PRIVATE KEY-----</c> or PKCS#8).</summary>
    public static ModSigningKey FromPem(string pem)
    {
        var e = ECDsa.Create();
        e.ImportFromPem(pem);
        return new ModSigningKey(e);
    }

    /// <summary>The private key as PEM (store securely).</summary>
    public string ExportPrivateKeyPem() => _ecdsa.ExportECPrivateKeyPem();

    /// <summary>The public key: base64 SubjectPublicKeyInfo.</summary>
    public string PublicKey => Convert.ToBase64String(_ecdsa.ExportSubjectPublicKeyInfo());

    /// <summary>Short id of the public key (first 16 hex digits of its SHA-256).</summary>
    public string Fingerprint => ModSignatures.FingerprintOf(PublicKey);

    internal byte[] Sign(byte[] data) => _ecdsa.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    /// <inheritdoc/>
    public void Dispose() => _ecdsa.Dispose();
}

/// <summary>Outcome of a signature check.</summary>
public enum ModSignatureState : byte
{
    /// <summary>No <c>signature.json</c>.</summary>
    Unsigned,
    /// <summary>Signature and every file hash match, and the key is trusted.</summary>
    Valid,
    /// <summary>Signature and hashes match, but the key is not in the trusted list.</summary>
    Untrusted,
    /// <summary>A file was changed, added or removed after signing, or the signature itself is bad.</summary>
    Invalid,
    /// <summary>The platform has no ECDSA (browser WebAssembly).</summary>
    Unavailable,
}

/// <summary>Result of <see cref="ModSignatures.Verify"/>.</summary>
public sealed record ModSignatureResult(ModSignatureState State, string? Fingerprint, string Message);

/// <summary>
/// Signs and verifies mods. A signature covers a <em>content hash manifest</em>: the SHA-256 of every file in the mod
/// (sorted by path), so adding, removing or editing any file breaks it. It is stored in <c>signature.json</c> at the
/// mod root together with the signer's public key; whether that key is trusted is the game's decision.
/// </summary>
public static class ModSignatures
{
    /// <summary>File holding the signature.</summary>
    public const string FileName = "signature.json";
    /// <summary>Algorithm id written to the file.</summary>
    public const string Algorithm = "ECDSA-P256-SHA256";

    /// <summary>SHA-256 (lowercase hex) of every file except <see cref="FileName"/>, sorted by path.</summary>
    public static SortedDictionary<string, string> ComputeHashes(IModContentSource source)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in source.EnumerateFiles())
        {
            if (string.Equals(f, FileName, StringComparison.OrdinalIgnoreCase)) continue;
            using var s = source.Open(f);
            map[f] = Convert.ToHexStringLower(SHA256.HashData(s));
        }
        return map;
    }

    /// <summary>The exact bytes that are signed.</summary>
    public static byte[] CanonicalPayload(IReadOnlyDictionary<string, string> hashes)
    {
        var sb = new StringBuilder("blitz.modsig/1\n");
        foreach (var (path, hash) in hashes.OrderBy(k => k.Key, StringComparer.Ordinal)) sb.Append(path).Append('\n').Append(hash).Append('\n');
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <summary>Short id of a base64 SPKI public key.</summary>
    public static string FingerprintOf(string publicKey)
    {
        try { return Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(publicKey)))[..16]; }
        catch (FormatException) { return "invalid"; }
    }

    /// <summary>Builds <c>signature.json</c> for the mod's current files.</summary>
    public static string CreateSignatureJson(IModContentSource source, ModSigningKey key)
    {
        var hashes = ComputeHashes(source);
        var sig = key.Sign(CanonicalPayload(hashes));
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("format", "blitz.modsig");
            w.WriteNumber("version", 1);
            w.WriteString("algorithm", Algorithm);
            w.WriteString("publicKey", key.PublicKey);
            w.WriteString("fingerprint", key.Fingerprint);
            w.WriteStartObject("files");
            foreach (var (p, h) in hashes) w.WriteString(p, h);
            w.WriteEndObject();
            w.WriteString("signature", Convert.ToBase64String(sig));
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// Verifies a mod's signature. <paramref name="trustedKeys"/> holds base64 public keys or fingerprints; an empty
    /// list means "no key is trusted", so a good signature reports <see cref="ModSignatureState.Untrusted"/>.
    /// </summary>
    public static ModSignatureResult Verify(IModContentSource source, IReadOnlyCollection<string> trustedKeys)
    {
        if (!source.Exists(FileName)) return new(ModSignatureState.Unsigned, null, "the mod is not signed.");
        string publicKey, signature;
        Dictionary<string, string> files;
        try
        {
            using var s = source.Open(FileName);
            using var doc = JsonDocument.Parse(s);
            var r = doc.RootElement;
            if (r.GetProperty("algorithm").GetString() != Algorithm) return new(ModSignatureState.Invalid, null, $"unsupported signature algorithm (expected {Algorithm}).");
            publicKey = r.GetProperty("publicKey").GetString() ?? "";
            signature = r.GetProperty("signature").GetString() ?? "";
            files = r.GetProperty("files").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new(ModSignatureState.Invalid, null, $"{FileName} is malformed: {ex.Message}");
        }
        string fp = FingerprintOf(publicKey);

        var actual = ComputeHashes(source);
        foreach (var (path, hash) in actual)
        {
            if (!files.TryGetValue(path, out var expected)) return new(ModSignatureState.Invalid, fp, $"'{path}' was added after the mod was signed.");
            if (!string.Equals(expected, hash, StringComparison.OrdinalIgnoreCase)) return new(ModSignatureState.Invalid, fp, $"'{path}' was modified after the mod was signed.");
        }
        foreach (var path in files.Keys)
            if (!actual.ContainsKey(path)) return new(ModSignatureState.Invalid, fp, $"'{path}' was removed after the mod was signed.");

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            bool ok = ecdsa.VerifyData(CanonicalPayload(files), Convert.FromBase64String(signature), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            if (!ok) return new(ModSignatureState.Invalid, fp, "the signature does not match the file hashes.");
        }
        catch (PlatformNotSupportedException)
        {
            return new(ModSignatureState.Unavailable, fp, "signatures cannot be verified on this platform.");
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return new(ModSignatureState.Invalid, fp, "the signature or public key is malformed: " + ex.Message);
        }
        bool trusted = trustedKeys.Any(k => k == publicKey || string.Equals(k, fp, StringComparison.OrdinalIgnoreCase));
        return trusted
            ? new(ModSignatureState.Valid, fp, $"signed by trusted key {fp}.")
            : new(ModSignatureState.Untrusted, fp, $"signed by key {fp}, which this game does not trust.");
    }
}

/// <summary>Builds <c>.blitzmod</c> packages: a zip of the mod folder, optionally signed.</summary>
public static class ModPackager
{
    /// <summary>Package file extension.</summary>
    public const string Extension = ".blitzmod";

    /// <summary>True for files that never go into a package (dot files and folders, editor and build output).</summary>
    public static bool IsExcluded(string path)
    {
        foreach (var seg in path.Split('/'))
            if (seg.StartsWith('.') || seg is "bin" or "obj") return true;
        return path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Validates the manifest, then zips the mod (deterministic: sorted entries, fixed timestamps). With a key, a fresh
    /// <c>signature.json</c> is added; without one, any stale signature in the source is left out.
    /// </summary>
    public static byte[] Pack(IModContentSource source, ModSigningKey? key, List<ModDiagnostic> diagnostics)
    {
        if (!source.Exists(ModManifest.FileName))
        {
            diagnostics.Add(ModDiagnostic.Error(ModCodes.ManifestUnreadable, null, $"{source.Description} has no {ModManifest.FileName}."));
            return [];
        }
        string json;
        using (var r = new StreamReader(source.Open(ModManifest.FileName))) json = r.ReadToEnd();
        if (ModManifest.Parse(json, diagnostics) == null) return [];

        var files = new MemoryModSource();
        foreach (var f in source.EnumerateFiles())
        {
            if (IsExcluded(f) || string.Equals(f, ModSignatures.FileName, StringComparison.OrdinalIgnoreCase)) continue;
            using var s = source.Open(f);
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            files.Add(f, ms.ToArray());
        }
        if (key != null) files.Add(ModSignatures.FileName, ModSignatures.CreateSignatureJson(files, key));

        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var f in files.EnumerateFiles())
            {
                var entry = zip.CreateEntry(f, CompressionLevel.Optimal);
                entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var es = entry.Open();
                es.Write(files.Read(f));
            }
        }
        return output.ToArray();
    }

    /// <summary>Packs a folder into <paramref name="outputPath"/>; returns the diagnostics (empty of errors on success).</summary>
    public static List<ModDiagnostic> PackFolder(string folder, string outputPath, ModSigningKey? key = null)
    {
        var diags = new List<ModDiagnostic>();
        var bytes = Pack(new FolderModSource(folder), key, diags);
        if (diags.Any(d => d.IsError)) return diags;
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllBytes(outputPath, bytes);
        return diags;
    }
}

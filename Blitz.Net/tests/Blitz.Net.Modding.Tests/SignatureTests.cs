using System.IO.Compression;
using Blitz.Net.Modding;

namespace Blitz.Net.Modding.Tests;

public class SignatureTests
{
    private static MemoryModSource Sample() => TestUtil.Mod("signed-mod", files: [("content/data/a.json", """{"a":1}"""), ("content/textures/t.png", "PNG")]);

    private static MemoryModSource Packed(byte[] package) { using var ms = new MemoryStream(package); return MemoryModSource.FromPackage(ms); }

    [Fact]
    public void Signed_Package_Verifies_And_Tampering_Is_Detected()
    {
        using var key = ModSigningKey.Create();
        var diags = new List<ModDiagnostic>();
        var package = ModPackager.Pack(Sample(), key, diags);
        Assert.DoesNotContain(diags, d => d.IsError);

        var mod = Packed(package);
        Assert.True(mod.Exists(ModSignatures.FileName));
        Assert.Equal(ModSignatureState.Valid, ModSignatures.Verify(mod, [key.PublicKey]).State);
        Assert.Equal(ModSignatureState.Valid, ModSignatures.Verify(mod, [key.Fingerprint]).State);
        Assert.Equal(ModSignatureState.Untrusted, ModSignatures.Verify(mod, []).State);

        using var other = ModSigningKey.Create();
        Assert.Equal(ModSignatureState.Untrusted, ModSignatures.Verify(mod, [other.PublicKey]).State);

        var edited = Packed(package).Add("content/data/a.json", """{"a":2}""");
        var r = ModSignatures.Verify(edited, [key.PublicKey]);
        Assert.Equal(ModSignatureState.Invalid, r.State);
        Assert.Contains("modified", r.Message);

        var added = Packed(package).Add("content/evil.txt", "x");
        Assert.Contains("added", ModSignatures.Verify(added, [key.PublicKey]).Message);

        var removed = Packed(package);
        removed.Remove("content/textures/t.png");
        Assert.Contains("removed", ModSignatures.Verify(removed, [key.PublicKey]).Message);

        // a forged signature over a re-hashed manifest still fails: the attacker lacks the private key
        var forged = Packed(package).Add("content/data/a.json", """{"a":3}""");
        using var attacker = ModSigningKey.Create();
        var sig = System.Text.Json.Nodes.JsonNode.Parse(ModSignatures.CreateSignatureJson(forged, attacker))!;
        sig["publicKey"] = key.PublicKey;
        forged.Add(ModSignatures.FileName, sig.ToJsonString());
        Assert.Equal(ModSignatureState.Invalid, ModSignatures.Verify(forged, [key.PublicKey]).State);
    }

    [Fact]
    public void Unsigned_Mods_Warn_Or_Fail_By_Policy()
    {
        Assert.Equal(ModSignatureState.Unsigned, ModSignatures.Verify(Sample(), []).State);

        var m = new ModManager();
        m.AddSource(Sample());
        m.Discover(); m.Apply();
        var mod = m.Get("signed-mod")!;
        Assert.Equal(ModState.Active, mod.State);
        Assert.Contains(mod.Diagnostics, d => d.Code == ModCodes.Unsigned && d.Severity == ModSeverity.Warning);

        m.Signatures.RequireSignatures = true;
        m.Apply();
        Assert.Equal(ModState.Failed, mod.State);
        Assert.Contains(mod.Diagnostics, d => d.Code == ModCodes.Unsigned && d.IsError);
    }

    [Fact]
    public void Required_Signatures_Accept_Trusted_Signers()
    {
        using var key = ModSigningKey.Create();
        var package = ModPackager.Pack(Sample(), key, []);
        var m = new ModManager();
        m.Signatures.RequireSignatures = true;
        m.AddSource(Packed(package));
        m.Discover(); m.Apply();
        Assert.Equal(ModState.Failed, m.Get("signed-mod")!.State);
        Assert.Contains(m.Get("signed-mod")!.Diagnostics, d => d.Code == ModCodes.UntrustedSigner && d.IsError);

        m.Signatures.TrustedKeys.Add(key.Fingerprint);
        m.Apply();
        Assert.Equal(ModState.Active, m.Get("signed-mod")!.State);
        Assert.Equal(ModSignatureState.Valid, m.Get("signed-mod")!.Signature!.State);
    }

    [Fact]
    public void Keys_Round_Trip_Through_Pem()
    {
        using var key = ModSigningKey.Create();
        using var again = ModSigningKey.FromPem(key.ExportPrivateKeyPem());
        Assert.Equal(key.PublicKey, again.PublicKey);
        var package = ModPackager.Pack(Sample(), again, []);
        Assert.Equal(ModSignatureState.Valid, ModSignatures.Verify(Packed(package), [key.Fingerprint]).State);
    }

    [Fact]
    public void Packages_Are_Deterministic_And_Skip_Junk()
    {
        var dir = TestUtil.TempDir("pack");
        TestUtil.WriteFolder(dir, Sample());
        Directory.CreateDirectory(Path.Combine(dir, ".git"));
        File.WriteAllText(Path.Combine(dir, ".git", "HEAD"), "ref");
        Directory.CreateDirectory(Path.Combine(dir, "obj"));
        File.WriteAllText(Path.Combine(dir, "obj", "x.cache"), "x");
        File.WriteAllText(Path.Combine(dir, ModSignatures.FileName), "{ stale }");
        var out1 = Path.Combine(dir, "..", Path.GetFileName(dir) + "-1" + ModPackager.Extension);
        var out2 = Path.Combine(dir, "..", Path.GetFileName(dir) + "-2" + ModPackager.Extension);
        Assert.DoesNotContain(ModPackager.PackFolder(dir, out1), d => d.IsError);
        Assert.DoesNotContain(ModPackager.PackFolder(dir, out2), d => d.IsError);
        Assert.Equal(File.ReadAllBytes(out1), File.ReadAllBytes(out2));
        var mod = MemoryModSource.FromPackage(out1);
        Assert.Equal(["content/data/a.json", "content/textures/t.png", "mod.json"], mod.EnumerateFiles());
    }

    [Fact]
    public void Invalid_Manifest_Is_Not_Packed()
    {
        var src = new MemoryModSource().Add("mod.json", """{ "id": "X Y", "name": "n", "version": "1" }""");
        var diags = new List<ModDiagnostic>();
        Assert.Empty(ModPackager.Pack(src, null, diags));
        Assert.Contains(diags, d => d.Code == ModCodes.InvalidId);
    }

    [Fact]
    public void Zip_Slip_Is_Rejected()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("mod.json").Open())) w.Write(TestUtil.Manifest("slip"));
            using (var w = new StreamWriter(zip.CreateEntry("../../evil.txt").Open())) w.Write("x");
        }
        ms.Position = 0;
        Assert.Throws<InvalidDataException>(() => MemoryModSource.FromPackage(ms));

        var path = Path.Combine(TestUtil.TempDir("slip"), "slip.zip");
        File.WriteAllBytes(path, ms.ToArray());
        Assert.Throws<InvalidDataException>(() => ModInstall.ExtractSafely(path, Path.Combine(Path.GetDirectoryName(path)!, "out")));
    }
}

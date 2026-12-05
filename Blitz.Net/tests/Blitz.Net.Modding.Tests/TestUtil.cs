using System.Text;
using Blitz.Net.Modding;

namespace Blitz.Net.Modding.Tests;

internal static class TestUtil
{
    /// <summary>A minimal valid manifest.</summary>
    public static string Manifest(string id, string version = "1.0.0", string extra = "") =>
        $$"""{ "id": "{{id}}", "name": "{{id}}", "version": "{{version}}"{{(extra.Length > 0 ? ", " + extra : "")}} }""";

    public static ModManifest Parse(string id, string version = "1.0.0", string extra = "") => ModManifest.Parse(Manifest(id, version, extra));

    public static MemoryModSource Mod(string id, string version = "1.0.0", string extra = "", params (string Path, string Text)[] files)
    {
        var m = new MemoryModSource("test " + id).Add(ModManifest.FileName, Manifest(id, version, extra));
        foreach (var (p, t) in files) m.Add(p, t);
        return m;
    }

    public static string TempDir(string name)
    {
        var d = Path.Combine(Path.GetTempPath(), "blitz-modding-tests", name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        return d;
    }

    public static void WriteFolder(string root, IModContentSource source)
    {
        foreach (var f in source.EnumerateFiles())
        {
            var dest = Path.Combine(root, f);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            using var s = source.Open(f);
            using var o = File.Create(dest);
            s.CopyTo(o);
        }
    }

    public static string Text(this Stream s) { using var r = new StreamReader(s, Encoding.UTF8); return r.ReadToEnd(); }
}

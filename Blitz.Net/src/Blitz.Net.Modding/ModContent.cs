using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using Blitz.Net.Assets;

namespace Blitz.Net.Modding;

/// <summary>
/// The files of one mod: a folder, a <c>.blitzmod</c> package or memory. Paths are relative to the mod root and use
/// '/'. Unlike a plain <see cref="IAssetSource"/> it can list its files, which the virtual file system needs for
/// conflict reports and merge patches.
/// </summary>
public interface IModContentSource : IAssetSource
{
    /// <summary>Where the files come from, for messages ("folder C:\mods\x", "package x.blitzmod").</summary>
    string Description { get; }

    /// <summary>Every file, as normalized relative paths.</summary>
    IEnumerable<string> EnumerateFiles();

    /// <summary>A stamp that changes when the file changes (hot reload), or null when the source never changes.</summary>
    DateTime? GetStamp(string path) => null;

    /// <summary>The folder on disk holding the mod, when there is one (publishing, plugin probing).</summary>
    string? RootDirectory => null;
}

/// <summary>Path helpers shared by the sources.</summary>
public static class ModPath
{
    /// <summary>Normalizes to '/' separators without a leading slash or "./"; throws when the path escapes the root.</summary>
    public static string Normalize(string path)
    {
        var p = path.Replace('\\', '/').TrimStart('/');
        while (p.StartsWith("./", StringComparison.Ordinal)) p = p[2..];
        if (!ModManifest.IsSafeRelativePath(p)) throw new UnauthorizedAccessException($"'{path}' escapes the mod root.");
        return p;
    }

    /// <summary>True when <paramref name="path"/> is inside <paramref name="folder"/> ("" = everything).</summary>
    public static bool IsUnder(string path, string folder) =>
        folder.Length == 0 || folder == "." || (path.Length > folder.Length && path[folder.Length] == '/' && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase));

    /// <summary>A simple glob: '*' matches within a segment, '**' across segments, '?' one character.</summary>
    public static bool Glob(string pattern, string path)
    {
        return Match(pattern.Replace('\\', '/'), 0, path, 0);
        static bool Match(string p, int pi, string s, int si)
        {
            while (pi < p.Length)
            {
                char c = p[pi];
                if (c == '*')
                {
                    bool deep = pi + 1 < p.Length && p[pi + 1] == '*';
                    int next = pi + (deep ? 2 : 1);
                    if (deep && next < p.Length && p[next] == '/') next++;
                    for (int k = si; k <= s.Length; k++)
                    {
                        if (Match(p, next, s, k)) return true;
                        if (k < s.Length && !deep && s[k] == '/') break;
                    }
                    return false;
                }
                if (si >= s.Length) return false;
                if (c != '?' && char.ToLowerInvariant(c) != char.ToLowerInvariant(s[si])) return false;
                if (c == '?' && s[si] == '/') return false;
                pi++; si++;
            }
            return si == s.Length;
        }
    }
}

/// <summary>A mod unpacked in a folder (development, Steam Workshop installs, extracted mod.io downloads).</summary>
public sealed class FolderModSource : IModContentSource
{
    /// <summary>Creates a source over <paramref name="root"/>.</summary>
    public FolderModSource(string root) { Root = Path.GetFullPath(root); }

    /// <summary>The folder.</summary>
    public string Root { get; }
    /// <inheritdoc/>
    public string Description => "folder " + Root;
    /// <inheritdoc/>
    public string? RootDirectory => Root;

    private string Full(string path) => Path.Combine(Root, ModPath.Normalize(path));
    /// <inheritdoc/>
    public bool Exists(string path) { try { return File.Exists(Full(path)); } catch (UnauthorizedAccessException) { return false; } }
    /// <inheritdoc/>
    public Stream Open(string path)
    {
        // Read fully so the file is not held open (hot reload rewrites files while the game runs).
        return new MemoryStream(File.ReadAllBytes(Full(path)), writable: false);
    }
    /// <inheritdoc/>
    public IEnumerable<string> EnumerateFiles() =>
        Directory.Exists(Root)
            ? Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Root, f).Replace('\\', '/'))
                .Where(p => !p.Split('/').Any(s => s.StartsWith('.')))   // hidden files: .git, .DS_Store, install markers
                .Order(StringComparer.Ordinal)
            : [];
    /// <inheritdoc/>
    public DateTime? GetStamp(string path) { var f = Full(path); return File.Exists(f) ? File.GetLastWriteTimeUtc(f) : null; }
}

/// <summary>
/// Mod files held in memory: tests, generated content, mods embedded in the game (the browser has no file system)
/// and extracted packages.
/// </summary>
public sealed class MemoryModSource : IModContentSource
{
    private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _stamps = new(StringComparer.OrdinalIgnoreCase);
    private long _version;

    /// <summary>Creates an empty source.</summary>
    public MemoryModSource(string description = "memory") { Description = description; }

    /// <inheritdoc/>
    public string Description { get; }

    /// <summary>Adds or replaces a file (bumps its hot-reload stamp).</summary>
    public MemoryModSource Add(string path, byte[] data)
    {
        var p = ModPath.Normalize(path);
        _files[p] = data;
        _stamps[p] = Interlocked.Increment(ref _version);
        return this;
    }

    /// <summary>Adds or replaces a UTF-8 text file.</summary>
    public MemoryModSource Add(string path, string text) => Add(path, System.Text.Encoding.UTF8.GetBytes(text));

    /// <summary>Removes a file.</summary>
    public bool Remove(string path) { var p = ModPath.Normalize(path); _stamps.TryRemove(p, out _); return _files.TryRemove(p, out _); }

    /// <summary>Number of files.</summary>
    public int Count => _files.Count;

    /// <inheritdoc/>
    public bool Exists(string path) { try { return _files.ContainsKey(ModPath.Normalize(path)); } catch (UnauthorizedAccessException) { return false; } }
    /// <inheritdoc/>
    public Stream Open(string path) =>
        _files.TryGetValue(ModPath.Normalize(path), out var b) ? new MemoryStream(b, writable: false) : throw new FileNotFoundException($"'{path}' is not in {Description}.");
    /// <summary>The raw bytes of a file.</summary>
    public byte[] Read(string path) => _files[ModPath.Normalize(path)];
    /// <inheritdoc/>
    public IEnumerable<string> EnumerateFiles() => _files.Keys.Order(StringComparer.Ordinal).ToArray();
    /// <inheritdoc/>
    public DateTime? GetStamp(string path) => _stamps.TryGetValue(ModPath.Normalize(path), out var v) ? new DateTime(v, DateTimeKind.Utc) : null;

    /// <summary>
    /// Reads a <c>.blitzmod</c> (zip) package. Entries that would escape the root ("zip slip") are rejected.
    /// </summary>
    public static MemoryModSource FromPackage(Stream zip, string description = "package")
    {
        var src = new MemoryModSource(description);
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var e in archive.Entries)
        {
            if (e.FullName.EndsWith('/') || e.Length == 0 && e.Name.Length == 0) continue;
            string p;
            try { p = ModPath.Normalize(e.FullName); }
            catch (UnauthorizedAccessException) { throw new InvalidDataException($"Package entry '{e.FullName}' escapes the mod root."); }
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            src.Add(p, ms.ToArray());
        }
        return src;
    }

    /// <summary>Reads a <c>.blitzmod</c> package from disk.</summary>
    public static MemoryModSource FromPackage(string path)
    {
        using var fs = File.OpenRead(path);
        return FromPackage(fs, "package " + Path.GetFileName(path));
    }

    /// <summary>
    /// Mods embedded in an assembly. Resource logical names must be <c>{prefix}{modFolder}/{path}</c> (backslashes are
    /// accepted), which a csproj produces with
    /// <c>&lt;EmbeddedResource Include="Mods\**\*" LogicalName="Mods/%(RecursiveDir)%(Filename)%(Extension)" /&gt;</c>.
    /// Returns one source per mod folder.
    /// </summary>
    public static IReadOnlyDictionary<string, MemoryModSource> FromEmbeddedResources(Assembly assembly, string prefix = "Mods/")
    {
        var result = new SortedDictionary<string, MemoryModSource>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames())
        {
            var n = name.Replace('\\', '/');
            if (!n.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var rest = n[prefix.Length..];
            int slash = rest.IndexOf('/');
            if (slash <= 0) continue;
            string folder = rest[..slash], path = rest[(slash + 1)..];
            if (!result.TryGetValue(folder, out var src)) result[folder] = src = new MemoryModSource("embedded " + folder);
            using var s = assembly.GetManifestResourceStream(name)!;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            src.Add(path, ms.ToArray());
        }
        return result;
    }
}

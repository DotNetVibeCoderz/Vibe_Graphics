using Blitz.Net.Assets;
using Blitz.Net.Graphics;

namespace Blitz.Net.Importers;

/// <summary>
/// How an importer reaches the files a document references (external tilesets, images, atlases). Paths given to
/// the delegates are already resolved against the referencing file and use forward slashes.
/// </summary>
public sealed class ImportContext
{
    private readonly Dictionary<string, Texture2D> _textures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates a context from two delegates.</summary>
    public ImportContext(Func<string, Stream> open, Func<string, Texture2D>? loadTexture = null)
    {
        Open = open ?? throw new ArgumentNullException(nameof(open));
        TextureLoader = loadTexture ?? (p => { using var s = open(p); return PngCodec.Decode(s); });
    }

    /// <summary>Opens a referenced file.</summary>
    public Func<string, Stream> Open { get; }

    /// <summary>Loads a referenced image (PNG by default).</summary>
    public Func<string, Texture2D> TextureLoader { get; }

    /// <summary>Loads an image once and caches it for the lifetime of the context.</summary>
    public Texture2D LoadTexture(string path)
    {
        if (_textures.TryGetValue(path, out var t)) return t;
        t = TextureLoader(path);
        t.Name ??= path;
        _textures[path] = t;
        return t;
    }

    /// <summary>Reads a referenced file fully.</summary>
    public byte[] ReadAllBytes(string path)
    {
        using var s = Open(path);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Files on disk; relative paths resolve against the current directory or the referencing file.</summary>
    public static ImportContext FileSystem() => new(p => File.OpenRead(p));

    /// <summary>Files from an <see cref="AssetManager"/>; textures go through its cache.</summary>
    public static ImportContext FromAssets(AssetManager assets)
    {
        ArgumentNullException.ThrowIfNull(assets);
        return new ImportContext(p => new MemoryStream(assets.Load<byte[]>(p), writable: false), p => assets.Load<Texture2D>(p));
    }

    /// <summary>In-memory files (tests, downloaded packs).</summary>
    public static ImportContext FromMemory(MemorySource source) =>
        new(p => source.Exists(p) ? source.Open(p) : throw new FileNotFoundException($"'{p}' is not in the memory source.", p));

    /// <summary>
    /// Resolves <paramref name="relative"/> against the folder of <paramref name="baseFile"/>, folding <c>.</c> and
    /// <c>..</c> segments, and returns a forward-slash path. Absolute paths and URLs are returned unchanged.
    /// </summary>
    public static string Resolve(string baseFile, string relative)
    {
        relative = relative.Replace('\\', '/');
        if (relative.Length == 0 || relative.StartsWith('/') || relative.Contains("://") || (relative.Length > 1 && relative[1] == ':')) return relative;
        string dir = baseFile.Replace('\\', '/');
        int slash = dir.LastIndexOf('/');
        dir = slash >= 0 ? dir[..(slash + 1)] : "";
        var parts = new List<string>();
        string prefix = "";
        if (dir.StartsWith('/')) prefix = "/";
        else if (dir.Length > 1 && dir[1] == ':') { prefix = dir[..3]; dir = dir[3..]; }
        foreach (var seg in (dir + relative).Split('/'))
        {
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == ".." && parts.Count > 0 && parts[^1] != "..") parts.RemoveAt(parts.Count - 1);
            else parts.Add(seg);
        }
        return prefix + string.Join('/', parts);
    }
}

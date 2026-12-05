using System.Collections.Concurrent;
using System.Reflection;
using Blitz.Net.Graphics;
using Blitz.Net.Scene;

namespace Blitz.Net.Assets;

/// <summary>Somewhere assets can be read from.</summary>
public interface IAssetSource
{
    bool Exists(string path);
    Stream Open(string path);
    ValueTask<Stream> OpenAsync(string path, CancellationToken ct = default) => ValueTask.FromResult(Open(path));
}

/// <summary>Assets in a folder on disk.</summary>
public sealed class FileSystemSource(string root) : IAssetSource
{
    public string Root { get; } = Path.GetFullPath(root);
    private string Full(string path)
    {
        var full = Path.GetFullPath(Path.Combine(Root, path));
        if (!full.StartsWith(Root, StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException($"'{path}' escapes the asset root.");
        return full;
    }
    public bool Exists(string path) => File.Exists(Full(path));
    public Stream Open(string path) => File.OpenRead(Full(path));
}

/// <summary>Assets embedded in an assembly; paths map to manifest names under <paramref name="prefix"/>.</summary>
public sealed class EmbeddedSource(Assembly assembly, string prefix) : IAssetSource
{
    private string Name(string path) => prefix + "." + path.Replace('/', '.').Replace('\\', '.');
    public bool Exists(string path) => assembly.GetManifestResourceInfo(Name(path)) != null;
    public Stream Open(string path) => assembly.GetManifestResourceStream(Name(path)) ?? throw new FileNotFoundException(path);
}

/// <summary>In-memory assets, for tests, generated content and downloaded packs.</summary>
public sealed class MemorySource : IAssetSource
{
    private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
    public void Add(string path, byte[] data) => _files[path] = data;
    public void Add(string path, string text) => _files[path] = System.Text.Encoding.UTF8.GetBytes(text);
    public bool Exists(string path) => _files.ContainsKey(path);
    public Stream Open(string path) => new MemoryStream(_files[path], writable: false);
}

/// <summary>Assets fetched over HTTP; used by Blazor WebAssembly where there is no file system.</summary>
public sealed class HttpSource(HttpClient client, string baseUrl = "") : IAssetSource
{
    public bool Exists(string path) => true;
    public Stream Open(string path) => OpenAsync(path).AsTask().GetAwaiter().GetResult();
    public async ValueTask<Stream> OpenAsync(string path, CancellationToken ct = default)
    {
        var bytes = await client.GetByteArrayAsync(baseUrl.TrimEnd('/') + "/" + path.TrimStart('/'), ct).ConfigureAwait(false);
        return new MemoryStream(bytes, writable: false);
    }
}

/// <summary>
/// Loads and caches assets by path. Sources are searched in the order added; loaders are registered per
/// type (no reflection). Built-in loaders: <see cref="Texture2D"/> (PNG), <see cref="TextureAtlas"/>
/// (<c>name.json</c> next to <c>name.png</c>), <see cref="PackedScene"/> (JSON), <see cref="string"/>
/// and <see cref="byte"/>[]. Loading the same path twice returns the cached instance.
/// </summary>
public sealed class AssetManager
{
    private readonly List<IAssetSource> _sources = [];
    private readonly ConcurrentDictionary<(Type, string), object> _cache = new();
    private readonly Dictionary<Type, Func<Stream, string, AssetManager, object>> _loaders = [];

    public AssetManager()
    {
        RegisterLoader((s, _, _) => PngCodec.Decode(s));
        RegisterLoader((s, _, _) => new PackedScene(new StreamReader(s).ReadToEnd()));
        RegisterLoader((s, _, _) => new StreamReader(s).ReadToEnd());
        RegisterLoader((s, _, _) => { using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); });
        RegisterLoader((s, path, am) =>
        {
            var json = new StreamReader(s).ReadToEnd();
            var tex = am.Load<Texture2D>(Path.ChangeExtension(path, ".png").Replace('\\', '/'));
            return TextureAtlas.LoadJson(tex, json);
        });
    }

    public IReadOnlyList<IAssetSource> Sources => _sources;
    public int CachedCount => _cache.Count;

    public AssetManager AddSource(IAssetSource source) { _sources.Add(source); return this; }
    public AssetManager AddDirectory(string path) => AddSource(new FileSystemSource(path));

    /// <summary>
    /// Inserts a source at <paramref name="index"/> (0 = searched first). Overlays such as a mod file system go in front
    /// of the base game's sources so their files win.
    /// </summary>
    public AssetManager InsertSource(int index, IAssetSource source)
    {
        _sources.Insert(Math.Clamp(index, 0, _sources.Count), source);
        return this;
    }

    /// <summary>Removes a source; returns false when it was not added. Cached assets are kept (call <see cref="Clear"/> or <see cref="Unload"/>).</summary>
    public bool RemoveSource(IAssetSource source) => _sources.Remove(source);

    public void RegisterLoader<T>(Func<Stream, string, AssetManager, T> loader) where T : notnull =>
        _loaders[typeof(T)] = (s, p, a) => loader(s, p, a);

    public bool Exists(string path) => _sources.Any(s => s.Exists(path));

    private IAssetSource Find(string path) =>
        _sources.FirstOrDefault(s => s.Exists(path)) ?? throw new FileNotFoundException($"Asset '{path}' not found in {_sources.Count} source(s).");

    public T Load<T>(string path) where T : notnull
    {
        path = path.Replace('\\', '/');
        if (_cache.TryGetValue((typeof(T), path), out var cached)) return (T)cached;
        if (!_loaders.TryGetValue(typeof(T), out var loader)) throw new NotSupportedException($"No loader for {typeof(T).Name}.");
        using var stream = Find(path).Open(path);
        var asset = loader(stream, path, this);
        if (asset is Texture2D t) t.Name ??= path;
        _cache[(typeof(T), path)] = asset;
        return (T)asset;
    }

    /// <summary>Loads on a background thread (or with async I/O for HTTP sources) — for streaming scenes in without hitches.</summary>
    public async Task<T> LoadAsync<T>(string path, CancellationToken ct = default) where T : notnull
    {
        path = path.Replace('\\', '/');
        if (_cache.TryGetValue((typeof(T), path), out var cached)) return (T)cached;
        if (!_loaders.TryGetValue(typeof(T), out var loader)) throw new NotSupportedException($"No loader for {typeof(T).Name}.");
        await using var stream = await Find(path).OpenAsync(path, ct).ConfigureAwait(false);
        var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
        ms.Position = 0;
        var asset = OperatingSystem.IsBrowser() ? loader(ms, path, this) : await Task.Run(() => loader(ms, path, this), ct).ConfigureAwait(false);
        _cache[(typeof(T), path)] = asset;
        return (T)asset;
    }

    /// <summary>Registers an already-built asset under a path (procedural textures, downloaded content).</summary>
    public void Add<T>(string path, T asset) where T : notnull => _cache[(typeof(T), path.Replace('\\', '/'))] = asset;

    public void Unload(string path)
    {
        foreach (var key in _cache.Keys.Where(k => k.Item2 == path).ToArray()) _cache.TryRemove(key, out _);
    }

    public void Clear() => _cache.Clear();
}

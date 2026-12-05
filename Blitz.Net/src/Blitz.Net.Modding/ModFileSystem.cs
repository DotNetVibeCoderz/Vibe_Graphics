using System.Collections.Concurrent;
using System.Text;
using Blitz.Net.Assets;

namespace Blitz.Net.Modding;

/// <summary>How mods may treat files matching a <see cref="ModFileRule"/>.</summary>
public enum ModFileMode : byte
{
    /// <summary>A mod file replaces the file (the last mod in load order wins). The default.</summary>
    Override,
    /// <summary>A mod's copy of a JSON file is applied as a merge patch instead of replacing it, so several mods can each change a few fields.</summary>
    MergeJson,
    /// <summary>Mods cannot change the file (anti-cheat data, licences, save formats).</summary>
    Locked,
}

/// <summary>A per-path rule of the virtual file system. Patterns are globs ('*', '**', '?'), case-insensitive.</summary>
public sealed record ModFileRule(string Pattern, ModFileMode Mode);

/// <summary>What one mod did to one virtual path.</summary>
public enum ModFileOperation : byte
{
    /// <summary>Replaced it.</summary>
    Override,
    /// <summary>Applied a JSON merge patch.</summary>
    Patch,
}

/// <summary>One contribution of a mod to a virtual path.</summary>
/// <param name="ModId">The mod.</param>
/// <param name="Operation">Replace or patch.</param>
/// <param name="SourcePath">Path inside the mod.</param>
public readonly record struct ModFileContribution(string ModId, ModFileOperation Operation, string SourcePath);

/// <summary>Two or more mods replace the same file. The last one in load order wins; the others are shadowed.</summary>
/// <param name="Path">The virtual path.</param>
/// <param name="Mods">Every mod that replaces it, in load order (the last one wins).</param>
/// <param name="DiscardedPatches">Mods whose patches were applied before a later replacement and are therefore lost.</param>
public sealed record ModFileConflict(string Path, IReadOnlyList<string> Mods, IReadOnlyList<string> DiscardedPatches)
{
    /// <summary>The mod whose file is used.</summary>
    public string Winner => Mods[^1];
}

/// <summary>One mod's content in the virtual file system.</summary>
/// <param name="ModId">The mod id.</param>
/// <param name="Source">Its files.</param>
/// <param name="ContentFolders">Folders mounted at the root ("." mounts the whole mod except its manifest and signature).</param>
public sealed record ModLayer(string ModId, IModContentSource Source, IReadOnlyList<string> ContentFolders);

/// <summary>
/// The virtual file system: mod content layered over the base game, in load order. It is an
/// <see cref="IAssetSource"/>, so after <see cref="Mount"/> every <see cref="AssetManager.Load{T}"/> (textures,
/// scenes, prefabs, JSON tables, visual scripts) resolves through it automatically.
/// <list type="bullet">
/// <item>A mod file at <c>{content}/textures/goblin.png</c> overrides <c>textures/goblin.png</c>; the last mod wins and
/// the clash is reported as a <see cref="ModFileConflict"/>.</item>
/// <item>A file named <c>data/items.patch.json</c> is an RFC 7386 merge patch for <c>data/items.json</c>. Patches from
/// several mods apply in load order on top of the base file (or the last override).</item>
/// <item><see cref="Rules"/> can turn whole folders into merge-by-default (<see cref="ModFileMode.MergeJson"/>) or lock
/// them (<see cref="ModFileMode.Locked"/>).</item>
/// </list>
/// Paths no mod touches are not answered here, so the asset manager falls through to the game's own sources.
/// </summary>
public sealed class ModFileSystem : IAssetSource
{
    /// <summary>Suffix of merge patch files.</summary>
    public const string PatchSuffix = ".patch.json";

    private readonly List<ModLayer> _layers = [];
    private Dictionary<string, List<(ModLayer Layer, ModFileOperation Op, string Src)>> _index = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte[]> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ModDiagnostic> _diagnostics = [];
    private List<ModFileConflict> _conflicts = [];
    private readonly object _gate = new();

    /// <summary>The source below the mods (the base game), used as the starting point of merge patches.</summary>
    public IAssetSource? Base { get; set; }

    /// <summary>Per-path rules; the first matching rule applies. Call <see cref="Rebuild"/> after changing them.</summary>
    public List<ModFileRule> Rules { get; } = [];

    /// <summary>Mod layers in load order (first = lowest priority).</summary>
    public IReadOnlyList<ModLayer> Layers => _layers;

    /// <summary>Findings from the last rebuild and from patches applied since (locked files, failed patches, conflicts).</summary>
    public IReadOnlyList<ModDiagnostic> Diagnostics { get { lock (_gate) return _diagnostics.ToArray(); } }

    /// <summary>Files replaced by more than one mod.</summary>
    public IReadOnlyList<ModFileConflict> Conflicts => _conflicts;

    /// <summary>Every virtual path some mod contributes to.</summary>
    public IEnumerable<string> Paths => _index.Keys.Order(StringComparer.Ordinal);

    /// <summary>Raised after <see cref="Rebuild"/> or <see cref="Invalidate"/> with the virtual paths whose content may have changed.</summary>
    public event Action<IReadOnlyCollection<string>>? Changed;

    /// <summary>Replaces the layers (in load order) and rebuilds the index.</summary>
    public void SetLayers(IEnumerable<ModLayer> layers)
    {
        _layers.Clear();
        _layers.AddRange(layers);
        Rebuild();
    }

    /// <summary>Appends a layer on top and rebuilds.</summary>
    public void AddLayer(ModLayer layer) { _layers.Add(layer); Rebuild(); }

    /// <summary>The mode for a virtual path.</summary>
    public ModFileMode ModeOf(string path)
    {
        foreach (var r in Rules) if (ModPath.Glob(r.Pattern, path)) return r.Mode;
        return ModFileMode.Override;
    }

    /// <summary>Re-scans every layer, recomputes overrides, patches and conflicts, and drops cached results.</summary>
    public void Rebuild()
    {
        var old = _index.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var index = new Dictionary<string, List<(ModLayer, ModFileOperation, string)>>(StringComparer.OrdinalIgnoreCase);
        var diags = new List<ModDiagnostic>();
        foreach (var layer in _layers)
        {
            foreach (var file in layer.Source.EnumerateFiles())
            {
                string? vpath = MapToVirtual(layer, file);
                if (vpath == null) continue;
                var op = ModFileOperation.Override;
                if (vpath.EndsWith(PatchSuffix, StringComparison.OrdinalIgnoreCase))
                {
                    vpath = vpath[..^PatchSuffix.Length] + ".json";
                    op = ModFileOperation.Patch;
                }
                var mode = ModeOf(vpath);
                if (mode == ModFileMode.Locked)
                {
                    diags.Add(ModDiagnostic.Warn(ModCodes.LockedFile, layer.ModId, $"'{vpath}' is locked by the game; the mod's {(op == ModFileOperation.Patch ? "patch" : "file")} is ignored."));
                    continue;
                }
                if (mode == ModFileMode.MergeJson && op == ModFileOperation.Override && vpath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) op = ModFileOperation.Patch;
                if (!index.TryGetValue(vpath, out var list)) index[vpath] = list = [];
                list.Add((layer, op, file));
            }
        }

        var conflicts = new List<ModFileConflict>();
        foreach (var (path, list) in index)
        {
            var overriders = list.Where(e => e.Item2 == ModFileOperation.Override).Select(e => e.Item1.ModId).ToList();
            if (overriders.Count < 2) continue;
            var lastOverride = list.FindLastIndex(e => e.Item2 == ModFileOperation.Override);
            var discarded = list.Take(lastOverride).Where(e => e.Item2 == ModFileOperation.Patch).Select(e => e.Item1.ModId).ToList();
            conflicts.Add(new ModFileConflict(path, overriders, discarded));
        }
        // A single override above earlier patches also loses those patches.
        foreach (var (path, list) in index)
        {
            int lastOverride = list.FindLastIndex(e => e.Item2 == ModFileOperation.Override);
            if (lastOverride <= 0) continue;
            foreach (var e in list.Take(lastOverride).Where(e => e.Item2 == ModFileOperation.Patch))
                diags.Add(ModDiagnostic.Warn(ModCodes.FileConflict, e.Item1.ModId, $"its patch to '{path}' is discarded because '{list[lastOverride].Item1.ModId}' replaces the whole file later in the load order."));
        }
        conflicts.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        foreach (var c in conflicts)
            diags.Add(ModDiagnostic.Warn(ModCodes.FileConflict, c.Winner, $"'{c.Path}' is replaced by {string.Join(", ", c.Mods)}; '{c.Winner}' wins (last in load order)."));

        lock (_gate)
        {
            _index = index;
            _conflicts = conflicts;
            _diagnostics.Clear();
            _diagnostics.AddRange(diags);
            _cache.Clear();
        }
        old.UnionWith(index.Keys);
        Changed?.Invoke(old);
    }

    /// <summary>Drops cached results for paths (all when null), e.g. after the base game changed.</summary>
    public void Invalidate(IReadOnlyCollection<string>? paths = null)
    {
        if (paths == null) { _cache.Clear(); Changed?.Invoke(_index.Keys.ToArray()); return; }
        foreach (var p in paths) _cache.TryRemove(p, out _);
        Changed?.Invoke(paths);
    }

    private static string? MapToVirtual(ModLayer layer, string file)
    {
        if (string.Equals(file, ModManifest.FileName, StringComparison.OrdinalIgnoreCase) || string.Equals(file, ModSignatures.FileName, StringComparison.OrdinalIgnoreCase))
            return null;
        foreach (var folder in layer.ContentFolders)
        {
            var f = folder.Replace('\\', '/').Trim('/');
            if (f is "" or ".") return file;
            if (ModPath.IsUnder(file, f)) return file[(f.Length + 1)..];
        }
        return null;
    }

    /// <summary>Which mods contribute to a virtual path, in load order (empty when none).</summary>
    public IReadOnlyList<ModFileContribution> GetContributions(string path)
    {
        path = path.Replace('\\', '/');
        return _index.TryGetValue(path, out var list) ? list.Select(e => new ModFileContribution(e.Layer.ModId, e.Op, e.Src)).ToArray() : [];
    }

    /// <inheritdoc/>
    public bool Exists(string path) => _index.ContainsKey(path.Replace('\\', '/'));

    /// <inheritdoc/>
    public Stream Open(string path) => new MemoryStream(ReadAllBytes(path), writable: false);

    /// <summary>The layered content of a virtual path.</summary>
    public byte[] ReadAllBytes(string path)
    {
        path = path.Replace('\\', '/');
        if (_cache.TryGetValue(path, out var hit)) return hit;
        if (!_index.TryGetValue(path, out var list)) throw new FileNotFoundException($"No mod provides '{path}'.");

        int start = list.FindLastIndex(e => e.Op == ModFileOperation.Override);
        byte[]? content = start >= 0 ? ReadSource(list[start].Layer.Source, list[start].Src) : ReadBase(path);
        if (start < 0) start = -1;
        string? text = null;
        for (int i = start + 1; i < list.Count; i++)
        {
            var (layer, op, src) = list[i];
            if (op != ModFileOperation.Patch) continue;
            text ??= content == null ? "" : Encoding.UTF8.GetString(content);
            try { text = JsonMergePatch.Apply(text, Encoding.UTF8.GetString(ReadSource(layer.Source, src))); }
            catch (System.Text.Json.JsonException ex)
            {
                lock (_gate) _diagnostics.Add(ModDiagnostic.Error(ModCodes.PatchFailed, layer.ModId, $"patch '{src}' for '{path}' is not valid JSON (or the file it patches is not): {ex.Message}"));
            }
        }
        var result = text != null ? Encoding.UTF8.GetBytes(text) : content ?? [];
        _cache[path] = result;
        return result;
    }

    /// <summary>The layered content as UTF-8 text.</summary>
    public string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));

    private byte[]? ReadBase(string path)
    {
        var b = Base;
        if (b == null || !b.Exists(path)) return null;
        using var s = b.Open(path);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static byte[] ReadSource(IModContentSource src, string path)
    {
        using var s = src.Open(path);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Puts this file system in front of <paramref name="assets"/>' sources so mod files win, and uses the remaining
    /// sources as the base for merge patches. Clears the asset cache so already loaded assets reload with mods applied.
    /// </summary>
    public void Mount(AssetManager assets)
    {
        if (!assets.Sources.Contains(this)) assets.InsertSource(0, this);
        Base = new AssetManagerBase(assets, this);
        _cache.Clear();
        assets.Clear();
    }

    /// <summary>Removes this file system from <paramref name="assets"/> and clears its cache.</summary>
    public void Unmount(AssetManager assets)
    {
        assets.RemoveSource(this);
        assets.Clear();
    }

    /// <summary>The asset manager's other sources, searched in order.</summary>
    private sealed class AssetManagerBase(AssetManager assets, IAssetSource self) : IAssetSource
    {
        private IAssetSource? Find(string path)
        {
            foreach (var s in assets.Sources) if (s != self && s.Exists(path)) return s;
            return null;
        }
        public bool Exists(string path) => Find(path) != null;
        public Stream Open(string path) => (Find(path) ?? throw new FileNotFoundException(path)).Open(path);
    }
}

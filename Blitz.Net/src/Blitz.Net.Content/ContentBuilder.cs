using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blitz.Net.Graphics;

namespace Blitz.Net.Content;

/// <summary>Options of <see cref="ContentBuilder.Build"/>.</summary>
public sealed class ContentBuildOptions
{
    /// <summary>Overrides the manifest's output folder (absolute, or relative to the current directory).</summary>
    public string? OutputDirectory { get; set; }

    /// <summary>Rebuild every item even when its hash is unchanged.</summary>
    public bool Force { get; set; }

    /// <summary>Progress messages ("built textures/bg.png").</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Build items in parallel (default true).</summary>
    public bool Parallel { get; set; } = true;
}

/// <summary>What a build did.</summary>
public sealed class ContentBuildResult
{
    /// <summary>Absolute output folder.</summary>
    public string OutputDirectory { get; init; } = "";
    /// <summary>Items rebuilt this run (cache keys such as <c>texture:art/bg.png</c>).</summary>
    public List<string> Built { get; } = [];
    /// <summary>Items whose inputs and settings were unchanged.</summary>
    public List<string> Skipped { get; } = [];
    /// <summary>Stale outputs deleted (inputs removed from the manifest or disk).</summary>
    public List<string> Removed { get; } = [];
    /// <summary>Every output file, relative to <see cref="OutputDirectory"/> with '/'.</summary>
    public List<string> Outputs { get; } = [];
    public List<string> Warnings { get; } = [];
    public TimeSpan Elapsed { get; set; }
}

/// <summary>
/// The incremental content builder. Each item (an atlas, a texture, an audio file, a copied file) gets a SHA-256
/// of its settings and input bytes; when the hash matches the cache in the output folder and its outputs exist,
/// the item is skipped. Items build in parallel; outputs of items that disappeared are deleted.
/// <code>
/// var result = ContentBuilder.Build("content.json");
/// Console.WriteLine($"{result.Built.Count} built, {result.Skipped.Count} up to date");
/// </code>
/// </summary>
public static class ContentBuilder
{
    public const string CacheFileName = ".blitzcontent-cache.json";

    private sealed record WorkItem(string Key, string Hash, Func<List<string>> Run);

    public static ContentBuildResult Build(string manifestPath, ContentBuildOptions? options = null)
    {
        options ??= new ContentBuildOptions();
        var sw = Stopwatch.StartNew();
        manifestPath = Path.GetFullPath(manifestPath);
        if (!File.Exists(manifestPath)) throw new ContentException($"Manifest not found: {manifestPath}");
        var manifest = ContentManifest.Load(manifestPath);
        string root = Path.GetDirectoryName(manifestPath)!;
        string output = Path.GetFullPath(options.OutputDirectory ?? Path.Combine(root, manifest.Output));
        Directory.CreateDirectory(output);
        var result = new ContentBuildResult { OutputDirectory = output };

        var cache = LoadCache(output);
        var items = Plan(manifest, root, output, result);
        var fresh = new ConcurrentDictionary<string, CacheEntry>(StringComparer.Ordinal);
        var built = new ConcurrentBag<string>();
        var errors = new ConcurrentBag<string>();

        void Process(WorkItem item)
        {
            if (!options.Force && cache.Items.TryGetValue(item.Key, out var old) && old.Hash == item.Hash
                && old.Outputs.All(o => File.Exists(Path.Combine(output, o))))
            {
                fresh[item.Key] = old;
                return;
            }
            try
            {
                var outs = item.Run();
                fresh[item.Key] = new CacheEntry { Hash = item.Hash, Outputs = outs };
                built.Add(item.Key);
                options.Log?.Invoke($"built {item.Key}");
            }
            catch (Exception e) when (e is ContentException or IOException or InvalidDataException or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                errors.Add($"{item.Key}: {e.Message}");
            }
        }

        if (options.Parallel) System.Threading.Tasks.Parallel.ForEach(items, Process);
        else foreach (var i in items) Process(i);

        // Stale outputs: recorded by the old cache, not claimed by any item now. Failed items keep theirs (and are
        // retried next time through an empty hash).
        var failed = errors.Select(e => e[..e.IndexOf(": ", StringComparison.Ordinal)]).ToHashSet(StringComparer.Ordinal);
        var claimed = new HashSet<string>(fresh.Values.SelectMany(e => e.Outputs), StringComparer.OrdinalIgnoreCase);
        foreach (var (key, entry) in cache.Items)
        {
            if (failed.Contains(key)) { fresh[key] = new CacheEntry { Hash = "", Outputs = entry.Outputs }; continue; }
            foreach (var o in entry.Outputs)
            {
                if (claimed.Contains(o)) continue;
                string path = Path.Combine(output, o);
                if (File.Exists(path)) { File.Delete(path); result.Removed.Add(o); }
            }
        }

        var newCache = new ContentCache();
        foreach (var kv in fresh.OrderBy(k => k.Key, StringComparer.Ordinal)) newCache.Items[kv.Key] = kv.Value;
        File.WriteAllText(Path.Combine(output, CacheFileName), JsonSerializer.Serialize(newCache, ContentJsonContext.Default.ContentCache));

        result.Built.AddRange(built.Order(StringComparer.Ordinal));
        result.Skipped.AddRange(items.Select(i => i.Key).Where(k => !built.Contains(k) && !failed.Contains(k)).Order(StringComparer.Ordinal));
        result.Outputs.AddRange(fresh.Values.SelectMany(e => e.Outputs).Where(o => File.Exists(Path.Combine(output, o))).Distinct().Order(StringComparer.Ordinal));
        result.Elapsed = sw.Elapsed;
        if (!errors.IsEmpty) throw new ContentException("Content build failed:\n  " + string.Join("\n  ", errors.Order(StringComparer.Ordinal)));
        return result;
    }

    /// <summary>Deletes every output recorded in the cache, and the cache. Returns the number of files deleted.</summary>
    public static int Clean(string manifestPath, string? outputDirectory = null)
    {
        manifestPath = Path.GetFullPath(manifestPath);
        var manifest = ContentManifest.Load(manifestPath);
        string output = Path.GetFullPath(outputDirectory ?? Path.Combine(Path.GetDirectoryName(manifestPath)!, manifest.Output));
        var cache = LoadCache(output);
        int n = 0;
        foreach (var o in cache.Items.Values.SelectMany(e => e.Outputs).Distinct())
        {
            string p = Path.Combine(output, o);
            if (File.Exists(p)) { File.Delete(p); n++; }
        }
        string c = Path.Combine(output, CacheFileName);
        if (File.Exists(c)) File.Delete(c);
        return n;
    }

    private static ContentCache LoadCache(string output)
    {
        string path = Path.Combine(output, CacheFileName);
        if (!File.Exists(path)) return new ContentCache();
        try { return JsonSerializer.Deserialize(File.ReadAllText(path), ContentJsonContext.Default.ContentCache) ?? new ContentCache(); }
        catch (JsonException) { return new ContentCache(); }
    }

    // ------------------------------------------------------------------ planning

    private static List<WorkItem> Plan(ContentManifest m, string root, string output, ContentBuildResult result)
    {
        var items = new List<WorkItem>();
        string outRel = Path.GetRelativePath(root, output).Replace('\\', '/');
        // Never feed the output folder back in as input.
        List<string> Inputs(IEnumerable<string> globs)
        {
            var files = Glob.Expand(root, globs);
            if (!outRel.StartsWith("..", StringComparison.Ordinal) && outRel != ".")
                files.RemoveAll(f => f.StartsWith(outRel + "/", StringComparison.OrdinalIgnoreCase));
            return files;
        }

        foreach (var a in m.Atlases)
        {
            var files = Inputs(a.Inputs).Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).ToList();
            if (files.Count == 0) { result.Warnings.Add($"atlas \"{a.Name}\": no PNG matches {string.Join(", ", a.Inputs)}"); continue; }
            string settings = $"atlas|{a.Name}|{a.Padding}|{a.MaxSize}|{a.PowerOfTwo}|{a.Compression}|{a.Quality}";
            items.Add(new WorkItem("atlas:" + a.Name, Hash(settings, root, files), () => BuildAtlas(a, root, files, output)));
        }
        foreach (var t in m.Textures)
            foreach (var f in Inputs(t.Inputs).Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)))
            {
                string settings = $"texture|{t.MaxSize}|{t.Compression}|{t.Quality}|{t.Premultiply}|{t.Filter}";
                items.Add(new WorkItem("texture:" + f, Hash(settings, root, [f]), () => BuildTexture(t, root, f, output)));
            }
        foreach (var a in m.Audio)
            foreach (var f in Inputs(a.Inputs).Where(IsAudio))
            {
                string settings = $"audio|{a.SampleRate}|{a.Channels}|{a.Bits}";
                items.Add(new WorkItem("audio:" + f, Hash(settings, root, [f]), () => BuildAudio(a, root, f, output)));
            }
        foreach (var c in m.Copy)
            foreach (var f in Inputs(c.Inputs))
            {
                string to = string.IsNullOrEmpty(c.To) ? f : $"{c.To.TrimEnd('/')}/{Path.GetFileName(f)}";
                items.Add(new WorkItem("copy:" + f, Hash("copy|" + to, root, [f]), () =>
                {
                    string dst = Path.Combine(output, to);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.Copy(Path.Combine(root, f), dst, overwrite: true);
                    return [to];
                }));
            }
        // Duplicate keys (a file matched by two rules of the same kind): the first rule wins.
        return items.GroupBy(i => i.Key).Select(g => g.First()).ToList();
    }

    private static bool IsAudio(string f) =>
        Path.GetExtension(f).ToLowerInvariant() is ".ogg" or ".mp3" or ".wav";

    private static string Hash(string settings, string root, IReadOnlyList<string> files)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(Encoding.UTF8.GetBytes(settings + "|v1|native=" + AssetsRuntime.IsAvailable + "\n"));
        foreach (var f in files)
        {
            h.AppendData(Encoding.UTF8.GetBytes(f + "\n"));
            h.AppendData(File.ReadAllBytes(Path.Combine(root, f)));
        }
        return Convert.ToHexString(h.GetHashAndReset());
    }

    // ------------------------------------------------------------------ builders

    /// <summary>Packs an atlas exactly like <see cref="AtlasPacker"/> (and <c>blitz atlas pack</c>): names are relative paths without extension.</summary>
    internal static TextureAtlas PackAtlas(AtlasRule a, string root, IReadOnlyList<string> files)
    {
        var packer = new AtlasPacker { Padding = a.Padding, MaxSize = a.MaxSize, PowerOfTwo = a.PowerOfTwo };
        string common = CommonFolder(files);
        foreach (var f in files)
        {
            string rel = common.Length > 0 ? f[(common.Length + 1)..] : f;
            packer.Add(Path.ChangeExtension(rel, null).Replace('\\', '/'), TextureTools.DecodePng(File.ReadAllBytes(Path.Combine(root, f))));
        }
        try { return packer.Pack(); }
        catch (InvalidOperationException e) { throw new ContentException($"atlas \"{a.Name}\": {e.Message}"); }
    }

    private static string CommonFolder(IReadOnlyList<string> files)
    {
        string? common = null;
        foreach (var f in files)
        {
            int slash = f.LastIndexOf('/');
            string dir = slash < 0 ? "" : f[..slash];
            if (common == null) { common = dir; continue; }
            while (common.Length > 0 && !(dir == common || dir.StartsWith(common + "/", StringComparison.Ordinal)))
            {
                int s = common.LastIndexOf('/');
                common = s < 0 ? "" : common[..s];
            }
        }
        return common ?? "";
    }

    private static List<string> BuildAtlas(AtlasRule a, string root, List<string> files, string output)
    {
        var atlas = PackAtlas(a, root, files);
        var outs = new List<string> { a.Name + ".png", a.Name + ".json" };
        atlas.Texture.SavePng(Path.Combine(output, a.Name + ".png"));
        File.WriteAllText(Path.Combine(output, a.Name + ".json"), atlas.ToJson());
        if (ContentManifest.ParseCompression(a.Compression, a.Name) is { } bc)
        {
            WriteDds(Path.Combine(output, a.Name + ".dds"), atlas.Texture, bc, a.Quality);
            outs.Add(a.Name + ".dds");
        }
        return outs;
    }

    private static List<string> BuildTexture(TextureRule t, string root, string file, string output)
    {
        var tex = TextureTools.DecodePng(File.ReadAllBytes(Path.Combine(root, file)));
        if (t.MaxSize > 0 && Math.Max(tex.Width, tex.Height) > t.MaxSize)
        {
            float k = (float)t.MaxSize / Math.Max(tex.Width, tex.Height);
            var filter = t.Filter.ToLowerInvariant() switch { "nearest" => ResizeFilter.Nearest, "bilinear" => ResizeFilter.Bilinear, "catmullrom" => ResizeFilter.CatmullRom, _ => ResizeFilter.Lanczos3 };
            tex = TextureTools.Resize(tex, Math.Max(1, (int)MathF.Round(tex.Width * k)), Math.Max(1, (int)MathF.Round(tex.Height * k)), filter);
        }
        string png = file;
        string dst = Path.Combine(output, png);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        tex.SavePng(dst);
        var outs = new List<string> { png };
        if (ContentManifest.ParseCompression(t.Compression, file) is { } bc)
        {
            var src = t.Premultiply ? tex : Unpremultiplied(tex);
            string dds = Path.ChangeExtension(file, ".dds");
            WriteDds(Path.Combine(output, dds), src, bc, t.Quality);
            outs.Add(dds);
        }
        return outs;
    }

    private static Texture2D Unpremultiplied(Texture2D t)
    {
        var c = new Texture2D(t.Width, t.Height);
        t.CopyToStraightRgba(System.Runtime.InteropServices.MemoryMarshal.AsBytes(c.Pixels.AsSpan()));
        return c;
    }

    private static void WriteDds(string path, Texture2D tex, BcFormat bc, int quality)
    {
        var data = TextureTools.CompressBc(tex, bc, quality);
        using var fs = File.Create(path);
        TextureTools.WriteDds(fs, tex.Width, tex.Height, bc, data);
    }

    private static List<string> BuildAudio(AudioRule a, string root, string file, string output)
    {
        var audio = AudioTools.Decode(File.ReadAllBytes(Path.Combine(root, file)), Path.GetExtension(file));
        if (a.Channels > 0) audio = AudioTools.ToChannels(audio, a.Channels);
        if (a.SampleRate > 0) audio = AudioTools.Resample(audio, a.SampleRate);
        string wav = Path.ChangeExtension(file, ".wav");
        string dst = Path.Combine(output, wav);
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.WriteAllBytes(dst, AudioTools.EncodeWav(audio, a.Bits));
        return [wav];
    }
}

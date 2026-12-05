using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Blitz.Net.Content;

/// <summary>
/// <c>content.json</c>: what the content build produces. Paths and globs are relative to the manifest's folder;
/// globs support <c>*</c>, <c>?</c> and <c>**</c> (any folders), with <c>/</c> on every OS.
/// <code>
/// {
///   "output": "bin/Content",
///   "atlases":  [{ "name": "characters", "inputs": ["art/chars/**/*.png"], "padding": 1, "maxSize": 2048, "compression": "bc7" }],
///   "textures": [{ "inputs": ["art/bg/*.png"], "maxSize": 1024, "compression": "bc7", "premultiply": true }],
///   "audio":    [{ "inputs": ["sfx/*.ogg", "music/*.mp3"], "sampleRate": 48000, "channels": 0, "bits": 16 }],
///   "copy":     [{ "inputs": ["data/**/*.json"], "to": "data" }]
/// }
/// </code>
/// </summary>
public sealed class ContentManifest
{
    /// <summary>Output folder (relative to the manifest), default <c>bin/Content</c>; the build command or MSBuild may override it.</summary>
    public string Output { get; set; } = "bin/Content";
    public List<AtlasRule> Atlases { get; set; } = [];
    public List<TextureRule> Textures { get; set; } = [];
    public List<AudioRule> Audio { get; set; } = [];
    public List<CopyRule> Copy { get; set; } = [];

    /// <summary>Parses a manifest; unknown properties are errors so typos do not silently do nothing.</summary>
    public static ContentManifest Parse(string json)
    {
        try
        {
            var m = JsonSerializer.Deserialize(json, ContentJsonContext.Default.ContentManifest) ?? throw new ContentException("The manifest is empty.");
            m.Check();
            return m;
        }
        catch (JsonException e) { throw new ContentException($"content.json: {e.Message}"); }
    }

    public static ContentManifest Load(string path) => Parse(File.ReadAllText(path));

    public string ToJson() => JsonSerializer.Serialize(this, ContentJsonContext.Default.ContentManifest);

    private void Check()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in Atlases)
        {
            if (string.IsNullOrWhiteSpace(a.Name)) throw new ContentException("Every atlas needs a \"name\".");
            if (!names.Add(a.Name)) throw new ContentException($"Atlas \"{a.Name}\" is declared twice.");
            if (a.Inputs.Count == 0) throw new ContentException($"Atlas \"{a.Name}\" has no \"inputs\".");
            if (a.MaxSize < 16) throw new ContentException($"Atlas \"{a.Name}\": maxSize must be at least 16.");
            ParseCompression(a.Compression, $"atlas \"{a.Name}\"");
        }
        foreach (var t in Textures)
        {
            if (t.Inputs.Count == 0) throw new ContentException("A texture rule has no \"inputs\".");
            ParseCompression(t.Compression, "texture rule");
        }
        foreach (var a in Audio)
        {
            if (a.Inputs.Count == 0) throw new ContentException("An audio rule has no \"inputs\".");
            if (a.Bits is not (16 or 32)) throw new ContentException("Audio \"bits\" must be 16 or 32.");
            if (a.Channels is < 0 or > 2) throw new ContentException("Audio \"channels\" must be 0 (keep), 1 or 2.");
        }
        foreach (var c in Copy)
            if (c.Inputs.Count == 0) throw new ContentException("A copy rule has no \"inputs\".");
    }

    /// <summary>"none" | "bc1" | "bc3" | "bc7" → null or the format.</summary>
    public static BcFormat? ParseCompression(string? value, string where) => (value ?? "none").ToLowerInvariant() switch
    {
        "none" or "" => null,
        "bc1" => BcFormat.Bc1,
        "bc3" => BcFormat.Bc3,
        "bc7" => BcFormat.Bc7,
        _ => throw new ContentException($"{where}: unknown compression \"{value}\" (use none, bc1, bc3 or bc7)."),
    };
}

/// <summary>Packs every matching image into one atlas (<c>name.png</c> + <c>name.json</c>, and <c>name.dds</c> when compressed).</summary>
public sealed class AtlasRule
{
    public string Name { get; set; } = "";
    public List<string> Inputs { get; set; } = [];
    public int Padding { get; set; } = 1;
    public int MaxSize { get; set; } = 4096;
    public bool PowerOfTwo { get; set; } = true;
    /// <summary>none, bc1, bc3 or bc7: also writes a <c>.dds</c> for the GPU.</summary>
    public string Compression { get; set; } = "none";
    public int Quality { get; set; } = 2;
}

/// <summary>Processes each matching image: optional downscale to <see cref="MaxSize"/>, PNG output, optional BC <c>.dds</c>.</summary>
public sealed class TextureRule
{
    public List<string> Inputs { get; set; } = [];
    /// <summary>0 = keep the size; otherwise the longer side is scaled down to this.</summary>
    public int MaxSize { get; set; }
    public string Compression { get; set; } = "none";
    public int Quality { get; set; } = 2;
    /// <summary>Compress premultiplied pixels (Blitz.Net's texture layout). PNG output always stores straight alpha.</summary>
    public bool Premultiply { get; set; } = true;
    public string Filter { get; set; } = "lanczos3";
}

/// <summary>Decodes each matching OGG/MP3/WAV file and writes a WAV (optionally resampled and remixed).</summary>
public sealed class AudioRule
{
    public List<string> Inputs { get; set; } = [];
    /// <summary>0 keeps the source rate.</summary>
    public int SampleRate { get; set; }
    /// <summary>0 keeps the source channels; 1 mono, 2 stereo.</summary>
    public int Channels { get; set; }
    /// <summary>16 (PCM) or 32 (float).</summary>
    public int Bits { get; set; } = 16;
}

/// <summary>Copies matching files unchanged, into <see cref="To"/> (relative to the output).</summary>
public sealed class CopyRule
{
    public List<string> Inputs { get; set; } = [];
    public string? To { get; set; }
}

/// <summary>A content build error with a readable message.</summary>
public sealed class ContentException(string message) : Exception(message);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, WriteIndented = true)]
[JsonSerializable(typeof(ContentManifest))]
[JsonSerializable(typeof(ContentCache))]
internal sealed partial class ContentJsonContext : JsonSerializerContext;

/// <summary>The incremental build cache: per item, the input+settings hash and the files it produced.</summary>
internal sealed class ContentCache
{
    public int Version { get; set; } = 1;
    public Dictionary<string, CacheEntry> Items { get; set; } = new(StringComparer.Ordinal);
}

internal sealed class CacheEntry
{
    public string Hash { get; set; } = "";
    public List<string> Outputs { get; set; } = [];
}

/// <summary>Glob matching over relative paths with '/' separators.</summary>
public static class Glob
{
    /// <summary>Files under <paramref name="root"/> matching any of <paramref name="patterns"/> (a leading '!' excludes), sorted ordinally.</summary>
    public static List<string> Expand(string root, IEnumerable<string> patterns)
    {
        var include = new List<Regex>();
        var exclude = new List<Regex>();
        foreach (var p in patterns)
        {
            if (p.StartsWith('!')) exclude.Add(ToRegex(p[1..]));
            else include.Add(ToRegex(p));
        }
        var result = new List<string>();
        if (!Directory.Exists(root)) return result;
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            if (include.Any(r => r.IsMatch(rel)) && !exclude.Any(r => r.IsMatch(rel))) result.Add(rel);
        }
        result.Sort(StringComparer.Ordinal);
        return result;
    }

    public static Regex ToRegex(string pattern)
    {
        pattern = pattern.Replace('\\', '/');
        while (pattern.StartsWith("./", StringComparison.Ordinal)) pattern = pattern[2..];
        pattern = pattern.TrimStart('/');
        var sb = new StringBuilder("^");
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '*' && i + 1 < pattern.Length && pattern[i + 1] == '*')
            {
                bool slash = i + 2 < pattern.Length && pattern[i + 2] == '/';
                sb.Append(slash ? "(?:.*/)?" : ".*");
                i += slash ? 2 : 1;
            }
            else if (c == '*') sb.Append("[^/]*");
            else if (c == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(c.ToString()));
        }
        sb.Append('$');
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}

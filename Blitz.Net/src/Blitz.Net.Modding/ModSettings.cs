using System.Text;
using System.Text.Json;

namespace Blitz.Net.Modding;

/// <summary>The user's mod list: load order and which mods are enabled.</summary>
public sealed class ModSettings
{
    /// <summary>Mods in the user's order, with their enabled flag.</summary>
    public List<(string Id, bool Enabled)> Entries { get; } = [];

    /// <summary>Serializes to JSON (<c>{"format":"blitz.modsettings","mods":[{"id":..,"enabled":..}]}</c>).</summary>
    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("format", "blitz.modsettings");
            w.WriteNumber("version", 1);
            w.WriteStartArray("mods");
            foreach (var (id, enabled) in Entries)
            {
                w.WriteStartObject();
                w.WriteString("id", id);
                w.WriteBoolean("enabled", enabled);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Parses settings; unreadable input gives empty settings (a corrupt file must not stop the game).</summary>
    public static ModSettings Parse(string? json)
    {
        var s = new ModSettings();
        if (string.IsNullOrWhiteSpace(json)) return s;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("mods", out var mods) || mods.ValueKind != JsonValueKind.Array) return s;
            foreach (var m in mods.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String) continue;
                bool enabled = !m.TryGetProperty("enabled", out var e) || e.ValueKind != JsonValueKind.False;
                if (s.Entries.All(x => x.Id != id.GetString())) s.Entries.Add((id.GetString()!, enabled));
            }
        }
        catch (JsonException) { }
        return s;
    }
}

/// <summary>Where <see cref="ModManager"/> keeps <see cref="ModSettings"/>.</summary>
public interface IModSettingsStore
{
    /// <summary>Reads the saved JSON, or null.</summary>
    string? Load();
    /// <summary>Saves JSON.</summary>
    void Save(string json);
}

/// <summary>Settings in a file (desktop).</summary>
public sealed class FileModSettingsStore(string path) : IModSettingsStore
{
    /// <summary>The file.</summary>
    public string Path { get; } = System.IO.Path.GetFullPath(path);
    /// <inheritdoc/>
    public string? Load() => File.Exists(Path) ? File.ReadAllText(Path) : null;
    /// <inheritdoc/>
    public void Save(string json)
    {
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = Path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, Path, overwrite: true);
    }
}

/// <summary>Settings in memory (tests, the browser demo; a web game can persist <see cref="Json"/> to local storage).</summary>
public sealed class MemoryModSettingsStore : IModSettingsStore
{
    /// <summary>The last saved JSON.</summary>
    public string? Json { get; set; }
    /// <summary>Number of saves.</summary>
    public int SaveCount { get; private set; }
    /// <inheritdoc/>
    public string? Load() => Json;
    /// <inheritdoc/>
    public void Save(string json) { Json = json; SaveCount++; }
}

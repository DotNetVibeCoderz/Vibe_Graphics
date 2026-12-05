using System.Text;
using System.Text.Json;

namespace Blitz.Net.Modding;

/// <summary>A dependency on another mod.</summary>
/// <param name="Id">The other mod's id.</param>
/// <param name="Range">Accepted versions.</param>
/// <param name="Optional">When true a missing dependency is fine; when present it must match the range and loads first.</param>
public sealed record ModDependency(string Id, VersionRange Range, bool Optional = false)
{
    /// <inheritdoc/>
    public override string ToString() => Id + " " + Range + (Optional ? " (optional)" : "");
}

/// <summary>What a mod runs. Every entry is a path relative to the mod root.</summary>
public sealed class ModEntryPoints
{
    /// <summary>Visual-script graphs (<c>.bvs.json</c>) started in the sandbox when the mod loads (scripted mods; AOT safe).</summary>
    public List<string> Scripts { get; init; } = [];
    /// <summary>An assembly implementing <c>IGamePlugin</c> (trusted code; needs Blitz.Net.Modding.Plugins and a JIT runtime).</summary>
    public string? Plugin { get; init; }
    /// <summary>Full name of the plugin type; when null the loader picks every public <c>IGamePlugin</c> in the assembly.</summary>
    public string? PluginType { get; init; }
    /// <summary>An assembly with editor extensions (<c>IEditorPlugin</c>), loaded by the editor only.</summary>
    public string? EditorPlugin { get; init; }

    /// <summary>True when nothing is declared.</summary>
    public bool IsEmpty => Scripts.Count == 0 && Plugin == null && EditorPlugin == null;
}

/// <summary>
/// The contents of <c>mod.json</c>. Parse with <see cref="Parse(string, List{ModDiagnostic}, string?)"/> (never throws; reports
/// <see cref="ModDiagnostic"/>s), write with <see cref="ToJson"/>. Only <c>id</c>, <c>name</c> and <c>version</c> are
/// required.
/// </summary>
/// <example>
/// <code>
/// {
///   "id": "goblin-rework", "name": "Goblin Rework", "version": "1.2.0",
///   "authors": ["Ana"], "description": "Smarter goblins.",
///   "game": "dungeon-demo", "engine": "&gt;=0.1.0 &lt;1.0.0",
///   "dependencies": { "core-items": "^1.0.0", "music-pack": { "version": "*", "optional": true } },
///   "loadAfter": ["hd-textures"], "loadBefore": [],
///   "permissions": ["audio", "scene.spawn"],
///   "entryPoints": { "scripts": ["scripts/goblin.bvs.json"] },
///   "content": ["content"]
/// }
/// </code>
/// </example>
public sealed class ModManifest
{
    /// <summary>File name of the manifest inside a mod.</summary>
    public const string FileName = "mod.json";

    /// <summary>Unique id: lowercase letters, digits, '.', '-' and '_', 2-64 characters, starting with a letter or digit.</summary>
    public string Id { get; init; } = "";
    /// <summary>Display name.</summary>
    public string Name { get; init; } = "";
    /// <summary>Semantic version.</summary>
    public SemVersion Version { get; init; }
    /// <summary>Authors.</summary>
    public List<string> Authors { get; init; } = [];
    /// <summary>Description.</summary>
    public string Description { get; init; } = "";
    /// <summary>Id of the game the mod is for (null: any game).</summary>
    public string? Game { get; init; }
    /// <summary>Accepted Blitz.Net engine versions.</summary>
    public VersionRange Engine { get; init; } = VersionRange.Any;
    /// <summary>Accepted game versions (checked when the game sets <see cref="ModEnvironment.GameVersion"/>).</summary>
    public VersionRange GameVersion { get; init; } = VersionRange.Any;
    /// <summary>Other mods this one needs.</summary>
    public List<ModDependency> Dependencies { get; init; } = [];
    /// <summary>Load order hint: load this mod before these (if present).</summary>
    public List<string> LoadBefore { get; init; } = [];
    /// <summary>Load order hint: load this mod after these (if present).</summary>
    public List<string> LoadAfter { get; init; } = [];
    /// <summary>Requested permissions (see <see cref="ModPermissions"/>).</summary>
    public List<string> Permissions { get; init; } = [];
    /// <summary>Scripts and plugins.</summary>
    public ModEntryPoints EntryPoints { get; init; } = new();
    /// <summary>Folders (relative to the mod root) whose files are mounted at the root of the virtual file system.</summary>
    public List<string> Content { get; init; } = ["content"];
    /// <summary>Free-form tags (for browsers and Workshop).</summary>
    public List<string> Tags { get; init; } = [];
    /// <summary>Optional homepage.</summary>
    public string? Homepage { get; init; }

    /// <summary>"id@version".</summary>
    public override string ToString() => Id + "@" + Version;

    /// <summary>True when <paramref name="id"/> is a valid mod id.</summary>
    public static bool IsValidId(string? id)
    {
        if (id is null || id.Length is < 2 or > 64) return false;
        if (!(char.IsAsciiLetterLower(id[0]) || char.IsAsciiDigit(id[0]))) return false;
        foreach (char c in id) if (!(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '-' or '_')) return false;
        return true;
    }

    /// <summary>True when <paramref name="path"/> is relative and stays inside the mod.</summary>
    public static bool IsSafeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var p = path.Replace('\\', '/');
        if (p.StartsWith('/') || (p.Length > 1 && p[1] == ':')) return false;
        foreach (var seg in p.Split('/')) if (seg == "..") return false;
        return true;
    }

    private static readonly HashSet<string> KnownFields = new(StringComparer.Ordinal)
    {
        "$schema", "id", "name", "version", "authors", "author", "description", "game", "engine", "gameVersion", "dependencies",
        "loadBefore", "loadAfter", "permissions", "entryPoints", "content", "tags", "homepage",
    };

    /// <summary>
    /// Parses and validates <c>mod.json</c>. Returns null when the manifest is unusable; every problem (including
    /// warnings such as unknown fields or permissions) is appended to <paramref name="diagnostics"/>.
    /// </summary>
    public static ModManifest? Parse(string json, List<ModDiagnostic> diagnostics, string? origin = null)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException ex)
        {
            diagnostics.Add(ModDiagnostic.Error(ModCodes.ManifestUnreadable, null, $"{origin ?? FileName} is not valid JSON: {ex.Message}"));
            return null;
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                diagnostics.Add(ModDiagnostic.Error(ModCodes.ManifestUnreadable, null, $"{origin ?? FileName} must contain a JSON object."));
                return null;
            }
            int errorsBefore = diagnostics.Count(d => d.IsError);
            string? id = Str(root, "id", null, diagnostics, required: true);
            string? modId = IsValidId(id) ? id : null;
            if (id != null && modId == null)
                diagnostics.Add(ModDiagnostic.Error(ModCodes.InvalidId, id, $"'{id}' is not a valid mod id: use 2-64 lowercase letters, digits, '.', '-' or '_', starting with a letter or digit."));
            string? name = Str(root, "name", modId, diagnostics, required: true);
            string? versionText = Str(root, "version", modId, diagnostics, required: true);
            SemVersion version = default;
            if (versionText != null && !SemVersion.TryParse(versionText, out version))
                diagnostics.Add(ModDiagnostic.Error(ModCodes.InvalidVersion, modId, $"version '{versionText}' is not a semantic version (MAJOR.MINOR.PATCH, for example 1.0.0)."));

            foreach (var p in root.EnumerateObject())
                if (!KnownFields.Contains(p.Name)) diagnostics.Add(ModDiagnostic.Warn(ModCodes.UnknownField, modId, $"unknown field '{p.Name}' in {FileName} (typo?)."));

            var authors = StrList(root, "authors", modId, diagnostics);
            if (Str(root, "author", modId, diagnostics) is { } single) authors.Insert(0, single);
            var deps = ParseDependencies(root, modId, diagnostics);
            foreach (var d in deps)
                if (d.Id == modId) diagnostics.Add(ModDiagnostic.Error(ModCodes.SelfDependency, modId, "a mod cannot depend on itself."));

            var perms = StrList(root, "permissions", modId, diagnostics);
            foreach (var p in perms)
                if (!ModPermissions.IsKnown(p)) diagnostics.Add(ModDiagnostic.Warn(ModCodes.UnknownPermission, modId, $"unknown permission '{p}'; the game may not grant it."));

            var entry = ParseEntryPoints(root, modId, diagnostics);
            var content = root.TryGetProperty("content", out _) ? StrList(root, "content", modId, diagnostics) : ["content"];
            foreach (var c in content)
                if (!IsSafeRelativePath(c) && c is not ("." or "")) diagnostics.Add(ModDiagnostic.Error(ModCodes.InvalidPath, modId, $"content folder '{c}' must be a relative path inside the mod."));

            var manifest = new ModManifest
            {
                Id = id ?? "",
                Name = name ?? "",
                Version = version,
                Authors = authors,
                Description = Str(root, "description", modId, diagnostics) ?? "",
                Game = Str(root, "game", modId, diagnostics),
                Engine = Range(root, "engine", modId, diagnostics),
                GameVersion = Range(root, "gameVersion", modId, diagnostics),
                Dependencies = deps,
                LoadBefore = StrList(root, "loadBefore", modId, diagnostics),
                LoadAfter = StrList(root, "loadAfter", modId, diagnostics),
                Permissions = perms,
                EntryPoints = entry,
                Content = content,
                Tags = StrList(root, "tags", modId, diagnostics),
                Homepage = Str(root, "homepage", modId, diagnostics),
            };
            return diagnostics.Count(d => d.IsError) > errorsBefore ? null : manifest;
        }
    }

    /// <summary>Parses a manifest and throws <see cref="FormatException"/> listing the errors when it is invalid.</summary>
    public static ModManifest Parse(string json)
    {
        var diags = new List<ModDiagnostic>();
        return Parse(json, diags) ?? throw new FormatException(string.Join("\n", diags.Where(d => d.IsError)));
    }

    private static string? Str(JsonElement root, string key, string? mod, List<ModDiagnostic> diags, bool required = false)
    {
        if (!root.TryGetProperty(key, out var e) || e.ValueKind == JsonValueKind.Null)
        {
            if (required) diags.Add(ModDiagnostic.Error(ModCodes.MissingField, mod, $"required field '{key}' is missing."));
            return null;
        }
        if (e.ValueKind != JsonValueKind.String)
        {
            diags.Add(ModDiagnostic.Error(ModCodes.WrongType, mod, $"'{key}' must be a string."));
            return null;
        }
        var s = e.GetString()!;
        if (required && string.IsNullOrWhiteSpace(s)) { diags.Add(ModDiagnostic.Error(ModCodes.MissingField, mod, $"required field '{key}' is empty.")); return null; }
        return s;
    }

    private static List<string> StrList(JsonElement root, string key, string? mod, List<ModDiagnostic> diags)
    {
        var list = new List<string>();
        if (!root.TryGetProperty(key, out var e) || e.ValueKind == JsonValueKind.Null) return list;
        if (e.ValueKind == JsonValueKind.String) { list.Add(e.GetString()!); return list; }
        if (e.ValueKind != JsonValueKind.Array) { diags.Add(ModDiagnostic.Error(ModCodes.WrongType, mod, $"'{key}' must be an array of strings.")); return list; }
        foreach (var x in e.EnumerateArray())
        {
            if (x.ValueKind == JsonValueKind.String) list.Add(x.GetString()!);
            else diags.Add(ModDiagnostic.Error(ModCodes.WrongType, mod, $"'{key}' must contain only strings."));
        }
        return list;
    }

    private static VersionRange Range(JsonElement root, string key, string? mod, List<ModDiagnostic> diags)
    {
        var s = Str(root, key, mod, diags);
        if (s == null) return VersionRange.Any;
        if (VersionRange.TryParse(s, out var r, out var err)) return r;
        diags.Add(ModDiagnostic.Error(ModCodes.InvalidRange, mod, $"'{key}': {err}"));
        return VersionRange.Any;
    }

    private static List<ModDependency> ParseDependencies(JsonElement root, string? mod, List<ModDiagnostic> diags)
    {
        var list = new List<ModDependency>();
        if (!root.TryGetProperty("dependencies", out var e) || e.ValueKind == JsonValueKind.Null) return list;
        void Add(string? depId, string? range, bool optional)
        {
            if (!IsValidId(depId)) { diags.Add(ModDiagnostic.Error(ModCodes.InvalidId, mod, $"dependency id '{depId}' is not a valid mod id.")); return; }
            if (!VersionRange.TryParse(range, out var r, out var err)) { diags.Add(ModDiagnostic.Error(ModCodes.InvalidRange, mod, $"dependency '{depId}': {err}")); return; }
            if (list.Any(d => d.Id == depId)) { diags.Add(ModDiagnostic.Warn(ModCodes.DuplicateId, mod, $"dependency '{depId}' is listed twice; the first entry is used.")); return; }
            list.Add(new ModDependency(depId!, r, optional));
        }
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String) Add(p.Name, p.Value.GetString(), false);
                else if (p.Value.ValueKind == JsonValueKind.Object)
                    Add(p.Name, p.Value.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "*",
                        p.Value.TryGetProperty("optional", out var o) && o.ValueKind == JsonValueKind.True);
                else diags.Add(ModDiagnostic.Error(ModCodes.WrongType, mod, $"dependency '{p.Name}' must be a version range string or an object."));
            }
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in e.EnumerateArray())
            {
                if (x.ValueKind != JsonValueKind.Object || !x.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.String)
                {
                    diags.Add(ModDiagnostic.Error(ModCodes.WrongType, mod, "each dependency must be an object with an 'id'."));
                    continue;
                }
                Add(idEl.GetString(), x.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "*",
                    x.TryGetProperty("optional", out var o) && o.ValueKind == JsonValueKind.True);
            }
        }
        else diags.Add(ModDiagnostic.Error(ModCodes.WrongType, mod, "'dependencies' must be an object or an array."));
        return list;
    }

    private static ModEntryPoints ParseEntryPoints(JsonElement root, string? mod, List<ModDiagnostic> diags)
    {
        if (!root.TryGetProperty("entryPoints", out var e) || e.ValueKind == JsonValueKind.Null) return new ModEntryPoints();
        if (e.ValueKind != JsonValueKind.Object) { diags.Add(ModDiagnostic.Error(ModCodes.WrongType, mod, "'entryPoints' must be an object.")); return new ModEntryPoints(); }
        var ep = new ModEntryPoints
        {
            Scripts = StrList(e, "scripts", mod, diags),
            Plugin = Str(e, "plugin", mod, diags),
            PluginType = Str(e, "pluginType", mod, diags),
            EditorPlugin = Str(e, "editorPlugin", mod, diags),
        };
        foreach (var p in ep.Scripts.Append(ep.Plugin).Append(ep.EditorPlugin))
            if (p != null && !IsSafeRelativePath(p)) diags.Add(ModDiagnostic.Error(ModCodes.InvalidPath, mod, $"entry point '{p}' must be a relative path inside the mod."));
        return ep;
    }

    /// <summary>Writes the manifest as indented JSON (the format <see cref="Parse(string)"/> reads).</summary>
    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("id", Id);
            w.WriteString("name", Name);
            w.WriteString("version", Version.ToString());
            Arr(w, "authors", Authors, always: true);
            w.WriteString("description", Description);
            if (Game != null) w.WriteString("game", Game);
            if (Engine.Text != "*") w.WriteString("engine", Engine.Text);
            if (GameVersion.Text != "*") w.WriteString("gameVersion", GameVersion.Text);
            w.WriteStartObject("dependencies");
            foreach (var d in Dependencies)
            {
                if (!d.Optional) { w.WriteString(d.Id, d.Range.Text); continue; }
                w.WriteStartObject(d.Id);
                w.WriteString("version", d.Range.Text);
                w.WriteBoolean("optional", true);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            Arr(w, "loadBefore", LoadBefore);
            Arr(w, "loadAfter", LoadAfter);
            Arr(w, "permissions", Permissions, always: true);
            w.WriteStartObject("entryPoints");
            Arr(w, "scripts", EntryPoints.Scripts, always: true);
            if (EntryPoints.Plugin != null) w.WriteString("plugin", EntryPoints.Plugin);
            if (EntryPoints.PluginType != null) w.WriteString("pluginType", EntryPoints.PluginType);
            if (EntryPoints.EditorPlugin != null) w.WriteString("editorPlugin", EntryPoints.EditorPlugin);
            w.WriteEndObject();
            Arr(w, "content", Content, always: true);
            Arr(w, "tags", Tags);
            if (Homepage != null) w.WriteString("homepage", Homepage);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void Arr(Utf8JsonWriter w, string key, List<string> items, bool always = false)
    {
        if (items.Count == 0 && !always) return;
        w.WriteStartArray(key);
        foreach (var s in items) w.WriteStringValue(s);
        w.WriteEndArray();
    }
}

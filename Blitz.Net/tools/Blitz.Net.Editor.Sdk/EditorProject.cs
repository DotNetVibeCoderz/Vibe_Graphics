using System.Text.Json;
using Blitz.Net.Assets;

namespace Blitz.Net.Editor;

/// <summary>Kinds of files the asset browser shows.</summary>
public enum AssetKind : byte { Other, Image, Scene, Atlas, Audio, Project }

/// <summary>A file in the project folder.</summary>
/// <param name="Path">Project-relative path with forward slashes (the form scene files store).</param>
/// <param name="FullPath">Absolute path on disk.</param>
/// <param name="Kind">Classification.</param>
public sealed record AssetEntry(string Path, string FullPath, AssetKind Kind)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path)?.Replace('\\', '/') ?? "";
}

/// <summary>Settings from <c>blitz.project.json</c>; every field is optional.</summary>
public sealed class ProjectSettings
{
    public string Name { get; set; } = "Untitled project";
    /// <summary>Scene opened when the project opens (project-relative).</summary>
    public string? MainScene { get; set; }
    /// <summary>Game resolution used by play mode.</summary>
    public int Width { get; set; } = 640;
    public int Height { get; set; } = 360;
    /// <summary>Optional game .csproj (project-relative) for <c>dotnet watch</c> hot reload.</summary>
    public string? GameProject { get; set; }
    /// <summary>Play-mode clear colour.</summary>
    public string? ClearColor { get; set; }
}

/// <summary>
/// A folder opened as a project. The folder is the asset root: scene files refer to textures and nested scenes
/// relative to it. <c>blitz.project.json</c> is optional.
/// </summary>
public sealed class EditorProject
{
    public const string FileName = "blitz.project.json";
    private static readonly string[] SkippedFolders = ["bin", "obj", ".git", ".vs", "node_modules"];

    private EditorProject(string root, ProjectSettings settings) { Root = root; Settings = settings; }

    public string Root { get; }
    public ProjectSettings Settings { get; }
    public string Name => Settings.Name;

    /// <summary>Opens a folder; reads <c>blitz.project.json</c> if present.</summary>
    public static EditorProject Open(string folder)
    {
        folder = System.IO.Path.GetFullPath(folder);
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        var settings = new ProjectSettings { Name = System.IO.Path.GetFileName(folder.TrimEnd('\\', '/')) };
        string file = System.IO.Path.Combine(folder, FileName);
        if (File.Exists(file))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var r = doc.RootElement;
            if (r.TryGetProperty("name", out var v)) settings.Name = v.GetString() ?? settings.Name;
            if (r.TryGetProperty("mainScene", out v)) settings.MainScene = v.GetString();
            if (r.TryGetProperty("width", out v)) settings.Width = v.GetInt32();
            if (r.TryGetProperty("height", out v)) settings.Height = v.GetInt32();
            if (r.TryGetProperty("gameProject", out v)) settings.GameProject = v.GetString();
            if (r.TryGetProperty("clearColor", out v)) settings.ClearColor = v.GetString();
        }
        return new EditorProject(folder, settings);
    }

    /// <summary>A new asset manager reading from the project folder.</summary>
    public AssetManager CreateAssetManager() => new AssetManager().AddDirectory(Root);

    public string GetFullPath(string assetPath) => System.IO.Path.GetFullPath(System.IO.Path.Combine(Root, assetPath));

    public string ToAssetPath(string fullPath) => System.IO.Path.GetRelativePath(Root, fullPath).Replace('\\', '/');

    /// <summary>All files the asset browser shows, sorted by folder then name.</summary>
    public IReadOnlyList<AssetEntry> EnumerateAssets()
    {
        var list = new List<AssetEntry>();
        Walk(Root, list);
        list.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return list;
    }

    private void Walk(string dir, List<AssetEntry> into)
    {
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            var kind = Classify(f);
            if (kind != AssetKind.Other) into.Add(new AssetEntry(ToAssetPath(f), f, kind));
        }
        foreach (var d in Directory.EnumerateDirectories(dir))
            if (!SkippedFolders.Contains(System.IO.Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)) Walk(d, into);
    }

    /// <summary>PNG → image, <c>*.scene.json</c> → scene, JSON next to a same-named PNG → atlas, WAV/OGG/MP3 → audio.</summary>
    public static AssetKind Classify(string path)
    {
        string name = System.IO.Path.GetFileName(path).ToLowerInvariant();
        if (name == FileName) return AssetKind.Project;
        if (name.EndsWith(".png")) return AssetKind.Image;
        if (name.EndsWith(".scene.json")) return AssetKind.Scene;
        if (name.EndsWith(".json") && File.Exists(System.IO.Path.ChangeExtension(path, ".png"))) return AssetKind.Atlas;
        if (name.EndsWith(".wav") || name.EndsWith(".ogg") || name.EndsWith(".mp3")) return AssetKind.Audio;
        return AssetKind.Other;
    }
}

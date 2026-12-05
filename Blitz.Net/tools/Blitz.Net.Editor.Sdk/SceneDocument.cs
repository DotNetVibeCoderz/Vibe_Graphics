using Blitz.Net.Assets;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor;

/// <summary>What kind of change a <see cref="SceneChange"/> reports.</summary>
public enum SceneChangeKind : byte
{
    /// <summary>Property values changed; the tree shape did not.</summary>
    Properties,
    /// <summary>Nodes were added, removed, moved or renamed.</summary>
    Structure,
    /// <summary>The whole scene was replaced (open, reload, snapshot undo).</summary>
    Reloaded,
}

/// <summary>A change notification; <see cref="Node"/> is the most relevant node, if any.</summary>
public readonly record struct SceneChange(SceneChangeKind Kind, Node? Node);

/// <summary>
/// An open scene or prefab: its live node tree (inside a <see cref="SceneTree"/> that is drawn but never updated
/// while editing), file path, asset manager and undo history.
/// </summary>
public sealed class SceneDocument
{
    private string? _lastSavedJson;

    public SceneDocument(Node root, AssetManager assets, string? filePath = null)
    {
        NodeState.EnsureRegistered();
        Assets = assets;
        FilePath = filePath;
        Tree = new SceneTree(root);
        Undo.Changed += () => DirtyChanged?.Invoke();
    }

    /// <summary>Creates an untitled scene with a <see cref="Node2D"/> root.</summary>
    public static SceneDocument CreateNew(AssetManager assets, string rootName = "Scene") => new(new Node2D(rootName), assets);

    /// <summary>Opens a scene file. <paramref name="assets"/> resolves textures and nested scenes.</summary>
    public static SceneDocument Open(string path, AssetManager assets, string? assetRoot = null)
    {
        string json = File.ReadAllText(path);
        var doc = new SceneDocument(new PackedScene(json).Instantiate(assets), assets, Path.GetFullPath(path)) { AssetRoot = assetRoot };
        doc._lastSavedJson = doc.Serialize();
        doc.LastWriteTimeUtc = File.GetLastWriteTimeUtc(path);
        return doc;
    }

    public SceneTree Tree { get; }
    public Node Root => Tree.Root;
    public AssetManager Assets { get; }
    public UndoStack Undo { get; } = new();
    public string? FilePath { get; set; }

    /// <summary>Project folder that asset paths are relative to (set by the editor when a project is open).</summary>
    public string? AssetRoot { get; set; }

    /// <summary>Converts a full path to the forward-slash, project-relative form used in scene files; null if outside the project.</summary>
    public string? ToAssetPath(string fullPath)
    {
        if (AssetRoot == null) return null;
        var rel = Path.GetRelativePath(AssetRoot, fullPath);
        return rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) ? null : rel.Replace('\\', '/');
    }

    /// <summary>True for documents opened through "Open prefab".</summary>
    public bool IsPrefab { get; set; }

    public string DisplayName => FilePath == null ? "Untitled" : Path.GetFileName(FilePath).Replace(".scene.json", "", StringComparison.OrdinalIgnoreCase);
    public bool IsDirty => Undo.IsDirty;
    public DateTime LastWriteTimeUtc { get; private set; }

    public event Action<SceneChange>? Changed;
    public event Action? DirtyChanged;

    public void NotifyChanged(SceneChangeKind kind, Node? node) => Changed?.Invoke(new SceneChange(kind, node));

    /// <summary>The scene as indented JSON (the file format).</summary>
    public string Serialize() => PackedScene.Serialize(Root);

    /// <summary>Writes the scene to <paramref name="path"/> (or <see cref="FilePath"/>) and marks the history saved.</summary>
    public void Save(string? path = null)
    {
        path ??= FilePath ?? throw new InvalidOperationException("The document has no file path; pass one.");
        string json = Serialize();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, json);
        FilePath = Path.GetFullPath(path);
        _lastSavedJson = json;
        LastWriteTimeUtc = File.GetLastWriteTimeUtc(path);
        if (ToAssetPath(FilePath) is { } rel) Assets.Unload(rel); // nested instances of this file must see the new content
        Undo.MarkSaved();
    }

    /// <summary>True when the file on disk differs from what this document last loaded or saved.</summary>
    public bool HasChangedOnDisk()
    {
        if (FilePath == null || !File.Exists(FilePath)) return false;
        if (File.GetLastWriteTimeUtc(FilePath) == LastWriteTimeUtc) return false;
        try { return File.ReadAllText(FilePath) != _lastSavedJson; }
        catch (IOException) { return false; }
    }

    /// <summary>Re-reads the file, replacing the tree. History is cleared (the disk version is the new baseline).</summary>
    public void ReloadFromDisk()
    {
        if (FilePath == null) return;
        string json = File.ReadAllText(FilePath);
        LoadJson(json);
        _lastSavedJson = Serialize();
        LastWriteTimeUtc = File.GetLastWriteTimeUtc(FilePath);
        Undo.Clear();
        Undo.MarkSaved();
    }

    /// <summary>Replaces the whole tree from JSON (used by snapshot undo and reload).</summary>
    public void LoadJson(string json)
    {
        ClearNestedCache();
        ReplaceRoot(new PackedScene(json).Instantiate(Assets));
        NotifyChanged(SceneChangeKind.Reloaded, Root);
    }

    /// <summary>Swaps the root node.</summary>
    public void ReplaceRoot(Node newRoot) => Tree.ChangeScene(newRoot);

    private void ClearNestedCache()
    {
        foreach (var si in Root.FindChildren<SceneInstance>())
            if (si.ScenePath != null) Assets.Unload(si.ScenePath);
    }
}

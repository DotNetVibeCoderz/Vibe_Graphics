using System.Numerics;
using Blitz.Net.Diagnostics;
using Blitz.Net.Graphics;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor;

/// <summary>The selected nodes. The first one is the "primary" node the inspector edits.</summary>
public sealed class Selection
{
    private readonly List<Node> _nodes = [];

    public IReadOnlyList<Node> Nodes => _nodes;
    public int Count => _nodes.Count;
    public Node? Primary => _nodes.Count > 0 ? _nodes[0] : null;
    public bool Contains(Node node) => _nodes.Contains(node);

    /// <summary>Raised after every change (on the UI thread).</summary>
    public event Action? Changed;

    public void Set(Node? node)
    {
        if (_nodes.Count == 1 && _nodes[0] == node) return;
        _nodes.Clear();
        if (node != null) _nodes.Add(node);
        Changed?.Invoke();
    }

    public void Set(IEnumerable<Node> nodes)
    {
        var list = nodes.Distinct().ToList();
        if (list.SequenceEqual(_nodes)) return;
        _nodes.Clear();
        _nodes.AddRange(list);
        Changed?.Invoke();
    }

    public void Add(Node node)
    {
        if (_nodes.Contains(node)) return;
        _nodes.Add(node);
        Changed?.Invoke();
    }

    public void Toggle(Node node)
    {
        if (!_nodes.Remove(node)) _nodes.Add(node);
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_nodes.Count == 0) return;
        _nodes.Clear();
        Changed?.Invoke();
    }

    /// <summary>Drops nodes that are no longer under <paramref name="root"/> (after undo, delete or reload).</summary>
    public void Prune(Node? root)
    {
        int removed = _nodes.RemoveAll(n => root == null || (n != root && !n.IsDescendantOf(root)));
        if (removed > 0) Changed?.Invoke();
    }

    /// <summary>Selected nodes without those whose ancestor is also selected (what delete/duplicate act on).</summary>
    public IReadOnlyList<Node> TopLevel() => _nodes.Where(n => !_nodes.Any(o => o != n && n.IsDescendantOf(o))).ToList();
}

/// <summary>The scene viewport, as tools and panels see it.</summary>
public interface IEditorViewport
{
    /// <summary>The editor camera (not the game's camera). Changing it moves the view.</summary>
    Camera2D Camera { get; }
    /// <summary>Viewport size in framebuffer pixels.</summary>
    Vector2 Size { get; }
    Vector2 ScreenToWorld(Vector2 screen);
    Vector2 WorldToScreen(Vector2 world);
    IEditorTool? ActiveTool { get; }
    /// <summary>Activates a registered tool by id. Returns false when it isn't registered.</summary>
    bool ActivateTool(string id);
    event Action<IEditorTool?>? ActiveToolChanged;
    bool SnapEnabled { get; set; }
    float GridSize { get; set; }
    /// <summary>Snaps a world position to the grid when snapping is on.</summary>
    Vector2 Snap(Vector2 world);
    /// <summary>Centres and zooms the camera on a world rectangle.</summary>
    void Frame(Mathematics.Rect worldBounds);
    /// <summary>Topmost selectable node at a world point (respects locks and visibility).</summary>
    Node? Pick(Vector2 world);
}

/// <summary>Services the editor window provides to plugins.</summary>
public interface IEditorHost
{
    /// <summary>Shows (and focuses) a panel by id; returns false when unknown.</summary>
    bool ShowPanel(string panelId);
    /// <summary>Opens a scene or prefab file in a document tab.</summary>
    void OpenScene(string path);
    /// <summary>Short message in the status bar.</summary>
    void SetStatus(string text);
}

/// <summary>Play-mode state of the editor.</summary>
public enum PlayState : byte { Editing, Playing, Paused }

/// <summary>
/// Everything a panel, tool or inspector needs: the open documents, the selection, undo, the project, the
/// viewport and the log. There is one context per editor window.
/// </summary>
public sealed class EditorContext
{
    private readonly List<SceneDocument> _documents = [];

    public Selection Selection { get; } = new();
    public IReadOnlyList<SceneDocument> Documents => _documents;

    /// <summary>The document shown in the viewport.</summary>
    public SceneDocument? Document { get; private set; }

    /// <summary>The scene being edited (the active document's root).</summary>
    public Node? SceneRoot => Document?.Root;

    /// <summary>Undo stack of the active document.</summary>
    public UndoStack? Undo => Document?.Undo;

    public EditorProject? Project { get; private set; }
    public IEditorViewport? Viewport { get; set; }
    public IEditorHost? Host { get; set; }

    /// <summary>The play-mode game while playing, else null.</summary>
    public Game? PlayGame { get; private set; }
    public PlayState PlayState { get; private set; }

    /// <summary>The game the editor viewport draws with (edit mode).</summary>
    public Game? ViewportGame { get; set; }

    public event Action? DocumentChanged;
    public event Action? DocumentsChanged;
    public event Action? ProjectChanged;
    public event Action? PlayStateChanged;
    /// <summary>Forwarded from the active document: structure or properties changed.</summary>
    public event Action<SceneChange>? SceneChanged;

    public void SetProject(EditorProject? project)
    {
        Project = project;
        ProjectChanged?.Invoke();
    }

    public void AddDocument(SceneDocument doc, bool activate = true)
    {
        if (!_documents.Contains(doc))
        {
            _documents.Add(doc);
            DocumentsChanged?.Invoke();
        }
        if (activate) SetActiveDocument(doc);
    }

    public void CloseDocument(SceneDocument doc)
    {
        if (!_documents.Remove(doc)) return;
        DocumentsChanged?.Invoke();
        if (Document == doc) SetActiveDocument(_documents.Count > 0 ? _documents[^1] : null);
    }

    public void SetActiveDocument(SceneDocument? doc)
    {
        if (Document == doc) return;
        if (Document != null) Document.Changed -= OnDocChanged;
        Document = doc;
        if (doc != null) doc.Changed += OnDocChanged;
        Selection.Clear();
        DocumentChanged?.Invoke();
    }

    private void OnDocChanged(SceneChange change)
    {
        if (change.Kind == SceneChangeKind.Structure) Selection.Prune(Document?.Root);
        SceneChanged?.Invoke(change);
    }

    public void SetPlayState(PlayState state, Game? game)
    {
        PlayState = state;
        PlayGame = state == PlayState.Editing ? null : game;
        PlayStateChanged?.Invoke();
    }

    /// <summary>Runs a command on the active document's undo stack.</summary>
    public void Execute(IEditorCommand command)
    {
        if (Document == null) throw new InvalidOperationException("No document is open.");
        Document.Undo.Execute(command);
    }

    /// <summary>Writes to the engine log under the "editor" category (shown in the console).</summary>
    public void Log(string message, LogLevel level = LogLevel.Info) => Diagnostics.Log.Write(level, "editor", message);
}

using System.Numerics;
using Blitz.Net.Editor.Nodes;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor;

/// <summary>
/// The editor's scene operations as undoable commands. The UI (menus, shortcuts, drag and drop) calls these;
/// so can plugins and tests.
/// </summary>
public static class EditorOps
{
    /// <summary>Meta key the lock toggle uses. Locked nodes cannot be picked in the viewport.</summary>
    public const string LockedMeta = "editor.locked";

    public static bool IsLocked(Node n)
    {
        for (Node? p = n; p != null; p = p.Parent)
            if (p.Meta.ContainsKey(LockedMeta)) return true;
        return false;
    }

    /// <summary>Interim type names that still load but are no longer offered in "Add node".</summary>
    private static readonly string[] ObsoleteTypeNames = ["TileMapLayer2D", "PointLightNode2D"];

    /// <summary>Node types offered in "Add node" (registered types minus internal ones).</summary>
    public static IReadOnlyList<string> AddableTypes() =>
        NodeRegistry.RegisteredTypes.Where(t => !t.StartsWith("__", StringComparison.Ordinal) && !ObsoleteTypeNames.Contains(t)).OrderBy(t => t, StringComparer.Ordinal).ToList();

    /// <summary>A sibling-unique name: "Crate", "Crate2", "Crate3"...</summary>
    public static string UniqueName(Node? parent, string baseName)
    {
        if (parent == null || parent.Children.All(c => c.Name != baseName)) return baseName;
        string stem = baseName.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        if (stem.Length == 0) stem = baseName;
        for (int i = 2; ; i++)
        {
            string name = stem + i;
            if (parent.Children.All(c => c.Name != name)) return name;
        }
    }

    /// <summary>Adds a node of a registered type under <paramref name="parent"/>, optionally at a world position.</summary>
    public static Node AddNode(SceneDocument doc, Node parent, string typeName, Vector2? worldPosition = null)
    {
        var node = NodeRegistry.Create(typeName);
        node.Name = UniqueName(parent, typeName);
        return AddPrepared(doc, parent, node, worldPosition, "Add " + typeName);
    }

    /// <summary>Adds a <see cref="Sprite2D"/> for a project PNG (what dropping an image on the viewport does).</summary>
    public static Node AddSprite(SceneDocument doc, Node parent, string texturePath, Vector2 worldPosition)
    {
        var s = new Sprite2D(UniqueName(parent, Path.GetFileNameWithoutExtension(texturePath).Replace(' ', '_'))) { TexturePath = texturePath };
        return AddPrepared(doc, parent, s, worldPosition, "Add sprite");
    }

    /// <summary>Adds a <see cref="SceneInstance"/> of a scene file (a prefab instance).</summary>
    public static Node AddInstance(SceneDocument doc, Node parent, string scenePath, Vector2 worldPosition)
    {
        string name = Path.GetFileName(scenePath).Replace(".scene.json", "", StringComparison.OrdinalIgnoreCase);
        var si = new SceneInstance(UniqueName(parent, name)) { ScenePath = scenePath };
        return AddPrepared(doc, parent, si, worldPosition, "Instance " + name);
    }

    private static Node AddPrepared(SceneDocument doc, Node parent, Node node, Vector2? world, string name)
    {
        if (world is { } w && node is Node2D n2)
        {
            Vector2 local = w;
            if (Parent2D(parent) is { } p && Matrix3x2.Invert(p.GlobalTransform, out var inv)) local = Vector2.Transform(w, inv);
            n2.Position = new Vector2(MathF.Round(local.X, 3), MathF.Round(local.Y, 3));
        }
        var cmd = AddNodeCommand.FromNode(doc, parent, node, -1, name);
        doc.Undo.Execute(cmd);
        return cmd.Created!;
    }

    private static Node2D? Parent2D(Node n)
    {
        for (Node? p = n; p != null; p = p.Parent)
        {
            if (p is CanvasLayer) return null;
            if (p is Node2D n2) return n2;
        }
        return null;
    }

    public static void Delete(SceneDocument doc, IEnumerable<Node> nodes)
    {
        var cmd = new DeleteNodesCommand(doc, nodes);
        if (!cmd.IsEmpty) doc.Undo.Execute(cmd);
    }

    /// <summary>Duplicates each top-level node next to itself (one undo step). Returns the copies.</summary>
    public static IReadOnlyList<Node> Duplicate(SceneDocument doc, IEnumerable<Node> nodes)
    {
        var list = nodes.Where(n => n != doc.Root).ToList();
        list = list.Where(n => !list.Any(o => o != n && n.IsDescendantOf(o))).ToList();
        // Process in reverse document order so earlier insertions never shift later source paths.
        list.Sort((a, b) => NodePaths.Compare(NodePaths.Of(doc.Root, b), NodePaths.Of(doc.Root, a)));
        var commands = new List<IEditorCommand>();
        var created = new List<Node>();
        foreach (var n in list)
        {
            var copy = new PackedScene(PackedScene.Serialize(n, indented: false)).Instantiate(doc.Assets);
            copy.Name = UniqueName(n.Parent, n.Name);
            var cmd = AddNodeCommand.FromNode(doc, n.Parent!, copy, NodePaths.IndexOf(n) + 1, "Duplicate");
            cmd.Do();
            commands.Add(cmd);
            created.Add(cmd.Created!);
        }
        if (commands.Count > 0) doc.Undo.Push(new CompositeCommand(commands.Count == 1 ? "Duplicate" : $"Duplicate {commands.Count} nodes", commands));
        created.Reverse();
        return created;
    }

    public static void Reparent(SceneDocument doc, Node node, Node newParent, Node? insertBefore = null) =>
        doc.Undo.Execute(new ReparentCommand(doc, node, newParent, insertBefore));

    public static void Rename(SceneDocument doc, Node node, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name == node.Name) return;
        doc.Undo.Execute(new RenameCommand(doc, node, name.Trim()));
    }

    public static void SetProperty(SceneDocument doc, Node node, string key, string valueJson, long mergeId = 0)
    {
        var cmd = SetPropertyCommand.Create(doc, node, key, valueJson, mergeId);
        if (cmd.OldJson == valueJson) return;
        doc.Undo.Execute(cmd);
    }

    public static void ToggleVisible(SceneDocument doc, Node2D node) =>
        SetProperty(doc, node, "visible", node.Visible ? "false" : "true");

    public static void ToggleLocked(SceneDocument doc, Node node) =>
        doc.Undo.Execute(new MetaCommand(doc, node, LockedMeta, node.Meta.ContainsKey(LockedMeta) ? null : "true", node.Meta.ContainsKey(LockedMeta) ? "Unlock" : "Lock"));

    // ------------------------------------------------------------------ prefabs

    /// <summary>True for nodes inside a prefab instance (their edits are not saved with the scene).</summary>
    public static SceneInstance? OwningInstance(Node node)
    {
        for (var p = node.Parent; p != null; p = p.Parent)
            if (p is SceneInstance si) return si;
        return null;
    }

    /// <summary>
    /// Writes the branch to <paramref name="fullPath"/> as a scene file (its root transform reset) and replaces it
    /// with a <see cref="SceneInstance"/> at the same transform. The scene change is undoable; the file stays.
    /// </summary>
    public static SceneInstance SaveBranchAsPrefab(SceneDocument doc, Node branch, string fullPath, string assetPath)
    {
        if (branch == doc.Root) throw new InvalidOperationException("Save the scene itself instead of its root as a prefab.");
        var copy = new PackedScene(PackedScene.Serialize(branch, indented: false)).Instantiate(doc.Assets);
        if (copy is Node2D c2) { c2.Position = Vector2.Zero; c2.Rotation = 0; c2.Scale = Vector2.One; }
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, PackedScene.Serialize(copy));
        doc.Assets.Unload(assetPath);

        var instance = new SceneInstance(branch.Name) { ScenePath = assetPath };
        if (branch is Node2D b) { instance.Position = b.Position; instance.Rotation = b.Rotation; instance.Scale = b.Scale; instance.ZIndex = b.ZIndex; }
        int[] path = NodePaths.Of(doc.Root, branch);
        doc.Undo.Execute(new ReplaceSubtreeCommand(doc, branch, PackedScene.Serialize(instance, indented: false), "Save branch as prefab"));
        return (SceneInstance)NodePaths.Resolve(doc.Root, path);
    }

    /// <summary>Discards edits made to an instance's content and reloads it from its file (undoable).</summary>
    public static void RevertInstance(SceneDocument doc, SceneInstance instance) =>
        doc.Undo.Execute(new InstanceContentCommand(doc, instance, null, "Revert instance"));

    /// <summary>Writes the instance's current content back to its prefab file and refreshes every instance of it (undoable).</summary>
    public static void ApplyToPrefab(SceneDocument doc, SceneInstance instance, string fullPath)
    {
        if (instance.Children.Count == 0 || instance.ScenePath == null) return;
        var content = new PackedScene(PackedScene.Serialize(instance.Children[0], indented: false)).Instantiate(doc.Assets);
        doc.Undo.Execute(new ApplyPrefabCommand(doc, instance.ScenePath, fullPath, PackedScene.Serialize(content)));
    }

    /// <summary>Reloads the content of every instance of <paramref name="scenePath"/> in a document (not undoable; use after a prefab file changed).</summary>
    public static int RefreshInstances(SceneDocument doc, string scenePath)
    {
        doc.Assets.Unload(scenePath);
        int n = 0;
        foreach (var si in doc.Root.FindChildren<SceneInstance>().Where(s => s.ScenePath == scenePath).ToList())
        {
            ReloadContent(doc, si);
            n++;
        }
        if (n > 0) doc.NotifyChanged(SceneChangeKind.Structure, null);
        return n;
    }

    internal static void ReloadContent(SceneDocument doc, SceneInstance si)
    {
        foreach (var c in si.Children.ToList()) si.RemoveChild(c);
        if (si.ScenePath != null && doc.Assets.Exists(si.ScenePath))
            si.AddChild(doc.Assets.Load<PackedScene>(si.ScenePath).Instantiate(doc.Assets));
    }

    // ------------------------------------------------------------------ bounds and picking

    private static readonly List<(Type Type, Func<Node2D, Rect?> Get)> BoundsProviders = [];

    /// <summary>Teaches the viewport how big a custom node type is (for picking and selection rectangles).</summary>
    public static void RegisterBounds<T>(Func<T, Rect?> provider) where T : Node2D =>
        BoundsProviders.Insert(0, (typeof(T), n => provider((T)n)));

    /// <summary>World-space bounds of a node for selection, or null when it has no area (then a small handle is used).</summary>
    public static Rect? GetBounds(Node2D node)
    {
        foreach (var (type, get) in BoundsProviders)
            if (type.IsInstanceOfType(node)) return get(node);
        switch (node)
        {
            case ColorRect cr:
                return QuadBounds(node.GlobalTransform, Vector2.Zero, cr.Size);
            case Label l:
                var font = l.Font ?? BitmapFont.Default;
                var size = font.MeasureString(l.Text.Length == 0 ? " " : l.Text, l.FontScale);
                return new Rect(l.GlobalPosition - new Vector2(size.X * l.AlignX, 0), size);
            case SceneInstance si:
                Rect? acc = null;
                foreach (var c in si.FindChildren<Node2D>())
                    if (GetBounds(c) is { } b) acc = acc is { } a ? Rect.Union(a, b) : b;
                return acc;
            case LightNode2D or CameraFollow2D:
                return null;
        }
        return node.GetBounds();
    }

    private static Rect QuadBounds(Matrix3x2 m, Vector2 min, Vector2 max)
    {
        Vector2 a = Vector2.Transform(min, m), b = Vector2.Transform(new Vector2(max.X, min.Y), m),
            c = Vector2.Transform(max, m), d = Vector2.Transform(new Vector2(min.X, max.Y), m);
        return Rect.FromMinMax(Vector2.Min(Vector2.Min(a, b), Vector2.Min(c, d)), Vector2.Max(Vector2.Max(a, b), Vector2.Max(c, d)));
    }

    /// <summary>All pickable 2D nodes in draw order (bottom first). Skips hidden, locked and prefab-internal nodes.</summary>
    public static List<Node2D> PickableNodes(Node root)
    {
        var list = new List<(int Z, int Order, Node2D Node)>();
        int order = 0;
        void Walk(Node n)
        {
            if (n is Node2D { Visible: false }) return;
            if (n is CanvasLayer { Visible: false }) return;
            if (n is Node2D n2 && n != root && !n.Meta.ContainsKey(LockedMeta)) list.Add((n2.EffectiveZ, order++, n2));
            if (n.Meta.ContainsKey(LockedMeta) || n is SceneInstance) return; // instance content is picked as the instance
            foreach (var c in n.Children) Walk(c);
        }
        Walk(root);
        list.Sort((a, b) => a.Z != b.Z ? a.Z.CompareTo(b.Z) : a.Order.CompareTo(b.Order));
        return list.Select(x => x.Node).ToList();
    }

    /// <summary>The topmost node at a world point; nodes without area are hit within <paramref name="handleRadius"/> of their origin.</summary>
    public static Node2D? Pick(Node root, Vector2 world, float handleRadius)
    {
        var nodes = PickableNodes(root);
        for (int i = nodes.Count - 1; i >= 0; i--)
        {
            var n = nodes[i];
            if (GetBounds(n) is { } b) { if (b.Contains(world)) return n; }
            else if (Vector2.Distance(n.GlobalPosition, world) <= handleRadius) return n;
        }
        return null;
    }
}

/// <summary>Replaces a prefab instance's content: with JSON, or (null) by reloading its file.</summary>
public sealed class InstanceContentCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly int[] _path;
    private readonly string? _oldContent, _newContent;

    public InstanceContentCommand(SceneDocument doc, SceneInstance instance, string? newContentJson, string name)
    {
        _doc = doc; _path = NodePaths.Of(doc.Root, instance); Name = name; _newContent = newContentJson;
        _oldContent = instance.Children.Count > 0 ? PackedScene.Serialize(instance.Children[0], indented: false) : null;
    }

    public override string Name { get; }
    public override void Do() => Set(_newContent);
    public override void Undo() => Set(_oldContent);

    private void Set(string? json)
    {
        var si = (SceneInstance)NodePaths.Resolve(_doc.Root, _path);
        if (json == null) { _doc.Assets.Unload(si.ScenePath ?? ""); EditorOps.ReloadContent(_doc, si); }
        else
        {
            foreach (var c in si.Children.ToList()) si.RemoveChild(c);
            si.AddChild(new PackedScene(json).Instantiate(_doc.Assets));
        }
        _doc.NotifyChanged(SceneChangeKind.Structure, si);
    }
}

/// <summary>Writes a prefab file and refreshes its instances; undo restores the previous file content.</summary>
public sealed class ApplyPrefabCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly string _scenePath, _fullPath, _newJson;
    private readonly string? _oldJson;

    public ApplyPrefabCommand(SceneDocument doc, string scenePath, string fullPath, string newJson)
    {
        _doc = doc; _scenePath = scenePath; _fullPath = fullPath; _newJson = newJson;
        _oldJson = File.Exists(fullPath) ? File.ReadAllText(fullPath) : null;
    }

    public override string Name => "Apply to prefab";
    public override void Do() => Write(_newJson);
    public override void Undo() { if (_oldJson != null) Write(_oldJson); }

    private void Write(string json)
    {
        File.WriteAllText(_fullPath, json);
        EditorOps.RefreshInstances(_doc, _scenePath);
    }
}

using System.Numerics;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor;

/// <summary>
/// An undoable edit. Commands address nodes by <see cref="NodePaths">index path</see> rather than by object
/// reference, because undoing a delete recreates nodes as new objects; paths stay valid through history.
/// </summary>
public interface IEditorCommand
{
    /// <summary>Shown in the Edit menu ("Undo Move").</summary>
    string Name { get; }
    void Do();
    void Undo();
    /// <summary>
    /// Called with the next command pushed right after this one. Return true after absorbing it (this command
    /// now ends in the state <paramref name="next"/> produced); used to coalesce drags and typing.
    /// </summary>
    bool TryMerge(IEditorCommand next);
}

/// <summary>Base class with a no-merge default.</summary>
public abstract class EditorCommand : IEditorCommand
{
    public abstract string Name { get; }
    public abstract void Do();
    public abstract void Undo();
    public virtual bool TryMerge(IEditorCommand next) => false;
}

/// <summary>An undo/redo history. One per document.</summary>
public sealed class UndoStack
{
    private static readonly object DirtyMarker = new();
    private readonly List<IEditorCommand> _undo = [];
    private readonly List<IEditorCommand> _redo = [];
    private object? _savedTop;

    /// <summary>Oldest commands are dropped beyond this count.</summary>
    public int Limit { get; set; } = 500;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoName => _undo.Count > 0 ? _undo[^1].Name : null;
    public string? RedoName => _redo.Count > 0 ? _redo[^1].Name : null;
    public IReadOnlyList<IEditorCommand> History => _undo;
    public int RedoCount => _redo.Count;

    /// <summary>True when the state differs from the last <see cref="MarkSaved"/>.</summary>
    public bool IsDirty => !ReferenceEquals(_savedTop, Top);

    /// <summary>Raised after execute, undo, redo, clear and save.</summary>
    public event Action? Changed;

    /// <summary>Raised with the command after it was applied (do, undo or redo), for refreshing views.</summary>
    public event Action<IEditorCommand>? Applied;

    private object? Top => _undo.Count > 0 ? _undo[^1] : null;

    /// <summary>Runs the command and records it.</summary>
    public void Execute(IEditorCommand command)
    {
        command.Do();
        Push(command);
        Applied?.Invoke(command);
    }

    /// <summary>Records a command whose effect has already been applied (for example a finished gizmo drag).</summary>
    public void Push(IEditorCommand command)
    {
        _redo.Clear();
        if (_undo.Count > 0 && _undo[^1].TryMerge(command))
        {
            if (ReferenceEquals(_savedTop, _undo[^1])) _savedTop = DirtyMarker; // merged past the save point
        }
        else
        {
            _undo.Add(command);
            if (_undo.Count > Limit)
            {
                if (ReferenceEquals(_savedTop, _undo[0])) _savedTop = DirtyMarker;
                _undo.RemoveAt(0);
            }
        }
        Changed?.Invoke();
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var c = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        c.Undo();
        _redo.Add(c);
        Applied?.Invoke(c);
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var c = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        c.Do();
        _undo.Add(c);
        Applied?.Invoke(c);
        Changed?.Invoke();
        return true;
    }

    public void MarkSaved()
    {
        _savedTop = Top;
        Changed?.Invoke();
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _savedTop = null;
        Changed?.Invoke();
    }
}

/// <summary>Index paths: the list of child indices from the document root ([] is the root itself).</summary>
public static class NodePaths
{
    public static int[] Of(Node root, Node node)
    {
        var path = new List<int>();
        for (var n = node; n != root; n = n.Parent!)
        {
            if (n.Parent == null) throw new InvalidOperationException($"{node} is not under {root}.");
            path.Add(IndexOf(n));
        }
        path.Reverse();
        return [.. path];
    }

    public static Node Resolve(Node root, ReadOnlySpan<int> path)
    {
        var n = root;
        foreach (int i in path) n = n.Children[i];
        return n;
    }

    public static int IndexOf(Node node)
    {
        var siblings = node.Parent!.Children;
        for (int i = 0; i < siblings.Count; i++) if (siblings[i] == node) return i;
        return -1;
    }

    /// <summary>Inserts a child at an index (AddChild appends; this moves it into place).</summary>
    public static void Insert(Node parent, Node child, int index)
    {
        parent.AddChild(child);
        if (index < parent.Children.Count - 1) parent.MoveChild(child, index);
    }

    /// <summary>Compares paths in document order.</summary>
    public static int Compare(int[] a, int[] b)
    {
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return a.Length.CompareTo(b.Length);
    }
}

/// <summary>
/// Sets one serialized property (fine grained: only that key changes). Consecutive edits of the same key with the
/// same non-zero <see cref="MergeId"/> coalesce, which is how scrubbing a number makes one undo step.
/// </summary>
public sealed class SetPropertyCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly int[] _path;
    private string _new;

    public SetPropertyCommand(SceneDocument doc, Node node, string key, string oldJson, string newJson, long mergeId = 0)
    {
        _doc = doc; _path = NodePaths.Of(doc.Root, node); Key = key; OldJson = oldJson; _new = newJson; MergeId = mergeId;
    }

    /// <summary>Creates the command from the node's current value (or the schema default when the key is not saved).</summary>
    public static SetPropertyCommand Create(SceneDocument doc, Node node, string key, string newJson, long mergeId = 0)
    {
        string old = NodeState.GetProperty(node, key)
                     ?? throw new InvalidOperationException($"'{key}' has no current value or schema default; cannot make it undoable.");
        return new SetPropertyCommand(doc, node, key, old, newJson, mergeId);
    }

    public string Key { get; }
    public string OldJson { get; }
    public string NewJson => _new;
    public long MergeId { get; }
    public override string Name => "Set " + InspectorSchema.Humanize(Key);

    public override void Do() => Apply(_new);
    public override void Undo() => Apply(OldJson);

    private void Apply(string json)
    {
        var node = NodePaths.Resolve(_doc.Root, _path);
        NodeState.SetProperty(node, Key, json, _doc.Assets);
        _doc.NotifyChanged(SceneChangeKind.Properties, node);
    }

    public override bool TryMerge(IEditorCommand next)
    {
        if (MergeId == 0 || next is not SetPropertyCommand s || s.MergeId != MergeId || s.Key != Key || !s._path.AsSpan().SequenceEqual(_path)) return false;
        _new = s._new;
        return true;
    }
}

/// <summary>Transform of one node, for <see cref="TransformCommand"/>.</summary>
public readonly record struct NodeTransform(Vector2 Position, float Rotation, Vector2 Scale)
{
    public static NodeTransform Of(Node2D n) => new(n.Position, n.Rotation, n.Scale);
    public void ApplyTo(Node2D n) { n.Position = Position; n.Rotation = Rotation; n.Scale = Scale; }
}

/// <summary>
/// A gizmo drag on any number of nodes, recorded once on mouse-up (the drag itself already moved the nodes), so a
/// whole drag is one undo step.
/// </summary>
public sealed class TransformCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly (int[] Path, NodeTransform Old, NodeTransform New)[] _items;

    public TransformCommand(SceneDocument doc, string name, IEnumerable<(Node2D Node, NodeTransform Old)> moved)
    {
        _doc = doc;
        Name = name;
        _items = moved.Select(m => (NodePaths.Of(doc.Root, m.Node), m.Old, NodeTransform.Of(m.Node))).ToArray();
    }

    public override string Name { get; }
    public bool IsEmpty => _items.All(i => i.Old == i.New);

    public override void Do() { foreach (var i in _items) Apply(i.Path, i.New); }
    public override void Undo() { foreach (var i in _items) Apply(i.Path, i.Old); }

    private void Apply(int[] path, NodeTransform t)
    {
        var n = (Node2D)NodePaths.Resolve(_doc.Root, path);
        t.ApplyTo(n);
        _doc.NotifyChanged(SceneChangeKind.Properties, n);
    }
}

/// <summary>Renames a node.</summary>
public sealed class RenameCommand(SceneDocument doc, Node node, string newName) : EditorCommand
{
    private readonly int[] _path = NodePaths.Of(doc.Root, node);
    private readonly string _old = node.Name;
    public override string Name => "Rename";
    public override void Do() => Set(newName);
    public override void Undo() => Set(_old);
    private void Set(string name)
    {
        var n = NodePaths.Resolve(doc.Root, _path);
        n.Name = name;
        doc.NotifyChanged(SceneChangeKind.Structure, n);
    }
}

/// <summary>Adds or removes a group (<paramref name="add"/>), or sets/removes a meta key when used through <see cref="MetaCommand"/>.</summary>
public sealed class GroupCommand(SceneDocument doc, Node node, string group, bool add) : EditorCommand
{
    private readonly int[] _path = NodePaths.Of(doc.Root, node);
    private readonly bool _had = node.IsInGroup(group);
    public override string Name => add ? "Add to group" : "Remove from group";
    public override void Do() => Set(add);
    public override void Undo() => Set(_had);
    private void Set(bool member)
    {
        var n = NodePaths.Resolve(doc.Root, _path);
        if (member) n.AddToGroup(group); else n.RemoveFromGroup(group);
        doc.NotifyChanged(SceneChangeKind.Properties, n);
    }
}

/// <summary>Sets (or with null, removes) a <see cref="Node.Meta"/> entry. The editor stores its lock flag here.</summary>
public sealed class MetaCommand(SceneDocument doc, Node node, string key, string? value, string? name = null) : EditorCommand
{
    private readonly int[] _path = NodePaths.Of(doc.Root, node);
    private readonly string? _old = node.Meta.GetValueOrDefault(key);
    public override string Name => name ?? "Set metadata";
    public override void Do() => Set(value);
    public override void Undo() => Set(_old);
    private void Set(string? v)
    {
        var n = NodePaths.Resolve(doc.Root, _path);
        if (v == null) n.Meta.Remove(key); else n.Meta[key] = v;
        doc.NotifyChanged(SceneChangeKind.Properties, n);
    }
}

/// <summary>Inserts a serialized subtree under a parent. <see cref="Created"/> is the live node after Do.</summary>
public sealed class AddNodeCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly int[] _parentPath;
    private readonly int _index;
    private readonly string _json;

    public AddNodeCommand(SceneDocument doc, Node parent, string subtreeJson, int index = -1, string name = "Add node")
    {
        _doc = doc;
        _parentPath = NodePaths.Of(doc.Root, parent);
        _index = index < 0 ? parent.Children.Count : index;
        _json = subtreeJson;
        Name = name;
    }

    /// <summary>Convenience: adds a node built in code (it is serialized; the instance itself is not inserted).</summary>
    public static AddNodeCommand FromNode(SceneDocument doc, Node parent, Node template, int index = -1, string name = "Add node") =>
        new(doc, parent, PackedScene.Serialize(template, indented: false), index, name);

    public override string Name { get; }
    public Node? Created { get; private set; }
    public int[] CreatedPath => [.. _parentPath, _index];

    public override void Do()
    {
        var parent = NodePaths.Resolve(_doc.Root, _parentPath);
        Created = new PackedScene(_json).Instantiate(_doc.Assets);
        NodePaths.Insert(parent, Created, _index);
        _doc.NotifyChanged(SceneChangeKind.Structure, Created);
    }

    public override void Undo()
    {
        var parent = NodePaths.Resolve(_doc.Root, _parentPath);
        parent.RemoveChild(parent.Children[_index]);
        Created = null;
        _doc.NotifyChanged(SceneChangeKind.Structure, parent);
    }
}

/// <summary>Deletes nodes (their subtrees are serialized so undo can rebuild them in place).</summary>
public sealed class DeleteNodesCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly (int[] Path, string Json)[] _items; // sorted in document order

    public DeleteNodesCommand(SceneDocument doc, IEnumerable<Node> nodes)
    {
        _doc = doc;
        var list = nodes.Where(n => n != doc.Root).ToList();
        list = list.Where(n => !list.Any(o => o != n && n.IsDescendantOf(o))).ToList();
        _items = list.Select(n => (NodePaths.Of(doc.Root, n), PackedScene.Serialize(n, indented: false)))
            .OrderBy(i => i.Item1, Comparer<int[]>.Create(NodePaths.Compare)).ToArray();
    }

    public override string Name => _items.Length == 1 ? "Delete node" : $"Delete {_items.Length} nodes";
    public bool IsEmpty => _items.Length == 0;

    public override void Do()
    {
        // Resolve everything first, then remove: paths refer to the state before the command.
        var nodes = _items.Select(i => NodePaths.Resolve(_doc.Root, i.Path)).ToArray();
        foreach (var n in nodes) n.RemoveFromParent();
        _doc.NotifyChanged(SceneChangeKind.Structure, null);
    }

    public override void Undo()
    {
        // Re-insert in document order so every index refers to an already-restored prefix.
        foreach (var (path, json) in _items)
        {
            var parent = NodePaths.Resolve(_doc.Root, path.AsSpan(0, path.Length - 1));
            NodePaths.Insert(parent, new PackedScene(json).Instantiate(_doc.Assets), path[^1]);
        }
        _doc.NotifyChanged(SceneChangeKind.Structure, null);
    }
}

/// <summary>Moves a node under a new parent (or to a new index under the same parent), keeping its global transform.</summary>
public sealed class ReparentCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly int[] _oldPath, _newParentPath;
    private readonly int _newIndex;
    private readonly bool _keepGlobal;
    private int[]? _newPath;
    private NodeTransform? _oldLocal;

    /// <param name="doc">The document.</param>
    /// <param name="node">The node to move.</param>
    /// <param name="newParent">Its new parent (may be the current one, to reorder).</param>
    /// <param name="insertBefore">Sibling to insert before, or null to append.</param>
    /// <param name="keepGlobalTransform">Adjust the local transform so the node does not jump on screen.</param>
    public ReparentCommand(SceneDocument doc, Node node, Node newParent, Node? insertBefore = null, bool keepGlobalTransform = true)
    {
        if (node == doc.Root) throw new InvalidOperationException("The scene root cannot be moved.");
        if (newParent == node || newParent.IsDescendantOf(node)) throw new InvalidOperationException("A node cannot be moved into itself.");
        _doc = doc;
        _oldPath = NodePaths.Of(doc.Root, node);
        _newParentPath = NodePaths.Of(doc.Root, newParent);
        _keepGlobal = keepGlobalTransform;
        // Index among the new parent's children after the node has been removed.
        int idx = insertBefore != null && insertBefore.Parent == newParent ? NodePaths.IndexOf(insertBefore) : newParent.Children.Count;
        if (node.Parent == newParent && NodePaths.IndexOf(node) < idx) idx--;
        _newIndex = idx;
    }

    public override string Name => "Reparent";

    public override void Do()
    {
        var node = NodePaths.Resolve(_doc.Root, _oldPath);
        var parent = NodePaths.Resolve(_doc.Root, _newParentPath);
        Matrix3x2? global = _keepGlobal && node is Node2D n2 ? n2.GlobalTransform : null;
        if (node is Node2D l) _oldLocal = NodeTransform.Of(l);
        node.RemoveFromParent();
        NodePaths.Insert(parent, node, Math.Min(_newIndex, parent.Children.Count));
        if (global is { } g && node is Node2D m) SetGlobal(m, g);
        _newPath = NodePaths.Of(_doc.Root, node);
        _doc.NotifyChanged(SceneChangeKind.Structure, node);
    }

    public override void Undo()
    {
        var node = NodePaths.Resolve(_doc.Root, _newPath!);
        node.RemoveFromParent();
        var oldParent = NodePaths.Resolve(_doc.Root, _oldPath.AsSpan(0, _oldPath.Length - 1));
        NodePaths.Insert(oldParent, node, _oldPath[^1]);
        if (_oldLocal is { } t && node is Node2D n2) t.ApplyTo(n2);
        _doc.NotifyChanged(SceneChangeKind.Structure, node);
    }

    private static void SetGlobal(Node2D node, Matrix3x2 global)
    {
        Matrix3x2 local = global;
        for (var p = node.Parent; p != null; p = p.Parent)
        {
            if (p is CanvasLayer) break;
            if (p is Node2D pn)
            {
                if (Matrix3x2.Invert(pn.GlobalTransform, out var inv)) local = global * inv;
                break;
            }
        }
        node.Position = local.Translation;
        node.Rotation = MathF.Atan2(local.M12, local.M11);
        float sx = MathF.Sqrt(local.M11 * local.M11 + local.M12 * local.M12);
        float det = local.M11 * local.M22 - local.M12 * local.M21;
        node.Scale = new Vector2(sx, sx == 0 ? 0 : det / sx);
        // Snap away float noise so an unchanged transform still serializes identically.
        node.Position = Round(node.Position);
        node.Scale = Round(node.Scale);
        if (MathF.Abs(node.Rotation) < 1e-6f) node.Rotation = 0;
    }

    private static Vector2 Round(Vector2 v) => new(MathF.Round(v.X, 4), MathF.Round(v.Y, 4));
}

/// <summary>
/// Replaces a subtree (or, with an empty path, the whole scene) by serialized JSON. The generic snapshot command
/// for structural edits that have no dedicated command (prefab conversion, plugin bulk edits).
/// </summary>
public sealed class ReplaceSubtreeCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly int[] _path;
    private readonly string _oldJson, _newJson;

    public ReplaceSubtreeCommand(SceneDocument doc, Node node, string newJson, string name = "Replace")
    {
        _doc = doc; _path = NodePaths.Of(doc.Root, node);
        _oldJson = PackedScene.Serialize(node, indented: false);
        _newJson = newJson; Name = name;
    }

    public override string Name { get; }
    public override void Do() => Replace(_newJson);
    public override void Undo() => Replace(_oldJson);

    private void Replace(string json)
    {
        var fresh = new PackedScene(json).Instantiate(_doc.Assets);
        if (_path.Length == 0) _doc.ReplaceRoot(fresh);
        else
        {
            var old = NodePaths.Resolve(_doc.Root, _path);
            var parent = old.Parent!;
            parent.RemoveChild(old);
            NodePaths.Insert(parent, fresh, _path[^1]);
        }
        _doc.NotifyChanged(SceneChangeKind.Structure, fresh);
    }
}

/// <summary>A whole-scene snapshot before and after an arbitrary edit; the simplest way to make a bulk change undoable.</summary>
public sealed class SceneSnapshotCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly string _before;
    private string? _after;

    /// <summary>Captures the "before" state. Make the edit, then call <see cref="Commit"/>.</summary>
    public SceneSnapshotCommand(SceneDocument doc, string name)
    {
        _doc = doc; Name = name; _before = doc.Serialize();
    }

    public override string Name { get; }

    /// <summary>Captures the "after" state and pushes the command (without re-running it).</summary>
    public void Commit()
    {
        _after = _doc.Serialize();
        if (_after != _before) _doc.Undo.Push(this);
        _doc.NotifyChanged(SceneChangeKind.Structure, null);
    }

    public override void Do() => _doc.LoadJson(_after!);
    public override void Undo() => _doc.LoadJson(_before);
}

/// <summary>Several commands as one undo step.</summary>
public sealed class CompositeCommand(string name, IReadOnlyList<IEditorCommand> commands) : EditorCommand
{
    public override string Name => name;
    public IReadOnlyList<IEditorCommand> Commands => commands;
    public override void Do() { foreach (var c in commands) c.Do(); }
    public override void Undo() { for (int i = commands.Count - 1; i >= 0; i--) commands[i].Undo(); }
}

/// <summary>A command from two delegates, for plugin state that is not part of the scene.</summary>
public sealed class DelegateCommand(string name, Action @do, Action undo) : EditorCommand
{
    public override string Name => name;
    public override void Do() => @do();
    public override void Undo() => undo();
}

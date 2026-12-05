using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Blitz.Net.Editor.App.Viewport;
using Blitz.Net.Editor.Nodes;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Editor.App.Panels;

internal sealed class SceneTreePanelFactory : IEditorPanel
{
    public string Id => "scene";
    public string Title => "Scene";
    public DockArea DefaultDock => DockArea.Left;
    public Control CreateControl(EditorContext context) => new SceneTreePanel(context);
}

/// <summary>
/// The node hierarchy: selection synced with the viewport, inline rename (F2 or double-click), reparent by drag
/// and drop (drop on the top or bottom edge of a row to insert as a sibling, in the middle to make a child),
/// add-node menu, and per-row visibility and lock toggles. Prefab instances get a badge.
/// </summary>
internal sealed class SceneTreePanel : DockPanel
{
    public const string NodeDragFormat = "blitz/node";
    private readonly EditorContext _ctx;
    private readonly TreeView _tree = new() { SelectionMode = SelectionMode.Multiple, Background = Brushes.Transparent };
    private readonly Dictionary<Node, TreeViewItem> _items = [];
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedInstances = new(StringComparer.Ordinal);
    private readonly TextBox _filter = new() { Watermark = "Filter nodes", Margin = new Thickness(0) };
    private bool _syncing, _rebuildQueued;
    private static Node? _dragNode;

    public SceneTreePanel(EditorContext ctx)
    {
        _ctx = ctx;
        var add = new Button { Content = Row(Icons.Make(Icons.Plus, 14), Ui.T("Add node", 12)), Padding = new Thickness(8, 3) };
        add.Flyout = BuildAddMenu();
        ToolTip.SetTip(add, "Add a child node to the selection (Ctrl+A)");
        var toolbar = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(8, 8, 8, 6) };
        toolbar.Children.Add(add);
        Grid.SetColumn(_filter, 1);
        _filter.Margin = new Thickness(6, 0, 0, 0);
        _filter.InnerLeftContent = new Border { Padding = new Thickness(6, 0, 0, 0), Child = Icons.Make(Icons.Search, 13, brush: Ui.B(Ui.Dim)) };
        toolbar.Children.Add(_filter);
        SetDock(toolbar, Dock.Top);
        Children.Add(toolbar);
        Children.Add(new ScrollViewer { Content = _tree, Margin = new Thickness(0, 0, 0, 4) });

        _filter.TextChanged += (_, _) => Rebuild();
        _tree.SelectionChanged += (_, _) =>
        {
            if (_syncing) return;
            var nodes = _tree.SelectedItems?.OfType<TreeViewItem>().Select(i => i.Tag).OfType<Node>().ToList() ?? [];
            _syncing = true;
            _ctx.Selection.Set(nodes);
            _syncing = false;
        };
        _tree.KeyDown += (_, e) =>
        {
            if (e.Key == Key.F2 && _ctx.Selection.Primary is { } n && _items.TryGetValue(n, out var item)) { BeginRename(item, n); e.Handled = true; }
        };
        ctx.Selection.Changed += SyncSelection;
        ctx.SceneChanged += c => { if (c.Kind != SceneChangeKind.Properties) QueueRebuild(); else QueueRefresh(c.Node); };
        ctx.DocumentChanged += Rebuild;
        Rebuild();
    }

    private static StackPanel Row(params Control[] items)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        foreach (var i in items) s.Children.Add(i);
        return s;
    }

    private MenuFlyout BuildAddMenu()
    {
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            foreach (var type in EditorOps.AddableTypes())
            {
                var mi = new MenuItem { Header = type, Icon = Icons.Make(IconFor(type), 14, brush: Ui.B(ColorFor(type))) };
                mi.Click += (_, _) => AddNode(type);
                flyout.Items.Add(mi);
            }
        };
        return flyout;
    }

    public void AddNode(string type)
    {
        if (_ctx.Document is not { } doc) return;
        var parent = _ctx.Selection.Primary is { } p && EditorOps.OwningInstance(p) == null && p is not SceneInstance ? p : doc.Root;
        var at = _ctx.Viewport is { } vp && parent == doc.Root ? vp.Snap(vp.Camera.Position) : (System.Numerics.Vector2?)null;
        var node = EditorOps.AddNode(doc, parent, type, at);
        _ctx.Selection.Set(node);
    }

    // ------------------------------------------------------------------ icons

    public static string IconFor(string type) => type switch
    {
        "Sprite2D" => Icons.Sprite,
        "Label" => Icons.Text,
        "ColorRect" => Icons.Rect,
        "CameraFollow2D" => Icons.Camera,
        "SceneInstance" => Icons.Prefab,
        "CanvasLayer" => Icons.Layers,
        "Timer" => Icons.Timer,
        "TileMapLayer2D" or "TileMapNode" => Icons.TileMap,
        "PointLightNode2D" or "LightNode2D" => Icons.Light,
        "AnimationPlayer" => Icons.Play,
        "AnimatedSprite2D" => Icons.Sprite,
        "Skeleton2D" => Icons.Bone,
        "LightingEnvironment2D" => Icons.Sun,
        "Node" => Icons.NodeGeneric,
        _ when type.Contains("Body") || type.Contains("Area") || type.Contains("Physics") => Icons.Body,
        _ => Icons.Node2D,
    };

    public static Color ColorFor(string type) => type switch
    {
        "Sprite2D" or "ColorRect" => Color.Parse("#FF8A5B"),
        "Label" or "CanvasLayer" => Color.Parse("#9AE3FF"),
        "PointLightNode2D" or "LightNode2D" or "LightingEnvironment2D" => Ui.Amber,
        "TileMapLayer2D" or "TileMapNode" => Ui.Green,
        "AnimationPlayer" or "AnimatedSprite2D" or "Skeleton2D" => Ui.Violet,
        "SceneInstance" => Ui.Cyan,
        "CameraFollow2D" => Ui.Violet,
        "Node" or "Timer" => Ui.Muted,
        _ when type.Contains("Body") || type.Contains("Area") || type.Contains("Physics") => Color.Parse("#6CB4FF"),
        _ => Color.Parse("#C9C4F0"),
    };

    private static string TypeName(Node n)
    {
        try { return NodeRegistry.NameOf(n); } catch (InvalidOperationException) { return n.GetType().Name; }
    }

    // ------------------------------------------------------------------ build

    private void QueueRebuild()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.UIThread.Post(() => { _rebuildQueued = false; Rebuild(); }, DispatcherPriority.Background);
    }

    private void QueueRefresh(Node? node)
    {
        if (node != null && _items.TryGetValue(node, out var item)) item.Header = MakeHeader(node);
    }

    private void Rebuild()
    {
        // Remember expansion by path so it survives undo (which recreates node objects).
        foreach (var (node, item) in _items)
        {
            // Prefab instances start collapsed (their content belongs to the prefab); other nodes start expanded.
            if (node is SceneInstance) { if (item.IsExpanded) _expandedInstances.Add(SafePath(node)); else _expandedInstances.Remove(SafePath(node)); }
            else if (!item.IsExpanded && node.Children.Count > 0) _collapsed.Add(SafePath(node)); else _collapsed.Remove(SafePath(node));
        }
        _items.Clear();
        _syncing = true;
        _tree.ItemsSource = null;
        _tree.Items.Clear();
        if (_ctx.Document is { } doc)
        {
            string filter = _filter.Text?.Trim() ?? "";
            var rootItem = Build(doc.Root, filter);
            if (rootItem != null) _tree.Items.Add(rootItem);
        }
        _syncing = false;
        SyncSelection();
    }

    private static string SafePath(Node n) { try { return n.GetPath(); } catch { return n.Name; } }

    private TreeViewItem? Build(Node node, string filter)
    {
        var children = new List<TreeViewItem>();
        foreach (var c in node.Children)
            if (Build(c, filter) is { } ci) children.Add(ci);
        bool matches = filter.Length == 0 || node.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) || TypeName(node).Contains(filter, StringComparison.OrdinalIgnoreCase);
        if (!matches && children.Count == 0) return null;
        var item = new TreeViewItem { Tag = node, Header = MakeHeader(node), IsExpanded = filter.Length > 0 || (node is SceneInstance ? _expandedInstances.Contains(SafePath(node)) : !_collapsed.Contains(SafePath(node))) };
        foreach (var c in children) item.Items.Add(c);
        _items[node] = item;
        WireDrag(item, node);
        return item;
    }

    private Control MakeHeader(Node node)
    {
        string type = TypeName(node);
        bool insideInstance = EditorOps.OwningInstance(node) != null;
        bool locked = node.Meta.ContainsKey(EditorOps.LockedMeta);
        bool hidden = node is Node2D { Visible: false };
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), Height = 24, Background = Brushes.Transparent };
        var icon = Icons.Make(IconFor(type), 14, brush: Ui.B(ColorFor(type), insideInstance ? 0.55 : 1));
        icon.Margin = new Thickness(0, 0, 7, 0);
        g.Children.Add(icon);
        var name = Ui.T(node.Name, 12.5, insideInstance || hidden ? Ui.Dim : Ui.Text);
        if (node == _ctx.SceneRoot) name.FontWeight = FontWeight.SemiBold;
        Grid.SetColumn(name, 1);
        g.Children.Add(name);
        ToolTip.SetTip(g, insideInstance ? $"{type} (inside a prefab instance: Apply or Revert from the instance)" : type);
        if (node is SceneInstance)
        {
            var chip = Ui.Chip("PREFAB", Ui.Cyan, 8.5);
            chip.Margin = new Thickness(6, 0, 4, 0);
            Grid.SetColumn(chip, 2);
            g.Children.Add(chip);
        }
        else if (node.Groups.Count > 0)
        {
            var chip = Ui.Chip(node.Groups.Count == 1 ? node.Groups.First().ToUpperInvariant() : $"{node.Groups.Count} GROUPS", Ui.Muted, 8.5);
            chip.Margin = new Thickness(6, 0, 4, 0);
            Grid.SetColumn(chip, 2);
            g.Children.Add(chip);
        }
        if (node is Node2D n2 && node != _ctx.SceneRoot && !insideInstance)
        {
            var eye = SmallToggle(hidden ? Icons.EyeOff : Icons.Eye, hidden ? "Show" : "Hide", hidden, () => { if (_ctx.Document is { } d) EditorOps.ToggleVisible(d, n2); });
            Grid.SetColumn(eye, 3);
            g.Children.Add(eye);
        }
        if (node != _ctx.SceneRoot && !insideInstance)
        {
            var lk = SmallToggle(locked ? Icons.Lock : Icons.Unlock, locked ? "Unlock" : "Lock (cannot be picked in the viewport)", locked, () => { if (_ctx.Document is { } d) EditorOps.ToggleLocked(d, node); });
            Grid.SetColumn(lk, 4);
            g.Children.Add(lk);
        }
        g.DoubleTapped += (_, e) => { if (_items.TryGetValue(node, out var it)) BeginRename(it, node); e.Handled = true; };
        g.ContextMenu = BuildContextMenu(node);
        return g;
    }

    private static Button SmallToggle(string icon, string tip, bool on, Action click)
    {
        var b = new Button { Content = Icons.Make(icon, 13) };
        b.Classes.Add("icon"); b.Classes.Add("small");
        b.Foreground = Ui.B(on ? Ui.Amber : Ui.Line);
        b.PointerEntered += (_, _) => b.Foreground = Ui.B(on ? Ui.Amber : Ui.Muted);
        b.PointerExited += (_, _) => b.Foreground = Ui.B(on ? Ui.Amber : Ui.Line);
        ToolTip.SetTip(b, tip);
        b.Click += (_, e) => { click(); e.Handled = true; };
        return b;
    }

    private ContextMenu BuildContextMenu(Node node)
    {
        var m = new ContextMenu();
        void Add(string header, Action a, bool enabled = true, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled, InputGesture = gesture != null ? KeyGesture.Parse(gesture) : null };
            mi.Click += (_, _) => a();
            m.Items.Add(mi);
        }
        var host = _ctx.Host as MainWindow;
        bool isRoot = node == _ctx.SceneRoot;
        Add("Rename", () => { if (_items.TryGetValue(node, out var it)) BeginRename(it, node); }, gesture: "F2");
        Add("Duplicate", () => host?.DuplicateSelection(), !isRoot, "Ctrl+D");
        Add("Delete", () => host?.DeleteSelection(), !isRoot, "Delete");
        m.Items.Add(new Separator());
        Add("Save branch as prefab…", () => host?.SaveBranchAsPrefab(node), !isRoot && node is not SceneInstance);
        if (node is SceneInstance si)
        {
            Add("Open prefab", () => host?.OpenPrefab(si));
            Add("Apply to prefab", () => host?.ApplyPrefab(si));
            Add("Revert instance", () => { if (_ctx.Document is { } d) EditorOps.RevertInstance(d, si); });
        }
        return m;
    }

    // ------------------------------------------------------------------ selection sync

    private void SyncSelection()
    {
        if (_syncing) return;
        _syncing = true;
        try
        {
            var sel = _tree.SelectedItems;
            sel?.Clear();
            foreach (var n in _ctx.Selection.Nodes)
                if (_items.TryGetValue(n, out var item))
                {
                    for (var p = item.Parent as TreeViewItem; p != null; p = p.Parent as TreeViewItem) p.IsExpanded = true;
                    sel?.Add(item);
                }
            if (_ctx.Selection.Primary is { } primary && _items.TryGetValue(primary, out var pi)) pi.BringIntoView();
        }
        finally { _syncing = false; }
    }

    // ------------------------------------------------------------------ rename

    private void BeginRename(TreeViewItem item, Node node)
    {
        if (_ctx.Document is not { } doc) return;
        var box = new TextBox { Text = node.Name, MinHeight = 22, Padding = new Thickness(4, 1), FontSize = 12.5 };
        item.Header = box;
        bool done = false;
        void Commit(bool apply)
        {
            if (done) return;
            done = true;
            if (apply && !string.IsNullOrWhiteSpace(box.Text) && box.Text != node.Name) EditorOps.Rename(doc, node, box.Text);
            else item.Header = MakeHeader(node);
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Commit(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { Commit(false); e.Handled = true; }
        };
        box.LostFocus += (_, _) => Commit(true);
        Dispatcher.UIThread.Post(() => { box.Focus(); box.SelectAll(); });
    }

    // ------------------------------------------------------------------ drag and drop

    private void WireDrag(TreeViewItem item, Node node)
    {
        Point? press = null;
        item.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(item).Properties.IsLeftButtonPressed && e.Source is Visual v && v.FindAncestorOfType<TreeViewItem>(true) == item) press = e.GetPosition(item);
        }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        item.AddHandler(PointerReleasedEvent, (_, _) => press = null, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);
        item.AddHandler(PointerMovedEvent, async (_, e) =>
        {
            if (press is not { } p0 || node == _ctx.SceneRoot || !e.GetCurrentPoint(item).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(item);
            if (Math.Abs(p.X - p0.X) + Math.Abs(p.Y - p0.Y) < 6) return;
            press = null;
            _dragNode = node;
            var data = new DataObject();
            data.Set(NodeDragFormat, node.Name);
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
            _dragNode = null;
            ClearDropHints();
        }, global::Avalonia.Interactivity.RoutingStrategies.Tunnel);

        DragDrop.SetAllowDrop(item, true);
        item.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (e.Source is Visual v && v.FindAncestorOfType<TreeViewItem>(true) != item) return;
            var zone = Zone(item, e);
            bool ok = e.Data.Contains(NodeDragFormat) ? _dragNode != null && CanDrop(_dragNode, node, zone)
                : e.Data.Get(SceneViewport.AssetDragFormat) is string path && (path.EndsWith(".png") || path.EndsWith(".scene.json"));
            e.DragEffects = ok ? (e.Data.Contains(NodeDragFormat) ? DragDropEffects.Move : DragDropEffects.Copy) : DragDropEffects.None;
            ClearDropHints();
            if (ok) ShowDropHint(item, e.Data.Contains(NodeDragFormat) ? zone : 0);
            e.Handled = true;
        });
        item.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (e.Source is Visual v && v.FindAncestorOfType<TreeViewItem>(true) != item) return;
            ClearDropHints();
            e.Handled = true;
            if (_ctx.Document is not { } doc) return;
            if (e.Data.Contains(NodeDragFormat) && _dragNode is { } dragged)
            {
                int zone = Zone(item, e);
                if (!CanDrop(dragged, node, zone)) return;
                try
                {
                    if (zone == 0) EditorOps.Reparent(doc, dragged, node);
                    else
                    {
                        var parent = node.Parent!;
                        int idx = NodePaths.IndexOf(node) + (zone > 0 ? 1 : 0);
                        var before = idx < parent.Children.Count ? parent.Children[idx] : null;
                        if (before == dragged) return;
                        EditorOps.Reparent(doc, dragged, parent, before);
                    }
                    _ctx.Selection.Set(dragged.Tree != null ? dragged : null);
                }
                catch (InvalidOperationException ex) { _ctx.Log(ex.Message, Diagnostics.LogLevel.Warning); }
            }
            else if (e.Data.Get(SceneViewport.AssetDragFormat) is string path)
            {
                var at = node is Node2D n2 ? n2.GlobalPosition : System.Numerics.Vector2.Zero;
                var created = path.EndsWith(".png") ? EditorOps.AddSprite(doc, node, path, at) : EditorOps.AddInstance(doc, node, path, at);
                _ctx.Selection.Set(created);
            }
        });
    }

    /// <summary>-1 = before, 0 = into, 1 = after; based on where in the row the pointer is.</summary>
    private static int Zone(TreeViewItem item, DragEventArgs e)
    {
        double y = e.GetPosition(item).Y;
        const double row = 24;
        if (y < row * 0.28) return -1;
        if (y > row * 0.72 && !item.IsExpanded) return 1;
        if (y > row * 0.72 && y < row) return 1;
        return 0;
    }

    private bool CanDrop(Node dragged, Node target, int zone)
    {
        if (dragged == target || target.IsDescendantOf(dragged)) return false;
        if (zone != 0 && target == _ctx.SceneRoot) return false;
        var parent = zone == 0 ? target : target.Parent;
        return parent != null && parent is not SceneInstance && EditorOps.OwningInstance(parent) == null;
    }

    private readonly List<TreeViewItem> _hinted = [];

    private void ShowDropHint(TreeViewItem item, int zone)
    {
        if (item.Header is not Grid g) return;
        var b = new Border
        {
            Name = "dropHint", IsHitTestVisible = false,
            BorderBrush = Ui.B(Ui.Cyan), Background = zone == 0 ? Ui.B(Ui.Cyan, 0.12) : Brushes.Transparent,
            BorderThickness = zone switch { -1 => new Thickness(0, 2, 0, 0), 1 => new Thickness(0, 0, 0, 2), _ => new Thickness(1) },
            CornerRadius = new CornerRadius(zone == 0 ? 3 : 0),
        };
        Grid.SetColumnSpan(b, 5);
        g.Children.Add(b);
        _hinted.Add(item);
    }

    private void ClearDropHints()
    {
        foreach (var item in _hinted)
            if (item.Header is Grid g) g.Children.RemoveAll(g.Children.OfType<Border>().Where(b => b.Name == "dropHint").ToList());
        _hinted.Clear();
    }
}

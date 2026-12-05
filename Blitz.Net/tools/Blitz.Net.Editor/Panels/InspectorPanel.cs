using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor.App.Panels;

internal sealed class InspectorPanelFactory : IEditorPanel
{
    public string Id => "inspector";
    public string Title => "Inspector";
    public DockArea DefaultDock => DockArea.Right;
    public Control CreateControl(EditorContext context) => new InspectorPanel(context);
}

/// <summary>
/// The generic, reflection-free inspector. The selected node is serialized through its own <c>Save</c>; each
/// field gets a typed editor (numbers, bools, strings, colours, vectors, rectangles, asset paths, raw JSON) and
/// every edit is written back through <c>Load</c> as a fine-grained, undoable <see cref="SetPropertyCommand"/>.
/// Registered <see cref="IInspectorExtension"/>s add their own UI above the fields.
/// </summary>
internal sealed class InspectorPanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly StackPanel _body = new() { Spacing = 0 };
    private readonly Dictionary<string, (IFieldEditor Editor, string Json, Control Reset, FieldHint? Hint)> _editors = new(StringComparer.Ordinal);
    private Node? _node;
    private bool _refreshQueued;
    private string _groupsSig = "";

    private static string GroupsSig(Node n) => string.Join("|", n.Groups.OrderBy(g => g, StringComparer.Ordinal)) + "#" + n.Name;

    public InspectorPanel(EditorContext ctx)
    {
        _ctx = ctx;
        Children.Add(new ScrollViewer { Content = _body, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        ctx.Selection.Changed += Rebuild;
        ctx.DocumentChanged += Rebuild;
        ctx.SceneChanged += c =>
        {
            if (_node == null) return;
            if (_node.Tree == null || c.Kind != SceneChangeKind.Properties) { Dispatcher.UIThread.Post(Rebuild, DispatcherPriority.Background); return; }
            if (c.Node == null || c.Node == _node) QueueRefresh();
        };
        EditorPlugins.Changed += () => Dispatcher.UIThread.Post(Rebuild);
        Rebuild();
    }

    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() => { _refreshQueued = false; RefreshValues(); }, DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ build

    private void Rebuild()
    {
        _editors.Clear();
        _body.Children.Clear();
        _node = _ctx.Selection.Primary;
        if (_node == null || _ctx.Document == null || _node.Tree == null)
        {
            _node = null;
            _body.Children.Add(Empty());
            return;
        }
        var node = _node;
        _groupsSig = GroupsSig(node);
        _body.Children.Add(Header(node));
        if (_ctx.Selection.Count > 1)
            _body.Children.Add(Banner(Icons.Layers, $"{_ctx.Selection.Count} nodes selected. Editing {node.Name}; transforms in the viewport apply to all.", Ui.Muted));

        if (node is SceneInstance si) _body.Children.Add(PrefabBar(si));
        else if (EditorOps.OwningInstance(node) is { } owner)
            _body.Children.Add(Banner(Icons.Prefab, $"Part of prefab instance \"{owner.Name}\". Changes here are not saved with the scene: use Apply to prefab or Revert on the instance.", Ui.Amber));

        bool hideDefault = false;
        foreach (var ext in EditorPlugins.Inspectors)
        {
            if (!ext.CanInspect(node)) continue;
            try
            {
                _body.Children.Add(new Border { Padding = new Thickness(12, 8), Child = ext.CreateEditor(node, _ctx) });
                hideDefault |= ext.ReplacesDefault;
            }
            catch (Exception ex) { _ctx.Log($"Inspector extension {ext.GetType().Name} failed: {ex.Message}", Diagnostics.LogLevel.Error); }
        }

        if (!hideDefault)
        {
            List<InspectorField> fields;
            try { fields = InspectorSchema.GetFields(node); }
            catch (Exception ex)
            {
                _body.Children.Add(Banner(Icons.Close, $"This node could not be serialized: {ex.Message}", Ui.Coral));
                return;
            }
            foreach (var section in fields.GroupBy(f => f.Section))
            {
                _body.Children.Add(SectionHeader(section.Key));
                var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("104,*,22"), Margin = new Thickness(12, 2, 8, 6) };
                int row = 0;
                foreach (var f in section)
                {
                    grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    AddRow(grid, row++, node, f);
                }
                _body.Children.Add(grid);
            }
        }
        _body.Children.Add(GroupsSection(node));
    }

    private Control Empty()
    {
        var s = new StackPanel { Margin = new Thickness(20, 40), Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        s.Children.Add(Icons.Make(Icons.Select, 32, brush: Ui.B(Ui.Line)));
        s.Children.Add(new TextBlock { Text = "Nothing selected", FontFamily = Ui.Display, FontSize = 15, Foreground = Ui.B(Ui.Text), HorizontalAlignment = HorizontalAlignment.Center });
        s.Children.Add(new TextBlock { Text = "Click a node in the viewport or the scene tree to edit its properties.", TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = Ui.B(Ui.Muted), MaxWidth = 240 });
        return s;
    }

    private Control Header(Node node)
    {
        string type;
        try { type = NodeRegistry.NameOf(node); } catch (InvalidOperationException) { type = node.GetType().Name; }
        var icon = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(7), Background = Ui.B(SceneTreePanel.ColorFor(type), 0.14),
            BorderBrush = Ui.B(SceneTreePanel.ColorFor(type), 0.45), BorderThickness = new Thickness(1),
            Child = Icons.Make(SceneTreePanel.IconFor(type), 18, brush: Ui.B(SceneTreePanel.ColorFor(type))),
        };
        var name = new TextBox { Text = node.Name, FontSize = 14, FontWeight = FontWeight.SemiBold, Padding = new Thickness(7, 3) };
        void CommitName()
        {
            if (_ctx.Document is { } d && !string.IsNullOrWhiteSpace(name.Text) && name.Text != node.Name) EditorOps.Rename(d, node, name.Text);
        }
        name.KeyDown += (_, e) => { if (e.Key == Key.Enter) { CommitName(); e.Handled = true; } };
        name.LostFocus += (_, _) => CommitName();
        var typeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        typeRow.Children.Add(Ui.Caption(type, 10.5, SceneTreePanel.ColorFor(type)));
        string path;
        try { path = _ctx.SceneRoot != null ? "/" + string.Join("/", PathFromRoot(node)) : node.GetPath(); } catch { path = node.Name; }
        typeRow.Children.Add(Ui.T(path, 10.5, Ui.Dim, font: Ui.Mono));
        var right = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        right.Children.Add(name);
        right.Children.Add(typeRow);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(12, 12, 12, 10) };
        g.Children.Add(icon);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return new Border { Child = g, BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    private IEnumerable<string> PathFromRoot(Node node)
    {
        var parts = new List<string>();
        for (Node? n = node; n != null && n != _ctx.SceneRoot; n = n.Parent) parts.Add(n.Name);
        parts.Add(_ctx.SceneRoot!.Name);
        parts.Reverse();
        return parts.Skip(1);
    }

    private static Border Banner(string icon, string text, Color color)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        var i = Icons.Make(icon, 14, brush: Ui.B(color));
        i.VerticalAlignment = VerticalAlignment.Top;
        i.Margin = new Thickness(0, 1, 8, 0);
        g.Children.Add(i);
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Ui.Text), FontSize = 12 };
        Grid.SetColumn(t, 1);
        g.Children.Add(t);
        return new Border
        {
            Child = g, Margin = new Thickness(12, 10, 12, 2), Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(5),
            Background = Ui.B(color, 0.09), BorderBrush = Ui.B(color, 0.4), BorderThickness = new Thickness(1, 1, 1, 1),
        };
    }

    private Control PrefabBar(SceneInstance si)
    {
        var host = _ctx.Host as MainWindow;
        var s = new StackPanel { Spacing = 8 };
        var top = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        top.Children.Add(Ui.Chip("PREFAB", Ui.Cyan));
        top.Children.Add(Ui.T(si.ScenePath ?? "(no scene)", 11.5, Ui.Cyan, font: Ui.Mono));
        s.Children.Add(top);
        var buttons = new WrapPanel();
        Button B(string text, string icon, Action a)
        {
            var b = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { Icons.Make(icon, 13), new TextBlock { Text = text, FontSize = 12 } } }, Margin = new Thickness(0, 0, 6, 0) };
            b.Click += (_, _) => a();
            return b;
        }
        buttons.Children.Add(B("Open", Icons.Prefab, () => host?.OpenPrefab(si)));
        buttons.Children.Add(B("Apply", Icons.ChevronUp, () => host?.ApplyPrefab(si)));
        buttons.Children.Add(B("Revert", Icons.Undo, () => { if (_ctx.Document is { } d) EditorOps.RevertInstance(d, si); }));
        s.Children.Add(buttons);
        return new Border
        {
            Child = s, Margin = new Thickness(12, 10, 12, 2), Padding = new Thickness(10, 8), CornerRadius = new CornerRadius(5),
            Background = Ui.B(Ui.Cyan, 0.07), BorderBrush = Ui.B(Ui.Cyan, 0.35), BorderThickness = new Thickness(1),
        };
    }

    private static Control SectionHeader(string title)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(12, 12, 12, 4) };
        g.Children.Add(Ui.Caption(title, 10.5, Ui.Muted));
        var rule = new Border { Height = 1, Background = Ui.B(Ui.Line), Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(rule, 1);
        g.Children.Add(rule);
        return g;
    }

    private void AddRow(Grid grid, int row, Node node, InspectorField f)
    {
        var label = new TextBlock
        {
            Text = f.Label, FontSize = 12, Foreground = Ui.B(f.IsDefault ? Ui.Muted : Ui.Text), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 8, 3), Background = Brushes.Transparent,
        };
        ToolTip.SetTip(label, $"{f.Key} ({f.Kind})");
        Grid.SetRow(label, row);
        grid.Children.Add(label);

        Commit commit = (json, merge) => Apply(node, f.Key, json, merge);
        IFieldEditor editor = f.Kind switch
        {
            FieldKind.Float or FieldKind.Int or FieldKind.Angle => new NumberEditor(f.Kind, f.Hint?.Step ?? 0.1, commit, label),
            FieldKind.Bool => new BoolEditor(commit),
            FieldKind.Color => new ColorEditor(commit),
            FieldKind.Vector2 => new VectorEditor(2, f.Hint?.Step ?? 0.1, commit),
            FieldKind.RectI => new VectorEditor(4, 1, commit),
            FieldKind.AssetPath => new AssetPathEditor(_ctx, f.Hint?.Extensions, commit),
            FieldKind.String => new TextEditor(commit),
            _ => new TextEditor(commit, rawJson: true),
        };
        try { editor.SetJson(f.ValueJson); }
        catch (Exception) { editor = new TextEditor(commit, rawJson: true); editor.SetJson(f.ValueJson); }
        editor.View.Margin = new Thickness(0, 3);
        Grid.SetRow(editor.View, row);
        Grid.SetColumn(editor.View, 1);
        grid.Children.Add(editor.View);

        var reset = new Button { Content = Icons.Make(Icons.Undo, 12), IsVisible = !f.IsDefault && f.Hint?.DefaultFor(node) != null && f.Hint.DefaultFor(node) != f.ValueJson };
        reset.Classes.Add("icon"); reset.Classes.Add("small");
        ToolTip.SetTip(reset, "Reset to default");
        reset.Click += (_, _) => { if (f.Hint?.DefaultFor(node) is { } d) Apply(node, f.Key, d, 0); };
        Grid.SetRow(reset, row);
        Grid.SetColumn(reset, 2);
        grid.Children.Add(reset);
        _editors[f.Key] = (editor, f.ValueJson, reset, f.Hint);
    }

    private void Apply(Node node, string key, string json, long merge)
    {
        if (_ctx.Document is not { } doc || node.Tree == null) return;
        try { EditorOps.SetProperty(doc, node, key, json, merge); }
        catch (Exception ex)
        {
            // Typically a value of the wrong shape for the node's Load (e.g. a fraction for an int).
            _ctx.Log($"Could not set {key} = {json}: {ex.Message}", Diagnostics.LogLevel.Warning);
            QueueRefresh();
        }
    }

    private void RefreshValues()
    {
        if (_node is not { Tree: not null } node) return;
        List<InspectorField> fields;
        try { fields = InspectorSchema.GetFields(node); } catch { return; }
        if (GroupsSig(node) != _groupsSig || fields.Count != _editors.Count || fields.Any(f => !_editors.ContainsKey(f.Key))) { Rebuild(); return; }
        foreach (var f in fields)
        {
            var e = _editors[f.Key];
            if (e.Json == f.ValueJson) continue;
            try { e.Editor.SetJson(f.ValueJson); } catch { /* shape changed; next rebuild fixes it */ }
            e.Reset.IsVisible = e.Hint?.DefaultFor(node) is { } d && d != f.ValueJson;
            _editors[f.Key] = (e.Editor, f.ValueJson, e.Reset, e.Hint);
        }
    }

    private Control GroupsSection(Node node)
    {
        var s = new StackPanel();
        s.Children.Add(SectionHeader("Groups"));
        var wrap = new WrapPanel { Margin = new Thickness(12, 2, 12, 4) };
        foreach (var g in node.Groups.OrderBy(x => x))
        {
            var chip = new Border
            {
                Background = Ui.B(Ui.PanelHi), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 2, 4, 2), Margin = new Thickness(0, 0, 6, 6),
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            row.Children.Add(Ui.T(g, 12, Ui.Text, font: Ui.Mono));
            var x = new Button { Content = Icons.Make(Icons.Close, 11) };
            x.Classes.Add("icon"); x.Classes.Add("small");
            var group = g;
            x.Click += (_, _) => { if (_ctx.Document is { } d) d.Undo.Execute(new GroupCommand(d, node, group, false)); };
            row.Children.Add(x);
            chip.Child = row;
            wrap.Children.Add(chip);
        }
        s.Children.Add(wrap);
        var add = new TextBox { Watermark = "Add to group…", Margin = new Thickness(12, 0, 12, 16) };
        add.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(add.Text) || _ctx.Document is not { } d) return;
            d.Undo.Execute(new GroupCommand(d, node, add.Text.Trim(), true));
            e.Handled = true;
        };
        s.Children.Add(add);
        return s;
    }
}

using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Blitz.Net.Editor.Tools.Graph;
using Blitz.Net.Editor.Tools.Ui;
using Blitz.Net.Graphics;
using Blitz.Net.ShaderGraph;
using CNode = Blitz.Net.Editor.Tools.Graph.GraphNode;
using SNode = Blitz.Net.ShaderGraph.GraphNode;
using SGraph = Blitz.Net.ShaderGraph.ShaderGraph;
using SLink = Blitz.Net.ShaderGraph.GraphLink;
using St = Blitz.Net.Editor.Tools.Ui.Style;

namespace Blitz.Net.Editor.Shading;

/// <summary>
/// The Shader Graph panel: node palette (left), node canvas (center), and on the right a live CPU preview of the
/// material (or of the selected node), the selected node's properties and inline input values, diagnostics
/// (errors also badge their nodes) and the generated WGSL. Edits are undoable (Ctrl+Z / Ctrl+Y).
/// </summary>
public sealed class ShaderGraphView : Grid
{
    private readonly EditorContext _ctx;
    private SGraph _graph = SampleGraphs.Dissolve();
    private CompiledShader? _compiled;
    private ShaderGraphEvaluator? _evaluator;
    private readonly Texture2D _crest = MakeCrest(96);
    private readonly Texture2D _preview = new(112, 112);
    private readonly Image _previewImage = new() { Width = 224, Height = 224, Stretch = Stretch.Fill };
    private readonly TextBlock _previewLabel = St.T("Material output", 11.5, St.Muted);
    private readonly StackPanel _props = new() { Spacing = 6, Margin = new Thickness(12, 4, 12, 8) };
    private readonly StackPanel _diagnostics = new() { Spacing = 4, Margin = new Thickness(12, 4, 12, 8) };
    private readonly SelectableTextBlock _code = new() { FontFamily = St.Mono, FontSize = 11, Foreground = St.B(St.Cyan), Margin = new Thickness(12, 4, 12, 12) };
    private readonly StackPanel _palette = new() { Spacing = 2 };
    private readonly TextBox _search = St.Box();
    private readonly Border _status = new();
    private readonly ComboBox _samples;
    private readonly Stack<string> _undo = new(), _redo = new();
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private string? _path;
    private bool _dirtyRebuild, _loading;

    /// <summary>The node canvas (shared GraphCanvas control).</summary>
    public GraphCanvas Canvas { get; } = new() { ShowMinimap = true, EmptyText = "Right-click to add a node" };

    /// <summary>The graph being edited.</summary>
    public SGraph Graph => _graph;

    public ShaderGraphView(EditorContext ctx)
    {
        _ctx = ctx;
        RowDefinitions = new RowDefinitions("Auto,*");
        ColumnDefinitions = new ColumnDefinitions("200,*,330");
        Background = St.B(St.Ink);

        // Toolbar ------------------------------------------------------------------------------------
        _samples = St.Combo(SampleGraphs.All.Select(s => s.Name), "Dissolve", 140);
        _samples.SelectionChanged += (_, _) => { if (!_loading && _samples.SelectedItem is string s) LoadSample(s); };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        bar.Children.Add(St.Caption("Shader Graph", 11, St.Amber));
        bar.Children.Add(St.Separator());
        bar.Children.Add(St.T("Sample", 12, St.Muted));
        bar.Children.Add(_samples);
        bar.Children.Add(St.LabelButton(Icons.Plus, "New", NewGraph, "Empty graph with a Material Output"));
        bar.Children.Add(St.LabelButton(Icons.Layers, "Open…", () => _ = OpenAsync(), "Open a .shadergraph.json"));
        bar.Children.Add(St.LabelButton(Icons.Frame, "Save…", () => _ = SaveAsync(), "Save as .shadergraph.json"));
        bar.Children.Add(St.Separator());
        bar.Children.Add(St.LabelButton(Icons.Layout, "Auto layout", () => Edit(() => SampleGraphs.Layout(_graph))));
        bar.Children.Add(St.LabelButton(Icons.Frame, "Fit", () => Canvas.FitToContent(30)));
        bar.Children.Add(St.Separator());
        bar.Children.Add(_status);
        var toolbar = St.Toolbar(bar);
        SetColumnSpan(toolbar, 3);
        Children.Add(toolbar);

        // Palette ------------------------------------------------------------------------------------
        _search.Watermark = "Search nodes";
        _search.TextChanged += (_, _) => BuildPalette();
        var left = new DockPanel { Background = St.B(St.Panel) };
        var searchHost = new Border { Child = _search, Padding = new Thickness(8, 8, 8, 4) };
        DockPanel.SetDock(searchHost, Dock.Top);
        left.Children.Add(searchHost);
        left.Children.Add(new ScrollViewer { Content = _palette, Padding = new Thickness(0, 0, 0, 8) });
        var leftBorder = new Border { Child = left, BorderBrush = St.B(St.Line), BorderThickness = new Thickness(0, 0, 1, 0) };
        SetRow(leftBorder, 1);
        Children.Add(leftBorder);
        BuildPalette();

        // Canvas ------------------------------------------------------------------------------------
        SetRow(Canvas, 1); SetColumn(Canvas, 1);
        Children.Add(Canvas);
        Canvas.CanConnect = CanConnect;
        Canvas.LinkRequested += r => Edit(() => _graph.Connect(Id(r.From), r.FromPort!.Id, Id(r.To), r.ToPort!.Id));
        Canvas.NodesMoved += moved =>
        {
            Push();
            foreach (var (n, _) in moved)
                if (n.Tag is SNode s) s.Position = new Vector2((float)n.Position.X, (float)n.Position.Y);
        };
        Canvas.DeleteRequested += DeleteSelection;
        Canvas.SelectionChanged += () => { RefreshSide(); RebuildEvaluator(); };
        Canvas.GraphContextRequested += (p, node, link) => ShowAddMenu(p, node, link);

        // Right column ------------------------------------------------------------------------------
        var right = new StackPanel();
        right.Children.Add(St.Section("Preview", St.Chip("CPU", St.Cyan)));
        var previewFrame = new Border
        {
            Child = _previewImage, Background = St.B(St.Field), BorderBrush = St.B(St.Line), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(6),
        };
        right.Children.Add(previewFrame);
        right.Children.Add(new Border { Child = _previewLabel, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4) });
        right.Children.Add(St.Section("Properties"));
        right.Children.Add(_props);
        right.Children.Add(St.Section("Diagnostics"));
        right.Children.Add(_diagnostics);
        right.Children.Add(St.Section("Generated WGSL", St.Chip("fn material", St.Amber)));
        right.Children.Add(_code);
        var rightBorder = new Border
        {
            Child = new ScrollViewer { Content = right }, Background = St.B(St.Panel), BorderBrush = St.B(St.Line), BorderThickness = new Thickness(1, 0, 0, 0),
        };
        SetRow(rightBorder, 1); SetColumn(rightBorder, 2);
        Children.Add(rightBorder);

        KeyDown += OnKey;
        Attach(_graph);
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(66), DispatcherPriority.Background, (_, _) => Tick());
        AttachedToVisualTree += (_, _) => timer.Start();
        DetachedFromVisualTree += (_, _) => timer.Stop();
    }

    // ------------------------------------------------------------------ model

    private static int Id(CNode n) => ((SNode)n.Tag!).Id;

    /// <summary>Loads one of <see cref="SampleGraphs"/> by name.</summary>
    public void LoadSample(string name)
    {
        var s = SampleGraphs.All.FirstOrDefault(x => x.Name == name);
        if (s.Create == null) return;
        _path = null;
        _undo.Clear(); _redo.Clear();
        Attach(s.Create());
        _loading = true;
        _samples.SelectedItem = name;
        _loading = false;
        Dispatcher.UIThread.Post(() => Canvas.FitToContent(30), DispatcherPriority.Background);
    }

    /// <summary>Selects the first node of a kind (screenshots, tests).</summary>
    public void SelectByKind(string kind)
    {
        var n = Canvas.Nodes.FirstOrDefault(c => c.Tag is SNode s && s.Kind == kind);
        Canvas.Select(n);
        RefreshSide();
        RebuildEvaluator();
    }

    private void Attach(SGraph g)
    {
        _graph.Changed -= OnGraphChanged;
        _graph = g;
        _graph.Changed += OnGraphChanged;
        Rebuild();
    }

    private void OnGraphChanged()
    {
        if (_dirtyRebuild) return;
        _dirtyRebuild = true;
        Dispatcher.UIThread.Post(() => { _dirtyRebuild = false; Rebuild(); }, DispatcherPriority.Background);
    }

    /// <summary>Pushes an undo snapshot, then applies <paramref name="change"/>.</summary>
    private void Edit(Action change)
    {
        Push();
        change();
        Rebuild();
    }

    private void Push()
    {
        _undo.Push(_graph.ToJson(false));
        _redo.Clear();
        if (_undo.Count > 200) { var keep = _undo.Take(200).Reverse().ToList(); _undo.Clear(); foreach (var k in keep) _undo.Push(k); }
    }

    private void Restore(Stack<string> from, Stack<string> to)
    {
        if (from.Count == 0) return;
        to.Push(_graph.ToJson(false));
        var g = SGraph.FromJson(from.Pop());
        Attach(g);
    }

    private void NewGraph()
    {
        Push();
        var g = new SGraph("material");
        g.Add("output", new Vector2(420, 120));
        _path = null;
        Attach(g);
    }

    private void DeleteSelection()
    {
        if (Canvas.SelectedLink is { } l && l.Tag is SLink link) { Edit(() => _graph.Disconnect(link.ToNode, link.ToPort)); return; }
        var ids = Canvas.SelectedNodes.Select(Id).ToList();
        if (ids.Count == 0) return;
        Edit(() => { foreach (var id in ids) _graph.Remove(id); });
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        if (ctrl && e.Key == Key.Z) { Restore(_undo, _redo); e.Handled = true; }
        else if (ctrl && e.Key == Key.Y) { Restore(_redo, _undo); e.Handled = true; }
        else if (ctrl && e.Key == Key.S) { _ = SaveAsync(); e.Handled = true; }
    }

    // ------------------------------------------------------------------ canvas sync

    private static readonly Dictionary<string, Color> CategoryColors = new()
    {
        ["Input"] = St.Sky, ["Math"] = St.Cyan, ["Noise"] = St.Violet, ["Color"] = St.Orange, ["UV"] = St.Green, ["Effect"] = St.Coral, ["Output"] = St.Amber,
    };

    private static Color TypeColor(PortType t) => t switch
    {
        PortType.Float => Color.Parse("#9C97C4"),
        PortType.Vec2 => St.Green,
        PortType.Vec3 => St.Orange,
        PortType.Vec4 => St.Violet,
        PortType.Bool => St.Coral,
        PortType.Texture or PortType.Sampler => St.Sky,
        _ => St.Cyan,
    };

    private void Rebuild()
    {
        _compiled = _graph.Compile();
        var diags = _compiled.Diagnostics.ToList();
        if (_compiled.Success) diags.AddRange(_compiled.ValidateWgsl());
        var errorNodes = diags.Where(d => d.Severity == DiagnosticSeverity.Error && d.NodeId != null).Select(d => d.NodeId!.Value).ToHashSet();

        var selected = Canvas.SelectedNodes.Select(n => n.Id).ToHashSet();
        Canvas.Nodes.Clear();
        Canvas.Links.Clear();
        Canvas.ClearSelection();
        var map = new Dictionary<int, CNode>();
        foreach (var n in _graph.Nodes)
        {
            var def = n.Definition;
            var c = new CNode(n.Id.ToString(), def?.Title ?? n.Kind)
            {
                Position = new Point(n.Position.X, n.Position.Y),
                Size = new Size(def?.Kind == "output" ? 190 : 176, 56),
                Accent = CategoryColors.GetValueOrDefault(def?.Category ?? "", St.Muted),
                Subtitle = Subtitle(n),
                Tag = n,
            };
            if (errorNodes.Contains(n.Id)) { c.Badge = "ERROR"; c.BadgeColor = St.Coral; }
            else if (def?.Parameter != null) { c.Badge = "PARAM"; c.BadgeColor = St.Amber; }
            if (def != null)
            {
                foreach (var p in def.Inputs) c.Ports.Add(new GraphPort(p.Name, p.Name, PortDirection.Input, PortTypes.Display(p.Type)) { Color = TypeColor(p.Type) });
                foreach (var p in def.Outputs) c.Ports.Add(new GraphPort(p.Name, p.Name, PortDirection.Output, PortTypes.Display(p.Type)) { Color = TypeColor(p.Type) });
            }
            map[n.Id] = c;
            Canvas.Nodes.Add(c);
            if (selected.Contains(c.Id)) Canvas.Select(c, additive: true);
        }
        foreach (var l in _graph.Links)
        {
            if (!map.TryGetValue(l.FromNode, out var a) || !map.TryGetValue(l.ToNode, out var b)) continue;
            var outPort = a.Ports.FirstOrDefault(p => p.Id == l.FromPort && p.Direction == PortDirection.Output);
            Canvas.Links.Add(new Tools.Graph.GraphLink(a, b, l.FromPort, l.ToPort) { Color = outPort?.Color, Tag = l });
        }
        Canvas.InvalidateVisual();

        // Status chip.
        int errors = diags.Count(d => d.Severity == DiagnosticSeverity.Error);
        _status.Child = errors == 0
            ? St.Chip($"COMPILED · {_compiled.Source.Split('\n').Length} LINES", St.Green)
            : St.Chip($"{errors} ERROR{(errors > 1 ? "S" : "")}", St.Coral);

        _diagnostics.Children.Clear();
        foreach (var d in diags.Where(d => d.Severity != DiagnosticSeverity.Info).Take(12))
        {
            var color = d.Severity == DiagnosticSeverity.Error ? St.Coral : St.Amber;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(St.Chip(d.NodeId is { } id ? $"#{id}" : "GRAPH", color));
            row.Children.Add(new TextBlock { Text = FirstLine(d.Message), TextWrapping = TextWrapping.Wrap, MaxWidth = 250, FontSize = 11.5, Foreground = St.B(St.Text) });
            var b = new Button { Content = row, Background = Brushes.Transparent, Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch };
            if (d.NodeId is { } nid) b.Click += (_, _) => { Canvas.Select(Canvas.Nodes.FirstOrDefault(c => c.Id == nid.ToString())); RefreshSide(); };
            _diagnostics.Children.Add(b);
        }
        if (_diagnostics.Children.Count == 0) _diagnostics.Children.Add(St.T("No problems. naga validated the WGSL.", 11.5, St.Green));
        _code.Text = _compiled.Success ? _compiled.MaterialFunction : "// fix the errors above to generate WGSL";
        RefreshSide();
        RebuildEvaluator();
    }

    private static string FirstLine(string s) { int i = s.IndexOf('\n'); return i < 0 ? s : s[..i]; }

    private static string? Subtitle(SNode n) => n.Kind switch
    {
        "param.float" or "param.color" or "param.vec2" => "params." + n.GetProperty("Name"),
        "input.texture" => "material_tex" + n.GetProperty("Slot"),
        "logic.compare" => "A " + n.GetProperty("Operator") + " B",
        _ => n.Definition is { Kind: var k } ? k : null,
    };

    private bool CanConnect(LinkRequest r)
    {
        if (r.FromPort is not { Direction: PortDirection.Output } fp || r.ToPort is not { Direction: PortDirection.Input } tp || r.From == r.To) return false;
        var fromDef = ((SNode)r.From.Tag!).Definition;
        var toDef = ((SNode)r.To.Tag!).Definition;
        var ft = fromDef?.Outputs.FirstOrDefault(p => p.Name == fp.Id)?.Type ?? PortType.Dynamic;
        var tt = toDef?.Inputs.FirstOrDefault(p => p.Name == tp.Id)?.Type ?? PortType.Dynamic;
        if (tt == PortType.Dynamic) return ft is not (PortType.Texture or PortType.Sampler);
        return PortTypes.CanConvert(ft == PortType.Dynamic ? PortType.Vec4 : ft, tt);
    }

    // ------------------------------------------------------------------ palette and menus

    private void BuildPalette()
    {
        _palette.Children.Clear();
        string q = _search.Text?.Trim() ?? "";
        foreach (var cat in NodeLibrary.All.Where(d => !d.Kind.StartsWith("test.")).GroupBy(d => d.Category))
        {
            var defs = cat.Where(d => q.Length == 0 || d.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || d.Kind.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (defs.Count == 0) continue;
            var color = CategoryColors.GetValueOrDefault(cat.Key, St.Muted);
            _palette.Children.Add(new Border { Child = St.Caption(cat.Key, 10, color), Padding = new Thickness(12, 10, 8, 2) });
            foreach (var d in defs)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(new Border { Width = 3, Height = 14, Background = St.B(color), CornerRadius = new CornerRadius(1) });
                row.Children.Add(St.T(d.Title, 12));
                var b = new Button { Content = row, Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 3), BorderThickness = new Thickness(0) };
                ToolTip.SetTip(b, string.IsNullOrEmpty(d.Description) ? d.Kind : $"{d.Kind}\n{d.Description}");
                var def = d;
                b.Click += (_, _) => AddNode(def.Kind, Canvas.ToGraph(new Point(Canvas.Bounds.Width * 0.45, Canvas.Bounds.Height * 0.4)));
                _palette.Children.Add(b);
            }
        }
    }

    private void AddNode(string kind, Point at)
    {
        SNode? created = null;
        Edit(() =>
        {
            var props = kind.StartsWith("param.") ? new[] { ("Name", UniqueParamName()) } : [];
            created = _graph.Add(kind, new Vector2((float)at.X, (float)at.Y), props);
        });
        if (created != null) { Canvas.Select(Canvas.Nodes.FirstOrDefault(n => n.Id == created.Id.ToString())); RefreshSide(); RebuildEvaluator(); }
    }

    private string UniqueParamName()
    {
        for (int i = 1; ; i++)
        {
            string n = "param" + i;
            if (!_graph.Nodes.Any(x => x.Properties.TryGetValue("Name", out var v) && v == n)) return n;
        }
    }

    private void ShowAddMenu(Point graphPoint, CNode? node, Tools.Graph.GraphLink? link)
    {
        var menu = new ContextMenu();
        if (node != null)
        {
            var del = new MenuItem { Header = "Delete node" };
            del.Click += (_, _) => { Canvas.Select(node); DeleteSelection(); };
            menu.Items.Add(del);
            var prev = new MenuItem { Header = "Preview this node" };
            prev.Click += (_, _) => { Canvas.Select(node); RefreshSide(); RebuildEvaluator(); };
            menu.Items.Add(prev);
        }
        else if (link?.Tag is SLink gl)
        {
            var del = new MenuItem { Header = "Delete link" };
            del.Click += (_, _) => Edit(() => _graph.Disconnect(gl.ToNode, gl.ToPort));
            menu.Items.Add(del);
        }
        else
            foreach (var cat in NodeLibrary.All.Where(d => !d.Kind.StartsWith("test.")).GroupBy(d => d.Category))
            {
                var sub = new MenuItem { Header = cat.Key };
                foreach (var d in cat)
                {
                    var item = new MenuItem { Header = d.Title };
                    var kind = d.Kind;
                    item.Click += (_, _) => AddNode(kind, graphPoint);
                    sub.Items.Add(item);
                }
                menu.Items.Add(sub);
            }
        menu.Open(Canvas);
    }

    // ------------------------------------------------------------------ side panel

    private SNode? SelectedModel => Canvas.SelectedNodes.Count == 1 ? Canvas.SelectedNodes.First().Tag as SNode : null;

    private void RefreshSide()
    {
        _props.Children.Clear();
        var n = SelectedModel;
        if (n?.Definition is not { } def)
        {
            _props.Children.Add(St.T("Select a node to edit its properties and inline input values.", 11.5, St.Muted));
            return;
        }
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        head.Children.Add(St.Chip($"#{n.Id}", CategoryColors.GetValueOrDefault(def.Category, St.Muted)));
        head.Children.Add(St.T(def.Title, 13, St.Text, FontWeight.SemiBold));
        _props.Children.Add(head);
        if (def.Description.Length > 0) _props.Children.Add(new TextBlock { Text = def.Description, TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = St.B(St.Muted) });

        foreach (var p in def.Properties)
        {
            Control editor;
            if (p.Kind == PropertyKind.Enum && p.Options != null)
            {
                var combo = St.Combo(p.Options, n.GetProperty(p.Name), 150);
                combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string s && s != n.GetProperty(p.Name)) Edit(() => _graph.SetProperty(n, p.Name, s)); };
                editor = combo;
            }
            else editor = Field(n.GetProperty(p.Name), s => Edit(() => _graph.SetProperty(n, p.Name, s)), p.Kind == PropertyKind.Gradient ? 190 : 150);
            _props.Children.Add(Row(p.Name, editor, St.Muted));
        }
        foreach (var p in def.Inputs)
        {
            if (_graph.LinkInto(n.Id, p.Name) is { } link)
            {
                var src = _graph.Find(link.FromNode);
                _props.Children.Add(Row(p.Name, St.T($"← #{link.FromNode} {src?.Definition?.Title} · {link.FromPort}", 11.5, St.Cyan), TypeColor(p.Type)));
                continue;
            }
            if (p.Type is PortType.Texture or PortType.Sampler || p.Source != DefaultSource.Value)
            {
                _props.Children.Add(Row(p.Name, St.T(p.Required ? "required: connect it" : DefaultText(p), 11.5, p.Required ? St.Coral : St.Dim), TypeColor(p.Type)));
                continue;
            }
            var v = n.InputValues.TryGetValue(p.Name, out var iv) ? iv : p.Default;
            int width = p.Type == PortType.Dynamic ? Math.Max(1, PortTypes.Width(p.DefaultType)) : PortTypes.Width(p.Type);
            string text = Values.FormatVector(v, Math.Max(1, width));
            _props.Children.Add(Row(p.Name, Field(text, s =>
            {
                var parsed = Values.ParseVector(s);
                if (width == 1 && p.Type == PortType.Dynamic) parsed = new Vector4(parsed.X, 0, 0, 0);
                Edit(() => _graph.SetInput(n, p.Name, parsed));
            }, 150), TypeColor(p.Type)));
        }
    }

    private static string DefaultText(PortDef p) => p.Source switch
    {
        DefaultSource.Uv => "default: input.uv",
        DefaultSource.BaseRgb => "default: sprite color",
        DefaultSource.BaseAlpha => "default: sprite alpha",
        DefaultSource.BaseRgba => "default: sprite RGBA",
        _ => p.Type == PortType.Sampler ? "default: material_sampler" : "",
    };

    private static Control Row(string label, Control editor, Color dot)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("12,96,*") };
        g.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = St.B(dot), VerticalAlignment = VerticalAlignment.Center });
        var l = St.T(label, 12, St.Text);
        SetColumn(l, 1);
        g.Children.Add(l);
        SetColumn(editor, 2);
        g.Children.Add(editor);
        return g;
    }

    private static TextBox Field(string text, Action<string> commit, double width)
    {
        var t = St.Box(text, width, mono: true);
        t.FontSize = 11.5;
        void Commit() { if (t.Text is { } s && s != text) { text = s; commit(s); } }
        t.LostFocus += (_, _) => Commit();
        t.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        return t;
    }

    // ------------------------------------------------------------------ preview

    private void RebuildEvaluator()
    {
        var sel = SelectedModel;
        bool nodePreview = sel != null && sel.Kind != "output" && sel.Definition is { Outputs.Count: > 0 } d && d.Outputs[0].Type is not (PortType.Texture or PortType.Sampler);
        _evaluator = ShaderGraphEvaluator.Create(_graph, nodePreview ? sel!.Id : null);
        _evaluator.BaseTexture = _crest;
        _evaluator.TargetSize = new Vector2(_preview.Width, _preview.Height);
        _previewLabel.Text = !_evaluator.IsValid ? "Preview unavailable: fix the errors" : nodePreview ? $"#{sel!.Id} {sel.Definition!.Title} · {sel.Definition.Outputs[0].Name}" : "Material output";
        Tick();
    }

    private void Tick()
    {
        if (_evaluator == null || !IsVisible) return;
        // Checkerboard backdrop so alpha reads clearly.
        for (int y = 0; y < _preview.Height; y++)
            for (int x = 0; x < _preview.Width; x++)
                _preview.Pixels[y * _preview.Width + x] = ((x / 8 + y / 8) & 1) == 0 ? 0xFF2A2450u : 0xFF221E44u;
        _evaluator.Render(_preview, _preview.Bounds, (float)_clock.Elapsed.TotalSeconds);
        _previewImage.Source = St.ToBitmap(_preview);
    }

    /// <summary>The faceted crest the preview shades (same art as the gallery demo).</summary>
    internal static Texture2D MakeCrest(int size)
    {
        var t = new Texture2D(size, size);
        float c = size / 2f, r = size * 0.4f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var p = new Vector2(x + 0.5f - c, y + 0.5f - c);
            var q = new Vector2(MathF.Abs(p.X), MathF.Abs(p.Y));
            float hex = MathF.Max(q.X * 0.866f + q.Y * 0.5f, q.Y);
            float a = Math.Clamp(r - hex + 0.5f, 0, 1);
            if (a <= 0) continue;
            int facet = (int)MathF.Floor((MathF.Atan2(p.Y, p.X) + MathF.PI) / (MathF.PI / 3)) % 6;
            float shade = 0.55f + 0.45f * MathF.Sin(facet * 1.7f + 0.6f);
            float k = (hex < r * 0.45f ? 1.25f : 1f) * (hex > r - 4 ? 0.55f : 1f);
            var col = Vector3.Clamp(new Vector3(0.45f + 0.5f * x / size, 0.35f + 0.25f * shade, 0.85f - 0.35f * y / size) * shade * k, Vector3.Zero, Vector3.One);
            t.SetPixel(x, y, new Mathematics.Color((int)(col.X * 255), (int)(col.Y * 255), (int)(col.Z * 255), (int)(a * 255)));
        }
        t.MarkDirty();
        return t;
    }

    // ------------------------------------------------------------------ files

    private static readonly FilePickerFileType GraphFiles = new("Shader graph") { Patterns = ["*.shadergraph.json", "*.json"] };

    private async Task OpenAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open shader graph", FileTypeFilter = [GraphFiles] });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        try
        {
            var g = ShaderGraphJson.Load(path);
            Push();
            _path = path;
            Attach(g);
            Canvas.FitToContent(30);
            _ctx.Host?.SetStatus($"Opened {Path.GetFileName(path)}");
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { _ctx.Host?.SetStatus("Could not open: " + e.Message); }
    }

    private async Task SaveAsync()
    {
        string? path = _path;
        if (path == null)
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return;
            var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Save shader graph", SuggestedFileName = _graph.Name + ".shadergraph.json", FileTypeChoices = [GraphFiles] });
            path = file?.TryGetLocalPath();
            if (path == null) return;
        }
        ShaderGraphJson.Save(_graph, path);
        _path = path;
        _ctx.Host?.SetStatus($"Saved {Path.GetFileName(path)}");
    }
}

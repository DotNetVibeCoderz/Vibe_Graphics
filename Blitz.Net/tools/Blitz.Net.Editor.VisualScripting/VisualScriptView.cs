using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Blitz.Net.Editor.Tools.Graph;
using Blitz.Net.Editor.Tools.Ui;
using Blitz.Net.Scene;
using Blitz.Net.VisualScripting;
using Point = Avalonia.Point;

namespace Blitz.Net.Editor.VisualScripting;

/// <summary>
/// The Visual Script panel: graph picker and toolbar, graphs/variables/functions on the left, the node canvas in the
/// centre, the node inspector on the right, problems and output at the bottom. Every edit is a snapshot command on
/// the panel's <see cref="UndoStack"/>. Live debugging attaches to a sandbox run (Simulate) or to the matching script
/// in the editor's play-mode game.
/// </summary>
public sealed class VisualScriptView : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly VsGraphCanvas _canvas = new() { ShowMinimap = true, EmptyText = "Right-click to add nodes. Drag from a pin to connect." };
    private readonly UndoStack _undo = new();
    private readonly StackPanel _graphs = new() { Spacing = 2 }, _vars = new() { Spacing = 4 }, _inspector = new() { Spacing = 6, Margin = new Thickness(10) };
    private readonly StackPanel _problems = new() { Spacing = 2 }, _output = new() { Spacing = 0 };
    private readonly TextBlock _title = Style.T("", 13, Style.Text, FontWeight.SemiBold);
    private readonly ContentControl _statusChip = new();
    private readonly ContentControl _liveChip = new();
    private readonly ComboBox _picker = new() { MinWidth = 220 };
    private readonly Button _simulate, _continue, _step;
    private readonly DispatcherTimer _poll;
    private VsDocument _doc = NewDocument();
    private string? _path;
    private string? _fn;
    private VsCompilation? _comp;
    private bool _picking;

    // debugging
    private VisualScriptNode? _session;
    private SceneTree? _sim;
    private Node2D? _simPlayer;
    private DispatcherTimer? _simTimer;
    private long _simFrame;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long[] _lastNodes = [], _lastLinks = [];
    private readonly Dictionary<string, double> _nodeHot = [];
    private readonly Dictionary<int, double> _linkHot = [];
    private readonly HashSet<string> _breakpoints = [];
    private string? _shownPause;

    public VisualScriptView(EditorContext ctx)
    {
        _ctx = ctx;
        Background = Style.B(Style.Ink);
        Focusable = true;

        // ---------------------------------------------------------- toolbar
        _simulate = Style.LabelButton(Icons.Play, "Simulate", ToggleSimulation, "Run this graph in a sandbox scene with live debugging");
        _continue = Style.LabelButton(Icons.Play, "Continue", Continue, "Resume after a breakpoint (F5)");
        _step = Style.LabelButton(Icons.Step, "Step", StepOver, "Run the paused node and stop at the next one (F10)");
        _picker.SelectionChanged += (_, _) => { if (!_picking && _picker.SelectedItem is ComboBoxItem { Tag: string p }) OpenFile(p); };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(new Border { Child = Icons.Make(Icons.Graph, 16, brush: Style.B(Style.Amber)), Margin = new Thickness(2, 0, 6, 0) });
        bar.Children.Add(_picker);
        bar.Children.Add(Style.IconButton(Icons.Plus, "New graph", NewGraph));
        bar.Children.Add(Style.IconButton(Icons.Save, "Save (Ctrl+S)", Save));
        bar.Children.Add(Style.Separator());
        bar.Children.Add(Style.IconButton(Icons.Undo, "Undo (Ctrl+Z)", () => { _undo.Undo(); }));
        bar.Children.Add(Style.IconButton(Icons.Redo, "Redo (Ctrl+Y)", () => { _undo.Redo(); }));
        bar.Children.Add(Style.Separator());
        bar.Children.Add(Style.LabelButton(Icons.Plus, "Node", () => ShowAddMenu(CenterOfView())));
        bar.Children.Add(Style.LabelButton(Icons.Comment, "Comment", AddComment, "Add a comment box"));
        bar.Children.Add(Style.LabelButton(Icons.Group, "Group", GroupSelection, "Group the selected nodes"));
        bar.Children.Add(Style.IconButton(Icons.Frame, "Fit to content", () => _canvas.FitToContent()));
        bar.Children.Add(Style.Separator());
        bar.Children.Add(_simulate);
        bar.Children.Add(_continue);
        bar.Children.Add(_step);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_liveChip);
        right.Children.Add(_statusChip);
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(8, 6) };
        top.Children.Add(bar);
        Grid.SetColumn(right, 1);
        top.Children.Add(right);
        var topBorder = new Border { Child = top, Background = Style.B(Style.Panel), BorderBrush = Style.B(Style.Line), BorderThickness = new Thickness(0, 0, 0, 1) };
        SetDock(topBorder, Dock.Top);
        Children.Add(topBorder);

        // ---------------------------------------------------------- left: graphs + variables
        var left = new StackPanel { Spacing = 6, Margin = new Thickness(10) };
        left.Children.Add(_title);
        left.Children.Add(Style.Section("Graphs", Style.IconButton(Icons.Plus, "Add a function", AddFunction, cls: "small")));
        left.Children.Add(_graphs);
        left.Children.Add(Style.Section("Variables", Style.IconButton(Icons.Plus, "Add a variable", AddVariable, cls: "small")));
        left.Children.Add(_vars);
        var leftBorder = new Border
        {
            Width = 252, Background = Style.B(Style.Panel), BorderBrush = Style.B(Style.Line), BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { Content = left },
        };
        SetDock(leftBorder, Dock.Left);
        Children.Add(leftBorder);

        // ---------------------------------------------------------- right: inspector
        var rightBorder = new Border
        {
            Width = 260, Background = Style.B(Style.Panel), BorderBrush = Style.B(Style.Line), BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new ScrollViewer { Content = _inspector },
        };
        SetDock(rightBorder, Dock.Right);
        Children.Add(rightBorder);

        // ---------------------------------------------------------- bottom: problems + output
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), Height = 132 };
        var probs = new DockPanel { Margin = new Thickness(10, 6) };
        var ph = Style.Caption("Problems");
        DockPanel.SetDock(ph, Dock.Top);
        probs.Children.Add(ph);
        probs.Children.Add(new ScrollViewer { Content = _problems, Margin = new Thickness(0, 4, 0, 0) });
        var outp = new DockPanel { Margin = new Thickness(10, 6) };
        var oh = Style.Caption("Output");
        DockPanel.SetDock(oh, Dock.Top);
        outp.Children.Add(oh);
        outp.Children.Add(new ScrollViewer { Content = _output, Margin = new Thickness(0, 4, 0, 0) });
        Grid.SetColumn(outp, 1);
        bottom.Children.Add(probs);
        bottom.Children.Add(new Border { Width = 1, Background = Style.B(Style.Line), HorizontalAlignment = HorizontalAlignment.Left, [Grid.ColumnProperty] = 1 });
        bottom.Children.Add(outp);
        var bottomBorder = new Border { Child = bottom, Background = Style.B(Style.Panel), BorderBrush = Style.B(Style.Line), BorderThickness = new Thickness(0, 1, 0, 0) };
        SetDock(bottomBorder, Dock.Bottom);
        Children.Add(bottomBorder);

        // ---------------------------------------------------------- canvas
        _canvas.CanConnect = CanConnect;
        _canvas.LinkRequested += OnLinkRequested;
        _canvas.NodesMoved += OnNodesMoved;
        _canvas.DeleteRequested += DeleteSelection;
        _canvas.SelectionChanged += RefreshInspector;
        _canvas.GraphContextRequested += OnContext;
        _canvas.NodeDoubleClicked += n => { if (n.Tag is VsNodeDef { Type: "function.call" } d && d.Prop("function") is { } f && _doc.FindFunction(f) != null) ShowGraph(f); };
        _canvas.BreakpointToggled += ToggleBreakpoint;
        _canvas.CanBreak = id => _fn == null && _comp?.Main.PcOf.ContainsKey(id) == true;
        Children.Add(_canvas);

        _undo.Changed += () => { Revalidate(); RefreshTitle(); };
        KeyDown += OnKey;
        ctx.ProjectChanged += RefreshPicker;
        ctx.PlayStateChanged += OnPlayState;
        _poll = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Background, (_, _) => PollDebugger());
        _poll.Start();
        DetachedFromVisualTree += (_, _) => { _poll.Stop(); StopSimulation(); };

        RefreshPicker();
        LoadDocument(_doc, null);
    }

    /// <summary>The canvas.</summary>
    public VsGraphCanvas Canvas => _canvas;
    /// <summary>The open document.</summary>
    public VsDocument Document => _doc;
    /// <summary>True while the attached script is paused at a breakpoint.</summary>
    public bool IsPaused => _session?.Debugger?.IsPaused == true;

    private VsGraphDef Graph => _fn != null && _doc.FindFunction(_fn) is { } f ? f.Graph : _doc.Graph;
    private VsFunctionDef? Function => _fn != null ? _doc.FindFunction(_fn) : null;

    private static VsDocument NewDocument()
    {
        var b = new VsBuilder("NewScript");
        b.Node("event.ready", 0, 0);
        b.Node("event.update", 0, 160);
        return b.Document;
    }

    // ------------------------------------------------------------------ files

    private void RefreshPicker()
    {
        _picking = true;
        _picker.Items.Clear();
        void Add(string label, string path)
        {
            _picker.Items.Add(new ComboBoxItem { Content = label, Tag = path });
            if (_path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(_path), StringComparison.OrdinalIgnoreCase)) _picker.SelectedIndex = _picker.Items.Count - 1;
        }
        if (_ctx.Project is { } p)
            foreach (var f in Directory.EnumerateFiles(p.Root, "*" + VsRuntime.Extension, SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
                Add(p.ToAssetPath(f), f);
        if (Directory.Exists(VisualScriptEditor.ExamplesFolder))
            foreach (var f in Directory.EnumerateFiles(VisualScriptEditor.ExamplesFolder, "*" + VsRuntime.Extension))
                Add("example: " + Path.GetFileName(f), f);
        if (_path == null) _picker.PlaceholderText = "Unsaved graph";
        _picking = false;
    }

    /// <summary>Opens a <c>.bvs.json</c> file.</summary>
    public void OpenFile(string path)
    {
        try
        {
            var doc = VsRuntime.LoadFile(path);
            LoadDocument(doc, path);
            RefreshPicker();
            _ctx.Host?.SetStatus("Opened " + Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            _ctx.Log("Cannot open visual script: " + ex.Message, Diagnostics.LogLevel.Error);
        }
    }

    private void LoadDocument(VsDocument doc, string? path)
    {
        StopSimulation();
        _session = null;
        _doc = doc;
        _path = path;
        _fn = null;
        _breakpoints.Clear();
        _undo.Clear();
        _undo.MarkSaved();
        Revalidate();
        RefreshTitle();
        Dispatcher.UIThread.Post(() => _canvas.FitToContent(), DispatcherPriority.Background);
    }

    private void NewGraph()
    {
        LoadDocument(NewDocument(), null);
        RefreshPicker();
    }

    private void Save()
    {
        string path = _path ?? Path.Combine(_ctx.Project?.Root ?? Environment.CurrentDirectory, "scripts", _doc.Name + VsRuntime.Extension);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        VsRuntime.SaveFile(_doc, path);
        _path = path;
        _undo.MarkSaved();
        RefreshPicker();
        _ctx.Host?.SetStatus("Saved " + Path.GetFileName(path));
    }

    // ------------------------------------------------------------------ editing (snapshot undo)

    private void Mutate(string name, Action<VsDocument> edit)
    {
        string before = VsRuntime.Serialize(_doc);
        edit(_doc);
        string after = VsRuntime.Serialize(_doc);
        if (before == after) { Revalidate(); return; }
        string? fn = _fn;
        _undo.Push(new DelegateCommand(name, () => Restore(after, fn), () => Restore(before, fn)));
    }

    private void Restore(string json, string? fn)
    {
        _doc = VsRuntime.Parse(json);
        _fn = fn != null && _doc.FindFunction(fn) != null ? fn : null;
    }

    private string NewId(VsGraphDef g, string prefix = "n")
    {
        int i = g.Nodes.Count + 1;
        while (g.FindNode(prefix + i) != null) i++;
        return prefix + i;
    }

    private void AddNode(string type, Point at, params string[] props)
    {
        var info = VsNodeRegistry.Get(type)?.Info;
        Mutate("Add " + (info?.Title ?? type), d =>
        {
            var g = Graph;
            var n = new VsNodeDef { Id = NewId(g), Type = type, X = (float)Math.Round(at.X / 10) * 10, Y = (float)Math.Round(at.Y / 10) * 10 };
            if (info?.DefaultProps is { } dp) n.Props = new Dictionary<string, string>(dp);
            for (int i = 0; i + 1 < props.Length; i += 2) (n.Props ??= [])[props[i]] = props[i + 1];
            g.Nodes.Add(n);
        });
    }

    private void AddComment()
    {
        var at = CenterOfView();
        Mutate("Add comment", _ => Graph.Comments.Add(new VsCommentDef { Id = "c" + (Graph.Comments.Count + 1), Text = "Comment", X = (float)at.X, Y = (float)at.Y, W = 260, H = 60 }));
    }

    private void GroupSelection()
    {
        var ids = _canvas.SelectedNodes.Select(n => n.Id).ToList();
        if (ids.Count == 0) { _ctx.Host?.SetStatus("Select nodes to group first."); return; }
        Mutate("Group nodes", _ => Graph.Groups.Add(new VsGroupDef { Id = "g" + (Graph.Groups.Count + 1), Title = "Group", Nodes = ids, Color = "#5EE6D0" }));
    }

    private void AddVariable() => Mutate("Add variable", d =>
    {
        int i = 1;
        while (d.FindVariable("var" + i) != null) i++;
        d.Variables.Add(new VsVariableDef { Name = "var" + i, Type = "float", Value = "0" });
    });

    private void AddFunction()
    {
        int i = 1;
        while (_doc.FindFunction("Function" + i) != null) i++;
        string name = "Function" + i;
        Mutate("Add function", d =>
        {
            var f = new VsFunctionDef { Name = name };
            f.Graph.Nodes.Add(new VsNodeDef { Id = "entry", Type = "function.entry", X = 0, Y = 0 });
            f.Graph.Nodes.Add(new VsNodeDef { Id = "return", Type = "function.return", X = 300, Y = 0 });
            f.Graph.Links.Add(new VsLinkDef { From = "entry", FromPin = "then", To = "return", ToPin = "exec" });
            d.Functions.Add(f);
        });
        ShowGraph(name);
    }

    private void ShowGraph(string? fn)
    {
        _fn = fn;
        _canvas.ClearSelection();
        Revalidate();
        Dispatcher.UIThread.Post(() => _canvas.FitToContent(), DispatcherPriority.Background);
    }

    private static string PinName(GraphPort p) => p.Id[(p.Id.IndexOf(':') + 1)..];

    private bool CanConnect(LinkRequest r)
    {
        if (r.FromPort is not { } a || r.ToPort is not { } b || r.From == r.To) return false;
        if (a.Direction != PortDirection.Output || b.Direction != PortDirection.Input) return false;
        return VsConversions.Classify(VsType.Parse(a.Type), VsType.Parse(b.Type)) != VsConversion.None;
    }

    private void OnLinkRequested(LinkRequest r)
    {
        if (!CanConnect(r)) return;
        string from = r.From.Id, fp = PinName(r.FromPort!), to = r.To.Id, tp = PinName(r.ToPort!);
        bool exec = r.FromPort!.Type == "exec";
        Mutate("Connect", _ =>
        {
            var g = Graph;
            if (exec) g.Links.RemoveAll(l => l.From == from && l.FromPin == fp);
            else g.Links.RemoveAll(l => l.To == to && l.ToPin == tp);
            g.Links.Add(new VsLinkDef { From = from, FromPin = fp, To = to, ToPin = tp });
        });
    }

    private void OnNodesMoved(IReadOnlyList<(GraphNode Node, Point From)> moved)
    {
        var pos = moved.Select(m => (m.Node.Id, m.Node.Position)).ToList();
        Mutate(pos.Count == 1 ? "Move node" : "Move nodes", _ =>
        {
            foreach (var (id, p) in pos) if (Graph.FindNode(id) is { } n) { n.X = (float)p.X; n.Y = (float)p.Y; }
        });
    }

    private void DeleteSelection()
    {
        var ids = _canvas.SelectedNodes.Select(n => n.Id).ToHashSet();
        var link = _canvas.SelectedLink?.Tag as VsLinkDef;
        if (ids.Count == 0 && link == null) return;
        Mutate(ids.Count > 0 ? "Delete nodes" : "Delete link", _ =>
        {
            var g = Graph;
            if (ids.Count > 0)
            {
                g.Nodes.RemoveAll(n => ids.Contains(n.Id));
                g.Links.RemoveAll(l => ids.Contains(l.From) || ids.Contains(l.To));
                foreach (var gr in g.Groups) gr.Nodes.RemoveAll(ids.Contains);
            }
            else g.Links.RemoveAll(l => l.From == link!.From && l.FromPin == link.FromPin && l.To == link.To && l.ToPin == link.ToPin);
        });
    }

    private void OnContext(Point at, GraphNode? node, GraphLink? link)
    {
        if (node == null && link == null) { ShowAddMenu(at); return; }
        var menu = new ContextMenu();
        if (node != null)
        {
            var del = new MenuItem { Header = "Delete" };
            del.Click += (_, _) => { _canvas.Select(node); DeleteSelection(); };
            var dup = new MenuItem { Header = "Duplicate" };
            dup.Click += (_, _) => Duplicate(node.Id);
            menu.Items.Add(dup);
            menu.Items.Add(del);
            if (_canvas.CanBreak(node.Id))
            {
                var bp = new MenuItem { Header = _breakpoints.Contains(node.Id) ? "Remove breakpoint" : "Add breakpoint" };
                bp.Click += (_, _) => ToggleBreakpoint(node.Id);
                menu.Items.Add(bp);
            }
            if (node.Tag is VsNodeDef { Type: "function.call" } d && d.Prop("function") is { } f)
            {
                var open = new MenuItem { Header = "Open function " + f };
                open.Click += (_, _) => ShowGraph(f);
                menu.Items.Add(open);
            }
        }
        else
        {
            var del = new MenuItem { Header = "Delete link" };
            del.Click += (_, _) => { _canvas.Select(link); DeleteSelection(); };
            menu.Items.Add(del);
        }
        menu.Open(_canvas);
    }

    private void Duplicate(string id)
    {
        Mutate("Duplicate", _ =>
        {
            var g = Graph;
            if (g.FindNode(id) is not { } src) return;
            var copy = VsRuntime.Parse(VsRuntime.Serialize(new VsDocument { Graph = new VsGraphDef { Nodes = [src] } })).Graph.Nodes[0];
            copy.Id = NewId(g);
            copy.X += 40; copy.Y += 40;
            g.Nodes.Add(copy);
        });
    }

    private Point CenterOfView() => _canvas.ToGraph(new Point(_canvas.Bounds.Width / 2 - 80, _canvas.Bounds.Height / 2 - 30));

    // ------------------------------------------------------------------ add-node search menu

    private void ShowAddMenu(Point at)
    {
        var entries = new List<(string Category, string Title, string Hint, Action Add)>();
        bool inFn = _fn != null;
        foreach (var info in VsNodeRegistry.All)
        {
            if (info.TypeId is "var.get" or "var.set" or "function.call") continue;
            if (inFn && info.Kind is VsNodeKind.Event or VsNodeKind.Latent) continue;
            if (!inFn && info.Kind is VsNodeKind.FunctionEntry or VsNodeKind.FunctionReturn) continue;
            var i = info;
            entries.Add((info.Category, info.Title, info.Description, () => AddNode(i.TypeId, at)));
        }
        foreach (var v in _doc.Variables)
        {
            var name = v.Name;
            entries.Add(("Variables", "Get " + name, v.Type, () => AddNode("var.get", at, "name", name)));
            entries.Add(("Variables", "Set " + name, v.Type, () => AddNode("var.set", at, "name", name)));
        }
        foreach (var f in _doc.Functions)
        {
            var name = f.Name;
            entries.Add(("Functions", "Call " + name, string.Join(", ", f.Inputs.Select(p => p.Name + ":" + p.Type)) + " → " + string.Join(", ", f.Outputs.Select(p => p.Name)), () => AddNode("function.call", at, "function", name)));
        }
        string[] order = ["Events", "Flow", "Variables", "Functions", "Scene", "Math", "Logic", "Vector", "Input & Time", "String", "Color", "List"];
        entries = entries.OrderBy(e => Array.IndexOf(order, e.Category) is var ix && ix < 0 ? 99 : ix).ThenBy(e => e.Title).ToList();

        var search = Style.Box();
        search.Watermark = "Search nodes";
        var list = new StackPanel { Spacing = 1 };
        var flyout = new Flyout { Placement = PlacementMode.Pointer };
        void Fill()
        {
            list.Children.Clear();
            string q = search.Text?.Trim() ?? "";
            string? cat = null;
            foreach (var e in entries.Where(e => q.Length == 0 || e.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Category.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(80))
            {
                if (e.Category != cat)
                {
                    cat = e.Category;
                    list.Children.Add(new Border { Child = Style.Caption(cat, 9.5, CategoryColor(cat)), Margin = new Thickness(4, 8, 0, 2) });
                }
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                row.Children.Add(Style.T(e.Title, 12.5, Style.Text));
                row.Children.Add(Style.T(e.Hint, 11, Style.Dim));
                var b = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 3) };
                b.Classes.Add("ghost");
                var add = e.Add;
                b.Click += (_, _) => { flyout.Hide(); add(); };
                list.Children.Add(b);
            }
        }
        search.TextChanged += (_, _) => Fill();
        search.KeyDown += (_, k) =>
        {
            if (k.Key == Key.Enter && list.Children.OfType<Button>().FirstOrDefault() is { } first) { first.Command?.Execute(null); first.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); }
        };
        Fill();
        var root = new DockPanel { Width = 360 };
        DockPanel.SetDock(search, Dock.Top);
        root.Children.Add(search);
        root.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380, Margin = new Thickness(0, 6, 0, 0) });
        flyout.Content = root;
        flyout.ShowAt(_canvas, true);
        Dispatcher.UIThread.Post(() => search.Focus(), DispatcherPriority.Background);
    }

    // ------------------------------------------------------------------ view model → canvas

    internal static Color CategoryColor(string? category) => category switch
    {
        "Events" => Style.Amber,
        "Flow" => Style.Text,
        "Functions" => Style.Coral,
        "Variables" => Style.Violet,
        "Scene" => Style.Green,
        "Input & Time" => Style.Orange,
        "Physics" => Style.Sky,
        _ => Style.Cyan,
    };

    internal static Color TypeColor(VsType t) => t.IsExec ? Style.Text : t.Kind switch
    {
        VsKind.Bool => Style.Coral,
        VsKind.Int => Style.Green,
        VsKind.Float => Style.Cyan,
        VsKind.String => Style.Violet,
        VsKind.Vector2 => Style.Amber,
        VsKind.Color => Style.Orange,
        VsKind.Node => Style.Sky,
        VsKind.Entity => Color.Parse("#E07BFF"),
        _ => Style.Muted,
    };

    private void Revalidate()
    {
        try { _comp = VsRuntime.Compile(_doc); }
        catch (Exception ex) { _comp = null; _ctx.Log("Visual script validation failed: " + ex.Message, Diagnostics.LogLevel.Error); }
        RebuildCanvas();
        RefreshSide();
        RefreshProblems();
        RefreshInspector();
    }

    private void RebuildCanvas()
    {
        var selected = _canvas.SelectedNodes.Select(n => n.Id).ToHashSet();
        _canvas.ClearSelection();
        _canvas.Nodes.Clear();
        _canvas.Links.Clear();
        _canvas.Errors.Clear();
        _canvas.Graph = Graph;
        var sctx = new VsSignatureContext(_doc, Function);
        var linkedIn = Graph.Links.Select(l => l.To + "\n" + l.ToPin).ToHashSet();
        var map = new Dictionary<string, GraphNode>();
        foreach (var n in Graph.Nodes)
        {
            var sig = VsNodeRegistry.Provider.GetSignature(n, sctx);
            var gn = new GraphNode(n.Id, sig?.Title ?? n.Type) { Position = new Point(n.X, n.Y), Size = new Size(188, 50), Tag = n, Accent = CategoryColor(sig?.Category) };
            if (sig == null) { gn.Accent = Style.Coral; gn.Badge = "UNKNOWN"; gn.BadgeColor = Style.Coral; }
            else
            {
                (gn.Badge, gn.BadgeColor) = sig.Kind switch
                {
                    VsNodeKind.Event => ("EVENT", Style.Amber),
                    VsNodeKind.Latent => ("LATENT", Style.Violet),
                    VsNodeKind.FunctionEntry => ("ENTRY", Style.Coral),
                    VsNodeKind.FunctionReturn => ("RETURN", Style.Coral),
                    VsNodeKind.Pure => ("PURE", Style.Dim),
                    _ => ((string?)null, Style.Green),
                };
                foreach (var p in sig.Pins)
                {
                    string label = p.DisplayName;
                    if (p.Dir == VsPinDir.In && !p.IsExec && !linkedIn.Contains(n.Id + "\n" + p.Name))
                    {
                        string? lit = n.InputLiteral(p.Name) ?? p.Default;
                        if (lit == VsLiteral.Self) lit = "self";
                        else if (lit == VsLiteral.Parent) lit = "parent";
                        if (!string.IsNullOrEmpty(lit)) label += " = " + (lit.Length > 14 ? lit[..13] + "…" : lit);
                    }
                    var port = new GraphPort((p.Dir == VsPinDir.In ? "in:" : "out:") + p.Name, label, p.Dir == VsPinDir.In ? PortDirection.Input : PortDirection.Output, p.IsExec ? "exec" : p.Type.ToString())
                    {
                        Color = TypeColor(p.Type),
                        Multiple = p.IsExec ? p.Dir == VsPinDir.In : p.Dir == VsPinDir.Out,
                    };
                    gn.Ports.Add(port);
                }
            }
            map[n.Id] = gn;
            _canvas.Nodes.Add(gn);
            if (selected.Contains(n.Id)) _canvas.Select(gn, additive: true);
        }
        var conv = _comp?.Conversions.Where(c => c.Function == _fn).ToDictionary(c => c.LinkIndex) ?? [];
        for (int i = 0; i < Graph.Links.Count; i++)
        {
            var l = Graph.Links[i];
            if (!map.TryGetValue(l.From, out var a) || !map.TryGetValue(l.To, out var b)) continue;
            var gl = new GraphLink(a, b, "out:" + l.FromPin, "in:" + l.ToPin) { Tag = l };
            if (conv.TryGetValue(i, out var c)) gl.Label = VsConversions.Hint(c.From, c.To) + (c.Kind == VsConversion.Dynamic ? " ?" : "");
            _canvas.Links.Add(gl);
        }
        if (_comp != null)
            foreach (var d in _comp.Diagnostics.Where(d => d.Function == _fn && d.NodeId != null && d.Severity == VsSeverity.Error))
                _canvas.Errors.TryAdd(d.NodeId!, d.Message);
        _canvas.Breakpoints.Clear();
        if (_fn == null) foreach (var b in _breakpoints) _canvas.Breakpoints.Add(b);
        _canvas.InvalidateVisual();
    }

    private void RefreshTitle()
    {
        _title.Text = (_path != null ? Path.GetFileName(_path) : _doc.Name + " (unsaved)") + (_undo.IsDirty ? "  •" : "");
    }

    private void RefreshSide()
    {
        _graphs.Children.Clear();
        _graphs.Children.Add(GraphRow("Event Graph", null, $"{_doc.Graph.Nodes.Count} nodes"));
        foreach (var f in _doc.Functions)
            _graphs.Children.Add(GraphRow(f.Name, f.Name, "(" + string.Join(", ", f.Inputs.Select(p => p.Type)) + ") → " + string.Join(", ", f.Outputs.Select(p => p.Type))));

        _vars.Children.Clear();
        if (_doc.Variables.Count == 0) _vars.Children.Add(Style.T("No variables yet.", 11.5, Style.Dim));
        string[] types = ["bool", "int", "float", "string", "vector2", "color", "node", "entity", "any", "list<int>", "list<float>", "list<string>", "list<vector2>", "list<node>", "list<any>"];
        for (int i = 0; i < _doc.Variables.Count; i++)
        {
            int idx = i;
            var v = _doc.Variables[i];
            var type = VsType.Parse(v.Type);
            var name = Style.Box(v.Name, 92);
            var kind = Style.Combo(types, v.Type, 84);
            var value = Style.Box(v.Value ?? "", double.NaN, mono: true);
            value.Watermark = "default";
            name.LostFocus += (_, _) => { var t = name.Text?.Trim() ?? ""; if (t.Length > 0 && t != _doc.Variables[idx].Name) RenameVariable(idx, t); };
            kind.SelectionChanged += (_, _) => { if (kind.SelectedItem is string s && s != _doc.Variables[idx].Type) Mutate("Change variable type", d => d.Variables[idx].Type = s); };
            value.LostFocus += (_, _) => { var t = value.Text; if (t != (_doc.Variables[idx].Value ?? "")) Mutate("Set variable value", d => d.Variables[idx].Value = string.IsNullOrEmpty(t) ? null : t); };
            var del = Style.IconButton(Icons.Trash, "Delete variable", () => Mutate("Delete variable", d => d.Variables.RemoveAt(idx)), cls: "small");
            var row1 = new DockPanel();
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Style.B(TypeColor(type)), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(dot, Dock.Left);
            DockPanel.SetDock(del, Dock.Right);
            DockPanel.SetDock(kind, Dock.Right);
            row1.Children.Add(dot);
            row1.Children.Add(del);
            row1.Children.Add(kind);
            row1.Children.Add(name);
            var stack = new StackPanel { Spacing = 3 };
            stack.Children.Add(row1);
            stack.Children.Add(value);
            _vars.Children.Add(new Border { Child = stack, Padding = new Thickness(6), CornerRadius = new CornerRadius(5), Background = Style.B(Style.Field), BorderBrush = Style.B(Style.Line), BorderThickness = new Thickness(1) });
        }
    }

    private void RenameVariable(int idx, string newName)
    {
        Mutate("Rename variable", d =>
        {
            var old = d.Variables[idx].Name;
            d.Variables[idx].Name = newName;
            foreach (var g in new[] { d.Graph }.Concat(d.Functions.Select(f => f.Graph)))
                foreach (var n in g.Nodes)
                    if (n.Type is "var.get" or "var.set" && n.Prop("name") == old) n.Props!["name"] = newName;
        });
    }

    private Control GraphRow(string title, string? fn, string sub)
    {
        bool active = _fn == fn;
        var s = new StackPanel { Spacing = 1 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        head.Children.Add(Icons.Make(fn == null ? Icons.Graph : Icons.Function, 13, brush: Style.B(fn == null ? Style.Amber : Style.Coral)));
        head.Children.Add(Style.T(title, 12.5, active ? Style.Text : Style.Muted, active ? FontWeight.SemiBold : FontWeight.Normal));
        s.Children.Add(head);
        s.Children.Add(Style.MonoText(sub, 10.5, Style.Dim));
        var b = new Button { Content = s, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 5) };
        if (!active) b.Classes.Add("ghost");
        b.Click += (_, _) => ShowGraph(fn);
        return b;
    }

    private void RefreshProblems()
    {
        _problems.Children.Clear();
        var diags = _comp?.Diagnostics ?? [];
        int errors = diags.Count(d => d.Severity == VsSeverity.Error), warnings = diags.Count(d => d.Severity == VsSeverity.Warning);
        _statusChip.Content = errors > 0 ? Style.Chip($"{errors} ERROR{(errors == 1 ? "" : "S")}", Style.Coral) : warnings > 0 ? Style.Chip($"VALID · {warnings} WARNING{(warnings == 1 ? "" : "S")}", Style.Amber) : Style.Chip("VALID", Style.Green);
        if (diags.Count == 0) { _problems.Children.Add(Style.T("No problems. The graph compiles.", 11.5, Style.Dim)); return; }
        foreach (var d in diags.OrderByDescending(d => d.Severity))
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(Style.Chip(d.Code, d.Severity == VsSeverity.Error ? Style.Coral : Style.Amber, 8.5));
            row.Children.Add(Style.MonoText((d.Function != null ? d.Function + "/" : "") + (d.NodeId ?? "doc"), 11, Style.Cyan));
            row.Children.Add(Style.T(d.Message, 11.5, Style.Text));
            var b = new Button { Content = row, Padding = new Thickness(4, 2), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            b.Classes.Add("ghost");
            var diag = d;
            b.Click += (_, _) => { if (_fn != diag.Function) ShowGraph(diag.Function); if (diag.NodeId != null) SelectNode(diag.NodeId); };
            _problems.Children.Add(b);
        }
    }

    /// <summary>Selects a node and centres the view on it.</summary>
    public void SelectNode(string id)
    {
        if (_canvas.Nodes.FirstOrDefault(n => n.Id == id) is not { } n) return;
        _canvas.Select(n);
        RefreshInspector();
        _canvas.InvalidateVisual();
    }

    private void RefreshInspector()
    {
        _inspector.Children.Clear();
        var gn = _canvas.SelectedNodes.Count == 1 ? _canvas.SelectedNodes.First() : null;
        if (gn?.Tag is not VsNodeDef n)
        {
            _inspector.Children.Add(Style.Caption("Inspector"));
            _inspector.Children.Add(Style.T("Select a node to edit its settings and input values. Click the dot in a node's corner to toggle a breakpoint.", 12, Style.Muted));
            _inspector.Children[^1].SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            AddPausedPins();
            return;
        }
        var sig = VsNodeRegistry.Provider.GetSignature(n, new VsSignatureContext(_doc, Function));
        var info = VsNodeRegistry.Get(n.Type)?.Info;
        var head = new StackPanel { Spacing = 2 };
        head.Children.Add(Style.Caption(sig?.Category ?? "Node", 10, CategoryColor(sig?.Category)));
        head.Children.Add(Style.T(sig?.Title ?? n.Type, 15, Style.Text, FontWeight.SemiBold));
        head.Children.Add(Style.MonoText(n.Type + "  #" + n.Id, 10.5, Style.Dim));
        if (info != null)
        {
            var desc = Style.T(info.Description, 11.5, Style.Muted);
            desc.TextWrapping = TextWrapping.Wrap;
            head.Children.Add(desc);
        }
        _inspector.Children.Add(head);

        if (_canvas.Errors.TryGetValue(n.Id, out var err))
        {
            var e = Style.T("⚠ " + err, 11.5, Style.Coral);
            e.TextWrapping = TextWrapping.Wrap;
            _inspector.Children.Add(e);
        }

        var props = new Dictionary<string, string>(info?.DefaultProps ?? []);
        if (n.Props != null) foreach (var kv in n.Props) props[kv.Key] = kv.Value;
        if (props.Count > 0)
        {
            _inspector.Children.Add(Style.Section("Settings"));
            foreach (var (key, val) in props)
            {
                string k = key;
                if (k is "name" && n.Type is "var.get" or "var.set") _inspector.Children.Add(Field(k, Style.Combo(_doc.Variables.Select(v => v.Name), val), s => SetProp(n.Id, k, s)));
                else if (k is "function") _inspector.Children.Add(Field(k, Style.Combo(_doc.Functions.Select(f => f.Name), val), s => SetProp(n.Id, k, s)));
                else _inspector.Children.Add(Field(k, Style.Box(val, double.NaN, mono: true), s => SetProp(n.Id, k, s)));
            }
        }
        if (sig != null)
        {
            var linked = Graph.Links.Where(l => l.To == n.Id).Select(l => l.ToPin).ToHashSet();
            var ins = sig.Select(VsPinDir.In, false).Where(p => !linked.Contains(p.Name)).ToList();
            if (ins.Count > 0)
            {
                _inspector.Children.Add(Style.Section("Input values"));
                foreach (var p in ins)
                {
                    var box = Style.Box(n.InputLiteral(p.Name) ?? "", double.NaN, mono: true);
                    box.Watermark = p.Default is VsLiteral.Self ? "self" : p.Default is VsLiteral.Parent ? "parent" : p.Default ?? (p.Required ? "required" : "default");
                    string pin = p.Name;
                    _inspector.Children.Add(Field(p.DisplayName + "  : " + p.Type, box, s => SetInput(n.Id, pin, s)));
                }
            }
        }
        AddPausedPins(n.Id);
    }

    private void AddPausedPins(string? nodeId = null)
    {
        var dbg = _session?.Debugger;
        if (dbg == null || _fn != null) return;
        string? id = nodeId ?? dbg.PausedNodeId;
        if (id == null) return;
        var pins = dbg.CapturePins(id);
        var sec = Style.Section(dbg.IsPaused ? "Pin values (paused)" : "Pin values (live)");
        _inspector.Children.Add(sec);
        if (dbg.IsPaused && dbg.PausedNodeId is { } pid)
            _inspector.Children.Add(Style.Chip("PAUSED AT " + pid, Style.Cyan));
        if (pins.Count == 0) _inspector.Children.Add(Style.T("No data pins.", 11.5, Style.Dim));
        foreach (var p in pins)
        {
            var row = new DockPanel();
            var name = Style.T((p.IsInput ? "→ " : "← ") + p.Pin, 11.5, Style.Muted);
            DockPanel.SetDock(name, Dock.Left);
            row.Children.Add(name);
            var val = Style.MonoText(p.Value.Length == 0 ? "—" : p.Value, 11.5, Style.Cyan);
            val.HorizontalAlignment = HorizontalAlignment.Right;
            row.Children.Add(val);
            _inspector.Children.Add(row);
        }
    }

    private static Control Field(string label, Control editor, Action<string> commit)
    {
        var s = new StackPanel { Spacing = 3 };
        s.Children.Add(Style.T(label, 11.5, Style.Muted));
        s.Children.Add(editor);
        switch (editor)
        {
            case TextBox tb:
                string start = tb.Text ?? "";
                tb.LostFocus += (_, _) => { if ((tb.Text ?? "") != start) commit(tb.Text ?? ""); };
                tb.KeyDown += (_, e) => { if (e.Key == Key.Enter && (tb.Text ?? "") != start) commit(tb.Text ?? ""); };
                break;
            case ComboBox cb:
                cb.SelectionChanged += (_, _) => { if (cb.SelectedItem is string v) commit(v); };
                break;
        }
        return s;
    }

    private void SetProp(string id, string key, string value) => Mutate("Set " + key, _ => { if (Graph.FindNode(id) is { } n) (n.Props ??= [])[key] = value; });

    private void SetInput(string id, string pin, string value) => Mutate("Set " + pin, _ =>
    {
        if (Graph.FindNode(id) is not { } n) return;
        if (value.Length == 0) n.Inputs?.Remove(pin);
        else (n.Inputs ??= [])[pin] = value;
    });

    // ------------------------------------------------------------------ keyboard

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl && e.Key == Key.Z) { _undo.Undo(); e.Handled = true; }
        else if (ctrl && e.Key == Key.Y) { _undo.Redo(); e.Handled = true; }
        else if (ctrl && e.Key == Key.S) { Save(); e.Handled = true; }
        else if (e.Key == Key.F10) { StepOver(); e.Handled = true; }
        else if (e.Key == Key.F9 && _canvas.SelectedNodes.Count == 1) { ToggleBreakpoint(_canvas.SelectedNodes.First().Id); e.Handled = true; }
    }

    // ------------------------------------------------------------------ live debugging

    /// <summary>Toggles a breakpoint on an event-graph node.</summary>
    public void ToggleBreakpoint(string id)
    {
        if (!_breakpoints.Remove(id)) _breakpoints.Add(id);
        _session?.Debugger?.SetBreakpoint(id, _breakpoints.Contains(id));
        if (_fn == null)
        {
            _canvas.Breakpoints.Clear();
            foreach (var b in _breakpoints) _canvas.Breakpoints.Add(b);
        }
        _canvas.InvalidateVisual();
    }

    private void Attach(VisualScriptNode script)
    {
        _session = script;
        var dbg = script.EnableDebugging();
        foreach (var b in _breakpoints) dbg.SetBreakpoint(b);
        _lastNodes = (long[])dbg.NodeCounts.Clone();
        _lastLinks = (long[])dbg.LinkCounts.Clone();
        dbg.Paused += OnScriptPaused;
    }

    private void OnScriptPaused(VsDebugger d)
    {
        // Breakpoints hit inside the game's tick (UI thread in the editor): pause play mode after it returns.
        if (_sim == null && _ctx.PlayState == PlayState.Playing)
            Dispatcher.UIThread.Post(() => _ctx.SetPlayState(PlayState.Paused, _ctx.PlayGame));
    }

    private void ToggleSimulation()
    {
        if (_sim != null) StopSimulation();
        else StartSimulation();
    }

    /// <summary>Runs the graph in a sandbox scene (a moving "player" node in group <c>player</c>) with the debugger attached.</summary>
    public void StartSimulation()
    {
        StopSimulation();
        var comp = VsRuntime.Compile(_doc);
        if (comp.HasErrors) { _ctx.Host?.SetStatus("Fix the errors before simulating."); return; }
        var script = new VisualScriptNode(VsRuntime.Clone(_doc), _doc.Name) { Position = new Vector2(320, 180), Trace = [] };
        script.Printed += (_, text) => AppendOutput(text);
        var root = new Node2D("Sandbox");
        _simPlayer = new Node2D("Player") { Position = new Vector2(420, 180) };
        _simPlayer.AddToGroup("player");
        root.AddChild(_simPlayer);
        root.AddChild(script);
        _sim = new SceneTree(root);
        _simFrame = 0;
        Attach(script);
        _output.Children.Clear();
        AppendOutput("▶ simulating " + _doc.Name + " in a sandbox");
        _simTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(1000.0 / 60), DispatcherPriority.Render, (_, _) => SimTick());
        _simTimer.Start();
        UpdateDebugButtons();
    }

    private void SimTick()
    {
        if (_sim == null) return;
        const float dt = 1f / 60;
        var t = new GameTime(dt, _simFrame * (double)dt, _simFrame);
        float s = _simFrame * dt;
        if (_simPlayer != null) _simPlayer.Position = new Vector2(320 + MathF.Cos(s * 0.9f) * 140, 180 + MathF.Sin(s * 1.4f) * 90);
        try
        {
            _sim.FixedUpdate(t);
            _sim.Update(t);
        }
        catch (Exception ex)
        {
            AppendOutput("✖ " + ex.Message);
            StopSimulation();
            return;
        }
        _simFrame++;
    }

    private void StopSimulation()
    {
        _simTimer?.Stop();
        _simTimer = null;
        if (_sim != null) { _session = null; AppendOutput("■ stopped"); }
        _sim = null;
        _simPlayer = null;
        ClearLive();
        UpdateDebugButtons();
    }

    private void Continue()
    {
        if (_session?.Debugger is not { IsPaused: true } d) return;
        d.Continue();
        if (_sim == null && _ctx.PlayGame != null) _ctx.SetPlayState(PlayState.Playing, _ctx.PlayGame);
    }

    private void StepOver()
    {
        if (_session?.Debugger is not { IsPaused: true } d) return;
        d.StepOver();
        if (_sim == null && _ctx.PlayGame is PlayGame g) g.Step();
    }

    private void OnPlayState()
    {
        if (_ctx.PlayState == PlayState.Editing && _sim == null) { _session = null; ClearLive(); }
        UpdateDebugButtons();
    }

    private void TryAttachToPlayMode()
    {
        if (_sim != null || _session != null || _ctx.PlayGame is not PlayGame g || g.Tree == null) return;
        string? asset = _path != null && _ctx.Project is { } p ? p.ToAssetPath(_path) : null;
        var match = g.Tree.Root.FindChildren<VisualScriptNode>().FirstOrDefault(s =>
            (asset != null && s.GraphPath == asset) || (s.Document is { } d && d.Name == _doc.Name));
        if (match == null) return;
        Attach(match);
        match.Printed += (_, text) => Dispatcher.UIThread.Post(() => AppendOutput(text));
        AppendOutput("● attached to '" + match.Name + "' in play mode");
    }

    private void AppendOutput(string text)
    {
        _output.Children.Add(Style.MonoText(text, 11, text.StartsWith('✖') ? Style.Coral : text[0] is '▶' or '■' or '●' ? Style.Amber : Style.Text));
        while (_output.Children.Count > 200) _output.Children.RemoveAt(0);
        if (_output.Parent is ScrollViewer sv) sv.ScrollToEnd();
    }

    private void ClearLive()
    {
        _nodeHot.Clear();
        _linkHot.Clear();
        _shownPause = null;
        _canvas.PausedNode = null;
        foreach (var n in _canvas.Nodes) n.Highlighted = false;
        foreach (var l in _canvas.Links) l.Highlighted = false;
        _canvas.InvalidateVisual();
    }

    private void UpdateDebugButtons()
    {
        bool live = _session != null;
        bool paused = IsPaused;
        _simulate.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { Icons.Make(_sim != null ? Icons.Stop : Icons.Play, 12, Style.B(_sim != null ? Style.Coral : Style.Amber)), new TextBlock { Text = _sim != null ? "Stop" : "Simulate", FontSize = 12, VerticalAlignment = VerticalAlignment.Center } },
        };
        _continue.IsEnabled = paused;
        _step.IsEnabled = paused;
        _liveChip.Content = paused ? Style.Chip("PAUSED", Style.Cyan) : live ? Style.Chip(_sim != null ? "SIMULATING" : "LIVE", Style.Amber) : null;
    }

    private void PollDebugger()
    {
        if (_ctx.PlayState != PlayState.Editing) TryAttachToPlayMode();
        var dbg = _session?.Debugger;
        if (dbg == null) return;
        double now = _clock.Elapsed.TotalSeconds;
        var table = _session!.Program?.Table;
        if (table != null && _lastNodes.Length == dbg.NodeCounts.Length)
        {
            for (int pc = 0; pc < dbg.NodeCounts.Length; pc++)
                if (dbg.NodeCounts[pc] != _lastNodes[pc]) { _lastNodes[pc] = dbg.NodeCounts[pc]; _nodeHot[table.NodeIds[pc]] = now; }
            for (int l = 0; l < dbg.LinkCounts.Length; l++)
                if (dbg.LinkCounts[l] != _lastLinks[l]) { _lastLinks[l] = dbg.LinkCounts[l]; _linkHot[l] = now; }
        }
        if (_fn == null)
        {
            foreach (var n in _canvas.Nodes) n.Highlighted = _nodeHot.TryGetValue(n.Id, out var t) && now - t < 0.18;
            foreach (var gl in _canvas.Links)
                gl.Highlighted = gl.Tag is VsLinkDef ld && Graph.Links.IndexOf(ld) is var i && i >= 0 && _linkHot.TryGetValue(i, out var t) && now - t < 0.18;
            _canvas.PausedNode = dbg.IsPaused ? dbg.PausedNodeId : null;
            if (dbg.IsPaused && dbg.PausedNodeId is { } pid && _canvas.Nodes.FirstOrDefault(n => n.Id == pid) is { } pn) pn.Highlighted = true;
        }
        string? pause = dbg.IsPaused ? dbg.PausedNodeId : null;
        if (pause != _shownPause)
        {
            _shownPause = pause;
            RefreshInspector();
            UpdateDebugButtons();
        }
        _canvas.InvalidateVisual();
    }
}

/// <summary>Icon geometry used by the panel (24×24 boxes).</summary>
internal static class Icons
{
    public const string Play = "M7,4 L20,12 L7,20 Z";
    public const string Stop = "M6,6 H18 V18 H6 Z";
    public const string Step = "M5,4 L14,12 L5,20 Z M16,4 H19 V20 H16 Z";
    public const string Plus = "M12,5 V19 M5,12 H19";
    public const string Save = "M5,4 H16 L20,8 V20 H4 V4 Z M8,4 V9 H15 V4 M8,20 V14 H16 V20";
    public const string Undo = "M9,5 L4,10 L9,15 M4,10 H15 A5,5 0 0 1 15,20 H11";
    public const string Redo = "M15,5 L20,10 L15,15 M20,10 H9 A5,5 0 0 0 9,20 H13";
    public const string Trash = "M5,7 H19 M10,7 V4.5 H14 V7 M7,7 L8,20 H16 L17,7";
    public const string Frame = "M4,9 V4 H9 M15,4 H20 V9 M20,15 V20 H15 M9,20 H4 V15";
    public const string Comment = "M4,5 H20 V16 H11 L6,20 V16 H4 Z";
    public const string Group = "M3,7 V3 H7 M17,3 H21 V7 M21,17 V21 H17 M7,21 H3 V17 M8,8 H16 V16 H8 Z";
    public const string Graph = "M4,5 H10 V10 H4 Z M14,14 H20 V19 H14 Z M10,7.5 C14,7.5 12,16.5 14,16.5";
    public const string Function = "M14,4 C10,4 10,8 10,12 C10,16 10,20 6,20 M7,11 H14";

    public static Control Make(string data, double size = 16, IBrush? brush = null)
    {
        var p = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data), Width = 24, Height = 24, Stretch = Stretch.None, StrokeThickness = 1.7,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round, Stroke = brush ?? Style.B(Style.Muted),
        };
        return new Viewbox { Width = size, Height = size, Child = p, VerticalAlignment = VerticalAlignment.Center };
    }
}

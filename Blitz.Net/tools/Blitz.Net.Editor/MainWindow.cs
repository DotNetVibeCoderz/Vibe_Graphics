using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Blitz.Net.Diagnostics;
using Blitz.Net.Editor.App.Panels;
using Blitz.Net.Editor.App.Viewport;
using Blitz.Net.Editor.Nodes;
using Blitz.Net.Scene;
using Path = System.IO.Path;

namespace Blitz.Net.Editor.App;

/// <summary>Command-line options.</summary>
internal sealed record EditorOptions(string? Project, string? Screenshot, string Panel, string? Select, bool NoLayout)
{
    /// <summary>Screenshot extras: a panel to show, a tool to activate, dock sizes "L,R,B", a world rect "x,y,w,h" to frame,
    /// seconds of play mode before capture, and a plugin staging step.</summary>
    public string? ShowPanel { get; init; }
    public string? Tool { get; init; }
    public string? Sizes { get; init; }
    public string? FrameRect { get; init; }
    public double PlaySeconds { get; init; }
    public string? Stage { get; init; }

    public static EditorOptions Parse(string[] args)
    {
        string? Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        string? project = Arg("--project") ?? args.FirstOrDefault(a => !a.StartsWith("--") && Directory.Exists(a));
        return new EditorOptions(project, Arg("--screenshot"), Arg("--panel") ?? "main", Arg("--select"), args.Contains("--no-layout"))
        {
            ShowPanel = Arg("--show-panel"), Tool = Arg("--tool"), Sizes = Arg("--sizes"), FrameRect = Arg("--frame"), Stage = Arg("--stage"),
            PlaySeconds = double.TryParse(Arg("--play"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ps) ? ps : 0,
        };
    }
}

/// <summary>
/// The editor window: title bar with menus, command bar, the dock host with all panels, and the status bar.
/// Also implements <see cref="IEditorHost"/> and owns play mode, file commands and keyboard shortcuts.
/// </summary>
internal sealed class MainWindow : Window, IEditorHost
{
    private readonly EditorOptions _options;
    private readonly EditorContext _ctx = new();
    private readonly DockHost _dock;
    private readonly SceneViewport _viewport;
    private readonly GamePanel _game;
    private readonly ConsoleSink _sink = new();
    private readonly ScriptHost _scripts;
    private readonly HotReloadService _hot;
    private readonly Dictionary<string, ToggleButton> _toolButtons = [];
    private readonly TextBlock _status = Ui.T("Ready", 12, Ui.Muted);
    private readonly TextBlock _cursor = Ui.MonoText("", 11, Ui.Muted);
    private readonly TextBlock _zoom = Ui.MonoText("", 11, Ui.Muted);
    private readonly TextBlock _selInfo = Ui.T("", 12, Ui.Muted);
    private readonly TextBlock _docTitle = Ui.T("", 12.5, Ui.Text);
    private readonly Border _modePill = new() { CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 1, 8, 2), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _modeText = new() { FontFamily = Ui.Display, FontWeight = FontWeight.Bold, FontSize = 10.5, LetterSpacing = 1.2 };
    private readonly Border _statusBar = new() { Height = 26 };
    private readonly ToggleButton _snap = Ui.IconToggle(Icons.Magnet, "Snapping: grid position, 15° rotation, 0.1 scale");
    private readonly ComboBox _gridSize = new() { Width = 72, MinHeight = 26, FontFamily = Ui.Mono, FontSize = 11.5 };
    private readonly Button _play, _pause, _step, _stop, _undo, _redo;
    private readonly ToggleButton _watch;

    public MainWindow(EditorOptions options)
    {
        _options = options;
        EditorNodes.Register();
        NodeState.EnsureRegistered();
        Log.AddSink(_sink);
        Log.MinimumLevel = LogLevel.Info;
        _ctx.Host = this;
        EditorPlugins.Attach(_ctx);
        _scripts = new ScriptHost(_ctx);
        _hot = new HotReloadService(_ctx);

        Title = "Blitz.Net Editor";
        Icon = new WindowIcon(global::Avalonia.Platform.AssetLoader.Open(new Uri("avares://Blitz.Net.Editor/Assets/icon.ico")));
        Width = 1600; Height = 940; MinWidth = 1000; MinHeight = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Ui.B(Ui.Deep);
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 38;

        // Panels and tools -----------------------------------------------
        _viewport = new SceneViewport(_ctx);
        _game = new GamePanel(_ctx, Play);
        foreach (var t in new IEditorTool[] { new SelectTool(), new MoveTool(), new RotateTool(), new ScaleTool() }) EditorPlugins.Register(t);
        EditorPlugins.Register(new SceneTreePanelFactory());
        EditorPlugins.Register(new AssetBrowserPanelFactory());
        EditorPlugins.Register(new FixedPanel("viewport", "Scene", DockArea.Center, _viewport));
        EditorPlugins.Register(new GamePanelFactory(() => _game));
        EditorPlugins.Register(new InspectorPanelFactory());
        EditorPlugins.Register(new ConsolePanelFactory(_sink, _scripts));
        EditorPlugins.Register(new ProfilerPanelFactory());
        EditorPlugins.Register(new FrameDebuggerPanelFactory());
        Blitz.Net.Editor.Tools.EditorTools.Register(); // content editors: tiles, animation timeline, sprite frames, state machine, bones

        _dock = new DockHost(_ctx);
        foreach (var p in EditorPlugins.Panels) _dock.AddPanel(p);
        EditorPlugins.Changed += () =>
        {
            foreach (var p in EditorPlugins.Panels) _dock.AddPanel(p);
            RebuildToolButtons();
        };
        _dock.Show("viewport");
        _dock.Show("scene");
        _dock.Show("console");

        _play = Transport(Icons.Play, "Play (F5)", Play, Ui.Amber);
        _pause = Transport(Icons.Pause, "Pause (F6)", Pause, Ui.Text);
        _step = Transport(Icons.Step, "Step one frame (F7)", StepFrame, Ui.Text);
        _stop = Transport(Icons.Stop, "Stop (Shift+F5)", Stop, Ui.Coral);
        _undo = Ui.IconButton(Icons.Undo, "Undo (Ctrl+Z)", () => _ctx.Undo?.Undo());
        _redo = Ui.IconButton(Icons.Redo, "Redo (Ctrl+Y)", () => _ctx.Undo?.Redo());
        _watch = Ui.IconToggle(Icons.Flame, "Hot reload: run dotnet watch for the game project");
        _watch.IsCheckedChanged += (_, _) => { if (_watch.IsChecked == true) _hot.Start(); else _hot.Stop(); };
        _hot.StateChanged += () => _watch.IsChecked = _hot.IsWatching;
        _hot.DocumentChangedOnDisk += doc =>
        {
            if (doc == _ctx.Document) _viewport.ShowChangedOnDisk(doc.DisplayName + ".scene.json");
            Log.Warn($"{doc.DisplayName} changed on disk.", "editor");
        };

        Content = BuildLayout();

        // State wiring -----------------------------------------------------
        _viewport.ActiveToolChanged += t => { foreach (var (id, b) in _toolButtons) b.IsChecked = t?.Id == id; };
        _viewport.CursorMoved += w => _cursor.Text = $"x {w.X,7:0.0}  y {w.Y,7:0.0}";
        _viewport.CameraChanged += () => _zoom.Text = $"{_viewport.Camera.Zoom * 100:0}%";
        _ctx.Selection.Changed += UpdateSelectionInfo;
        _ctx.DocumentChanged += OnDocumentChanged;
        _ctx.PlayStateChanged += UpdatePlayState;
        _snap.IsChecked = true;
        _snap.IsCheckedChanged += (_, _) => _viewport.SnapEnabled = _snap.IsChecked == true;
        foreach (var s in new[] { 4, 8, 16, 32, 64 }) _gridSize.Items.Add(new ComboBoxItem { Content = s.ToString() });
        _gridSize.SelectedIndex = 2;
        _gridSize.SelectionChanged += (_, _) => { if (_gridSize.SelectedItem is ComboBoxItem { Content: string s }) _viewport.GridSize = float.Parse(s); };
        _viewport.ActivateTool("move");
        UpdatePlayState();
        OnDocumentChanged();

        AddHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_, e) => { if (e.Key == Key.Space) _viewport.SpaceHeld = false; }, RoutingStrategies.Tunnel);
        Opened += OnOpened;
        Closing += (_, _) => { if (_options.Screenshot == null && !_options.NoLayout) _dock.TrySaveTo(DockHost.DefaultLayoutPath); };
        Closed += (_, _) => { _hot.Dispose(); StopPlay(); };

        if (_options.Screenshot == null && !_options.NoLayout) _dock.TryLoadFrom(DockHost.DefaultLayoutPath);
        Profiler.Target = _ctx.ViewportGame;
    }

    private sealed class FixedPanel(string id, string title, DockArea dock, Control control) : IEditorPanel
    {
        public string Id => id;
        public string Title => title;
        public DockArea DefaultDock => dock;
        public Control CreateControl(EditorContext context) => control;
    }

    // ------------------------------------------------------------------ layout

    private Control BuildLayout()
    {
        var root = new DockPanel();
        var title = BuildTitleBar();
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);
        var bar = BuildCommandBar();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        BuildStatusBar();
        DockPanel.SetDock(_statusBar, Dock.Bottom);
        root.Children.Add(_statusBar);
        root.Children.Add(_dock);
        return root;
    }

    private Control BuildTitleBar()
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,150"), Height = 38, Background = Ui.B(Ui.Ink) };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Margin = new Thickness(14, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new global::Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(Icons.Bolt), Fill = Ui.B(Ui.Amber), Width = 11, Height = 18, Stretch = Stretch.Uniform });
        brand.Children.Add(new TextBlock { Text = "BLITZ.NET", FontFamily = Ui.Display, FontWeight = FontWeight.Bold, FontSize = 15, LetterSpacing = 1.4, Foreground = Ui.B(Ui.Text), VerticalAlignment = VerticalAlignment.Center });
        brand.Children.Add(new TextBlock { Text = "EDITOR", FontFamily = Ui.Display, FontWeight = FontWeight.SemiBold, FontSize = 11, LetterSpacing = 1.6, Foreground = Ui.B(Ui.Amber), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
        g.Children.Add(brand);
        var menu = BuildMenu();
        Grid.SetColumn(menu, 1);
        g.Children.Add(menu);
        _docTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _docTitle.IsHitTestVisible = false;
        Grid.SetColumn(_docTitle, 2);
        g.Children.Add(_docTitle);
        g.PointerPressed += (_, e) =>
        {
            if (e.Source == g || e.Source == _docTitle) BeginMoveDrag(e);
        };
        return new Border { Child = g, BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    private Menu BuildMenu()
    {
        var m = new Menu { VerticalAlignment = VerticalAlignment.Center };
        MenuItem Item(string header, Action a, string? gesture = null, Func<bool>? enabled = null)
        {
            var mi = new MenuItem { Header = header, InputGesture = gesture != null ? KeyGesture.Parse(gesture) : null };
            mi.Click += (_, _) => a();
            if (enabled != null) mi.AttachedToVisualTree += (_, _) => mi.IsEnabled = enabled();
            return mi;
        }
        MenuItem Top(string header, params object[] items)
        {
            var mi = new MenuItem { Header = header, FontSize = 12.5 };
            foreach (var i in items) mi.Items.Add(i);
            return mi;
        }
        m.Items.Add(Top("_File",
            Item("New scene", NewScene, "Ctrl+N"),
            Item("Open scene…", () => _ = OpenSceneDialog(), "Ctrl+O"),
            Item("Open project folder…", () => _ = OpenProjectDialog()),
            new Separator(),
            Item("Save", () => _ = Save(), "Ctrl+S"),
            Item("Save as…", () => _ = SaveAs(), "Ctrl+Shift+S"),
            Item("Reload scene from disk", ReloadFromDisk),
            Item("Close without saving", () => { if (_ctx.Document is { } d) _ctx.CloseDocument(d); }),
            new Separator(),
            Item("Exit", Close, "Alt+F4")));
        var addMenu = new MenuItem { Header = "Add node" };
        addMenu.SubmenuOpened += (_, _) =>
        {
            addMenu.Items.Clear();
            foreach (var t in EditorOps.AddableTypes()) addMenu.Items.Add(Item(t, () => AddNode(t)));
        };
        addMenu.Items.Add(new MenuItem { Header = "…" });
        m.Items.Add(Top("_Edit",
            Item("Undo", () => _ctx.Undo?.Undo(), "Ctrl+Z"),
            Item("Redo", () => _ctx.Undo?.Redo(), "Ctrl+Y"),
            new Separator(),
            Item("Duplicate", DuplicateSelection, "Ctrl+D"),
            Item("Delete", DeleteSelection, "Delete"),
            Item("Select all", SelectAll, "Ctrl+A"),
            Item("Frame selection", _viewport.FrameSelection, "F")));
        m.Items.Add(Top("_Node",
            addMenu,
            new Separator(),
            Item("Save branch as prefab…", () => { if (_ctx.Selection.Primary is { } n) SaveBranchAsPrefab(n); }),
            Item("Open prefab", () => { if (_ctx.Selection.Primary is SceneInstance si) OpenPrefab(si); }),
            Item("Apply to prefab", () => { if (_ctx.Selection.Primary is SceneInstance si) ApplyPrefab(si); }),
            Item("Revert instance", () => { if (_ctx.Selection.Primary is SceneInstance si && _ctx.Document is { } d) EditorOps.RevertInstance(d, si); })));
        var panels = new MenuItem { Header = "Panels" };
        panels.SubmenuOpened += (_, _) =>
        {
            panels.Items.Clear();
            foreach (var p in _dock.Panels.OrderBy(p => p.Panel.Title)) panels.Items.Add(Item(p.Panel.Title, () => _dock.Show(p.Panel.Id)));
        };
        panels.Items.Add(new MenuItem { Header = "…" });
        m.Items.Add(Top("_View",
            panels,
            Item("Reset layout", _dock.ResetLayout),
            new Separator(),
            Item("Select tool", () => _viewport.ActivateTool("select"), "Q"),
            Item("Move tool", () => _viewport.ActivateTool("move"), "W"),
            Item("Rotate tool", () => _viewport.ActivateTool("rotate"), "E"),
            Item("Scale tool", () => _viewport.ActivateTool("scale"), "R")));
        m.Items.Add(Top("_Run",
            Item("Play", Play, "F5"),
            Item("Pause", Pause, "F6"),
            Item("Step frame", StepFrame, "F7"),
            Item("Stop", Stop, "Shift+F5"),
            new Separator(),
            Item("Start dotnet watch", _hot.Start),
            Item("Stop dotnet watch", _hot.Stop)));
        m.Items.Add(Top("_Help",
            Item("Editor guide (docs/en/editor.md)", () => Log.Info("The editor guide is docs/en/editor.md (Bahasa Indonesia: docs/id/editor.md).", "editor")),
            Item("About Blitz.Net Editor", () => _ = new AboutDialog().ShowDialog(this))));
        return m;
    }

    private Button Transport(string icon, string tip, Action a, Color color)
    {
        var b = new Button { Content = Icons.Make(icon, 15, stroke: false, brush: Ui.B(color)), Width = 34, Height = 28, Padding = new Thickness(0), Background = Brushes.Transparent };
        ToolTip.SetTip(b, tip);
        b.Click += (_, _) => a();
        return b;
    }

    private Control BuildCommandBar()
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Height = 42, Background = Ui.B(Ui.Panel) };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center };
        _toolStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
        left.Children.Add(new Border { Child = _toolStrip, Background = Ui.B(Ui.Ink), CornerRadius = new CornerRadius(6), Padding = new Thickness(2) });
        RebuildToolButtons();
        left.Children.Add(Ui.Separator());
        left.Children.Add(_snap);
        var gridIcon = Icons.Make(Icons.Grid, 14, brush: Ui.B(Ui.Muted));
        gridIcon.Margin = new Thickness(6, 0, 4, 0);
        ToolTip.SetTip(gridIcon, "Grid size");
        left.Children.Add(gridIcon);
        left.Children.Add(_gridSize);
        left.Children.Add(Ui.Separator());
        var add = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { Icons.Make(Icons.Plus, 14), new TextBlock { Text = "Node", FontSize = 12 } } }, Padding = new Thickness(8, 3) };
        var addFlyout = new MenuFlyout();
        addFlyout.Opening += (_, _) =>
        {
            addFlyout.Items.Clear();
            foreach (var t in EditorOps.AddableTypes())
            {
                var mi = new MenuItem { Header = t, Icon = Icons.Make(SceneTreePanel.IconFor(t), 14, brush: Ui.B(SceneTreePanel.ColorFor(t))) };
                mi.Click += (_, _) => AddNode(t);
                addFlyout.Items.Add(mi);
            }
        };
        add.Flyout = addFlyout;
        ToolTip.SetTip(add, "Add a node under the selection");
        left.Children.Add(add);
        g.Children.Add(left);

        var transport = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        transport.Children.Add(_play); transport.Children.Add(_pause); transport.Children.Add(_step); transport.Children.Add(_stop);
        var tb = new Border { Child = transport, Background = Ui.B(Ui.Ink), CornerRadius = new CornerRadius(6), Padding = new Thickness(3), VerticalAlignment = VerticalAlignment.Center, BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(1) };
        Grid.SetColumn(tb, 1);
        g.Children.Add(tb);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(_undo);
        right.Children.Add(_redo);
        right.Children.Add(Ui.Separator());
        right.Children.Add(_watch);
        var about = Ui.IconButton(Icons.Bolt, "About Blitz.Net Editor", () => _ = new AboutDialog().ShowDialog(this), stroke: false);
        right.Children.Add(about);
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        return new Border { Child = g, BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(0, 0, 0, 1) };
    }

    private StackPanel _toolStrip = new();

    private void RebuildToolButtons()
    {
        _toolStrip.Children.Clear();
        _toolButtons.Clear();
        foreach (var t in EditorPlugins.Tools)
        {
            var b = new ToggleButton { Content = t.IconPath != null ? Icons.Make(t.IconPath, 16, stroke: t.Id is not ("select" or "move")) : new TextBlock { Text = t.Title[..1] } };
            b.Classes.Add("icon");
            ToolTip.SetTip(b, t.Shortcut != null ? $"{t.Title} ({t.Shortcut})" : t.Title);
            var id = t.Id;
            b.Click += (_, _) => { _viewport.ActivateTool(id); b.IsChecked = true; };
            b.IsChecked = _viewport.ActiveTool?.Id == id;
            _toolButtons[id] = b;
            _toolStrip.Children.Add(b);
        }
    }

    private void BuildStatusBar()
    {
        _modePill.Child = _modeText;
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto") };
        _modePill.Margin = new Thickness(8, 0, 10, 0);
        g.Children.Add(_modePill);
        Grid.SetColumn(_status, 1);
        g.Children.Add(_status);
        Control Cell(Control c, int col)
        {
            var b = new Border { Child = c, Padding = new Thickness(12, 0), BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(1, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch };
            c.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(b, col);
            g.Children.Add(b);
            return b;
        }
        Cell(_selInfo, 2);
        Cell(_cursor, 3);
        Cell(_zoom, 4);
        Cell(new TextBlock { Text = "Gravicode Studios", FontSize = 11, Foreground = Ui.B(Ui.Dim), VerticalAlignment = VerticalAlignment.Center }, 5);
        _statusBar.Child = g;
        _statusBar.BorderBrush = Ui.B(Ui.Line);
        _statusBar.BorderThickness = new Thickness(0, 1, 0, 0);
    }

    // ------------------------------------------------------------------ state

    private void UpdateSelectionInfo()
    {
        int n = _ctx.Selection.Count;
        _selInfo.Text = n == 0 ? "No selection" : n == 1 ? _ctx.Selection.Primary!.Name : $"{n} nodes selected";
    }

    private void OnDocumentChanged()
    {
        var doc = _ctx.Document;
        UpdateTitle();
        if (doc != null)
        {
            doc.DirtyChanged -= UpdateTitle;
            doc.DirtyChanged += UpdateTitle;
            doc.Undo.Changed -= UpdateUndo;
            doc.Undo.Changed += UpdateUndo;
        }
        UpdateUndo();
    }

    private void UpdateTitle()
    {
        var doc = _ctx.Document;
        string project = _ctx.Project?.Name ?? "No project";
        _docTitle.Text = doc == null ? project : $"{doc.DisplayName}{(doc.IsDirty ? " •" : "")}   —   {project}";
        Title = doc == null ? "Blitz.Net Editor" : $"{doc.DisplayName}{(doc.IsDirty ? "*" : "")} — Blitz.Net Editor";
    }

    private void UpdateUndo()
    {
        var u = _ctx.Undo;
        _undo.IsEnabled = u?.CanUndo == true;
        _redo.IsEnabled = u?.CanRedo == true;
        ToolTip.SetTip(_undo, u?.UndoName is { } un ? $"Undo {un} (Ctrl+Z)" : "Undo (Ctrl+Z)");
        ToolTip.SetTip(_redo, u?.RedoName is { } rn ? $"Redo {rn} (Ctrl+Y)" : "Redo (Ctrl+Y)");
    }

    private void UpdatePlayState()
    {
        var s = _ctx.PlayState;
        _play.IsEnabled = s != PlayState.Playing && _ctx.Document != null;
        _pause.IsEnabled = s == PlayState.Playing;
        _step.IsEnabled = s == PlayState.Paused;
        _stop.IsEnabled = s != PlayState.Editing;
        (string text, Color fg, Color bg) = s switch
        {
            PlayState.Playing => ("PLAYING", Ui.Ink, Ui.Amber),
            PlayState.Paused => ("PAUSED", Ui.Ink, Ui.Cyan),
            _ => ("EDIT", Ui.Text, Ui.PanelHi),
        };
        _modeText.Text = text;
        _modeText.Foreground = Ui.B(fg);
        _modePill.Background = Ui.B(bg);
        // The status bar itself turns amber while the game runs: impossible to forget you're in play mode.
        _statusBar.Background = s == PlayState.Playing ? Ui.B(Ui.Amber, 0.16) : s == PlayState.Paused ? Ui.B(Ui.Cyan, 0.12) : Ui.B(Ui.Ink);
    }

    public void SetStatus(string text) => _status.Text = text;

    public bool ShowPanel(string panelId) => _dock.Show(panelId);

    // ------------------------------------------------------------------ project and documents

    private async void OnOpened(object? sender, EventArgs e)
    {
        Log.Info("Blitz.Net Editor started. Made by Gravicode Studios, led by Kang Fadhil.", "editor");
        var project = _options.Project ?? FindSampleProject();
        if (project != null) OpenProject(project);
        if (_options.Screenshot == null) _scripts.WarmUp();
        else await ScreenshotMode.RunAsync(this, _options);
    }

    private static string? FindSampleProject()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "SampleProject");
        if (Directory.Exists(local)) return local;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "tools", "Blitz.Net.Editor", "SampleProject");
            if (Directory.Exists(p)) return p;
        }
        return null;
    }

    public void OpenProject(string folder)
    {
        try
        {
            var project = EditorProject.Open(folder);
            foreach (var d in _ctx.Documents.ToList()) _ctx.CloseDocument(d);
            _ctx.SetProject(project);
            Log.Info($"Opened project \"{project.Name}\" ({project.Root}).", "editor");
            if (project.Settings.MainScene is { } main && File.Exists(project.GetFullPath(main))) OpenScene(project.GetFullPath(main));
            UpdateTitle();
        }
        catch (Exception ex) { Log.Error($"Could not open project {folder}: {ex.Message}", "editor"); }
    }

    public void OpenScene(string path) => OpenDocument(path, prefab: false);

    private SceneDocument? OpenDocument(string path, bool prefab)
    {
        var full = Path.GetFullPath(path);
        var existing = _ctx.Documents.FirstOrDefault(d => d.FilePath != null && string.Equals(d.FilePath, full, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { _ctx.SetActiveDocument(existing); _dock.Show("viewport"); return existing; }
        try
        {
            var assets = _ctx.Project?.CreateAssetManager() ?? new Assets.AssetManager().AddDirectory(Path.GetDirectoryName(full)!);
            var doc = SceneDocument.Open(full, assets, _ctx.Project?.Root ?? Path.GetDirectoryName(full));
            doc.IsPrefab = prefab;
            _ctx.AddDocument(doc);
            _dock.Show("viewport");
            int count = doc.Root.FindChildren<Node>().Count() + 1;
            Log.Info($"Opened {(prefab ? "prefab" : "scene")} {Path.GetFileName(full)} ({count} nodes).", "editor");
            Dispatcher.UIThread.Post(() => _viewport.FrameSelection(), DispatcherPriority.Background);
            return doc;
        }
        catch (Exception ex)
        {
            Log.Error($"Could not open {Path.GetFileName(full)}: {ex.Message}", "editor");
            return null;
        }
    }

    private void NewScene()
    {
        var assets = _ctx.Project?.CreateAssetManager() ?? new Assets.AssetManager();
        var doc = SceneDocument.CreateNew(assets, "Scene");
        doc.AssetRoot = _ctx.Project?.Root;
        _ctx.AddDocument(doc);
        Log.Info("Created a new scene.", "editor");
    }

    private async Task OpenSceneDialog()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open scene", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Blitz scene") { Patterns = ["*.scene.json", "*.json"] }],
            SuggestedStartLocation = _ctx.Project != null ? await StorageProvider.TryGetFolderFromPathAsync(_ctx.Project.Root) : null,
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } p) OpenScene(p);
    }

    private async Task OpenProjectDialog()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open project folder" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } p) OpenProject(p);
    }

    public async Task Save()
    {
        if (_ctx.Document is not { } doc) return;
        if (doc.FilePath == null) { await SaveAs(); return; }
        try
        {
            doc.Save();
            Log.Info($"Saved {Path.GetFileName(doc.FilePath)}.", "editor");
            SetStatus($"Saved {Path.GetFileName(doc.FilePath)}");
            if (doc.ToAssetPath(doc.FilePath) is { } asset)
                foreach (var other in _ctx.Documents.Where(d => d != doc))
                    if (EditorOps.RefreshInstances(other, asset) > 0) Log.Info($"Refreshed instances of {asset} in {other.DisplayName}.", "editor");
        }
        catch (Exception ex) { Log.Error($"Save failed: {ex.Message}", "editor"); }
    }

    private async Task SaveAs()
    {
        if (_ctx.Document is not { } doc) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save scene as", SuggestedFileName = doc.DisplayName + ".scene.json", DefaultExtension = ".scene.json",
            SuggestedStartLocation = _ctx.Project != null ? await StorageProvider.TryGetFolderFromPathAsync(_ctx.Project.Root) : null,
        });
        if (file?.TryGetLocalPath() is not { } p) return;
        doc.Save(p);
        doc.AssetRoot ??= _ctx.Project?.Root;
        Log.Info($"Saved {Path.GetFileName(p)}.", "editor");
        _viewport.Context.SetActiveDocument(doc);
        UpdateTitle();
    }

    private void ReloadFromDisk()
    {
        if (_ctx.Document is not { FilePath: not null } doc) return;
        doc.ReloadFromDisk();
        Log.Info($"Reloaded {doc.DisplayName} from disk.", "editor");
    }

    // ------------------------------------------------------------------ edit commands

    private void AddNode(string type)
    {
        if (_ctx.Document is not { } doc) return;
        var parent = _ctx.Selection.Primary is { } p && p is not SceneInstance && EditorOps.OwningInstance(p) == null ? p : doc.Root;
        Vector2? at = parent == doc.Root ? _viewport.Snap(_viewport.Camera.Position) : null;
        try { _ctx.Selection.Set(EditorOps.AddNode(doc, parent, type, at)); }
        catch (Exception ex) { Log.Error($"Could not add {type}: {ex.Message}", "editor"); }
    }

    public void DeleteSelection()
    {
        if (_ctx.Document is not { } doc || _ctx.Selection.Count == 0) return;
        var nodes = _ctx.Selection.TopLevel().Where(n => EditorOps.OwningInstance(n) == null).ToList();
        _ctx.Selection.Clear();
        EditorOps.Delete(doc, nodes);
    }

    public void DuplicateSelection()
    {
        if (_ctx.Document is not { } doc || _ctx.Selection.Count == 0) return;
        var copies = EditorOps.Duplicate(doc, _ctx.Selection.TopLevel().Where(n => EditorOps.OwningInstance(n) == null));
        if (copies.Count > 0) _ctx.Selection.Set(copies);
    }

    private void SelectAll()
    {
        if (_ctx.SceneRoot is { } root) _ctx.Selection.Set(EditorOps.PickableNodes(root));
    }

    public void SaveBranchAsPrefab(Node node)
    {
        if (_ctx.Document is not { } doc || _ctx.Project is not { } project || node == doc.Root) return;
        string folder = Path.Combine(project.Root, "prefabs");
        string baseName = string.Concat(node.Name.Where(c => char.IsLetterOrDigit(c) || c is '_' or '-')).ToLowerInvariant();
        if (baseName.Length == 0) baseName = "prefab";
        string file = Path.Combine(folder, baseName + ".scene.json");
        for (int i = 2; File.Exists(file); i++) file = Path.Combine(folder, $"{baseName}{i}.scene.json");
        try
        {
            var si = EditorOps.SaveBranchAsPrefab(doc, node, file, project.ToAssetPath(file));
            _ctx.Selection.Set(si);
            Log.Info($"Saved branch {node.Name} as prefab {project.ToAssetPath(file)}.", "editor");
        }
        catch (Exception ex) { Log.Error($"Save as prefab failed: {ex.Message}", "editor"); }
    }

    public void OpenPrefab(SceneInstance si)
    {
        if (si.ScenePath == null || _ctx.Project is not { } p) return;
        OpenDocument(p.GetFullPath(si.ScenePath), prefab: true);
    }

    public void ApplyPrefab(SceneInstance si)
    {
        if (si.ScenePath == null || _ctx.Project is not { } p || _ctx.Document is not { } doc) return;
        EditorOps.ApplyToPrefab(doc, si, p.GetFullPath(si.ScenePath));
        Log.Info($"Applied {si.Name} to {si.ScenePath}.", "editor");
    }

    // ------------------------------------------------------------------ play mode

    public void Play()
    {
        if (_ctx.PlayState == PlayState.Paused) { _ctx.SetPlayState(PlayState.Playing, _ctx.PlayGame); return; }
        if (_ctx.PlayState != PlayState.Editing || _ctx.Document is not { } doc) return;
        var game = PlayGame.FromDocument(doc, _ctx.Project?.Settings);
        try { game.EnsureStarted(); }
        catch (Exception ex)
        {
            Log.Error($"The scene could not start: {ex.Message}", "play");
            game.Dispose();
            return;
        }
        game.Faulted += (_, ex) => Dispatcher.UIThread.Post(() =>
        {
            Log.Error($"Game code threw {ex.GetType().Name}: {ex.Message}. The game is paused; press Stop to return to editing.", "play");
            if (_ctx.PlayState == PlayState.Playing) _ctx.SetPlayState(PlayState.Paused, _ctx.PlayGame);
        });
        Profiler.Target = game;
        _ctx.SetPlayState(PlayState.Playing, game);
        _dock.Show("game");
        Log.Info($"Playing a copy of {doc.DisplayName} at {game.Width}×{game.Height}.", "play");
    }

    public void Pause()
    {
        if (_ctx.PlayState == PlayState.Playing) _ctx.SetPlayState(PlayState.Paused, _ctx.PlayGame);
    }

    public void StepFrame()
    {
        if (_ctx.PlayState != PlayState.Paused || _ctx.PlayGame is not PlayGame g) return;
        g.Step();
        _game.View.InvalidateVisual();
    }

    public void Stop()
    {
        if (_ctx.PlayState == PlayState.Editing) return;
        StopPlay();
        _dock.Show("viewport");
        Log.Info("Stopped. The edit state is unchanged.", "play");
    }

    private void StopPlay()
    {
        var game = _ctx.PlayGame;
        _ctx.SetPlayState(PlayState.Editing, null);
        Profiler.Target = _ctx.ViewportGame;
        game?.Dispose();
    }

    // ------------------------------------------------------------------ keyboard

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        var focused = FocusManager?.GetFocusedElement() as Visual;
        bool typing = focused is TextBox;
        bool inGame = _ctx.PlayState == PlayState.Playing && focused != null && (focused == _game.View || focused.FindAncestorOfType<GamePanel>() != null);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        bool handled = true;
        switch (e.Key)
        {
            case Key.F5 when shift: Stop(); break;
            case Key.F5: Play(); break;
            case Key.F6: Pause(); break;
            case Key.F7: StepFrame(); break;
            case Key.S when ctrl && shift: _ = SaveAs(); break;
            case Key.S when ctrl: _ = Save(); break;
            case Key.N when ctrl: NewScene(); break;
            case Key.O when ctrl: _ = OpenSceneDialog(); break;
            case Key.Z when ctrl && shift && !typing: _ctx.Undo?.Redo(); break;
            case Key.Z when ctrl && !typing: _ctx.Undo?.Undo(); break;
            case Key.Y when ctrl && !typing: _ctx.Undo?.Redo(); break;
            case Key.D when ctrl && !typing: DuplicateSelection(); break;
            case Key.A when ctrl && !typing && !inGame: SelectAll(); break;
            default: handled = false; break;
        }
        if (!handled && !typing && !inGame && !ctrl)
        {
            handled = true;
            switch (e.Key)
            {
                case Key.Delete: DeleteSelection(); break;
                case Key.F: _viewport.FrameSelection(); break;
                case Key.Space: _viewport.SpaceHeld = true; handled = focused == _viewport.View; break;
                case Key.Escape: _ctx.Selection.Clear(); break;
                default:
                    var tool = EditorPlugins.Tools.FirstOrDefault(t => t.Shortcut != null && string.Equals(t.Shortcut, e.Key.ToString(), StringComparison.OrdinalIgnoreCase));
                    if (tool != null) _viewport.ActivateTool(tool.Id); else handled = false;
                    break;
            }
        }
        if (handled) e.Handled = true;
    }

    // ------------------------------------------------------------------ hooks used by screenshot mode

    internal EditorContext Context => _ctx;
    internal DockHost Docks => _dock;
    internal SceneViewport SceneView => _viewport;
    internal ConsoleSink Sink => _sink;
}

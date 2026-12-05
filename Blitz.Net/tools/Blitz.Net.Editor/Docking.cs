using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Blitz.Net.Editor.App;

/// <summary>A registered panel and where it currently lives.</summary>
internal sealed class PanelEntry(IEditorPanel panel, DockArea area)
{
    public IEditorPanel Panel { get; } = panel;
    public DockArea Area { get; set; } = area;
    public Control? Content { get; set; }
}

/// <summary>
/// The editor's docking surface, written directly on a Grid with splitters (no docking library):
/// <code>
/// ┌──────┬────────────────────┬──────┐
/// │ Left │ Center (viewport)  │Right │
/// │      ├────────────────────┤      │
/// │      │ Bottom (console)   │      │
/// └──────┴────────────────────┴──────┘
/// </code>
/// Each area is a <see cref="DockPane"/> with a tab strip. Tabs move between areas by drag and drop or the tab's
/// context menu; side areas collapse to a rail and the bottom to its tab strip. <see cref="SaveLayout"/> and
/// <see cref="LoadLayout"/> persist all of it as JSON.
/// </summary>
internal sealed class DockHost : Grid
{
    public const string DragFormat = "blitz/panel";
    private const double RailSize = 30, HeaderSize = 31;

    private readonly EditorContext _context;
    private readonly Dictionary<string, PanelEntry> _panels = new(StringComparer.Ordinal);
    private readonly Dictionary<DockArea, DockPane> _panes = [];
    private readonly Grid _centerGrid = new() { RowDefinitions = new RowDefinitions("*,5,250") };
    private readonly GridSplitter _leftSplit, _rightSplit, _bottomSplit;
    private readonly HashSet<DockArea> _collapsed = [];
    private double _left = 290, _right = 350, _bottom = 250;

    public DockHost(EditorContext context)
    {
        _context = context;
        ColumnDefinitions = new ColumnDefinitions("290,5,*,5,350");
        Background = Ui.B(Ui.Deep);
        foreach (DockArea a in Enum.GetValues<DockArea>()) _panes[a] = new DockPane(this, a);

        _leftSplit = Splitter(GridResizeDirection.Columns);
        _rightSplit = Splitter(GridResizeDirection.Columns);
        _bottomSplit = Splitter(GridResizeDirection.Rows);

        SetColumn(_panes[DockArea.Left], 0); Children.Add(_panes[DockArea.Left]);
        SetColumn(_leftSplit, 1); Children.Add(_leftSplit);
        SetColumn(_centerGrid, 2); Children.Add(_centerGrid);
        SetColumn(_rightSplit, 3); Children.Add(_rightSplit);
        SetColumn(_panes[DockArea.Right], 4); Children.Add(_panes[DockArea.Right]);
        SetRow(_panes[DockArea.Center], 0); _centerGrid.Children.Add(_panes[DockArea.Center]);
        SetRow(_bottomSplit, 1); _centerGrid.Children.Add(_bottomSplit);
        SetRow(_panes[DockArea.Bottom], 2); _centerGrid.Children.Add(_panes[DockArea.Bottom]);
    }

    public EditorContext Context => _context;
    public IEnumerable<PanelEntry> Panels => _panels.Values;
    public IReadOnlyList<PanelEntry> PanelsIn(DockArea area) => _panels.Values.Where(p => p.Area == area).ToList();

    private static GridSplitter Splitter(GridResizeDirection dir) => new()
    {
        ResizeDirection = dir, Background = Ui.B(Ui.Deep),
        ResizeBehavior = GridResizeBehavior.PreviousAndNext,
    };

    // ------------------------------------------------------------------ panels

    public void AddPanel(IEditorPanel panel, DockArea? area = null)
    {
        if (_panels.ContainsKey(panel.Id)) return;
        var e = new PanelEntry(panel, area ?? panel.DefaultDock);
        _panels[panel.Id] = e;
        _panes[e.Area].Add(e);
        RefreshSizes();
    }

    public void Move(string id, DockArea area, bool activate = true)
    {
        if (!_panels.TryGetValue(id, out var e)) return;
        if (e.Area != area)
        {
            _panes[e.Area].Remove(e);
            e.Area = area;
            _panes[area].Add(e);
        }
        if (activate) { _collapsed.Remove(area); _panes[area].Activate(e); }
        RefreshSizes();
    }

    /// <summary>Brings a panel to front (expanding its area). Returns false if unknown.</summary>
    public bool Show(string id)
    {
        if (!_panels.TryGetValue(id, out var e)) return false;
        _collapsed.Remove(e.Area);
        _panes[e.Area].Activate(e);
        RefreshSizes();
        return true;
    }

    /// <summary>The control of a panel, creating it if needed.</summary>
    internal Control Materialize(PanelEntry e) => e.Content ??= e.Panel.CreateControl(_context);

    public bool IsCollapsed(DockArea area) => _collapsed.Contains(area);

    public void SetCollapsed(DockArea area, bool collapsed)
    {
        if (area == DockArea.Center) return;
        if (collapsed == _collapsed.Contains(area)) return;
        CaptureSizes();
        if (collapsed) _collapsed.Add(area); else _collapsed.Remove(area);
        RefreshSizes();
    }

    public void SetSizes(double left, double right, double bottom)
    {
        _left = left; _right = right; _bottom = bottom;
        RefreshSizes();
    }

    private void CaptureSizes()
    {
        if (!_collapsed.Contains(DockArea.Left) && ColumnDefinitions[0].ActualWidth > RailSize + 1) _left = ColumnDefinitions[0].ActualWidth;
        if (!_collapsed.Contains(DockArea.Right) && ColumnDefinitions[4].ActualWidth > RailSize + 1) _right = ColumnDefinitions[4].ActualWidth;
        if (!_collapsed.Contains(DockArea.Bottom) && _centerGrid.RowDefinitions[2].ActualHeight > HeaderSize + 1) _bottom = _centerGrid.RowDefinitions[2].ActualHeight;
    }

    private void RefreshSizes()
    {
        foreach (var (area, pane) in _panes) pane.SetCollapsed(_collapsed.Contains(area));
        bool leftEmpty = _panes[DockArea.Left].IsEmpty, rightEmpty = _panes[DockArea.Right].IsEmpty, bottomEmpty = _panes[DockArea.Bottom].IsEmpty;
        ColumnDefinitions[0].Width = new GridLength(leftEmpty ? 0 : _collapsed.Contains(DockArea.Left) ? RailSize : _left);
        ColumnDefinitions[4].Width = new GridLength(rightEmpty ? 0 : _collapsed.Contains(DockArea.Right) ? RailSize : _right);
        _centerGrid.RowDefinitions[2].Height = new GridLength(bottomEmpty ? 0 : _collapsed.Contains(DockArea.Bottom) ? HeaderSize : _bottom);
        _leftSplit.IsEnabled = !leftEmpty && !_collapsed.Contains(DockArea.Left);
        _rightSplit.IsEnabled = !rightEmpty && !_collapsed.Contains(DockArea.Right);
        _bottomSplit.IsEnabled = !bottomEmpty && !_collapsed.Contains(DockArea.Bottom);
        ColumnDefinitions[1].Width = new GridLength(leftEmpty ? 0 : 5);
        ColumnDefinitions[3].Width = new GridLength(rightEmpty ? 0 : 5);
        _centerGrid.RowDefinitions[1].Height = new GridLength(bottomEmpty ? 0 : 5);
    }

    // ------------------------------------------------------------------ persistence

    public static string DefaultLayoutPath =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Blitz.Net", "Editor", "layout.json");

    public string SaveLayout()
    {
        CaptureSizes();
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("version", 1);
            w.WriteNumber("left", Math.Round(_left));
            w.WriteNumber("right", Math.Round(_right));
            w.WriteNumber("bottom", Math.Round(_bottom));
            w.WriteStartObject("areas");
            foreach (var (area, pane) in _panes)
            {
                w.WriteStartObject(area.ToString());
                w.WriteStartArray("panels");
                foreach (var e in pane.Entries) w.WriteStringValue(e.Panel.Id);
                w.WriteEndArray();
                if (pane.Active != null) w.WriteString("active", pane.Active.Panel.Id);
                w.WriteBoolean("collapsed", _collapsed.Contains(area));
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Applies a saved layout. Unknown panel ids are ignored; panels missing from the file keep their default area.</summary>
    public void LoadLayout(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.TryGetProperty("left", out var v)) _left = Math.Max(120, v.GetDouble());
        if (r.TryGetProperty("right", out v)) _right = Math.Max(160, v.GetDouble());
        if (r.TryGetProperty("bottom", out v)) _bottom = Math.Max(80, v.GetDouble());
        _collapsed.Clear();
        if (r.TryGetProperty("areas", out var areas))
        {
            foreach (var a in areas.EnumerateObject())
            {
                if (!Enum.TryParse<DockArea>(a.Name, out var area)) continue;
                if (a.Value.TryGetProperty("panels", out var ids))
                    foreach (var id in ids.EnumerateArray())
                        if (id.GetString() is { } s && _panels.ContainsKey(s)) Move(s, area, activate: false);
                if (a.Value.TryGetProperty("active", out var act) && act.GetString() is { } aid && _panels.TryGetValue(aid, out var e) && e.Area == area)
                    _panes[area].Activate(e);
                if (a.Value.TryGetProperty("collapsed", out var c) && c.GetBoolean()) _collapsed.Add(area);
            }
        }
        RefreshSizes();
    }

    public void TrySaveTo(string path)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, SaveLayout());
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void TryLoadFrom(string path)
    {
        try { if (File.Exists(path)) LoadLayout(File.ReadAllText(path)); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _context.Log("Ignoring unreadable layout file: " + ex.Message, Diagnostics.LogLevel.Warning);
        }
    }

    /// <summary>Puts every panel back in its default area.</summary>
    public void ResetLayout()
    {
        foreach (var e in _panels.Values.ToList()) Move(e.Panel.Id, e.Panel.DefaultDock, activate: false);
        foreach (var pane in _panes.Values) pane.ActivateFirst();
        _collapsed.Clear();
        SetSizes(290, 350, 250);
    }
}

/// <summary>One dock area: a tab strip over a stack of panel contents (only the active one is visible).</summary>
internal sealed class DockPane : Border
{
    private readonly DockHost _host;
    private readonly List<PanelEntry> _entries = [];
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly StackPanel _rail = new() { Orientation = Orientation.Vertical, Spacing = 6, Margin = new Thickness(0, 8), IsVisible = false };
    private readonly Grid _content = new() { ClipToBounds = true };
    private readonly Button _collapse;
    private readonly DockPanel _header;
    private readonly Border _dropHint;
    private bool _collapsed;

    public DockPane(DockHost host, DockArea area)
    {
        _host = host;
        Area = area;
        Background = Ui.B(Ui.Panel);
        CornerRadius = new CornerRadius(area == DockArea.Center ? 0 : 0);
        ClipToBounds = true;

        _collapse = Ui.IconButton(CollapseIcon(false), "Collapse panel area", () => host.SetCollapsed(Area, !_collapsed));
        _collapse.Classes.Add("small");
        _collapse.IsVisible = area != DockArea.Center;
        _collapse.Margin = new Thickness(0, 0, 4, 0);
        _header = new DockPanel { Height = 31, Background = Ui.B(Ui.Ink), LastChildFill = true };
        DockPanel.SetDock(_collapse, Dock.Right);
        _header.Children.Add(_collapse);
        _header.Children.Add(new ScrollViewer
        {
            Content = _tabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(4, 0, 0, 0),
        });

        _dropHint = new Border
        {
            BorderBrush = Ui.B(Ui.Cyan), BorderThickness = new Thickness(2), Background = Ui.B(Ui.Cyan, 0.07),
            IsVisible = false, IsHitTestVisible = false,
        };

        var root = new DockPanel();
        var headerWrap = new Border { Child = _header, BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(0, 0, 0, 1) };
        DockPanel.SetDock(headerWrap, Dock.Top);
        root.Children.Add(headerWrap);
        root.Children.Add(_content);
        var layered = new Grid();
        layered.Children.Add(root);
        layered.Children.Add(_rail);
        layered.Children.Add(_dropHint);
        Child = layered;

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => _dropHint.IsVisible = false);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    public DockArea Area { get; }
    public IReadOnlyList<PanelEntry> Entries => _entries;
    public PanelEntry? Active { get; private set; }
    public bool IsEmpty => _entries.Count == 0;

    private string CollapseIcon(bool collapsed) => Area switch
    {
        DockArea.Left => collapsed ? Icons.ChevronRight : Icons.ChevronLeft,
        DockArea.Right => collapsed ? Icons.ChevronLeft : Icons.ChevronRight,
        _ => collapsed ? Icons.ChevronUp : Icons.ChevronDown,
    };

    public void Add(PanelEntry e)
    {
        _entries.Add(e);
        if (Active == null) Activate(e); else Rebuild();
    }

    public void Remove(PanelEntry e)
    {
        _entries.Remove(e);
        if (e.Content != null) _content.Children.Remove(e.Content);
        if (Active == e) { Active = null; ActivateFirst(); } else Rebuild();
    }

    public void ActivateFirst()
    {
        if (_entries.Count > 0) Activate(_entries[0]); else Rebuild();
    }

    public void Activate(PanelEntry e)
    {
        Active = e;
        var control = _host.Materialize(e);
        if (!_content.Children.Contains(control))
        {
            (control.Parent as Panel)?.Children.Remove(control);
            _content.Children.Add(control);
        }
        Rebuild();
    }

    public void SetCollapsed(bool collapsed)
    {
        _collapsed = collapsed;
        _collapse.Content = Icons.Make(CollapseIcon(collapsed), 14);
        bool rail = collapsed && Area is DockArea.Left or DockArea.Right;
        _rail.IsVisible = rail;
        ((DockPanel)((Grid)Child!).Children[0]).IsVisible = !rail;
        _content.IsVisible = !collapsed;
        Rebuild();
    }

    private void Rebuild()
    {
        foreach (var c in _content.Children) c.IsVisible = Active?.Content == c;
        _tabs.Children.Clear();
        _rail.Children.Clear();
        foreach (var e in _entries) _tabs.Children.Add(MakeTab(e, vertical: false));
        if (_collapsed && Area is DockArea.Left or DockArea.Right)
        {
            var expand = Ui.IconButton(CollapseIcon(true), "Expand", () => _host.SetCollapsed(Area, false));
            expand.Classes.Add("small");
            expand.HorizontalAlignment = HorizontalAlignment.Center;
            _rail.Children.Add(expand);
            foreach (var e in _entries) _rail.Children.Add(MakeTab(e, vertical: true));
        }
    }

    private Control MakeTab(PanelEntry e, bool vertical)
    {
        bool active = e == Active && !_collapsed;
        var label = Ui.Caption(e.Panel.Title, 11, active ? Ui.Text : Ui.Muted);
        var underline = new Border { Height = 2, Background = active ? Ui.B(Ui.Amber) : Brushes.Transparent, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Bottom };
        var inner = new Grid { Margin = new Thickness(10, 0) };
        inner.Children.Add(label);
        inner.Children.Add(underline);
        Control content = inner;
        if (vertical) content = new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = inner };
        var tab = new Border
        {
            Child = content, Height = vertical ? double.NaN : 31, Cursor = new Cursor(StandardCursorType.Hand),
            Background = Brushes.Transparent, Padding = vertical ? new Thickness(0, 6) : default,
        };
        ToolTip.SetTip(tab, $"{e.Panel.Title} — drag to another area, right-click for options");
        tab.PointerEntered += (_, _) => { if (e != Active) label.Foreground = Ui.B(Ui.Text); };
        tab.PointerExited += (_, _) => { if (e != Active || _collapsed) label.Foreground = Ui.B(e == Active && !_collapsed ? Ui.Text : Ui.Muted); };

        Point? pressAt = null;
        tab.PointerPressed += (_, args) =>
        {
            if (!args.GetCurrentPoint(tab).Properties.IsLeftButtonPressed) return;
            pressAt = args.GetPosition(tab);
            if (_collapsed) _host.SetCollapsed(Area, false);
            Activate(e);
        };
        tab.PointerReleased += (_, _) => pressAt = null;
        tab.PointerMoved += async (_, args) =>
        {
            if (pressAt is not { } start || !args.GetCurrentPoint(tab).Properties.IsLeftButtonPressed) return;
            var p = args.GetPosition(tab);
            if (Math.Abs(p.X - start.X) + Math.Abs(p.Y - start.Y) < 6) return;
            pressAt = null;
            var data = new DataObject();
            data.Set(DockHost.DragFormat, e.Panel.Id);
            await DragDrop.DoDragDrop(args, data, DragDropEffects.Move);
        };

        var menu = new ContextMenu();
        foreach (var area in Enum.GetValues<DockArea>())
        {
            var mi = new MenuItem { Header = $"Move to {area}", IsEnabled = area != Area };
            var target = area;
            mi.Click += (_, _) => _host.Move(e.Panel.Id, target);
            menu.Items.Add(mi);
        }
        if (Area != DockArea.Center)
        {
            menu.Items.Add(new Separator());
            var col = new MenuItem { Header = _collapsed ? "Expand area" : "Collapse area" };
            col.Click += (_, _) => _host.SetCollapsed(Area, !_collapsed);
            menu.Items.Add(col);
        }
        tab.ContextMenu = menu;
        return tab;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.Data.Contains(DockHost.DragFormat))
        {
            e.DragEffects = DragDropEffects.Move;
            _dropHint.IsVisible = true;
            e.Handled = true;
        }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        _dropHint.IsVisible = false;
        if (e.Data.Get(DockHost.DragFormat) is string id)
        {
            _host.Move(id, Area);
            e.Handled = true;
        }
    }
}

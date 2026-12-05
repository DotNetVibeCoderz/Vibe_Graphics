using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Blitz.Net.Editor.App.Viewport;

namespace Blitz.Net.Editor.App.Panels;

internal sealed class AssetBrowserPanelFactory : IEditorPanel
{
    public string Id => "assets";
    public string Title => "Assets";
    public DockArea DefaultDock => DockArea.Left;
    public Control CreateControl(EditorContext context) => new AssetBrowserPanel(context);
}

/// <summary>
/// Lists the project's PNGs (with thumbnails), scenes, atlases and audio, grouped by folder. Drag a PNG or scene
/// onto the viewport or the scene tree; double-click a scene to open it.
/// </summary>
internal sealed class AssetBrowserPanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly StackPanel _list = new() { Spacing = 4, Margin = new Thickness(8, 0, 8, 8) };
    private readonly TextBox _search = new() { Watermark = "Search assets" };
    private readonly Dictionary<string, (DateTime Stamp, Bitmap Bitmap)> _thumbs = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _debounce;

    public AssetBrowserPanel(EditorContext ctx)
    {
        _ctx = ctx;
        var refresh = Ui.IconButton(Icons.Reload, "Refresh", Refresh);
        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(8, 8, 8, 6) };
        _search.InnerLeftContent = new Border { Padding = new Thickness(6, 0, 0, 0), Child = Icons.Make(Icons.Search, 13, brush: Ui.B(Ui.Dim)) };
        bar.Children.Add(_search);
        Grid.SetColumn(refresh, 1);
        refresh.Margin = new Thickness(4, 0, 0, 0);
        bar.Children.Add(refresh);
        SetDock(bar, Dock.Top);
        Children.Add(bar);
        Children.Add(new ScrollViewer { Content = _list });
        _search.TextChanged += (_, _) => Refresh();
        ctx.ProjectChanged += OnProject;
        OnProject();
    }

    private void OnProject()
    {
        _watcher?.Dispose();
        _watcher = null;
        if (_ctx.Project is { } p)
        {
            _watcher = new FileSystemWatcher(p.Root) { IncludeSubdirectories = true, EnableRaisingEvents = true };
            FileSystemEventHandler h = (_, _) => Dispatcher.UIThread.Post(QueueRefresh);
            _watcher.Created += h; _watcher.Deleted += h; _watcher.Changed += h;
            _watcher.Renamed += (_, _) => Dispatcher.UIThread.Post(QueueRefresh);
        }
        Refresh();
    }

    private void QueueRefresh()
    {
        _debounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => { _debounce!.Stop(); Refresh(); });
        _debounce.Stop();
        _debounce.Start();
    }

    public void Refresh()
    {
        _list.Children.Clear();
        if (_ctx.Project is not { } project)
        {
            _list.Children.Add(new TextBlock { Text = "Open a project folder (File › Open project) to browse its assets.", TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Ui.Muted), Margin = new Thickness(4, 8) });
            return;
        }
        string q = _search.Text?.Trim() ?? "";
        var assets = project.EnumerateAssets().Where(a => a.Kind != AssetKind.Project && (q.Length == 0 || a.Path.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
        if (assets.Count == 0)
        {
            _list.Children.Add(new TextBlock { Text = q.Length > 0 ? $"Nothing matches \"{q}\"." : "No PNG, scene, atlas or audio files in this project yet.", TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Ui.Muted), Margin = new Thickness(4, 8) });
            return;
        }
        foreach (var group in assets.GroupBy(a => a.Folder))
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(2, 8, 0, 4) };
            header.Children.Add(Icons.Make(Icons.Folder, 13, brush: Ui.B(Ui.Dim)));
            header.Children.Add(Ui.Caption(group.Key.Length == 0 ? project.Name : group.Key, 10.5));
            header.Children.Add(Ui.T(group.Count().ToString(), 10.5, Ui.Dim, font: Ui.Mono));
            _list.Children.Add(header);
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var a in group) wrap.Children.Add(MakeTile(a));
            _list.Children.Add(wrap);
        }
    }

    private static (string Icon, Color Color, string Label) Style(AssetKind kind) => kind switch
    {
        AssetKind.Image => (Icons.Sprite, Color.Parse("#FF8A5B"), "PNG"),
        AssetKind.Scene => (Icons.Prefab, Ui.Cyan, "SCENE"),
        AssetKind.Atlas => (Icons.Atlas, Ui.Violet, "ATLAS"),
        AssetKind.Audio => (Icons.Audio, Color.Parse("#F2E36B"), "AUDIO"),
        _ => (Icons.NodeGeneric, Ui.Muted, "FILE"),
    };

    private Control MakeTile(AssetEntry a)
    {
        var (icon, color, label) = Style(a.Kind);
        Control preview;
        if (a.Kind == AssetKind.Image && Thumb(a.FullPath) is { } bmp)
        {
            var img = new Image { Source = bmp, Stretch = Stretch.Uniform, Width = 52, Height = 52 };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.None);
            preview = img;
        }
        else preview = Icons.Make(icon, 26, brush: Ui.B(color));

        var thumbBox = new Border
        {
            Width = 64, Height = 60, CornerRadius = new CornerRadius(5), Background = Ui.B(Ui.Deep),
            BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(1), Child = preview, ClipToBounds = true,
        };
        var kind = new Border
        {
            Background = Ui.B(color, 0.9), CornerRadius = new CornerRadius(0, 4, 0, 4), Padding = new Thickness(3, 0, 3, 1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = label, FontFamily = Ui.Display, FontWeight = FontWeight.Bold, FontSize = 7.5, Foreground = Ui.B(Ui.Ink) },
        };
        var thumbLayer = new Grid();
        thumbLayer.Children.Add(thumbBox);
        thumbLayer.Children.Add(kind);
        string display = a.Name.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase) ? a.Name[..^11] : a.Name;
        var name = new TextBlock
        {
            Text = display, FontSize = 10.5, Foreground = Ui.B(Ui.Text), TextTrimming = TextTrimming.CharacterEllipsis,
            HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 70, Margin = new Thickness(0, 4, 0, 0),
        };
        var stack = new StackPanel();
        stack.Children.Add(thumbLayer);
        stack.Children.Add(name);
        var tile = new Border { Child = stack, Padding = new Thickness(4), Margin = new Thickness(0, 0, 4, 4), CornerRadius = new CornerRadius(6), Width = 76, Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
        ToolTip.SetTip(tile, a.Path + (a.Kind is AssetKind.Image or AssetKind.Scene ? "\nDrag into the viewport to place it." : ""));
        tile.PointerEntered += (_, _) => tile.Background = Ui.B(Ui.PanelHi);
        tile.PointerExited += (_, _) => tile.Background = Brushes.Transparent;

        Point? press = null;
        tile.PointerPressed += (_, e) =>
        {
            if (e.ClickCount == 2 && a.Kind == AssetKind.Scene) { _ctx.Host?.OpenScene(a.FullPath); return; }
            if (e.GetCurrentPoint(tile).Properties.IsLeftButtonPressed) press = e.GetPosition(tile);
        };
        tile.PointerReleased += (_, _) => press = null;
        tile.PointerMoved += async (_, e) =>
        {
            if (press is not { } p0 || !e.GetCurrentPoint(tile).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(tile);
            if (Math.Abs(p.X - p0.X) + Math.Abs(p.Y - p0.Y) < 6) return;
            press = null;
            var data = new DataObject();
            data.Set(SceneViewport.AssetDragFormat, a.Path);
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Copy);
        };
        if (a.Kind == AssetKind.Scene)
        {
            var open = new MenuItem { Header = "Open" };
            open.Click += (_, _) => _ctx.Host?.OpenScene(a.FullPath);
            tile.ContextMenu = new ContextMenu { Items = { open } };
        }
        return tile;
    }

    private Bitmap? Thumb(string path)
    {
        try
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            if (_thumbs.TryGetValue(path, out var t) && t.Stamp == stamp) return t.Bitmap;
            using var fs = File.OpenRead(path);
            var bmp = new Bitmap(fs);
            _thumbs[path] = (stamp, bmp);
            return bmp;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }
}

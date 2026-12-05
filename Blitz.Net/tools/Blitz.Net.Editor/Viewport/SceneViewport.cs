using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Blitz.Net.Avalonia;
using Blitz.Net.Editor.Nodes;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;
using Color = Blitz.Net.Mathematics.Color;
using Rect = Blitz.Net.Mathematics.Rect;

namespace Blitz.Net.Editor.App.Viewport;

/// <summary>
/// The edit-mode renderer: a <see cref="Game"/> whose camera is the editor camera. It draws the grid, the edited
/// scene (drawn, never updated, so gameplay code does not run while editing) and the selection and tool overlays.
/// </summary>
internal sealed class ViewportGame : Game
{
    private readonly SceneViewport _owner;

    public ViewportGame(SceneViewport owner) : base(new GameSettings { Width = 960, Height = 600, ClearColor = new Color(17, 14, 38) })
    {
        _owner = owner;
        Camera.PixelSnap = false;
    }

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(Settings.ClearColor);
        Batch.Begin(Framebuffer);
        _owner.DrawGrid(Batch);
        Batch.End();
        if (_owner.Context.Document is { } doc)
        {
            var lighting = doc.Tree.Lighting;
            bool was = lighting?.Enabled ?? false;
            if (lighting != null) lighting.Enabled = was && _owner.PreviewLighting;
            doc.Tree.Draw(this, time);
            if (lighting != null) lighting.Enabled = was;
        }
        Batch.Begin(Framebuffer);
        _owner.DrawOverlay(Batch);
        Batch.End();
    }
}

/// <summary>
/// The scene viewport panel: document tabs, the <see cref="BlitzView"/> showing <see cref="ViewportGame"/>, camera
/// navigation (middle drag or space+drag to pan, wheel to zoom at the cursor), routing of pointer events to the
/// active <see cref="IEditorTool"/>, and asset drops (PNG → Sprite2D, scene → SceneInstance).
/// </summary>
internal sealed class SceneViewport : Grid, IEditorViewport
{
    public const string AssetDragFormat = "blitz/asset";
    private static readonly Color GridMinor = new(29, 25, 64), GridMajor = new(43, 38, 92);
    private static readonly Color AxisX = new(255, 107, 129, 150), AxisY = new(123, 216, 143, 150);
    private static readonly Color Amber = new(255, 196, 0), CyanC = new(94, 230, 208);

    private readonly BlitzView _view;
    private readonly ViewportGame _game;
    private readonly StackPanel _docTabs = new() { Orientation = Orientation.Horizontal, Spacing = 1 };
    private readonly Border _banner;
    private readonly TextBlock _bannerText = Ui.T("", 12, Ui.Text);
    private readonly Border _empty;
    private IEditorTool? _tool;
    private bool _panning;
    private Vector2 _panLast;
    private Vector2 _cursorScreen;

    public SceneViewport(EditorContext context)
    {
        Context = context;
        context.Viewport = this;
        RowDefinitions = new RowDefinitions("Auto,Auto,*");
        _game = new ViewportGame(this);
        context.ViewportGame = _game;
        _view = new BlitzView { Game = _game, ScaleMode = ScaleMode.Resize, PixelScale = 1, Focusable = true };

        // Document tabs ----------------------------------------------------
        var tabsBar = new Border
        {
            Background = Ui.B(Ui.Ink), Height = 30, BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new ScrollViewer { Content = _docTabs, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden },
        };
        SetRow(tabsBar, 0);
        Children.Add(tabsBar);

        // Reload banner ----------------------------------------------------
        var reload = new Button { Content = "Reload from disk", Margin = new Thickness(8, 0, 0, 0) };
        reload.Classes.Add("accent");
        reload.Click += (_, _) => { Context.Document?.ReloadFromDisk(); _banner!.IsVisible = false; };
        var keep = new Button { Content = "Keep my version", Margin = new Thickness(6, 0, 0, 0) };
        keep.Click += (_, _) => _banner!.IsVisible = false;
        var bannerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 6) };
        bannerRow.Children.Add(Icons.Make(Icons.Reload, 14, brush: Ui.B(Ui.Amber)));
        _bannerText.Margin = new Thickness(8, 0, 0, 0);
        bannerRow.Children.Add(_bannerText);
        bannerRow.Children.Add(reload);
        bannerRow.Children.Add(keep);
        _banner = new Border { Background = Ui.B(Ui.Amber, 0.12), BorderBrush = Ui.B(Ui.Amber, 0.5), BorderThickness = new Thickness(0, 0, 0, 1), Child = bannerRow, IsVisible = false };
        SetRow(_banner, 1);
        Children.Add(_banner);

        // View -------------------------------------------------------------
        var viewHost = new Grid();
        viewHost.Children.Add(_view);
        viewHost.Children.Add(BuildViewOptions());
        _empty = BuildEmptyState();
        viewHost.Children.Add(_empty);
        SetRow(viewHost, 2);
        Children.Add(viewHost);

        _view.PointerPressed += OnPressed;
        _view.PointerMoved += OnMoved;
        _view.PointerReleased += OnReleased;
        _view.PointerWheelChanged += OnWheel;
        DragDrop.SetAllowDrop(_view, true);
        _view.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        _view.AddHandler(DragDrop.DropEvent, OnDrop);

        context.DocumentChanged += () => { RebuildTabs(); UpdateEmpty(); };
        context.DocumentsChanged += RebuildTabs;
        UpdateEmpty();
    }

    public EditorContext Context { get; }
    public BlitzView View => _view;
    public Game Game => _game;
    public bool PreviewLighting { get; set; } = true;
    public bool SpaceHeld { get; set; }
    public Node2D? Hovered { get; private set; }

    /// <summary>Raised when the cursor's world position changes (status bar readout).</summary>
    public event Action<Vector2>? CursorMoved;
    public event Action? CameraChanged;

    // ------------------------------------------------------------------ IEditorViewport

    public Camera2D Camera => _game.Camera;
    public Vector2 Size => new(_game.Width, _game.Height);
    public Vector2 ScreenToWorld(Vector2 screen) => _game.Camera.ScreenToWorld(screen);
    public Vector2 WorldToScreen(Vector2 world) => _game.Camera.WorldToScreen(world);
    public IEditorTool? ActiveTool => _tool;
    public event Action<IEditorTool?>? ActiveToolChanged;
    public bool SnapEnabled { get; set; } = true;
    public float GridSize { get; set; } = 16;

    public bool ActivateTool(string id)
    {
        var tool = EditorPlugins.FindTool(id);
        if (tool == null) return false;
        if (tool == _tool) return true;
        _tool?.Deactivate(Context);
        _tool = tool;
        tool.Activate(Context);
        ActiveToolChanged?.Invoke(tool);
        return true;
    }

    public Vector2 Snap(Vector2 world) =>
        SnapEnabled && GridSize > 0 ? new Vector2(MathF.Round(world.X / GridSize) * GridSize, MathF.Round(world.Y / GridSize) * GridSize) : world;

    public void Frame(Rect bounds)
    {
        if (bounds.IsEmpty) bounds = bounds.Inflate(64);
        var size = Size;
        if (size.X < 2 || size.Y < 2) size = new Vector2(960, 600);
        float zoom = MathF.Min(size.X / bounds.Width, size.Y / bounds.Height) * 0.82f;
        Camera.Zoom = Math.Clamp(zoom, 0.05f, 32f);
        Camera.Position = bounds.Center;
        CameraChanged?.Invoke();
    }

    public Node? Pick(Vector2 world) => Context.SceneRoot is { } root ? EditorOps.Pick(root, world, 9 / Camera.Zoom) : null;

    /// <summary>Frames the selection, or the whole scene when nothing is selected.</summary>
    public void FrameSelection()
    {
        var nodes = Context.Selection.Count > 0 ? Context.Selection.Nodes.OfType<Node2D>().ToList()
            : Context.SceneRoot is { } r ? EditorOps.PickableNodes(r) : [];
        Rect? acc = null;
        foreach (var n in nodes)
        {
            var b = EditorOps.GetBounds(n) ?? Rect.FromCenter(n.GlobalPosition, new Vector2(48, 48));
            acc = acc is { } a ? Rect.Union(a, b) : b;
        }
        if (acc is { } bounds) Frame(bounds.Inflate(8));
        else if (Context.Project is { } p) Frame(new Rect(0, 0, p.Settings.Width, p.Settings.Height));
    }

    public void ShowChangedOnDisk(string fileName)
    {
        _bannerText.Text = $"{fileName} changed on disk.";
        _banner.IsVisible = true;
    }

    // ------------------------------------------------------------------ chrome

    private Control BuildViewOptions()
    {
        var lighting = Ui.IconToggle(Icons.Sun, "Preview lighting");
        lighting.IsChecked = true;
        lighting.IsCheckedChanged += (_, _) => PreviewLighting = lighting.IsChecked == true;
        var frame = Ui.IconButton(Icons.Frame, "Frame selection (F)", FrameSelection);
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        panel.Children.Add(lighting);
        panel.Children.Add(frame);
        return new Border
        {
            Child = panel, Background = Ui.B(Ui.Ink, 0.85), CornerRadius = new CornerRadius(6), Padding = new Thickness(3),
            BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10),
        };
    }

    private Border BuildEmptyState()
    {
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 8 };
        s.Children.Add(Icons.Make(Icons.Scene, 40, brush: Ui.B(Ui.Line)));
        s.Children.Add(new TextBlock { Text = "No scene open", FontFamily = Ui.Display, FontSize = 18, Foreground = Ui.B(Ui.Text), HorizontalAlignment = HorizontalAlignment.Center });
        s.Children.Add(new TextBlock { Text = "Open a scene from the asset browser, or create one with File › New scene (Ctrl+N).", Foreground = Ui.B(Ui.Muted), HorizontalAlignment = HorizontalAlignment.Center });
        return new Border { Background = Ui.B(Ui.Deep), Child = s };
    }

    private void UpdateEmpty() => _empty.IsVisible = Context.Document == null;

    private void RebuildTabs()
    {
        _docTabs.Children.Clear();
        foreach (var doc in Context.Documents)
        {
            bool active = doc == Context.Document;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(Icons.Make(doc.IsPrefab ? Icons.Prefab : Icons.Scene, 13, brush: Ui.B(doc.IsPrefab ? Ui.Cyan : active ? Ui.Amber : Ui.Muted)));
            row.Children.Add(Ui.T(doc.DisplayName, 12, active ? Ui.Text : Ui.Muted, active ? FontWeight.SemiBold : FontWeight.Normal));
            var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = Ui.B(Ui.Amber), IsVisible = doc.IsDirty, VerticalAlignment = VerticalAlignment.Center };
            doc.DirtyChanged += () => dot.IsVisible = doc.IsDirty;
            row.Children.Add(dot);
            var close = Ui.IconButton(Icons.Close, "Close", () => Context.Host?.SetStatus(CloseDocument(doc)));
            close.Classes.Add("small");
            row.Children.Add(close);
            var tab = new Border
            {
                Child = row, Padding = new Thickness(12, 0, 4, 0), Height = 30,
                Background = active ? Ui.B(Ui.Panel) : Brushes.Transparent,
                BorderBrush = active ? Ui.B(Ui.Amber) : Brushes.Transparent, BorderThickness = new Thickness(0, 2, 0, 0),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            tab.PointerPressed += (_, _) => Context.SetActiveDocument(doc);
            _docTabs.Children.Add(tab);
        }
    }

    private string CloseDocument(SceneDocument doc)
    {
        if (doc.IsDirty) return $"{doc.DisplayName} has unsaved changes. Save it (Ctrl+S) or use File › Close without saving.";
        Context.CloseDocument(doc);
        return $"Closed {doc.DisplayName}.";
    }

    // ------------------------------------------------------------------ drawing

    internal void DrawGrid(SpriteBatch b)
    {
        var cam = Camera;
        var view = cam.VisibleBounds;
        float spacing = Math.Max(1, GridSize);
        while (spacing * cam.Zoom < 7) spacing *= 2;
        int major = 8;
        float w = _game.Width, h = _game.Height;
        long i0 = (long)MathF.Floor(view.X / spacing), i1 = (long)MathF.Ceiling(view.Right / spacing);
        for (long i = i0; i <= i1; i++)
        {
            float sx = MathF.Round(WorldToScreen(new Vector2(i * spacing, 0)).X);
            b.FillRect(new Rect(sx, 0, 1, h), i % major == 0 ? GridMajor : GridMinor);
        }
        long j0 = (long)MathF.Floor(view.Y / spacing), j1 = (long)MathF.Ceiling(view.Bottom / spacing);
        for (long j = j0; j <= j1; j++)
        {
            float sy = MathF.Round(WorldToScreen(new Vector2(0, j * spacing)).Y);
            b.FillRect(new Rect(0, sy, w, 1), j % major == 0 ? GridMajor : GridMinor);
        }
        var o = WorldToScreen(Vector2.Zero);
        b.FillRect(new Rect(0, MathF.Round(o.Y), w, 1), AxisX);
        b.FillRect(new Rect(MathF.Round(o.X), 0, 1, h), AxisY);

        // The game's screen at the origin: what the default camera shows in play mode.
        if (Context.Project is { } p)
        {
            var a = WorldToScreen(Vector2.Zero);
            var c = WorldToScreen(new Vector2(p.Settings.Width, p.Settings.Height));
            b.DrawRect(new Rect(MathF.Round(a.X), MathF.Round(a.Y), MathF.Round(c.X - a.X), MathF.Round(c.Y - a.Y)), new Color(94, 230, 208, 90));
            b.DrawString($"{p.Settings.Width}x{p.Settings.Height}", new Vector2(MathF.Round(a.X) + 4, MathF.Round(a.Y) - 11), new Color(94, 230, 208, 150));
        }
    }

    internal void DrawOverlay(SpriteBatch b)
    {
        if (Context.SceneRoot is not { } root) return;
        // Gizmo icons for nodes that have no visible body.
        foreach (var n in root.FindChildren<Node2D>())
        {
            if (!n.IsVisibleInTree) continue;
            var p = WorldToScreen(n.GlobalPosition);
            if (n is LightNode2D light)
            {
                var c = light.Light.Color;
                var tint = new Color(c.R, c.G, c.B, (byte)200);
                b.FillCircle(p, 5, tint);
                b.DrawCircle(p, 8, new Color(255, 255, 255, 140), 1);
                for (int k = 0; k < 8; k++)
                {
                    float a = k * MathF.PI / 4;
                    var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
                    b.DrawLine(p + d * 10, p + d * 14, new Color(255, 255, 255, 140), 1.2f);
                }
                if (Context.Selection.Contains(n) && light.Light is Blitz.Net.Graphics.Lighting.PointLight2D pl) b.DrawCircle(p, pl.Radius * Camera.Zoom, new Color(255, 196, 0, 110), 1);
            }
            else if (n is CameraFollow2D cam && Context.Project is { } proj)
            {
                var half = new Vector2(proj.Settings.Width, proj.Settings.Height) * 0.5f / MathF.Max(0.01f, cam.Zoom);
                var a = WorldToScreen(n.GlobalPosition - half);
                var c = WorldToScreen(n.GlobalPosition + half);
                b.DrawRect(Rect.FromMinMax(a, c), new Color(181, 140, 255, 140));
                b.DrawString("camera", a + new Vector2(3, 3), new Color(181, 140, 255, 200));
            }
        }

        if (Hovered is { } hov && !Context.Selection.Contains(hov) && EditorOps.GetBounds(hov) is { } hb)
            b.DrawRect(ToScreen(hb), new Color(156, 151, 196, 140));

        foreach (var node in Context.Selection.Nodes)
        {
            if (node is not Node2D n || node == root) continue;
            bool prefab = n is SceneInstance;
            var color = prefab ? CyanC : Amber;
            var bounds = EditorOps.GetBounds(n);
            if (bounds is { } wb)
            {
                var r = ToScreen(wb).Inflate(2);
                b.DrawRect(r, color.WithAlpha((byte)80));
                Brackets(b, r, color);
                if (node == Context.Selection.Primary)
                {
                    string tag = prefab ? "prefab " + n.Name : n.Name;
                    var size = BitmapFont.Default.MeasureString(tag);
                    var at = new Vector2(MathF.Round(r.X), MathF.Round(r.Y) - size.Y - 6);
                    b.FillRect(new Rect(at.X, at.Y, size.X + 8, size.Y + 4), new Color(16, 13, 36, 220));
                    b.DrawString(tag, at + new Vector2(4, 2), color);
                }
            }
            else
            {
                var p = WorldToScreen(n.GlobalPosition);
                b.FillQuad(p + new Vector2(0, -6), p + new Vector2(6, 0), p + new Vector2(0, 6), p + new Vector2(-6, 0), color.WithAlpha((byte)200));
            }
        }
        _tool?.DrawOverlay(Context, b);
    }

    private Rect ToScreen(Rect world)
    {
        var a = WorldToScreen(world.Position);
        var c = WorldToScreen(new Vector2(world.Right, world.Bottom));
        return Rect.FromMinMax(Vector2.Min(a, c), Vector2.Max(a, c));
    }

    /// <summary>HUD-style corner brackets: the selection look.</summary>
    private static void Brackets(SpriteBatch b, Rect r, Color c)
    {
        float len = MathF.Min(10, MathF.Min(r.Width, r.Height) / 2);
        float x0 = MathF.Round(r.X), y0 = MathF.Round(r.Y), x1 = MathF.Round(r.Right), y1 = MathF.Round(r.Bottom);
        b.FillRect(new Rect(x0, y0, len, 2), c); b.FillRect(new Rect(x0, y0, 2, len), c);
        b.FillRect(new Rect(x1 - len, y0, len, 2), c); b.FillRect(new Rect(x1 - 2, y0, 2, len), c);
        b.FillRect(new Rect(x0, y1 - 2, len, 2), c); b.FillRect(new Rect(x0, y1 - len, 2, len), c);
        b.FillRect(new Rect(x1 - len, y1 - 2, len, 2), c); b.FillRect(new Rect(x1 - 2, y1 - len, 2, len), c);
    }

    // ------------------------------------------------------------------ input

    private static ToolModifiers Mods(KeyModifiers k) =>
        (k.HasFlag(KeyModifiers.Shift) ? ToolModifiers.Shift : 0) | (k.HasFlag(KeyModifiers.Control) ? ToolModifiers.Control : 0) | (k.HasFlag(KeyModifiers.Alt) ? ToolModifiers.Alt : 0);

    private ToolPointer MakePointer(PointerEventArgs e, ToolButton button, int clicks = 1)
    {
        var s = _view.ToFramebuffer(e.GetPosition(_view));
        return new ToolPointer(s, ScreenToWorld(s), button, Mods(e.KeyModifiers), clicks);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        _view.Focus();
        var props = e.GetCurrentPoint(_view).Properties;
        if (props.IsMiddleButtonPressed || (props.IsLeftButtonPressed && SpaceHeld))
        {
            _panning = true;
            _panLast = _view.ToFramebuffer(e.GetPosition(_view));
            e.Pointer.Capture(_view);
            e.Handled = true;
            return;
        }
        if (Context.Document == null || _tool == null) return;
        var button = props.IsLeftButtonPressed ? ToolButton.Left : props.IsRightButtonPressed ? ToolButton.Right : ToolButton.None;
        if (_tool.OnPointerPressed(Context, MakePointer(e, button, e.ClickCount)))
        {
            e.Pointer.Capture(_view);
            e.Handled = true;
        }
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        var s = _view.ToFramebuffer(e.GetPosition(_view));
        _cursorScreen = s;
        if (_panning)
        {
            Camera.Position -= (s - _panLast) / Camera.Zoom;
            _panLast = s;
            CameraChanged?.Invoke();
            return;
        }
        var world = ScreenToWorld(s);
        CursorMoved?.Invoke(world);
        if (Context.Document == null) return;
        _tool?.OnPointerMoved(Context, MakePointer(e, ToolButton.None));
        Hovered = Pick(world) as Node2D;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_panning) { _panning = false; e.Pointer.Capture(null); return; }
        if (Context.Document == null) return;
        var b = e.InitialPressMouseButton == MouseButton.Left ? ToolButton.Left : e.InitialPressMouseButton == MouseButton.Right ? ToolButton.Right : ToolButton.None;
        _tool?.OnPointerReleased(Context, MakePointer(e, b));
        e.Pointer.Capture(null);
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        var s = _view.ToFramebuffer(e.GetPosition(_view));
        var before = ScreenToWorld(s);
        float factor = MathF.Pow(1.15f, (float)e.Delta.Y);
        Camera.Zoom = Math.Clamp(Camera.Zoom * factor, 0.05f, 32f);
        var after = ScreenToWorld(s);
        Camera.Position += before - after;
        CameraChanged?.Invoke();
        e.Handled = true;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.Data.Get(AssetDragFormat) is string path && Context.Document != null &&
            (path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".scene.json", StringComparison.OrdinalIgnoreCase)))
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else e.DragEffects = DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.Data.Get(AssetDragFormat) is not string path || Context.Document is not { } doc) return;
        var world = Snap(ScreenToWorld(_view.ToFramebuffer(e.GetPosition(_view))));
        try
        {
            Node created = path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                ? EditorOps.AddSprite(doc, doc.Root, path, world)
                : EditorOps.AddInstance(doc, doc.Root, path, world);
            Context.Selection.Set(created);
            Context.Log($"Added {created.Name} from {path}.");
        }
        catch (Exception ex)
        {
            Context.Log($"Could not add {path}: {ex.Message}", Diagnostics.LogLevel.Error);
        }
        e.Handled = true;
    }
}

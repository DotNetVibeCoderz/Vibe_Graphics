using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Blitz.Net.Editor.Tools.Ui;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;
using Color = Avalonia.Media.Color;

namespace Blitz.Net.Editor.Tools.Tilemap;

/// <summary>The dockable Tile Palette panel ("tilemap.palette").</summary>
public sealed class TilePalettePanel(TileEditorState state) : IEditorPanel
{
    public const string PanelId = "tilemap.palette";
    public string Id => PanelId;
    public string Title => "Tiles";
    public DockArea DefaultDock => DockArea.Right;
    public Control CreateControl(EditorContext context) => new TilePaletteView(context, state);
}

/// <summary>
/// Tile palette UI: tile map layers (visibility, lock, opacity), brushes, the tile set with click-and-drag stamp
/// selection, autotile terrains, and the flags and custom properties of the selected tile. Every change is undoable.
/// </summary>
internal sealed class TilePaletteView : DockPanel
{
    private static readonly (TileBrush Brush, string Icon, string Tip)[] Brushes =
    [
        (TileBrush.Pencil, Icons.Pencil, "Pencil: paint the stamp"),
        (TileBrush.Rectangle, Icons.Rect, "Rectangle fill (drag)"),
        (TileBrush.Line, Icons.Line, "Line (drag)"),
        (TileBrush.Fill, Icons.Bucket, "Flood fill"),
        (TileBrush.Terrain, Icons.Terrain, "Autotile terrain: paints through the active terrain's rules"),
        (TileBrush.Eraser, Icons.Eraser, "Eraser (right button erases with any brush)"),
        (TileBrush.Picker, Icons.Picker, "Picker (or Ctrl+click with any brush)"),
    ];

    private readonly EditorContext _ctx;
    private readonly TileEditorState _state;
    private readonly StackPanel _body = new();
    private readonly PaletteCanvas _palette;
    private readonly Dictionary<TileBrush, ToggleButton> _brushButtons = [];
    private bool _applying, _rebuildQueued;
    private TileMapNode? _node;

    public TilePaletteView(EditorContext ctx, TileEditorState state)
    {
        _ctx = ctx;
        _state = state;
        _palette = new PaletteCanvas(state);
        Background = Style.B(Style.Panel);
        Children.Add(new ScrollViewer { Content = _body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        ctx.Selection.Changed += QueueRebuild;
        ctx.DocumentChanged += QueueRebuild;
        ctx.SceneChanged += c => { if (!_applying && (c.Kind != SceneChangeKind.Properties || c.Node is TileMapNode || c.Node == null)) QueueRebuild(); };
        state.Changed += () =>
        {
            foreach (var (b, t) in _brushButtons) t.IsChecked = b == state.Brush;
            _palette.InvalidateVisual();
            QueueRebuild();
        };
        Rebuild();
    }

    private void QueueRebuild()
    {
        if (_rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.UIThread.Post(() => { _rebuildQueued = false; Rebuild(); }, DispatcherPriority.Background);
    }

    private void Rebuild()
    {
        _body.Children.Clear();
        _brushButtons.Clear();
        _node = TileEditorState.Target(_ctx);
        _body.Children.Add(Layers());
        if (_node == null)
        {
            _body.Children.Add(Style.EmptyState(Icons.Tiles, "No tile map selected", "Select a TileMapNode (in the layer list above or the scene tree) to paint it. Press T for the tile brush."));
            return;
        }
        _body.Children.Add(Header(_node));
        _body.Children.Add(BrushBar());
        _palette.Node = _node;
        _palette.Margin = new Thickness(12, 4, 12, 4);
        if (_palette.Parent is Panel old) old.Children.Remove(_palette);
        _body.Children.Add(new StackPanel { Children = { Style.Section("Palette", Style.MonoText($"{_node.Map.TileSet.Count} tiles · {_node.Map.TileWidth}×{_node.Map.TileHeight}", 10.5, Style.Dim)), _palette } });
        _body.Children.Add(Terrains(_node));
        _body.Children.Add(TileProperties(_node));
    }

    // ------------------------------------------------------------------ sections

    private Control Header(TileMapNode node)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(12, 10, 12, 2) };
        var icon = new Border
        {
            Width = 30, Height = 30, CornerRadius = new CornerRadius(6), Background = Style.B(Style.Green, 0.14), BorderBrush = Style.B(Style.Green, 0.45),
            BorderThickness = new Thickness(1), Child = Icons.Make(Icons.Tiles, 16, brush: Style.B(Style.Green)),
        };
        g.Children.Add(icon);
        var text = new StackPanel { Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Style.T(node.Name, 13.5, Style.Text, FontWeight.SemiBold));
        text.Children.Add(Style.MonoText(node.TileSetPath ?? "(no tile set)", 10.5, Style.Cyan));
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        var tool = Style.LabelButton(Icons.Pencil, "Paint", () => _ctx.Viewport?.ActivateTool(TilemapTool.ToolId), "Activate the tile brush (T)");
        if (_ctx.Viewport?.ActiveTool?.Id == TilemapTool.ToolId) tool.Classes.Add("accent");
        Grid.SetColumn(tool, 2);
        g.Children.Add(tool);
        return g;
    }

    private Control BrushBar()
    {
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
        foreach (var (brush, icon, tip) in Brushes)
        {
            var t = Style.IconToggle(icon, tip);
            t.IsChecked = brush == _state.Brush;
            var b = brush;
            t.Click += (_, _) =>
            {
                _state.Brush = b;
                t.IsChecked = true;
                if (_ctx.Viewport?.ActiveTool?.Id != TilemapTool.ToolId) _ctx.Viewport?.ActivateTool(TilemapTool.ToolId);
            };
            _brushButtons[brush] = t;
            strip.Children.Add(t);
        }
        var box = new Border { Child = strip, Background = Style.B(Style.Ink), CornerRadius = new CornerRadius(6), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left };
        var s = new StackPanel { Margin = new Thickness(12, 6, 12, 0), Spacing = 5 };
        s.Children.Add(box);
        var stamp = _state.Stamp;
        s.Children.Add(Style.T(stamp.Width * stamp.Height > 1 ? $"Stamp {stamp.Width}×{stamp.Height} from tile {stamp.Ids[0]}" : $"Tile {_state.SelectedTile} · drag in the palette for a multi-tile stamp", 11, Style.Muted));
        return s;
    }

    private Control Layers()
    {
        var s = new StackPanel();
        s.Children.Add(Style.Section("Layers"));
        var layers = _ctx.SceneRoot?.FindChildren<TileMapNode>().ToList() ?? [];
        if (layers.Count == 0)
        {
            s.Children.Add(new TextBlock { Text = "This scene has no tile map. Add a TileMapNode from + Node.", Foreground = Style.B(Style.Dim), Margin = new Thickness(12, 2, 12, 6), TextWrapping = TextWrapping.Wrap, FontSize = 11.5 });
            return s;
        }
        foreach (var layer in layers) s.Children.Add(LayerRow(layer));
        return s;
    }

    private Control LayerRow(TileMapNode layer)
    {
        bool active = layer == _node;
        bool locked = layer.Meta.ContainsKey(EditorOps.LockedMeta);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,64,Auto,Auto"), Height = 28 };
        g.Children.Add(new Border { Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = Style.B(active ? Style.Amber : Style.Green, active ? 1 : 0.5), Margin = new Thickness(0, 0, 8, 0) });
        var name = Style.T(layer.Name, 12.5, layer.Visible ? Style.Text : Style.Dim, active ? FontWeight.SemiBold : FontWeight.Normal);
        Grid.SetColumn(name, 1);
        g.Children.Add(name);
        long merge = Random.Shared.NextInt64(1, long.MaxValue);
        var opacity = new OpacityBar(layer.Modulate.A / 255.0, v =>
        {
            if (_ctx.Document is not { } doc) return;
            var c = layer.Modulate.WithAlpha((float)v);
            Apply(() => EditorOps.SetProperty(doc, layer, "modulate", $"\"{c}\"", merge));
        });
        ToolTip.SetTip(opacity, "Layer opacity (drag)");
        Grid.SetColumn(opacity, 2);
        g.Children.Add(opacity);
        var eye = Style.IconButton(layer.Visible ? Icons.Eye : Icons.EyeOff, layer.Visible ? "Hide layer" : "Show layer", () =>
        {
            if (_ctx.Document is { } doc) EditorOps.ToggleVisible(doc, layer);
        });
        eye.Classes.Add("small");
        Grid.SetColumn(eye, 3);
        g.Children.Add(eye);
        var lk = Style.IconButton(locked ? Icons.Lock : Icons.Unlock, locked ? "Unlock layer" : "Lock layer (no painting or picking)", () =>
        {
            if (_ctx.Document is { } doc) EditorOps.ToggleLocked(doc, layer);
        });
        lk.Classes.Add("small");
        if (locked) lk.Foreground = Style.B(Style.Amber);
        Grid.SetColumn(lk, 4);
        g.Children.Add(lk);
        var row = new Border
        {
            Child = g, Padding = new Thickness(12, 0, 8, 0), Background = active ? Style.B(Style.PanelHi) : Avalonia.Media.Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        row.PointerPressed += (_, e) => { if (e.Source is not OpacityBar) _ctx.Selection.Set(layer); };
        return row;
    }

    private Control Terrains(TileMapNode node)
    {
        var s = new StackPanel();
        var modes = Style.Combo(Enum.GetNames<AutoTileMode>(), nameof(AutoTileMode.Edges16), 128);
        var add = Style.LabelButton(Icons.Plus, "From tile", () =>
        {
            var mode = Enum.Parse<AutoTileMode>((string)modes.SelectedItem!);
            ushort first = _state.SelectedTile == 0 ? (ushort)1 : _state.SelectedTile;
            EditKey(node, "terrains", "[]", n => n.Terrains.Add(new TileTerrain($"Terrain {n.Terrains.Count + 1}", mode, first)), "Add terrain");
        }, "Add a terrain whose variants start at the selected tile, laid out in mask order");
        s.Children.Add(Style.Section("Autotile terrains"));
        if (node.Terrains.Count == 0)
            s.Children.Add(new TextBlock { Text = "No terrains. Select the first variant tile, pick a rule and add one: Edges16 and WangCorners16 use 16 tiles in mask order, Blob47 uses 47.", Foreground = Style.B(Style.Dim), Margin = new Thickness(12, 0, 12, 4), TextWrapping = TextWrapping.Wrap, FontSize = 11.5 });
        for (int i = 0; i < node.Terrains.Count; i++)
        {
            int index = i;
            var t = node.Terrains[i];
            bool active = index == Math.Clamp(_state.TerrainIndex, 0, node.Terrains.Count - 1);
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), Height = 30 };
            g.Children.Add(new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(2), BorderBrush = Style.B(active ? Style.Amber : Style.Muted), Background = active ? Style.B(Style.Amber) : null, Margin = new Thickness(0, 0, 8, 0) });
            var name = Style.Box(t.Name);
            name.Margin = new Thickness(0, 2);
            name.LostFocus += (_, _) =>
            {
                if (name.Text is { Length: > 0 } nn && nn != t.Name)
                    EditKey(node, "terrains", "[]", n => n.Terrains[index] = n.Terrains[index] with { Name = nn.Trim() }, "Rename terrain");
            };
            Grid.SetColumn(name, 1);
            g.Children.Add(name);
            var chip = Style.Chip(t.Mode.ToString().ToUpperInvariant(), Style.Cyan);
            chip.Margin = new Thickness(6, 0);
            Grid.SetColumn(chip, 2);
            g.Children.Add(chip);
            var first = Style.MonoText($"#{t.FirstTileId}", 11, Style.Muted);
            Grid.SetColumn(first, 3);
            g.Children.Add(first);
            var del = Style.IconButton(Icons.Trash, "Delete terrain", () => EditKey(node, "terrains", "[]", n => n.Terrains.RemoveAt(index), "Delete terrain"));
            del.Classes.Add("small");
            del.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(del, 4);
            g.Children.Add(del);
            var row = new Border { Child = g, Padding = new Thickness(12, 0, 8, 0), Background = active ? Style.B(Style.PanelHi) : Avalonia.Media.Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand) };
            row.PointerPressed += (_, e) => { if (e.Source is not TextBox) { _state.TerrainIndex = index; _state.Brush = TileBrush.Terrain; } };
            s.Children.Add(row);
        }
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(12, 6, 12, 2) };
        bar.Children.Add(modes);
        bar.Children.Add(add);
        s.Children.Add(bar);
        return s;
    }

    private Control TileProperties(TileMapNode node)
    {
        var s = new StackPanel();
        ushort id = _state.SelectedTile;
        var def = node.Map.TileSet.Get(id);
        s.Children.Add(Style.Section(def == null ? "Tile" : $"Tile {id}"));
        if (def == null)
        {
            s.Children.Add(new TextBlock { Text = "Pick a tile in the palette to edit its flags and properties.", Foreground = Style.B(Style.Dim), Margin = new Thickness(12, 0), FontSize = 11.5 });
            return s;
        }
        var flags = new WrapPanel { Margin = new Thickness(12, 2, 12, 4) };
        foreach (var f in new[] { TileFlags.Solid, TileFlags.OneWay, TileFlags.Opaque, TileFlags.Hazard, TileFlags.Climbable })
        {
            bool on = (def.Flags & f) != 0;
            var color = f switch { TileFlags.Solid => Style.Sky, TileFlags.OneWay => Style.Green, TileFlags.Opaque => Style.Violet, TileFlags.Hazard => Style.Coral, _ => Style.Amber };
            var t = new ToggleButton
            {
                IsChecked = on, Padding = new Thickness(9, 2), MinHeight = 24, Margin = new Thickness(0, 0, 5, 5), FontSize = 11.5,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), Background = Style.B(color, on ? 1 : 0.35) }, new TextBlock { Text = f.ToString() } } },
            };
            var flag = f;
            t.Click += (_, _) => EditKey(node, "tileDefs", "{}", n =>
            {
                var d = n.Map.TileSet[id];
                var nf = d.Flags ^ flag;
                n.Map.TileSet.SetFlags(id, nf);
            }, $"Set tile {id} {flag}");
            flags.Children.Add(t);
        }
        s.Children.Add(flags);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("104,*"), Margin = new Thickness(12, 0, 12, 4) };
        grid.Children.Add(Style.T("Nav cost", 12, Style.Muted));
        var nav = Style.Box(def.NavCost.ToString(System.Globalization.CultureInfo.InvariantCulture), 70, mono: true);
        nav.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(nav, "Pathfinding cost (0 = blocked, 1 = normal)");
        void CommitNav()
        {
            if (byte.TryParse(nav.Text, out var v) && v != def.NavCost) EditKey(node, "tileDefs", "{}", n => n.Map.TileSet[id].NavCost = v, $"Set tile {id} nav cost");
        }
        nav.LostFocus += (_, _) => CommitNav();
        nav.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitNav(); };
        Grid.SetColumn(nav, 1);
        grid.Children.Add(nav);
        s.Children.Add(grid);

        s.Children.Add(new TextBlock { Text = "Custom properties", Foreground = Style.B(Style.Muted), FontSize = 12, Margin = new Thickness(12, 4, 12, 2) });
        foreach (var (k, v) in (def.Properties ?? []).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("104,*,Auto"), Margin = new Thickness(12, 1, 8, 1) };
            row.Children.Add(Style.MonoText(k, 11.5, Style.Text));
            var val = Style.Box(v, mono: true);
            string key = k;
            val.LostFocus += (_, _) =>
            {
                if (val.Text != v) EditKey(node, "tileDefs", "{}", n => (n.Map.TileSet[id].Properties ??= new(StringComparer.Ordinal))[key] = val.Text ?? "", $"Set tile {id} {key}");
            };
            Grid.SetColumn(val, 1);
            row.Children.Add(val);
            var del = Style.IconButton(Icons.Close, "Remove property", () => EditKey(node, "tileDefs", "{}", n => n.Map.TileSet[id].Properties?.Remove(key), $"Remove tile {id} {key}"));
            del.Classes.Add("small");
            Grid.SetColumn(del, 2);
            row.Children.Add(del);
            s.Children.Add(row);
        }
        var addRow = new Grid { ColumnDefinitions = new ColumnDefinitions("104,*,Auto"), Margin = new Thickness(12, 4, 8, 8) };
        var newKey = Style.Box("", mono: true);
        newKey.Watermark = "key";
        newKey.Margin = new Thickness(0, 0, 4, 0);
        var newVal = Style.Box("", mono: true);
        newVal.Watermark = "value";
        Grid.SetColumn(newVal, 1);
        var addBtn = Style.IconButton(Icons.Plus, "Add property", () =>
        {
            if (string.IsNullOrWhiteSpace(newKey.Text)) return;
            string key = newKey.Text.Trim(), value = newVal.Text ?? "";
            EditKey(node, "tileDefs", "{}", n => (n.Map.TileSet[id].Properties ??= new(StringComparer.Ordinal))[key] = value, $"Add tile {id} {key}");
        });
        addBtn.Classes.Add("small");
        Grid.SetColumn(addBtn, 2);
        addRow.Children.Add(newKey);
        addRow.Children.Add(newVal);
        addRow.Children.Add(addBtn);
        s.Children.Add(addRow);
        return s;
    }

    // ------------------------------------------------------------------ edits

    private void Apply(Action a)
    {
        _applying = true;
        try { a(); }
        finally { _applying = false; }
    }

    /// <summary>Mutates the node, then records the change of one serialized key as an undoable <see cref="SetPropertyCommand"/>.</summary>
    private void EditKey(TileMapNode node, string key, string emptyJson, Action<TileMapNode> mutate, string name)
    {
        if (_ctx.Document is not { } doc) return;
        string before = TileEditCommands.Get(node, key, emptyJson);
        mutate(node);
        string after = TileEditCommands.Get(node, key, emptyJson);
        if (before == after) return;
        doc.Undo.Execute(new SetPropertyCommand(doc, node, key, before, after));
        _ = name;
    }
}

/// <summary>Helpers shared by the palette and tests.</summary>
public static class TileEditCommands
{
    /// <summary>The raw JSON of one saved key of <paramref name="node"/>, or <paramref name="emptyJson"/> when the node omits it.</summary>
    public static string Get(Node node, string key, string emptyJson)
    {
        var props = NodeState.SavePropsObject(node);
        return props.TryGetPropertyValue(key, out var v) && v != null ? v.ToJsonString() : emptyJson;
    }
}

/// <summary>The tile set drawn at an integer zoom with a grid; click picks a tile, drag picks a rectangular stamp.</summary>
internal sealed class PaletteCanvas : Control
{
    private readonly TileEditorState _state;
    private WriteableBitmap? _bitmap;
    private Graphics.Texture2D? _source;
    private int _sourceVersion = -1;
    private (int X, int Y)? _dragStart, _hover;
    private (int X, int Y) _dragEnd;

    public PaletteCanvas(TileEditorState state) { _state = state; ClipToBounds = true; Cursor = new Cursor(StandardCursorType.Hand); }

    public TileMapNode? Node { get; set; }

    private Graphics.Texture2D? Texture => Node?.Map.TileSet.Count > 0 ? Node.Map.TileSet[1].Region.Texture : null;
    private int Columns => Texture is { } t ? Math.Max(1, t.Width / Node!.Map.TileWidth) : 1;
    private int Rows => Texture is { } t ? Math.Max(1, t.Height / Node!.Map.TileHeight) : 1;

    private double Scale()
    {
        if (Texture is not { } t) return 1;
        double w = Math.Max(120, Bounds.Width > 0 ? Bounds.Width : 300);
        return Math.Clamp(Math.Floor(w / t.Width), 1, 4);
    }

    protected override Size MeasureOverride(Size available)
    {
        if (Texture is not { } t) return new Size(0, 60);
        double w = double.IsInfinity(available.Width) ? 300 : available.Width;
        double s = Math.Clamp(Math.Floor(w / t.Width), 1, 4);
        return new Size(w, t.Height * s + 2);
    }

    public override void Render(DrawingContext ctx)
    {
        if (Texture is not { } tex || Node == null)
        {
            ctx.DrawText(Style.Format("The layer has no tile set texture. Set \"Tile set\" in the inspector.", 11.5, Style.Dim), new Point(0, 8));
            return;
        }
        if (_bitmap == null || _source != tex || _sourceVersion != tex.Version)
        {
            _bitmap = Style.ToBitmap(tex);
            _source = tex;
            _sourceVersion = tex.Version;
        }
        double s = Scale();
        var r = new Rect(0, 0, tex.Width * s, tex.Height * s);
        Style.Checker(ctx, r, 8);
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            ctx.DrawImage(_bitmap, new Rect(0, 0, tex.Width, tex.Height), r);
        double tw = Node.Map.TileWidth * s, th = Node.Map.TileHeight * s;
        var gridPen = new Pen(Style.B(Style.Deep, 0.55), 1);
        for (int x = 0; x <= Columns; x++) ctx.DrawLine(gridPen, new Point(Math.Round(x * tw) + 0.5, 0), new Point(Math.Round(x * tw) + 0.5, r.Height));
        for (int y = 0; y <= Rows; y++) ctx.DrawLine(gridPen, new Point(0, Math.Round(y * th) + 0.5), new Point(r.Width, Math.Round(y * th) + 0.5));

        // Terrain members: a small green tick in the corner.
        if (Node.Terrains.Count > 0)
        {
            var terrain = Node.Terrains[Math.Clamp(_state.TerrainIndex, 0, Node.Terrains.Count - 1)];
            foreach (var id in terrain.CreateAutoTiler().Members)
            {
                int i = id - 1;
                var c = new Rect(i % Columns * tw, i / Columns * th, tw, th);
                ctx.FillRectangle(Style.B(Style.Green, _state.Brush == TileBrush.Terrain ? 0.22 : 0.0), c);
                ctx.FillRectangle(Style.B(Style.Green), new Rect(c.Right - 6, c.Y + 2, 4, 4));
            }
        }

        if (_hover is { } h && _dragStart == null)
            ctx.DrawRectangle(null, new Pen(Style.B(Style.Text, 0.6), 1), new Rect(h.X * tw, h.Y * th, tw, th));
        // Selection (or the drag in progress).
        (int X, int Y, int W, int H) sel;
        if (_dragStart is { } d) sel = (Math.Min(d.X, _dragEnd.X), Math.Min(d.Y, _dragEnd.Y), Math.Abs(d.X - _dragEnd.X) + 1, Math.Abs(d.Y - _dragEnd.Y) + 1);
        else
        {
            int first = _state.SelectedTile - 1;
            sel = first < 0 ? (-1, -1, 0, 0) : (first % Columns, first / Columns, _state.Stamp.Width, _state.Stamp.Height);
        }
        if (sel.W > 0)
        {
            var sr = new Rect(sel.X * tw, sel.Y * th, sel.W * tw, sel.H * th);
            ctx.DrawRectangle(Style.B(Style.Amber, 0.12), new Pen(Style.B(Style.Amber), 2), sr.Deflate(1));
        }
    }

    private (int X, int Y) CellAt(Point p)
    {
        double s = Scale();
        return (Math.Clamp((int)(p.X / (Node!.Map.TileWidth * s)), 0, Columns - 1), Math.Clamp((int)(p.Y / (Node.Map.TileHeight * s)), 0, Rows - 1));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (Texture == null) return;
        _dragStart = _dragEnd = CellAt(e.GetPosition(this));
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (Texture == null) return;
        var c = CellAt(e.GetPosition(this));
        if (_dragStart != null) _dragEnd = c; else _hover = c;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e) { _hover = null; InvalidateVisual(); }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_dragStart is not { } d) return;
        e.Pointer.Capture(null);
        _dragStart = null;
        int x0 = Math.Min(d.X, _dragEnd.X), y0 = Math.Min(d.Y, _dragEnd.Y);
        var stamp = TileStamp.FromPalette(Columns, x0, y0, Math.Abs(d.X - _dragEnd.X) + 1, Math.Abs(d.Y - _dragEnd.Y) + 1);
        if (_state.Brush is TileBrush.Picker or TileBrush.Eraser) _state.Brush = TileBrush.Pencil;
        _state.Stamp = stamp;
        InvalidateVisual();
    }
}

/// <summary>A compact drag-to-set percentage bar (layer opacity).</summary>
internal sealed class OpacityBar : Control
{
    private double _value;
    private readonly Action<double> _changed;

    public OpacityBar(double value, Action<double> changed)
    {
        _value = Math.Clamp(value, 0, 1); _changed = changed;
        Height = 18; Margin = new Thickness(6, 0); VerticalAlignment = VerticalAlignment.Center;
        Cursor = new Cursor(StandardCursorType.SizeWestEast);
    }

    public override void Render(DrawingContext ctx)
    {
        var r = new Rect(Bounds.Size);
        ctx.DrawRectangle(Style.B(Style.Field), new Pen(Style.B(Style.Line), 1), r, 3, 3);
        ctx.DrawRectangle(Style.B(Style.Green, 0.35), null, new Rect(1, 1, Math.Max(0, (r.Width - 2) * _value), r.Height - 2), 2, 2);
        var t = Style.Format($"{_value * 100:0}%", 10, Style.Text, Style.MonoFace);
        ctx.DrawText(t, new Point((r.Width - t.Width) / 2, (r.Height - t.Height) / 2));
    }

    private void Set(PointerEventArgs e)
    {
        double v = Math.Round(Math.Clamp(e.GetPosition(this).X / Math.Max(1, Bounds.Width), 0, 1) * 20) / 20;
        if (v == _value) return;
        _value = v;
        InvalidateVisual();
        _changed(v);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e) { e.Pointer.Capture(this); Set(e); e.Handled = true; }
    protected override void OnPointerMoved(PointerEventArgs e) { if (e.Pointer.Captured == this) Set(e); }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) => e.Pointer.Capture(null);
}

internal static class VisualExtensions
{
    public static T? FindAncestorOfType<T>(this Visual v) where T : class
    {
        for (var p = v.GetVisualParentSafe(); p != null; p = p.GetVisualParentSafe())
            if (p is T t) return t;
        return null;
    }

    private static Visual? GetVisualParentSafe(this Visual v) => Avalonia.VisualTree.VisualExtensions.GetVisualParent(v);
}

using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Blitz.Net.Animation;
using Blitz.Net.Editor.Tools.Tilemap;
using Blitz.Net.Editor.Tools.Ui;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;
using Rect = Avalonia.Rect;
using Point = Avalonia.Point;
using Size = Avalonia.Size;

namespace Blitz.Net.Editor.Tools.Animation;

/// <summary>Editable copy of an <see cref="AnimatedSprite2D"/>'s animations, written back as its <c>"animations"</c> JSON.</summary>
public sealed class SpriteFramesModel
{
    public sealed class Anim
    {
        public string Name = "anim";
        public LoopMode Loop = LoopMode.Loop;
        public List<RectI> Frames = [];
        public List<float> Durations = [];
        public Dictionary<int, string> Events = [];
    }

    public List<Anim> Animations { get; } = [];

    public static SpriteFramesModel From(AnimatedSprite2D sprite)
    {
        var m = new SpriteFramesModel();
        foreach (var a in sprite.Animator.Library.Values)
            m.Animations.Add(new Anim
            {
                Name = a.Name, Loop = a.Loop, Frames = a.Frames.Select(f => f.Source).ToList(), Durations = a.Durations.ToList(),
                Events = new Dictionary<int, string>(a.Events),
            });
        return m;
    }

    public Anim? Get(string? name) => Animations.FirstOrDefault(a => a.Name == name);

    public string UniqueName(string stem)
    {
        if (Get(stem) == null) return stem;
        for (int i = 2; ; i++) if (Get(stem + i) == null) return stem + i;
    }

    /// <summary>The <c>"animations"</c> JSON (same format as <see cref="AnimatedSprite2D"/> writes). Animations without frames are dropped.</summary>
    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new System.Text.Json.Utf8JsonWriter(ms))
        {
            w.WriteStartArray();
            foreach (var a in Animations.Where(a => a.Frames.Count > 0))
            {
                w.WriteStartObject();
                w.WriteString("name", a.Name);
                w.WriteString("loop", a.Loop.ToString());
                w.WriteStartArray("frames");
                foreach (var f in a.Frames) { w.WriteStartArray(); w.WriteNumberValue(f.X); w.WriteNumberValue(f.Y); w.WriteNumberValue(f.Width); w.WriteNumberValue(f.Height); w.WriteEndArray(); }
                w.WriteEndArray();
                if (a.Durations.All(d => d == a.Durations[0])) w.WriteNumber("fps", MathF.Round(1f / a.Durations[0], 4));
                else { w.WriteStartArray("durations"); foreach (var d in a.Durations) w.WriteNumberValue(d); w.WriteEndArray(); }
                if (a.Events.Count > 0)
                {
                    w.WriteStartObject("events");
                    foreach (var (k, v) in a.Events.Where(e => e.Key < a.Frames.Count).OrderBy(e => e.Key)) w.WriteString(k.ToString(System.Globalization.CultureInfo.InvariantCulture), v);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>Applies this model to <paramref name="sprite"/> as one undo step.</summary>
    public bool Commit(SceneDocument doc, AnimatedSprite2D sprite, string name)
    {
        string before = TileEditCommands.Get(sprite, "animations", "[]"), after = ToJson();
        if (before == after) return false;
        doc.Undo.Execute(new SetPropertyCommand(doc, sprite, "animations", before, after));
        return true;
    }
}

/// <summary>The dockable Sprite Frames editor ("animation.frames").</summary>
public sealed class SpriteFramesPanel : IEditorPanel
{
    public const string PanelId = "animation.frames";
    public string Id => PanelId;
    public string Title => "Sprite Frames";
    public DockArea DefaultDock => DockArea.Bottom;
    public Control CreateControl(EditorContext context) => new SpriteFramesView(context);
}

/// <summary>Frame strip editor for <see cref="AnimatedSprite2D"/>: animations, frames picked from the sheet grid, per-frame durations and events.</summary>
internal sealed class SpriteFramesView : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly ComboBox _anims = new() { MinWidth = 120, MinHeight = 26, FontSize = 12 };
    private readonly ComboBox _loop = Style.Combo(Enum.GetNames<LoopMode>(), null, 96);
    private readonly TextBox _fps = Style.Box("", 52, mono: true);
    private readonly TextBlock _title = Style.T("", 12.5, Style.Text, FontWeight.SemiBold);
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 10) };
    private readonly StackPanel _frameProps = new();
    private readonly SheetPicker _sheet;
    private readonly Button _play;
    private readonly DispatcherTimer _timer;
    private AnimatedSprite2D? _sprite;
    private string? _anim;
    private int _frame;
    private bool _updating, _queued;
    private DateTime _last;

    public SpriteFramesView(EditorContext ctx)
    {
        _ctx = ctx;
        Background = Style.B(Style.Panel);
        _sheet = new SheetPicker { CellClicked = AddFrame };
        _play = Style.IconButton(Icons.Play, "Preview in the viewport", TogglePlay, stroke: false);
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        bar.Children.Add(Style.Chip("SPRITE FRAMES", Style.Orange));
        bar.Children.Add(_title);
        bar.Children.Add(Style.Separator());
        bar.Children.Add(_anims);
        bar.Children.Add(Style.IconButton(Icons.Plus, "New animation", NewAnim));
        bar.Children.Add(Style.IconButton(Icons.Rename, "Rename animation", RenameAnim));
        bar.Children.Add(Style.IconButton(Icons.Trash, "Delete animation", () => Edit("Delete animation", m => m.Animations.RemoveAll(a => a.Name == _anim))));
        bar.Children.Add(Style.Separator());
        bar.Children.Add(_play);
        bar.Children.Add(Lbl("Loop"));
        bar.Children.Add(_loop);
        bar.Children.Add(Lbl("FPS"));
        bar.Children.Add(_fps);
        var autoplay = Style.LabelButton(Icons.Entry, "Autoplay", () =>
        {
            if (_sprite != null && _ctx.Document is { } doc && _anim != null) EditorOps.SetProperty(doc, _sprite, "autoplay", "\"" + System.Text.Json.JsonEncodedText.Encode(_anim) + "\"");
        }, "Play this animation when the scene starts (when there is no state machine)");
        bar.Children.Add(autoplay);
        var top = Style.Toolbar(new ScrollViewer { Content = bar, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        SetDock(top, Dock.Top);
        Children.Add(top);

        var left = new DockPanel();
        var props = new Border { Child = _frameProps, BorderBrush = Style.B(Style.Line), BorderThickness = new Thickness(0, 1, 0, 0) };
        SetDock(props, Dock.Bottom);
        left.Children.Add(props);
        left.Children.Add(new ScrollViewer { Content = _strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Background = Style.B(Style.Deep) });
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,1,340") };
        body.Children.Add(left);
        var rule = new Border { Background = Style.B(Style.Line) };
        Grid.SetColumn(rule, 1);
        body.Children.Add(rule);
        var sheetPanel = new DockPanel();
        var sheetHead = Style.Section("Sheet · click a cell to add a frame");
        SetDock(sheetHead, Dock.Top);
        sheetPanel.Children.Add(sheetHead);
        sheetPanel.Children.Add(new ScrollViewer { Content = _sheet, Margin = new Thickness(12, 0, 12, 10) });
        Grid.SetColumn(sheetPanel, 2);
        body.Children.Add(sheetPanel);
        Children.Add(body);

        _anims.SelectionChanged += (_, _) => { if (!_updating && _anims.SelectedItem is string a) { _anim = a; _frame = 0; ShowFrame(); Rebuild(); } };
        _loop.SelectionChanged += (_, _) => { if (!_updating && _loop.SelectedItem is string l) Edit("Set loop mode", m => { if (m.Get(_anim) is { } a) a.Loop = Enum.Parse<LoopMode>(l); }); };
        void CommitFps()
        {
            if (_updating || !Style.TryParse(_fps.Text, out var fps) || fps <= 0) return;
            Edit("Set FPS", m => { if (m.Get(_anim) is { } a) for (int i = 0; i < a.Durations.Count; i++) a.Durations[i] = 1f / fps; });
        }
        _fps.LostFocus += (_, _) => CommitFps();
        _fps.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitFps(); };
        _timer = Ui.Timers.Create(16, DispatcherPriority.Render, Tick);
        ctx.Selection.Changed += Queue;
        ctx.DocumentChanged += Queue;
        ctx.SceneChanged += c => { if (c.Kind != SceneChangeKind.Properties || (c.Node == _sprite && c.Node != null)) Queue(); };
        DetachedFromVisualTree += (_, _) => StopPlay();
        Rebuild();
    }

    private static TextBlock Lbl(string s) { var t = Style.T(s, 11.5, Style.Dim); t.Margin = new Thickness(6, 0, 2, 0); return t; }

    private void Queue()
    {
        if (_queued) return;
        _queued = true;
        Dispatcher.UIThread.Post(() => { _queued = false; Rebuild(); }, DispatcherPriority.Background);
    }

    private void Edit(string name, Action<SpriteFramesModel> change)
    {
        if (_sprite == null || _ctx.Document is not { } doc) return;
        var m = SpriteFramesModel.From(_sprite);
        change(m);
        m.Commit(doc, _sprite, name);
        Rebuild();
    }

    private void Rebuild()
    {
        _updating = true;
        try
        {
            var sprite = _ctx.Selection.Primary as AnimatedSprite2D ?? _ctx.Selection.Primary?.FindChild<AnimatedSprite2D>();
            if (sprite != _sprite) { StopPlay(); _anim = null; _frame = 0; }
            _sprite = sprite;
            _strip.Children.Clear();
            _frameProps.Children.Clear();
            _anims.Items.Clear();
            if (sprite == null)
            {
                _title.Text = "Select an AnimatedSprite2D";
                _sheet.Set(null, Vector2Zero);
                _strip.Children.Add(Style.EmptyState(Icons.Film, "No animated sprite", "Select an AnimatedSprite2D to edit its animations and frames."));
                return;
            }
            _title.Text = sprite.Name;
            var model = SpriteFramesModel.From(sprite);
            foreach (var a in model.Animations) _anims.Items.Add(a.Name);
            _anim = model.Get(_anim)?.Name ?? sprite.Animator.Current?.Name ?? model.Animations.FirstOrDefault()?.Name;
            _anims.SelectedItem = _anim;
            var anim = model.Get(_anim);
            _loop.SelectedItem = anim?.Loop.ToString();
            _fps.Text = anim is { Durations.Count: > 0 } ? Style.F(1f / anim.Durations.Average(), "0.#") : "";
            var sheetTex = sprite.Animator.Library.Values.FirstOrDefault()?.Frames[0].Texture;
            if (sprite.TexturePath != null && _ctx.Document?.Assets is { } assets && assets.Exists(sprite.TexturePath)) sheetTex = assets.Load<Graphics.Texture2D>(sprite.TexturePath);
            _sheet.Set(sheetTex, new System.Numerics.Vector2(sprite.FrameSize.X, sprite.FrameSize.Y));
            _sheet.Used = anim?.Frames.ToHashSet() ?? [];
            if (anim == null)
            {
                _strip.Children.Add(new TextBlock { Text = sprite.TexturePath == null ? "Set the sprite's Sheet (texture) and Frame size in the inspector, then press + to add an animation." : "Press + to add an animation, then click cells in the sheet to add frames.", Foreground = Style.B(Style.Muted), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8) });
                return;
            }
            _frame = Math.Clamp(_frame, 0, Math.Max(0, anim.Frames.Count - 1));
            for (int i = 0; i < anim.Frames.Count; i++) _strip.Children.Add(FrameCard(anim, i, sheetTex));
            FrameProps(anim);
        }
        finally { _updating = false; }
    }

    private static readonly System.Numerics.Vector2 Vector2Zero = default;

    private Control FrameCard(SpriteFramesModel.Anim anim, int i, Graphics.Texture2D? tex)
    {
        bool sel = i == _frame;
        var r = anim.Frames[i];
        double scale = Math.Clamp(Math.Floor(72.0 / Math.Max(r.Width, r.Height)), 1, 6);
        var img = new Image { Width = r.Width * scale, Height = r.Height * scale, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.None);
        if (tex != null) img.Source = Style.ToBitmap(tex, r);
        var thumb = new Border { Width = 84, Height = 84, Background = Style.B(Style.Field), CornerRadius = new CornerRadius(4), Child = img, ClipToBounds = true };
        var info = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        info.Children.Add(Style.MonoText($"#{i}", 11, sel ? Style.Amber : Style.Muted));
        var ms = Style.MonoText($"{anim.Durations[i] * 1000:0}ms", 10.5, Style.Cyan);
        Grid.SetColumn(ms, 1);
        info.Children.Add(ms);
        var stack = new StackPanel { Children = { thumb, info } };
        if (anim.Events.TryGetValue(i, out var evt))
        {
            var chip = Style.Chip("⚑ " + evt, Style.Violet, 9);
            chip.Margin = new Thickness(0, 4, 0, 0);
            chip.HorizontalAlignment = HorizontalAlignment.Left;
            stack.Children.Add(chip);
        }
        var card = new Border
        {
            Child = stack, Padding = new Thickness(6), CornerRadius = new CornerRadius(6), Width = 98,
            Background = Style.B(sel ? Style.PanelHi : Style.Panel), BorderBrush = Style.B(sel ? Style.Amber : Style.Line), BorderThickness = new Thickness(sel ? 2 : 1),
            Cursor = new Cursor(StandardCursorType.Hand), VerticalAlignment = VerticalAlignment.Top,
        };
        card.PointerPressed += (_, _) => { _frame = i; ShowFrame(); Rebuild(); };
        return card;
    }

    private void FrameProps(SpriteFramesModel.Anim anim)
    {
        if (anim.Frames.Count == 0) return;
        int i = _frame;
        var g = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(12, 6) };
        g.Children.Add(Style.Caption($"Frame {i}"));
        g.Children.Add(Style.Separator());
        g.Children.Add(Lbl("Duration ms"));
        var dur = Style.Box(Style.F(anim.Durations[i] * 1000, "0"), 64, mono: true);
        void CommitDur() { if (Style.TryParse(dur.Text, out var v) && v > 0) Edit("Set frame duration", m => m.Get(_anim)!.Durations[i] = v / 1000f); }
        dur.LostFocus += (_, _) => CommitDur();
        dur.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitDur(); };
        g.Children.Add(dur);
        g.Children.Add(Lbl("Event"));
        var evt = Style.Box(anim.Events.GetValueOrDefault(i, ""), 110, mono: true);
        evt.Watermark = "footstep…";
        void CommitEvt()
        {
            string v = (evt.Text ?? "").Trim();
            if (v == anim.Events.GetValueOrDefault(i, "")) return;
            Edit("Set frame event", m => { var a = m.Get(_anim)!; if (v.Length == 0) a.Events.Remove(i); else a.Events[i] = v; });
        }
        evt.LostFocus += (_, _) => CommitEvt();
        evt.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitEvt(); };
        g.Children.Add(evt);
        g.Children.Add(Style.Separator());
        g.Children.Add(Style.IconButton(Icons.ChevronLeft, "Move frame left", () => Move(-1)));
        g.Children.Add(Style.IconButton(Icons.ChevronRight, "Move frame right", () => Move(1)));
        g.Children.Add(Style.IconButton(Icons.Trash, "Delete frame", () =>
        {
            Edit("Delete frame", m =>
            {
                var a = m.Get(_anim)!;
                a.Frames.RemoveAt(i); a.Durations.RemoveAt(i);
                a.Events = a.Events.Where(e => e.Key != i).ToDictionary(e => e.Key > i ? e.Key - 1 : e.Key, e => e.Value);
            });
        }));
        _frameProps.Children.Add(g);
    }

    private void Move(int dir)
    {
        int i = _frame, j = i + dir;
        Edit("Move frame", m =>
        {
            var a = m.Get(_anim)!;
            if (j < 0 || j >= a.Frames.Count) return;
            (a.Frames[i], a.Frames[j]) = (a.Frames[j], a.Frames[i]);
            (a.Durations[i], a.Durations[j]) = (a.Durations[j], a.Durations[i]);
            a.Events = a.Events.ToDictionary(e => e.Key == i ? j : e.Key == j ? i : e.Key, e => e.Value);
        });
        _frame = Math.Max(0, j);
        Rebuild();
    }

    private void AddFrame(RectI cell)
    {
        if (_sprite == null) return;
        if (_anim == null) NewAnim();
        Edit("Add frame", m =>
        {
            var a = m.Get(_anim) ?? new SpriteFramesModel.Anim { Name = _anim ?? "anim" };
            if (!m.Animations.Contains(a)) m.Animations.Add(a);
            int at = a.Frames.Count == 0 ? 0 : Math.Min(_frame + 1, a.Frames.Count);
            a.Frames.Insert(at, cell);
            a.Durations.Insert(at, a.Durations.Count > 0 ? a.Durations[Math.Max(0, at - 1)] : 0.1f);
            a.Events = a.Events.ToDictionary(e => e.Key >= at ? e.Key + 1 : e.Key, e => e.Value);
            _frame = at;
        });
        ShowFrame();
    }

    private void NewAnim()
    {
        if (_sprite == null) return;
        var m0 = SpriteFramesModel.From(_sprite);
        string name = m0.UniqueName("anim");
        var first = new RectI(0, 0, (int)_sprite.FrameSize.X, (int)_sprite.FrameSize.Y);
        Edit("New animation", m => m.Animations.Add(new SpriteFramesModel.Anim { Name = name, Frames = [first], Durations = [0.1f] }));
        _anim = name;
        Rebuild();
    }

    private void RenameAnim()
    {
        if (_anim is not { } current) return;
        var box = Style.Box(current, 150);
        var flyout = new Flyout { Content = new StackPanel { Spacing = 6, Children = { Style.Caption("Rename animation"), box } } };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            string n = (box.Text ?? "").Trim();
            if (n.Length > 0 && n != current)
            {
                Edit("Rename animation", m => { if (m.Get(n) == null && m.Get(current) is { } a) a.Name = n; });
                _anim = n;
                Rebuild();
            }
            flyout.Hide();
        };
        flyout.ShowAt(_anims);
        box.Focus();
    }

    // ------------------------------------------------------------------ preview

    private void ShowFrame()
    {
        if (_sprite == null || _anim == null || !_sprite.Animator.Library.ContainsKey(_anim)) return;
        _sprite.Animator.Play(_anim, restart: true);
        _sprite.Animator.Stop();
        _sprite.Animator.SetFrame(_frame);
        _ctx.Document?.NotifyChanged(SceneChangeKind.Properties, null);
    }

    private void TogglePlay()
    {
        if (_timer.IsEnabled) { StopPlay(); return; }
        if (_sprite == null || _anim == null || !_sprite.Animator.Library.ContainsKey(_anim)) return;
        _sprite.Animator.Play(_anim, restart: true);
        _last = DateTime.UtcNow;
        _timer.Start();
        _play.Content = Icons.Make(Icons.Pause, 16, false);
    }

    private void StopPlay()
    {
        if (!_timer.IsEnabled) return;
        _timer.Stop();
        _play.Content = Icons.Make(Icons.Play, 16, false);
        ShowFrame();
    }

    private void Tick()
    {
        if (_sprite == null) { StopPlay(); return; }
        var now = DateTime.UtcNow;
        _sprite.Animator.Update((float)(now - _last).TotalSeconds);
        _last = now;
        if (!_sprite.Animator.Playing) _sprite.Animator.Play(_anim!, restart: true);
    }
}

/// <summary>The sprite sheet with a frame-size grid; clicking a cell reports its rectangle.</summary>
internal sealed class SheetPicker : Control
{
    private Graphics.Texture2D? _tex;
    private WriteableBitmap? _bmp;
    private System.Numerics.Vector2 _cell;
    private (int X, int Y)? _hover;

    public Action<RectI>? CellClicked { get; set; }
    public HashSet<RectI> Used { get; set; } = [];

    public SheetPicker() { Cursor = new Cursor(StandardCursorType.Hand); }

    public void Set(Graphics.Texture2D? tex, System.Numerics.Vector2 cell)
    {
        if (tex != _tex) _bmp = tex != null ? Style.ToBitmap(tex) : null;
        _tex = tex;
        _cell = new System.Numerics.Vector2(Math.Max(1, cell.X), Math.Max(1, cell.Y));
        InvalidateMeasure();
        InvalidateVisual();
    }

    private double Scale => _tex == null ? 1 : Math.Clamp(Math.Floor(300.0 / _tex.Width), 1, 6);

    protected override Size MeasureOverride(Size a) => _tex == null ? new Size(0, 40) : new Size(_tex.Width * Scale, _tex.Height * Scale);

    public override void Render(DrawingContext ctx)
    {
        if (_tex == null || _bmp == null) { ctx.DrawText(Style.Format("No sheet texture.", 11.5, Style.Dim), new Point(0, 8)); return; }
        double s = Scale;
        var r = new Rect(0, 0, _tex.Width * s, _tex.Height * s);
        Style.Checker(ctx, r, 8);
        using (ctx.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            ctx.DrawImage(_bmp, new Rect(0, 0, _tex.Width, _tex.Height), r);
        var pen = new Pen(Style.B(Style.Deep, 0.6), 1);
        for (double x = 0; x <= _tex.Width; x += _cell.X) ctx.DrawLine(pen, new Point(Math.Round(x * s) + 0.5, 0), new Point(Math.Round(x * s) + 0.5, r.Height));
        for (double y = 0; y <= _tex.Height; y += _cell.Y) ctx.DrawLine(pen, new Point(0, Math.Round(y * s) + 0.5), new Point(r.Width, Math.Round(y * s) + 0.5));
        foreach (var u in Used)
            ctx.DrawRectangle(Style.B(Style.Amber, 0.14), new Pen(Style.B(Style.Amber, 0.8), 1.5), new Rect(u.X * s, u.Y * s, u.Width * s, u.Height * s).Deflate(1));
        if (_hover is { } h)
            ctx.DrawRectangle(null, new Pen(Style.B(Style.Cyan), 2), new Rect(h.X * _cell.X * s, h.Y * _cell.Y * s, _cell.X * s, _cell.Y * s).Deflate(1));
    }

    private (int, int)? CellAt(Point p)
    {
        if (_tex == null) return null;
        double s = Scale;
        int x = (int)(p.X / (_cell.X * s)), y = (int)(p.Y / (_cell.Y * s));
        return x < 0 || y < 0 || (x + 1) * _cell.X > _tex.Width || (y + 1) * _cell.Y > _tex.Height ? null : (x, y);
    }

    protected override void OnPointerMoved(PointerEventArgs e) { _hover = CellAt(e.GetPosition(this)); InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { _hover = null; InvalidateVisual(); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (CellAt(e.GetPosition(this)) is { } c)
            CellClicked?.Invoke(new RectI((int)(c.Item1 * _cell.X), (int)(c.Item2 * _cell.Y), (int)_cell.X, (int)_cell.Y));
    }
}

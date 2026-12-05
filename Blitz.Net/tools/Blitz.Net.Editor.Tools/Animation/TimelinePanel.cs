using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Blitz.Net.Animation;
using Blitz.Net.Editor.Tools.Ui;
using Blitz.Net.Scene;
using Color = Avalonia.Media.Color;
using Point = Avalonia.Point;
using Rect = Avalonia.Rect;
using Size = Avalonia.Size;

namespace Blitz.Net.Editor.Tools.Animation;

/// <summary>The dockable Animation timeline ("animation.timeline").</summary>
public sealed class TimelinePanel(AnimationSession session) : IEditorPanel
{
    public const string PanelId = "animation.timeline";
    public string Id => PanelId;
    public string Title => "Animation";
    public DockArea DefaultDock => DockArea.Bottom;
    public Control CreateControl(EditorContext context) => new TimelineView(context, session);
}

/// <summary>
/// Timeline UI: clip picker and transport on top; track list, time ruler, keyframe diamonds and the playhead below.
/// Scrubbing previews the clip live on the edited scene.
/// </summary>
internal sealed class TimelineView : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly AnimationSession _s;
    private readonly TimelineCanvas _canvas;
    private readonly ComboBox _clips = new() { MinWidth = 130, MinHeight = 26, FontSize = 12 };
    private readonly ComboBox _loop = Style.Combo(Enum.GetNames<LoopMode>(), null, 96);
    private readonly ComboBox _fps = Style.Combo(["12", "24", "30", "60"], "30", 64);
    private readonly ComboBox _ease = Style.Combo(Enum.GetNames<Ease>(), null, 112);
    private readonly TextBox _length = Style.Box("", 58, mono: true);
    private readonly TextBlock _time = Style.MonoText("0.00", 12, Style.Amber);
    private readonly TextBlock _player = Style.T("", 12, Style.Muted);
    private readonly Button _play;
    private readonly ToggleButton _loopPreview = Style.IconToggle(Icons.Loop, "Loop preview");
    private readonly DispatcherTimer _timer;
    private DateTime _lastTick;
    private bool _updating, _refreshQueued;

    public TimelineView(EditorContext ctx, AnimationSession session)
    {
        _ctx = ctx;
        _s = session;
        _canvas = new TimelineCanvas(ctx, session);
        Background = Style.B(Style.Panel);
        _loopPreview.IsChecked = true;
        _play = Style.IconButton(Icons.Play, "Play preview (Space in the timeline)", TogglePlay, stroke: false);

        StackPanel Group() => new() { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 2, 10, 2) };
        var left = Group();
        left.Children.Add(Style.Chip("PLAYER", Style.Violet));
        left.Children.Add(_player);
        left.Children.Add(_clips);
        left.Children.Add(Small(Icons.Plus, "New clip", NewClip));
        left.Children.Add(Small(Icons.Rename, "Rename clip", RenameClip));
        left.Children.Add(Small(Icons.Trash, "Delete clip", DeleteClip));
        var transport = Group();
        transport.Children.Add(Small(Icons.ToStart, "Go to start", () => Seek(0)));
        transport.Children.Add(_play);
        transport.Children.Add(_loopPreview);
        transport.Children.Add(new Border { Child = _time, Background = Style.B(Style.Deep), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 3), Margin = new Thickness(4, 0) });
        var clipProps = Group();
        clipProps.Children.Add(Label("Loop"));
        clipProps.Children.Add(_loop);
        clipProps.Children.Add(Label("Length"));
        clipProps.Children.Add(_length);
        clipProps.Children.Add(Label("Snap"));
        clipProps.Children.Add(_fps);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
        var addTrack = Style.LabelButton(Icons.Plus, "Track", () => { }, "Add a track for a property of the selected node");
        var trackMenu = new MenuFlyout();
        trackMenu.Opening += (_, _) => FillTrackMenu(trackMenu);
        addTrack.Flyout = trackMenu;
        right.Children.Add(addTrack);
        right.Children.Add(Style.LabelButton(Icons.KeyPlus, "Key", KeySelectedTrack, "Key the selected track's current value at the playhead (or double-click a row)"));
        right.Children.Add(Style.LabelButton(Icons.Pose, "Key pose", KeyPose, "Key every bone of the selected Skeleton2D (or the selected node's position, rotation and scale)"));
        right.Children.Add(Label("Ease"));
        right.Children.Add(_ease);
        right.Children.Add(Small(Icons.Trash, "Delete selected keys (Delete)", () => _canvas.DeleteSelection()));

        right.Margin = new Thickness(0, 2, 0, 2);
        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        bar.Children.Add(left);
        bar.Children.Add(transport);
        bar.Children.Add(clipProps);
        bar.Children.Add(right);
        var top = Style.Toolbar(bar);
        SetDock(top, Dock.Top);
        Children.Add(top);
        Children.Add(_canvas);

        _clips.SelectionChanged += (_, _) =>
        {
            if (_updating || _clips.SelectedItem is not string name) return;
            _s.ClipName = name;
            _s.Time = 0;
            _s.Preview(_ctx);
            Refresh();
        };
        _loop.SelectionChanged += (_, _) =>
        {
            if (_updating || _loop.SelectedItem is not string m || _s.Clip is not { } clip || _ctx.Document is not { } doc) return;
            TimelineOps.Edit(doc, _s.Player!, _ => clip.Loop = Enum.Parse<LoopMode>(m));
        };
        _fps.SelectionChanged += (_, _) => { if (_fps.SelectedItem is string f) _s.Fps = float.Parse(f); _canvas.InvalidateVisual(); };
        _ease.SelectionChanged += (_, _) =>
        {
            if (_updating || _ease.SelectedItem is not string e || _s.Clip is not { } clip || _ctx.Document is not { } doc || _canvas.SelectedKeys.Count == 0) return;
            TimelineOps.Edit(doc, _s.Player!, _ => TimelineOps.SetEase(clip, _canvas.SelectedKeys, Enum.Parse<Ease>(e)));
            _canvas.InvalidateVisual();
        };
        void CommitLength()
        {
            if (_updating || _s.Clip is not { } clip || _ctx.Document is not { } doc) return;
            float? len = string.IsNullOrWhiteSpace(_length.Text) ? null : Style.TryParse(_length.Text, out var v) && v > 0 ? v : clip.LengthOverride;
            if (len != clip.LengthOverride) TimelineOps.Edit(doc, _s.Player!, _ => clip.LengthOverride = len);
        }
        _length.LostFocus += (_, _) => CommitLength();
        _length.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitLength(); };
        _canvas.SelectionChanged += UpdateEase;
        _canvas.TimeChanged += () => _time.Text = $"{_s.Time:0.00} s";
        _canvas.PlayToggled += TogglePlay;

        _timer = Ui.Timers.Create(16, DispatcherPriority.Render, Tick);
        ctx.Selection.Changed += QueueRefresh;
        ctx.DocumentChanged += QueueRefresh;
        ctx.SceneChanged += c => { if (c.Kind != SceneChangeKind.Properties || c.Node is AnimationPlayer) QueueRefresh(); };
        session.Changed += QueueRefresh;
        DetachedFromVisualTree += (_, _) => StopPlay();
        Refresh();
    }

    private static TextBlock Label(string s) { var t = Style.T(s, 11.5, Style.Dim); t.Margin = new Thickness(6, 0, 2, 0); return t; }

    private static Button Small(string icon, string tip, Action a) { var b = Style.IconButton(icon, tip, a); return b; }

    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.UIThread.Post(() => { _refreshQueued = false; Refresh(); }, DispatcherPriority.Background);
    }

    public void Refresh()
    {
        _updating = true;
        try
        {
            var player = _s.Resolve(_ctx);
            _player.Text = player == null ? "none in scene" : $"{player.Name} → {player.RootNode.Name}";
            _clips.Items.Clear();
            if (player != null) foreach (var c in player.Clips) _clips.Items.Add(c.Name);
            _clips.SelectedItem = _s.ClipName;
            var clip = _s.Clip;
            _loop.SelectedItem = clip?.Loop.ToString();
            _length.Text = clip?.LengthOverride is { } l ? Style.F(l) : "";
            _length.Watermark = clip != null ? Style.F(clip.Length) : "";
            _time.Text = $"{_s.Time:0.00} s";
            _canvas.Validate();
            UpdateEase();
        }
        finally { _updating = false; }
        _canvas.InvalidateVisual();
    }

    private void UpdateEase()
    {
        bool was = _updating;
        _updating = true;
        var keys = _canvas.SelectedKeys;
        var clip = _s.Clip;
        _ease.IsEnabled = keys.Count > 0;
        _ease.SelectedItem = keys.Count > 0 && clip != null && clip.Tracks.ElementAtOrDefault(keys[0].Track) is PropertyTrack t && keys[0].Key < t.Keys.Count ? t.Keys[keys[0].Key].Ease.ToString() : null;
        _updating = was;
    }

    // ------------------------------------------------------------------ clip commands

    private void NewClip()
    {
        if (_ctx.Document is not { } doc || (_s.Player ?? _s.Resolve(_ctx)) is not { } p) { _ctx.Host?.SetStatus("Select or add an AnimationPlayer first."); return; }
        string name = TimelineOps.UniqueClipName(p, "clip");
        TimelineOps.Edit(doc, p, pl => pl.Add(new AnimationClip(name) { Loop = LoopMode.Loop, LengthOverride = 1f }));
        _s.ClipName = name;
        Refresh();
    }

    private void RenameClip()
    {
        if (_s.Player is not { } p || _s.ClipName is not { } current) return;
        var box = Style.Box(current, 160);
        var flyout = new Flyout { Content = new StackPanel { Spacing = 6, Children = { Style.Caption("Rename clip"), box } } };
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || _ctx.Document is not { } doc) return;
            string name = (box.Text ?? "").Trim();
            if (name.Length > 0 && name != current && p.GetClip(name) == null)
            {
                TimelineOps.Edit(doc, p, pl => TimelineOps.RenameClip(pl, current, name));
                _s.ClipName = name;
                Refresh();
            }
            flyout.Hide();
        };
        flyout.ShowAt(_clips);
        box.Focus();
    }

    private void DeleteClip()
    {
        if (_ctx.Document is not { } doc || _s.Player is not { } p || _s.ClipName is not { } name) return;
        TimelineOps.Edit(doc, p, pl => pl.Remove(name));
        _s.ClipName = p.Clips.FirstOrDefault()?.Name;
        Refresh();
    }

    private void FillTrackMenu(MenuFlyout menu)
    {
        menu.Items.Clear();
        var node = _ctx.Selection.Primary;
        if (_s.Player is not { } p || node == null || (node != p.RootNode && !node.IsDescendantOf(p.RootNode)))
        {
            menu.Items.Add(new MenuItem { Header = "Select a node under the player's root to add its properties", IsEnabled = false });
            return;
        }
        string path = TimelineOps.RelativePath(p.RootNode, node);
        menu.Items.Add(new MenuItem { Header = $"{node.Name}{(path.Length > 0 ? "  (" + path + ")" : "")}", IsEnabled = false });
        foreach (var prop in PropertyBindings.PropertiesOf(node))
        {
            var mi = new MenuItem { Header = prop, FontFamily = Style.Mono, FontSize = 11.5 };
            string pr = prop;
            mi.Click += (_, _) => AddTrack(node, pr);
            menu.Items.Add(mi);
        }
    }

    private void AddTrack(Node node, string property)
    {
        if (_ctx.Document is not { } doc || _s.Player is not { } p) return;
        if (_s.ClipName == null) NewClip();
        string clipName = _s.ClipName!;
        TimelineOps.Edit(doc, p, pl => TimelineOps.KeyCurrentValue(pl, clipName, node, property, _s.Time));
        Refresh();
    }

    private void KeySelectedTrack()
    {
        if (_s.Clip is not { } clip || _canvas.SelectedTrack is not { } ti || clip.Tracks.ElementAtOrDefault(ti) is not PropertyTrack t || _s.Player is not { } p) return;
        var target = t.NodePath is "" or "." ? p.RootNode : p.RootNode.GetNodeOrNull(t.NodePath);
        if (target != null) _s.Key(_ctx, target, t.Property);
        Refresh();
    }

    private void KeyPose()
    {
        var node = _ctx.Selection.Primary;
        if (node is Skeleton2D sk && sk.Bones.Count > 0)
        {
            var props = sk.Bones.Select(b => $"bone:{b.Name}:rotation").ToList();
            props.Add($"bone:{sk.Bones[0].Name}:position");
            _s.Key(_ctx, sk, [.. props]);
        }
        else if (node is Node2D n) _s.Key(_ctx, n, "position", "rotation", "scale");
        Refresh();
    }

    // ------------------------------------------------------------------ playback

    private void Seek(float t)
    {
        _s.Time = t;
        _s.Preview(_ctx);
        _time.Text = $"{_s.Time:0.00} s";
        _canvas.InvalidateVisual();
    }

    private void TogglePlay()
    {
        if (_timer.IsEnabled) { StopPlay(); return; }
        if (_s.Clip == null) return;
        _lastTick = DateTime.UtcNow;
        _timer.Start();
        _play.Content = Icons.Make(Icons.Pause, 16, false);
    }

    private void StopPlay()
    {
        _timer.Stop();
        _play.Content = Icons.Make(Icons.Play, 16, false);
    }

    private void Tick()
    {
        if (_s.Clip is not { } clip) { StopPlay(); return; }
        var now = DateTime.UtcNow;
        float dt = (float)(now - _lastTick).TotalSeconds;
        _lastTick = now;
        float len = Math.Max(0.01f, clip.Length);
        float t = _s.Time + dt;
        if (t > len)
        {
            if (_loopPreview.IsChecked == true) t %= len;
            else { t = len; StopPlay(); }
        }
        Seek(t);
    }
}

/// <summary>Track list, ruler, keys and playhead, drawn directly.</summary>
internal sealed class TimelineCanvas : Control
{
    private const double LabelW = 230, RulerH = 30, RowH = 28;
    private readonly EditorContext _ctx;
    private readonly AnimationSession _s;
    private double _pps = 240, _scroll; // pixels per second; horizontal scroll in seconds
    private enum Drag { None, Scrub, Keys, Box }
    private Drag _drag;
    private Point _down;
    private string _before = "";
    private float _dragOrigin;
    private List<(int Track, int Key, float Time)> _dragKeys = [];
    private bool _moved;
    private Dictionary<int, List<PropertyKey>> _snapshot = [];

    public TimelineCanvas(EditorContext ctx, AnimationSession s) { _ctx = ctx; _s = s; ClipToBounds = true; Focusable = true; }

    public List<(int Track, int Key)> SelectedKeys { get; } = [];
    public int? SelectedTrack { get; private set; }
    public event Action? SelectionChanged;
    public event Action? TimeChanged;
    public event Action? PlayToggled;

    private IReadOnlyList<PropertyTrack> Tracks => _s.Clip?.Tracks.OfType<PropertyTrack>().ToList() ?? [];

    /// <summary>Drops selections that no longer exist (after undo or clip change).</summary>
    public void Validate()
    {
        var clip = _s.Clip;
        SelectedKeys.RemoveAll(k => clip == null || clip.Tracks.ElementAtOrDefault(k.Track) is not PropertyTrack t || k.Key >= t.Keys.Count);
        if (SelectedTrack is { } st && (clip == null || st >= clip.Tracks.Count)) SelectedTrack = null;
        if (clip != null && Bounds.Width > LabelW + 40)
        {
            double fit = (Bounds.Width - LabelW - 40) / Math.Max(0.5, clip.Length * 1.08);
            if (_fitFor != clip.Name) { _pps = Math.Clamp(fit, 40, 1200); _scroll = 0; _fitFor = clip.Name; }
        }
    }

    private string? _fitFor;

    private double X(float t) => LabelW + 14 + (t - _scroll) * _pps;
    private float T(double x) => (float)((x - LabelW - 14) / _pps + _scroll);

    private static Color KindColor(TrackValueKind k) => k switch
    {
        TrackValueKind.Vector2 => Style.Cyan,
        TrackValueKind.Angle => Style.Violet,
        TrackValueKind.Color => Style.Orange,
        TrackValueKind.Bool => Style.Coral,
        _ => Style.Green,
    };

    protected override Size MeasureOverride(Size a) => new(double.IsInfinity(a.Width) ? 600 : a.Width, double.IsInfinity(a.Height) ? 200 : a.Height);

    public override void Render(DrawingContext ctx)
    {
        var b = new Rect(Bounds.Size);
        ctx.FillRectangle(Style.B(Style.Deep), b);
        var clip = _s.Clip;
        var tracks = Tracks;

        // Track column.
        ctx.FillRectangle(Style.B(Style.Ink), new Rect(0, 0, LabelW, b.Height));
        ctx.FillRectangle(Style.B(Style.Line), new Rect(LabelW, 0, 1, b.Height));
        ctx.DrawText(Style.Format("TRACKS", 10, Style.Muted, Style.DisplayFace), new Point(14, (RulerH - 12) / 2));
        if (clip != null) ctx.DrawText(Style.Format($"{tracks.Count}", 10, Style.Dim, Style.MonoFace), new Point(LabelW - 24, (RulerH - 12) / 2));

        if (_s.Player == null || clip == null)
        {
            string msg = _s.Player == null
                ? "No AnimationPlayer in this scene. Add one (+ Node › AnimationPlayer); its tracks animate nodes under its parent."
                : "This player has no clips yet. Press + next to the clip list to create one, then add tracks.";
            var t = Style.Format(msg, 12.5, Style.Muted);
            t.MaxTextWidth = Math.Max(200, b.Width - LabelW - 80);
            ctx.DrawText(t, new Point(LabelW + 40, RulerH + 30));
            DrawRuler(ctx, b, 2);
            return;
        }

        float len = clip.Length;
        // Rows.
        for (int i = 0; i < tracks.Count; i++)
        {
            double y = RulerH + i * RowH;
            bool selRow = SelectedTrack == i;
            if (selRow) ctx.FillRectangle(Style.B(Style.PanelHi), new Rect(0, y, b.Width, RowH));
            else if (i % 2 == 1) ctx.FillRectangle(Style.B(Style.Ink, 0.45), new Rect(LabelW + 1, y, b.Width, RowH));
            ctx.FillRectangle(Style.B(Style.Line, 0.5), new Rect(0, y + RowH - 1, b.Width, 1));
            var tr = tracks[i];
            var kc = KindColor(tr.Kind);
            ctx.FillRectangle(Style.B(kc), new Rect(8, y + 7, 3, RowH - 14));
            string node = tr.NodePath is "" or "." ? _s.Player.RootNode.Name : tr.NodePath;
            var nt = Style.Format(node, 11.5, tr.Binding == null && !string.IsNullOrEmpty(tr.NodePath) && _s.Player.RootNode.GetNodeOrNull(tr.NodePath) == null ? Style.Coral : Style.Text);
            nt.MaxTextWidth = 70; nt.MaxLineCount = 1; nt.Trimming = TextTrimming.CharacterEllipsis;
            ctx.DrawText(nt, new Point(18, y + (RowH - nt.Height) / 2));
            string prop = tr.Property.StartsWith("bone:", StringComparison.Ordinal) && tr.Property.Split(':') is { Length: 3 } bp ? $"{bp[1]} · {bp[2]}" : tr.Property;
            var pt = Style.Format(prop, 11, kc, Style.MonoFace);
            double pw = LabelW - 24 - Math.Min(nt.Width, 70) - 12;
            pt.MaxTextWidth = pw; pt.MaxLineCount = 1; pt.Trimming = TextTrimming.CharacterEllipsis;
            ctx.DrawText(pt, new Point(LabelW - 10 - Math.Min(pt.Width, pw), y + (RowH - pt.Height) / 2));
        }

        using (ctx.PushClip(new Rect(LabelW + 1, 0, b.Width - LabelW, b.Height)))
        {
            // Beyond the clip end.
            double endX = X(len);
            if (endX < b.Width) ctx.FillRectangle(Style.B(Style.Ink, 0.7), new Rect(endX, RulerH, b.Width - endX, b.Height));
            DrawGridLines(ctx, b);
            ctx.FillRectangle(Style.B(Style.Coral, 0.7), new Rect(Math.Round(endX), RulerH, 1, b.Height));

            for (int i = 0; i < tracks.Count; i++)
            {
                var tr = tracks[i];
                double cy = RulerH + i * RowH + RowH / 2;
                var kc = KindColor(tr.Kind);
                for (int k = 0; k + 1 < tr.Keys.Count; k++)
                {
                    double x0 = X(tr.Keys[k].Time), x1 = X(tr.Keys[k + 1].Time);
                    bool same = tr.Keys[k].Value == tr.Keys[k + 1].Value;
                    ctx.FillRectangle(Style.B(kc, same ? 0.12 : 0.28), new Rect(x0, cy - 2, Math.Max(0, x1 - x0), 4));
                    var ease = tr.Keys[k].Ease;
                    if (ease != Ease.Linear && x1 - x0 > 96)
                    {
                        var et = Style.Format(ease.ToString(), 9.5, Style.Muted, Style.MonoFace);
                        ctx.DrawText(et, new Point((x0 + x1) / 2 - et.Width / 2, cy - et.Height - 3));
                        DrawEaseGlyph(ctx, ease, new Rect((x0 + x1) / 2 - 9, cy + 4, 18, 8), kc);
                    }
                }
                for (int k = 0; k < tr.Keys.Count; k++)
                {
                    bool sel = SelectedKeys.Contains((i, k));
                    double x = X(tr.Keys[k].Time);
                    var g = Diamond(new Point(x, cy), sel ? 7 : 6);
                    ctx.DrawGeometry(Style.B(sel ? Style.Amber : kc), new Pen(Style.B(Style.Deep), 1.5), g);
                }
            }
            DrawRuler(ctx, b, len);
            // Playhead.
            double px = X(_s.Time);
            ctx.FillRectangle(Style.B(Style.Amber), new Rect(Math.Round(px), RulerH - 6, 1.5, b.Height));
            var head = new StreamGeometry();
            using (var c = head.Open())
            {
                c.BeginFigure(new Point(px - 6, 4), true);
                c.LineTo(new Point(px + 7, 4)); c.LineTo(new Point(px + 7, RulerH - 10)); c.LineTo(new Point(px + 0.5, RulerH - 4)); c.LineTo(new Point(px - 6, RulerH - 10));
                c.EndFigure(true);
            }
            ctx.DrawGeometry(Style.B(Style.Amber), null, head);
        }

        if (_drag == Drag.Box)
        {
            var r = new Rect(_down, _last);
            ctx.DrawRectangle(Style.B(Style.Amber, 0.08), new Pen(Style.B(Style.Amber, 0.7), 1), Normalize(r));
        }
        if (tracks.Count == 0)
        {
            var t = Style.Format("Select a node and use + Track to animate one of its properties. Keys take the node's current value.", 12, Style.Dim);
            t.MaxTextWidth = Math.Max(200, b.Width - LabelW - 80);
            ctx.DrawText(t, new Point(LabelW + 30, RulerH + 24));
        }
    }

    private Point _last;
    private static Rect Normalize(Rect r) => new(Math.Min(r.X, r.Right), Math.Min(r.Y, r.Bottom), Math.Abs(r.Width), Math.Abs(r.Height));

    private static StreamGeometry Diamond(Point c, double r)
    {
        var g = new StreamGeometry();
        using var s = g.Open();
        s.BeginFigure(new Point(c.X, c.Y - r), true);
        s.LineTo(new Point(c.X + r, c.Y)); s.LineTo(new Point(c.X, c.Y + r)); s.LineTo(new Point(c.X - r, c.Y));
        s.EndFigure(true);
        return g;
    }

    private static void DrawEaseGlyph(DrawingContext ctx, Ease ease, Rect r, Color c)
    {
        var g = new StreamGeometry();
        using (var s = g.Open())
        {
            for (int i = 0; i <= 12; i++)
            {
                float t = i / 12f;
                var p = new Point(r.X + t * r.Width, r.Bottom - Easing.Evaluate(ease, t) * r.Height);
                if (i == 0) s.BeginFigure(p, false); else s.LineTo(p);
            }
            s.EndFigure(false);
        }
        ctx.DrawGeometry(null, new Pen(Style.B(c, 0.8), 1.2), g);
    }

    private (double Major, double Minor) Steps()
    {
        double fps = Math.Max(1, _s.Fps);
        double minor = 1 / fps;
        while (minor * _pps < 7) minor *= 2;
        double major = 0.1;
        foreach (var m in new[] { 0.1, 0.25, 0.5, 1, 2, 5, 10 }) { major = m; if (m * _pps >= 70) break; }
        return (major, minor);
    }

    private void DrawGridLines(DrawingContext ctx, Rect b)
    {
        var (major, _) = Steps();
        for (double t = Math.Floor(_scroll / major) * major; X((float)t) < b.Width; t += major)
            ctx.FillRectangle(Style.B(Style.Line, 0.45), new Rect(Math.Round(X((float)t)), RulerH, 1, b.Height));
    }

    private void DrawRuler(DrawingContext ctx, Rect b, float len)
    {
        ctx.FillRectangle(Style.B(Style.Ink), new Rect(LabelW + 1, 0, b.Width, RulerH));
        ctx.FillRectangle(Style.B(Style.Line), new Rect(0, RulerH - 1, b.Width, 1));
        var (major, minor) = Steps();
        for (double t = Math.Floor(_scroll / minor) * minor; X((float)t) < b.Width; t += minor)
        {
            double x = Math.Round(X((float)t));
            if (x < LabelW) continue;
            bool isMajor = Math.Abs(t / major - Math.Round(t / major)) < 1e-4;
            ctx.FillRectangle(Style.B(isMajor ? Style.Muted : Style.Line), new Rect(x, isMajor ? RulerH - 12 : RulerH - 6, 1, isMajor ? 11 : 5));
            if (isMajor)
                ctx.DrawText(Style.Format(Style.F(t, "0.##") + "s", 9.5, Style.Muted, Style.MonoFace), new Point(x + 3, 3));
        }
        _ = len;
    }

    // ------------------------------------------------------------------ input

    private (int Track, int Key)? KeyAt(Point p)
    {
        var tracks = Tracks;
        int row = (int)((p.Y - RulerH) / RowH);
        if (p.Y < RulerH || row < 0 || row >= tracks.Count) return null;
        var tr = tracks[row];
        for (int k = tr.Keys.Count - 1; k >= 0; k--)
            if (Math.Abs(X(tr.Keys[k].Time) - p.X) <= 7) return (row, k);
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        _down = _last = p;
        _moved = false;
        if (_s.Clip is not { } clip) return;
        e.Pointer.Capture(this);
        bool additive = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (p.Y < RulerH && p.X > LabelW) { _drag = Drag.Scrub; Scrub(p.X); return; }
        int row = (int)((p.Y - RulerH) / RowH);
        if (p.X < LabelW)
        {
            SelectedTrack = row >= 0 && row < Tracks.Count ? row : null;
            if (SelectedTrack != null && Tracks[row].Property is { } prop && _s.Player is { } pl)
            {
                var target = Tracks[row].NodePath is "" or "." ? pl.RootNode : pl.RootNode.GetNodeOrNull(Tracks[row].NodePath);
                if (target != null) _ctx.Selection.Set(target);
                _ = prop;
            }
            SelectionChanged?.Invoke();
            InvalidateVisual();
            return;
        }
        if (KeyAt(p) is { } key)
        {
            if (additive) { if (!SelectedKeys.Remove(key)) SelectedKeys.Add(key); }
            else if (!SelectedKeys.Contains(key)) { SelectedKeys.Clear(); SelectedKeys.Add(key); }
            SelectedTrack = key.Track;
            _before = TimelineOps.ClipsJson(_s.Player!);
            _dragOrigin = T(p.X);
            _dragKeys = SelectedKeys.Select(k => (k.Track, k.Key, Tracks[k.Track].Keys[k.Key].Time)).ToList();
            _snapshot = SelectedKeys.Select(k => k.Track).Distinct().ToDictionary(t => t, t => Tracks[t].Keys.ToList());
            _drag = Drag.Keys;
            SelectionChanged?.Invoke();
            InvalidateVisual();
            return;
        }
        if (row >= 0 && row < Tracks.Count && e.ClickCount == 2)
        {
            // Double-click an empty spot: key the track's current value there.
            var tr = Tracks[row];
            _s.Time = Math.Max(0, TimelineOps.Snap(T(p.X), _s.Fps));
            var target = tr.NodePath is "" or "." ? _s.Player!.RootNode : _s.Player!.RootNode.GetNodeOrNull(tr.NodePath);
            if (target != null) _s.Key(_ctx, target, tr.Property);
            TimeChanged?.Invoke();
            return;
        }
        if (!additive) SelectedKeys.Clear();
        SelectedTrack = row >= 0 && row < Tracks.Count ? row : SelectedTrack;
        _drag = Drag.Box;
        SelectionChanged?.Invoke();
        InvalidateVisual();
        _ = clip;
    }

    private void Scrub(double x)
    {
        _s.Time = Math.Max(0, TimelineOps.Snap(T(x), _s.Fps));
        _s.Preview(_ctx);
        TimeChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        _last = p;
        switch (_drag)
        {
            case Drag.Scrub: Scrub(p.X); break;
            case Drag.Keys when _s.Clip is not null:
                if (!_moved && Math.Abs(p.X - _down.X) < 3) return;
                _moved = true;
                float delta = T(p.X) - _dragOrigin;
                var tracks = Tracks;
                SelectedKeys.Clear();
                foreach (var (ti, original) in _snapshot)
                {
                    var tr = tracks[ti];
                    var items = original.Select((k, i) => (Key: k, Sel: _dragKeys.Any(d => d.Track == ti && d.Key == i))).ToList();
                    items = items.Select(x => x.Sel ? (x.Key with { Time = MathF.Max(0, TimelineOps.Snap(x.Key.Time + delta, _s.Fps)) }, true) : x)
                        .OrderBy(x => x.Item1.Time).ToList();
                    tr.Keys.Clear();
                    for (int i = 0; i < items.Count; i++)
                    {
                        tr.Keys.Add(items[i].Item1);
                        if (items[i].Item2) SelectedKeys.Add((ti, i));
                    }
                }
                _s.Preview(_ctx);
                InvalidateVisual();
                break;
            case Drag.Box:
                InvalidateVisual();
                break;
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var drag = _drag;
        _drag = Drag.None;
        e.Pointer.Capture(null);
        if (drag == Drag.Keys && _moved && _ctx.Document is { } doc && _s.Player is { } p)
            TimelineOps.Commit(doc, p, _before);
        else if (drag == Drag.Box)
        {
            var r = Normalize(new Rect(_down, _last));
            if (r.Width < 3 && r.Height < 3) { Scrub(_down.X); return; }
            var tracks = Tracks;
            for (int i = 0; i < tracks.Count; i++)
            {
                double cy = RulerH + i * RowH + RowH / 2;
                for (int k = 0; k < tracks[i].Keys.Count; k++)
                    if (r.Contains(new Point(X(tracks[i].Keys[k].Time), cy)) && !SelectedKeys.Contains((i, k))) SelectedKeys.Add((i, k));
            }
            SelectionChanged?.Invoke();
        }
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _scroll = Math.Max(0, _scroll - e.Delta.Y * 80 / _pps);
        else
        {
            float at = T(p.X);
            _pps = Math.Clamp(_pps * Math.Pow(1.15, e.Delta.Y), 20, 3000);
            _scroll = Math.Max(0, at - (p.X - LabelW - 14) / _pps);
        }
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Delete or Key.Back) { DeleteSelection(); e.Handled = true; }
        else if (e.Key == Key.Space) { PlayToggled?.Invoke(); e.Handled = true; }
    }

    public void DeleteSelection()
    {
        if (_s.Clip is not { } clip || _ctx.Document is not { } doc || _s.Player is not { } p) return;
        if (SelectedKeys.Count > 0)
        {
            var keys = SelectedKeys.ToList();
            TimelineOps.Edit(doc, p, _ => TimelineOps.DeleteKeys(clip, keys));
            SelectedKeys.Clear();
        }
        else if (SelectedTrack is { } t && t < clip.Tracks.Count)
        {
            TimelineOps.Edit(doc, p, _ => clip.Tracks.RemoveAt(t));
            SelectedTrack = null;
        }
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }
}

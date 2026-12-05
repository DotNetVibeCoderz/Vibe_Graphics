using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Blitz.Net.Diagnostics;

namespace Blitz.Net.Editor.App.Panels;

internal sealed class ProfilerPanelFactory : IEditorPanel
{
    public string Id => "profiler";
    public string Title => "Profiler";
    public DockArea DefaultDock => DockArea.Bottom;
    public Control CreateControl(EditorContext context) => new ProfilerPanel(context);
}

/// <summary>Aggregated row of the scope table.</summary>
internal readonly record struct ScopeRow(string Name, double Total, double Self, int Calls, int Depth);

/// <summary>
/// CPU profiler UI over <see cref="Profiler"/>: a 300-frame history graph (click a bar to inspect that frame and
/// pause recording), a flame-style bar of the frame's nested scopes, and tables of the top scopes, node types
/// (per-node <c>OnUpdate</c> self time) and ECS systems.
/// </summary>
internal sealed class ProfilerPanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly ProfilerGraph _graph;
    private readonly StackPanel _tables = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly ToggleButton _record, _nodes;
    private readonly TextBlock _target = Ui.T("", 11.5, Ui.Muted);
    private readonly TextBlock _stats = Ui.MonoText("", 11);
    private readonly DispatcherTimer _timer;

    public ProfilerPanel(EditorContext ctx)
    {
        _ctx = ctx;
        _graph = new ProfilerGraph();
        _record = Toggle(Icons.Record, "Record", stroke: false);
        _nodes = Toggle(Icons.Node2D, "Node timing");
        _record.IsChecked = Profiler.Enabled;
        _nodes.IsChecked = Profiler.NodeTiming;
        _record.IsCheckedChanged += (_, _) => { Profiler.Enabled = _record.IsChecked == true; if (Profiler.Enabled) _graph.Selected = -1; Refresh(); };
        _nodes.IsCheckedChanged += (_, _) => Profiler.NodeTiming = _nodes.IsChecked == true;
        var clear = new Button { Content = "Clear", Padding = new Thickness(10, 2) };
        clear.Click += (_, _) => { Profiler.Clear(); _graph.Selected = -1; Refresh(); };
        _graph.FrameClicked += () => { _record.IsChecked = false; Refresh(); };

        var bar = new DockPanel { Margin = new Thickness(8, 6), LastChildFill = false };
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        left.Children.Add(_record); left.Children.Add(_nodes); left.Children.Add(clear);
        left.Children.Add(Ui.Separator());
        left.Children.Add(_target);
        bar.Children.Add(left);
        DockPanel.SetDock(_stats, Dock.Right);
        bar.Children.Add(_stats);
        var barBorder = new Border { Child = bar, BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(0, 0, 0, 1) };
        SetDock(barBorder, Dock.Top);
        Children.Add(barBorder);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,5,340") };
        body.Children.Add(_graph);
        var split = new GridSplitter { Background = Ui.B(Ui.Deep), ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(split, 1);
        body.Children.Add(split);
        var tableScroll = new ScrollViewer { Content = _tables, Background = Ui.B(Ui.Ink) };
        Grid.SetColumn(tableScroll, 2);
        body.Children.Add(tableScroll);
        Children.Add(body);

        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => { if (Profiler.Enabled) Refresh(); });
        AttachedToVisualTree += (_, _) => _timer.Start();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
        ctx.PlayStateChanged += Refresh;
        Refresh();
    }

    private static ToggleButton Toggle(string icon, string text, bool stroke = true)
    {
        var t = new ToggleButton { Padding = new Thickness(8, 2), MinHeight = 24 };
        t.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Icons.Make(icon, 12, stroke), new TextBlock { Text = text, FontSize = 12 } } };
        return t;
    }

    public void Refresh()
    {
        _record.IsChecked = Profiler.Enabled;
        _nodes.IsChecked = Profiler.NodeTiming;
        _target.Text = _ctx.PlayGame != null ? "Profiling the game view" : "Profiling the editor viewport (press Play to profile the game)";
        _graph.InvalidateVisual();
        var frame = Profiler.GetFrame(Math.Max(0, _graph.Selected));
        int n = Profiler.FrameCount;
        if (n > 0)
        {
            double sum = 0, max = 0;
            for (int i = 0; i < n; i++) { var f = Profiler.GetFrame(i)!; sum += f.Milliseconds; max = Math.Max(max, f.Milliseconds); }
            double avg = sum / n;
            _stats.Text = string.Create(CultureInfo.InvariantCulture, $"avg {avg:0.00} ms   max {max:0.00} ms   {n} frames");
        }
        else _stats.Text = Profiler.Enabled ? "waiting for frames…" : "not recording";
        BuildTables(frame);
    }

    private void BuildTables(ProfilerFrame? frame)
    {
        _tables.Children.Clear();
        if (frame == null)
        {
            _tables.Children.Add(new TextBlock { Text = "Press Record to capture frames. Scopes from Game.Tick, the scene tree and your own Profiler.Scope(\"…\") calls appear here.", TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Ui.Muted), Margin = new Thickness(12) });
            return;
        }
        var rows = Aggregate(frame).OrderByDescending(r => r.Total).Take(14).ToList();
        _tables.Children.Add(Table($"Frame {frame.Index} · {frame.Milliseconds:0.00} ms", ["Scope", "Total", "Self", "Calls"],
            rows.Select(r => new[] { new string(' ', r.Depth * 2) + r.Name, Ms(r.Total), Ms(r.Self), r.Calls.ToString() }), frame.Milliseconds, rows.Select(r => r.Total).ToList()));
        var nodes = frame.NodeTypes.ToArray().OrderByDescending(s => s.Milliseconds).Take(10).ToList();
        if (nodes.Count > 0)
            _tables.Children.Add(Table("Node types (OnUpdate self time)", ["Type", "Total", "Avg", "Nodes"],
                nodes.Select(s => new[] { s.Name, Ms(s.Milliseconds), Ms(s.Milliseconds / Math.Max(1, s.Calls)), s.Calls.ToString() }), frame.Milliseconds, nodes.Select(s => s.Milliseconds).ToList()));
        else if (Profiler.NodeTiming && _ctx.PlayGame == null)
            _tables.Children.Add(new TextBlock { Text = "Node timing measures OnUpdate, which only runs in play mode.", Foreground = Ui.B(Ui.Dim), Margin = new Thickness(12, 4), TextWrapping = TextWrapping.Wrap, FontSize = 11.5 });
        var systems = frame.Systems.ToArray().OrderByDescending(s => s.Milliseconds).ToList();
        if (systems.Count > 0)
            _tables.Children.Add(Table("ECS systems", ["System", "Total", "", "Runs"],
                systems.Select(s => new[] { s.Name, Ms(s.Milliseconds), "", s.Calls.ToString() }), frame.Milliseconds, systems.Select(s => s.Milliseconds).ToList()));
    }

    private static string Ms(double v) => v.ToString(v < 0.1 ? "0.000" : "0.00", CultureInfo.InvariantCulture);

    internal static List<ScopeRow> Aggregate(ProfilerFrame frame)
    {
        var s = frame.Samples;
        var child = new double[s.Length];
        for (int i = 0; i < s.Length; i++) if (s[i].Parent >= 0) child[s[i].Parent] += s[i].Milliseconds;
        var map = new Dictionary<string, (double Total, double Self, int Calls, int Depth)>(StringComparer.Ordinal);
        for (int i = 0; i < s.Length; i++)
        {
            map.TryGetValue(s[i].Name, out var a);
            map[s[i].Name] = (a.Total + s[i].Milliseconds, a.Self + Math.Max(0, s[i].Milliseconds - child[i]), a.Calls + 1, a.Calls == 0 ? s[i].Depth : Math.Min(a.Depth, s[i].Depth));
        }
        return map.Select(kv => new ScopeRow(kv.Key, kv.Value.Total, kv.Value.Self, kv.Value.Calls, kv.Value.Depth)).ToList();
    }

    private static Control Table(string title, string[] headers, IEnumerable<string[]> rows, double frameMs, List<double> totals)
    {
        var s = new StackPanel { Margin = new Thickness(12, 10, 12, 4) };
        s.Children.Add(Ui.Caption(title, 10.5, Ui.Muted));
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,58,58,44"), Margin = new Thickness(0, 6, 0, 0) };
        g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (int c = 0; c < headers.Length; c++)
        {
            var h = Ui.T(headers[c], 10.5, Ui.Dim);
            h.HorizontalAlignment = c == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            Grid.SetColumn(h, c);
            g.Children.Add(h);
        }
        int r = 1;
        foreach (var row in rows)
        {
            g.RowDefinitions.Add(new RowDefinition(new GridLength(21)));
            double frac = frameMs > 0 ? Math.Clamp(totals[r - 1] / frameMs, 0, 1) : 0;
            var barBg = new Grid { ColumnDefinitions = new ColumnDefinitions($"{frac.ToString(CultureInfo.InvariantCulture)}*,{(1 - frac).ToString(CultureInfo.InvariantCulture)}*"), Margin = new Thickness(0, 2) };
            barBg.Children.Add(new Border { Background = Ui.B(Ui.Amber, 0.12), CornerRadius = new CornerRadius(2) });
            Grid.SetRow(barBg, r);
            g.Children.Add(barBg);
            for (int c = 0; c < row.Length; c++)
            {
                var t = c == 0 ? Ui.T(row[c], 11.5, Ui.Text) : Ui.MonoText(row[c], 11, c == 1 ? Ui.Cyan : Ui.Muted);
                t.HorizontalAlignment = c == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                t.Margin = new Thickness(c == 0 ? 4 : 0, 0, 0, 0);
                Grid.SetColumn(t, c);
                Grid.SetRow(t, r);
                g.Children.Add(t);
            }
            r++;
        }
        s.Children.Add(g);
        return s;
    }
}

/// <summary>History bars (top) and the flame view of the selected frame (bottom), drawn directly.</summary>
internal sealed class ProfilerGraph : Control
{
    private const double HistoryH = 96, Pad = 12, RowH = 20;
    private static readonly Typeface Face = new(Ui.Body);
    private static readonly Typeface MonoFace = new(Ui.Mono);
    private static readonly Color[] PhaseColors =
    [
        Color.Parse("#5EE6D0"), Color.Parse("#FFC400"), Color.Parse("#B58CFF"), Color.Parse("#FF8A5B"), Color.Parse("#6CB4FF"), Color.Parse("#7BD88F"), Color.Parse("#FF6B81"),
    ];

    /// <summary>Frames ago of the inspected frame, or -1 to follow the latest.</summary>
    public int Selected { get; set; } = -1;
    public event Action? FrameClicked;

    public ProfilerGraph() { ClipToBounds = true; Cursor = new Cursor(StandardCursorType.Hand); }

    private static IBrush Brush(Color c, double a = 1) => new SolidColorBrush(c, a);

    private static FormattedText Text(string s, double size, Color c, bool mono = false) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, mono ? MonoFace : Face, size, Brush(c));

    private static Color PhaseColor(string name) => name switch
    {
        "Input" => Color.Parse("#9C97C4"),
        "Fixed" => Color.Parse("#6CB4FF"),
        "Update" => Color.Parse("#5EE6D0"),
        "Draw" => Color.Parse("#FFC400"),
        "Post" => Color.Parse("#B58CFF"),
        _ => PhaseColors[(int)((uint)StringComparer.Ordinal.GetHashCode(name) % PhaseColors.Length)],
    };

    public override void Render(DrawingContext ctx)
    {
        var b = Bounds;
        ctx.FillRectangle(Brush(Ui.Panel), new Rect(b.Size));
        int n = Profiler.FrameCount;
        double w = b.Width - Pad * 2;

        // History -----------------------------------------------------------
        var hist = new Rect(Pad, Pad + 14, w, HistoryH);
        ctx.DrawText(Text("FRAME TIME · LAST 300 FRAMES", 10, Ui.Muted), new Point(Pad, Pad - 2));
        ctx.FillRectangle(Brush(Ui.Deep), hist, 4);
        double scale = 33.3;
        for (int i = 0; i < n; i++) scale = Math.Max(scale, Profiler.GetFrame(i)!.Milliseconds * 1.1);
        foreach (var (ms, label) in new[] { (16.67, "60 fps"), (33.3, "30 fps") })
        {
            if (ms > scale) continue;
            double y = hist.Bottom - ms / scale * hist.Height;
            ctx.DrawLine(new Pen(Brush(Ui.Line), 1, new DashStyle([4, 4], 0)), new Point(hist.X, y), new Point(hist.Right, y));
            ctx.DrawText(Text(label, 9.5, Ui.Dim, mono: true), new Point(hist.Right - 40, y - 13));
        }
        double bw = hist.Width / Profiler.HistoryLength;
        for (int i = 0; i < n; i++)
        {
            var f = Profiler.GetFrame(i)!;
            double x = hist.Right - (i + 1) * bw;
            double h = Math.Max(1, f.Milliseconds / scale * hist.Height);
            var c = f.Milliseconds > 33.3 ? Ui.Coral : f.Milliseconds > 16.67 ? Ui.Amber : Ui.Cyan;
            bool sel = i == Math.Max(0, Selected) && n > 0;
            ctx.FillRectangle(Brush(c, sel ? 1 : 0.55), new Rect(x, hist.Bottom - h, Math.Max(1, bw - 0.6), h));
            if (sel && Selected >= 0) ctx.DrawRectangle(new Pen(Brush(Ui.Text), 1), new Rect(x - 1, hist.Y, bw + 1, hist.Height));
        }

        // Flame -------------------------------------------------------------
        double top = hist.Bottom + 26;
        var frame = Profiler.GetFrame(Math.Max(0, Selected));
        ctx.DrawText(Text(frame == null ? "FRAME" : $"FRAME {frame.Index} · {frame.Milliseconds:0.00} ms", 10, Ui.Muted), new Point(Pad, top - 16));
        if (frame == null)
        {
            ctx.DrawText(Text("No frames recorded yet.", 12, Ui.Dim), new Point(Pad, top + 8));
            return;
        }
        var samples = frame.Samples;
        double total = Math.Max(0.001, frame.Milliseconds);
        int maxDepth = 0;
        foreach (var s in samples) maxDepth = Math.Max(maxDepth, s.Depth);
        var area = new Rect(Pad, top, w, (maxDepth + 1) * RowH);
        ctx.FillRectangle(Brush(Ui.Deep), area.Inflate(new Thickness(0, 0, 0, 2)), 4);
        // Ticks every millisecond (or coarser).
        double step = total > 20 ? 5 : total > 8 ? 2 : total > 2 ? 0.5 : 0.1;
        for (double t = step; t < total; t += step)
        {
            double x = area.X + t / total * area.Width;
            ctx.DrawLine(new Pen(Brush(Ui.Line, 0.6), 1), new Point(x, area.Y), new Point(x, area.Bottom));
            ctx.DrawText(Text(t.ToString("0.#", CultureInfo.InvariantCulture) + "ms", 9, Ui.Dim, mono: true), new Point(x + 2, area.Bottom + 3));
        }
        for (int i = 0; i < samples.Length; i++)
        {
            var s = samples[i];
            double x0 = area.X + frame.ToFrameMs(s.Start) / total * area.Width;
            double x1 = area.X + frame.ToFrameMs(s.End) / total * area.Width;
            var r = new Rect(x0, area.Y + s.Depth * RowH + 1, Math.Max(1.5, x1 - x0 - 1), RowH - 2);
            string root = s.Name;
            for (int p = s.Parent; p >= 0; p = samples[p].Parent) root = samples[p].Name;
            var c = PhaseColor(s.Depth == 0 ? s.Name : root);
            ctx.FillRectangle(Brush(c, s.Depth == 0 ? 0.9 : 0.55), r, 2);
            if (r.Width > 46)
            {
                var label = Text($"{s.Name} {s.Milliseconds:0.00}", 10.5, s.Depth == 0 ? Ui.Ink : Ui.Text);
                label.MaxTextWidth = r.Width - 6;
                label.MaxLineCount = 1;
                label.Trimming = TextTrimming.CharacterEllipsis;
                using (ctx.PushClip(r)) ctx.DrawText(label, new Point(r.X + 4, r.Y + 3));
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var p = e.GetPosition(this);
        var hist = new Rect(Pad, Pad + 14, Bounds.Width - Pad * 2, HistoryH);
        if (!hist.Contains(p) || Profiler.FrameCount == 0) return;
        double bw = hist.Width / Profiler.HistoryLength;
        int ago = (int)((hist.Right - p.X) / bw);
        Selected = Math.Clamp(ago, 0, Profiler.FrameCount - 1);
        FrameClicked?.Invoke();
        InvalidateVisual();
    }
}

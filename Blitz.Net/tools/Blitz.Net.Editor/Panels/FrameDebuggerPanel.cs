using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Blitz.Net.Graphics;
using RectI = Blitz.Net.Mathematics.RectI;
using BColor = Blitz.Net.Mathematics.Color;
using AColor = Avalonia.Media.Color;
using Rect = Blitz.Net.Mathematics.Rect;

namespace Blitz.Net.Editor.App.Panels;

internal sealed class FrameDebuggerPanelFactory : IEditorPanel
{
    public string Id => "framedebugger";
    public string Title => "Frame debugger";
    public DockArea DefaultDock => DockArea.Bottom;
    public Control CreateControl(EditorContext context) => new FrameDebuggerPanel(context);
}

/// <summary>One frame's batches, recorded through <see cref="SpriteBatch.Observer"/>.</summary>
internal sealed class CapturedFrame
{
    public sealed record Batch(int Index, RectI Scissor, uint[] Before, int Width, int Height, DrawCommand[] Commands);

    public List<Batch> Batches { get; } = [];
    public Texture2D? Final { get; set; }
    public string Source { get; set; } = "";
    public int CommandCount => Batches.Sum(b => b.Commands.Length);

    /// <summary>
    /// Captures the next frame of <paramref name="game"/>: installs an observer, ticks the game once with zero
    /// elapsed time, and keeps only batches drawn into that game's framebuffer. The pixels of the target are
    /// copied at the start of each batch, so a replay starts from exactly what the batch drew over (lighting and
    /// post effects from earlier passes included).
    /// </summary>
    public static CapturedFrame Capture(Game game, string source)
    {
        var frame = new CapturedFrame { Source = source };
        var observer = new Recorder(frame, game);
        var previous = SpriteBatch.Observer;
        SpriteBatch.Observer = observer;
        try { game.Tick(0); }
        finally { SpriteBatch.Observer = previous; }
        frame.Final = game.Framebuffer.Clone();
        return frame;
    }

    private sealed class Recorder(CapturedFrame frame, Game game) : IBatchObserver
    {
        public void OnBatch(Texture2D target, RectI scissor, ReadOnlySpan<DrawCommand> commands)
        {
            if (target != game.Framebuffer) return;
            frame.Batches.Add(new Batch(frame.Batches.Count, scissor, (uint[])target.Pixels.Clone(), target.Width, target.Height, commands.ToArray()));
        }
    }

    /// <summary>Renders batch <paramref name="batch"/> up to and including command <paramref name="upTo"/> with the CPU rasterizer.</summary>
    public Texture2D Replay(int batch, int upTo)
    {
        var b = Batches[batch];
        var tex = new Texture2D(b.Width, b.Height, (uint[])b.Before.Clone());
        Span<Vector2> pts = stackalloc Vector2[4];
        for (int i = 0; i <= upTo && i < b.Commands.Length; i++)
        {
            ref readonly var c = ref b.Commands[i];
            switch (c.Kind)
            {
                case DrawKind.Sprite: Rasterizer.DrawSprite(tex, b.Scissor, c.Texture!, c.Source, c.Transform, c.Color, c.Blend); break;
                case DrawKind.Convex:
                    pts[0] = c.P0; pts[1] = c.P1; pts[2] = c.P2; pts[3] = c.P3;
                    Rasterizer.FillConvex(tex, b.Scissor, pts[..c.PointCount], c.Color, c.Blend);
                    break;
                case DrawKind.Circle: Rasterizer.FillCircle(tex, b.Scissor, c.P0, c.Radius, c.InnerRadius, c.Color, c.Blend); break;
            }
        }
        return tex;
    }

    public static Rect Bounds(in DrawCommand c)
    {
        switch (c.Kind)
        {
            case DrawKind.Sprite:
            {
                var m = c.Transform;
                Vector2 a = Vector2.Transform(Vector2.Zero, m), b = Vector2.Transform(new Vector2(c.Source.Width, 0), m),
                    d = Vector2.Transform(new Vector2(0, c.Source.Height), m), e = Vector2.Transform(new Vector2(c.Source.Width, c.Source.Height), m);
                return Rect.FromMinMax(Vector2.Min(Vector2.Min(a, b), Vector2.Min(d, e)), Vector2.Max(Vector2.Max(a, b), Vector2.Max(d, e)));
            }
            case DrawKind.Circle:
                return Rect.FromCenter(c.P0, new Vector2(c.Radius * 2));
            default:
                var min = Vector2.Min(Vector2.Min(c.P0, c.P1), c.P2);
                var max = Vector2.Max(Vector2.Max(c.P0, c.P1), c.P2);
                if (c.PointCount == 4) { min = Vector2.Min(min, c.P3); max = Vector2.Max(max, c.P3); }
                return Rect.FromMinMax(min, max);
        }
    }
}

/// <summary>
/// Captures one frame's sprite batches and lets you step through the draw commands: the preview shows the frame
/// drawn up to the selected command, with that command's bounds highlighted.
/// </summary>
internal sealed class FrameDebuggerPanel : DockPanel
{
    private readonly EditorContext _ctx;
    private readonly ListBox _list = new() { Background = Brushes.Transparent };
    private readonly Image _preview = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _detail = new() { FontFamily = Ui.Mono, FontSize = 11, Foreground = Ui.B(Ui.Muted), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _position = Ui.MonoText("", 11);
    private readonly Slider _slider = new() { Minimum = 0, Maximum = 0, Width = 260, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
    private readonly List<(int Batch, int Command)> _flat = [];
    private CapturedFrame? _frame;
    private WriteableBitmap? _bitmap;
    private bool _syncing;

    public FrameDebuggerPanel(EditorContext ctx)
    {
        _ctx = ctx;
        RenderOptions.SetBitmapInterpolationMode(_preview, BitmapInterpolationMode.None);
        var capture = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Icons.Make(Icons.Capture, 14), new TextBlock { Text = "Capture frame", FontSize = 12 } } } };
        capture.Classes.Add("accent");
        capture.Click += (_, _) => CaptureNow();
        var first = Ui.IconButton(Icons.ChevronLeft, "Previous command (,)", () => Step(-1));
        var next = Ui.IconButton(Icons.ChevronRight, "Next command (.)", () => Step(1));
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(8, 6) };
        bar.Children.Add(capture);
        bar.Children.Add(Ui.Separator());
        bar.Children.Add(first);
        bar.Children.Add(_slider);
        bar.Children.Add(next);
        bar.Children.Add(_position);
        var barBorder = new Border { Child = bar, BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(0, 0, 0, 1) };
        SetDock(barBorder, Dock.Top);
        Children.Add(barBorder);

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("380,5,*") };
        body.Children.Add(_list);
        var split = new GridSplitter { Background = Ui.B(Ui.Deep), ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(split, 1);
        body.Children.Add(split);
        var right = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Background = Ui.B(Ui.Deep) };
        right.Children.Add(new Border { Child = _preview, Margin = new Thickness(10), Background = new SolidColorBrush(AColor.Parse("#0B0919")) });
        var detailBox = new Border { Child = _detail, Padding = new Thickness(12, 6, 12, 8), Background = Ui.B(Ui.Ink), BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(detailBox, 1);
        right.Children.Add(detailBox);
        Grid.SetColumn(right, 2);
        body.Children.Add(right);
        Children.Add(body);

        _list.SelectionChanged += (_, _) =>
        {
            if (_syncing || _list.SelectedItem is not ListBoxItem { Tag: int flat }) return;
            Show(flat);
        };
        _slider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty && !_syncing && _flat.Count > 0) Show((int)Math.Round(_slider.Value));
        };
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.OemComma) { Step(-1); e.Handled = true; }
            if (e.Key == Key.OemPeriod) { Step(1); e.Handled = true; }
        };
        _detail.Text = "Capture a frame to list its draw batches and commands. Captures the game view while playing, otherwise the editor viewport.";
    }

    private int _current;

    public void Step(int d)
    {
        if (_flat.Count == 0) return;
        Show(Math.Clamp(_current + d, 0, _flat.Count - 1));
    }

    /// <summary>Shows the first captured command matching <paramref name="match"/>; returns false if none does.</summary>
    public bool ShowFirst(Func<DrawCommand, bool> match)
    {
        if (_frame == null) return false;
        for (int i = 0; i < _flat.Count; i++)
            if (match(_frame.Batches[_flat[i].Batch].Commands[_flat[i].Command])) { Show(i); return true; }
        return false;
    }

    public void CaptureNow()
    {
        var game = _ctx.PlayGame ?? _ctx.ViewportGame;
        if (game == null) return;
        _frame = CapturedFrame.Capture(game, _ctx.PlayGame != null ? "game view" : "editor viewport");
        _ctx.Log($"Captured a frame of the {_frame.Source}: {_frame.Batches.Count} batches, {_frame.CommandCount} draw commands.");
        BuildList();
        if (_flat.Count > 0) Show(_flat.Count - 1);
    }

    private void BuildList()
    {
        _flat.Clear();
        _list.Items.Clear();
        if (_frame == null) return;
        foreach (var b in _frame.Batches)
        {
            var header = new ListBoxItem { IsEnabled = false, Content = BatchHeader(b) };
            _list.Items.Add(header);
            for (int i = 0; i < b.Commands.Length; i++)
            {
                _list.Items.Add(new ListBoxItem { Tag = _flat.Count, Content = CommandRow(_flat.Count, b.Commands[i]) });
                _flat.Add((b.Index, i));
            }
        }
        _syncing = true;
        _slider.Maximum = Math.Max(0, _flat.Count - 1);
        _syncing = false;
    }

    private static Control BatchHeader(CapturedFrame.Batch b)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(8, 8, 8, 3) };
        s.Children.Add(Ui.Caption($"Batch {b.Index + 1}", 10.5, Ui.Amber));
        s.Children.Add(Ui.T($"{b.Commands.Length} commands · scissor {b.Scissor.Width}×{b.Scissor.Height}", 11, Ui.Dim));
        return s;
    }

    private static Control CommandRow(int flat, in DrawCommand c)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("44,58,62,*"), Margin = new Thickness(8, 1) };
        g.Children.Add(Ui.MonoText("#" + flat, 11, Ui.Dim));
        var kindColor = c.Kind switch { DrawKind.Sprite => Color.Parse("#FF8A5B"), DrawKind.Circle => Ui.Violet, _ => Ui.Cyan };
        var kind = Ui.T(c.Kind.ToString(), 11.5, kindColor, FontWeight.SemiBold);
        Grid.SetColumn(kind, 1);
        g.Children.Add(kind);
        var blend = Ui.T(c.Blend.ToString(), 11, Ui.Muted);
        Grid.SetColumn(blend, 2);
        g.Children.Add(blend);
        var r = CapturedFrame.Bounds(c);
        string what = c.Kind == DrawKind.Sprite ? $"{Short(c.Texture?.Name)} {c.Source.Width}×{c.Source.Height}" : $"{r.Width:0}×{r.Height:0} at {r.X:0},{r.Y:0}";
        var desc = Ui.T(what, 11, Ui.Text, font: Ui.Mono);
        Grid.SetColumn(desc, 3);
        g.Children.Add(desc);
        return g;
    }

    private static string Short(string? name) => name == null ? "(texture)" : name.Length > 26 ? "…" + name[^25..] : name;

    private void Show(int flat)
    {
        if (_frame == null || flat < 0 || flat >= _flat.Count) return;
        _current = flat;
        var (bi, ci) = _flat[flat];
        var tex = _frame.Replay(bi, ci);
        var cmd = _frame.Batches[bi].Commands[ci];
        var r = CapturedFrame.Bounds(cmd);
        Highlight(tex, r);
        Present(tex);
        _syncing = true;
        _slider.Value = flat;
        foreach (var item in _list.Items.OfType<ListBoxItem>())
            if (item.Tag is int t && t == flat) { _list.SelectedItem = item; _list.ScrollIntoView(item); break; }
        _syncing = false;
        _position.Text = $"{flat + 1} / {_flat.Count}";
        var col = new BColor(cmd.Color).ToString();
        _detail.Text =
            FormattableString.Invariant($"batch {bi + 1}  command {ci + 1}/{_frame.Batches[bi].Commands.Length}   {cmd.Kind} · {cmd.Blend} · tint {col} (premultiplied)\n") +
            FormattableString.Invariant($"bounds  x {r.X:0.#}  y {r.Y:0.#}  w {r.Width:0.#}  h {r.Height:0.#}   rows {cmd.MinY}–{cmd.MaxY}") +
            (cmd.Kind == DrawKind.Sprite ? FormattableString.Invariant($"\nsource {cmd.Source}   texture {cmd.Texture?.Name ?? "(unnamed)"}  {cmd.Texture?.Width}×{cmd.Texture?.Height}") : "");
        _detail.Foreground = Ui.B(Ui.Text);
    }

    private static void Highlight(Texture2D tex, Rect r)
    {
        var clip = tex.Bounds;
        uint amber = new BColor(255, 196, 0).Premultiplied();
        uint fill = new BColor(255, 196, 0, 40).Premultiplied();
        Rasterizer.FillRect(tex, clip, r, fill, BlendMode.Alpha);
        Rasterizer.FillRect(tex, clip, new Rect(r.X - 1, r.Y - 1, r.Width + 2, 1), amber, BlendMode.Alpha);
        Rasterizer.FillRect(tex, clip, new Rect(r.X - 1, r.Bottom, r.Width + 2, 1), amber, BlendMode.Alpha);
        Rasterizer.FillRect(tex, clip, new Rect(r.X - 1, r.Y, 1, r.Height), amber, BlendMode.Alpha);
        Rasterizer.FillRect(tex, clip, new Rect(r.Right, r.Y, 1, r.Height), amber, BlendMode.Alpha);
    }

    private void Present(Texture2D tex)
    {
        if (_bitmap == null || _bitmap.PixelSize.Width != tex.Width || _bitmap.PixelSize.Height != tex.Height)
            _bitmap = new WriteableBitmap(new PixelSize(tex.Width, tex.Height), new global::Avalonia.Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
        using (var fb = _bitmap.Lock())
        {
            unsafe
            {
                fixed (uint* src = tex.Pixels)
                    for (int y = 0; y < tex.Height; y++)
                        Buffer.MemoryCopy(src + (long)y * tex.Width, (byte*)fb.Address + (long)y * fb.RowBytes, fb.RowBytes, tex.Width * 4L);
            }
        }
        _preview.Source = null;
        _preview.Source = _bitmap;
        _preview.InvalidateVisual();
    }
}

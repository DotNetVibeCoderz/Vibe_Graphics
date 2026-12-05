using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Blitz.Net.Editor.App.Panels;

/// <summary>An inspector value editor. <see cref="SetJson"/> refreshes it from the node without committing.</summary>
internal interface IFieldEditor
{
    Control View { get; }
    void SetJson(string json);
}

/// <summary>Commits a raw JSON value; a non-zero merge id coalesces a drag into one undo step.</summary>
internal delegate void Commit(string json, long mergeId);

internal static class Scrub
{
    private static long _session = 1;

    /// <summary>Makes <paramref name="handle"/> a horizontal scrubber: dragging changes the value by <paramref name="step"/> per pixel.</summary>
    public static void Attach(Control handle, Func<double> get, double step, Action<double, long> set)
    {
        handle.Cursor = new Cursor(StandardCursorType.SizeWestEast);
        double startValue = 0, startX = 0;
        long session = 0;
        handle.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            startValue = get();
            startX = e.GetPosition(handle).X;
            session = Interlocked.Increment(ref _session);
            e.Pointer.Capture(handle);
            e.Handled = true;
        };
        handle.PointerMoved += (_, e) =>
        {
            if (session == 0) return;
            double dx = e.GetPosition(handle).X - startX;
            double mult = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : e.KeyModifiers.HasFlag(KeyModifiers.Alt) ? 0.1 : 1;
            set(startValue + Math.Round(dx) * step * mult, session);
        };
        handle.PointerReleased += (_, e) => { session = 0; e.Pointer.Capture(null); };
    }

    public static string Format(double v, bool integer) =>
        integer ? Math.Round(v).ToString(CultureInfo.InvariantCulture) : Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

    public static bool TryParse(string? s, out double v) =>
        double.TryParse(s?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
}

/// <summary>A numeric text box with an optional scrub handle (axis letter) on its left.</summary>
internal sealed class NumberBox : Border
{
    private readonly TextBox _box = new() { MinWidth = 0, Classes = { "mono" } };
    private readonly bool _integer;
    private double _value;

    public NumberBox(string? axis, Color axisColor, double step, bool integer, Action<double, long> commit)
    {
        _integer = integer;
        Child = _box;
        _box.HorizontalContentAlignment = HorizontalAlignment.Left;
        if (axis != null)
        {
            var handle = new Border
            {
                Width = 18, Background = Brushes.Transparent, Margin = new Thickness(2, 0, 0, 0),
                Child = new TextBlock { Text = axis, FontFamily = Ui.Display, FontWeight = FontWeight.Bold, FontSize = 11, Foreground = new SolidColorBrush(axisColor), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            ToolTip.SetTip(handle, "Drag to scrub (Shift ×10, Alt ×0.1)");
            Scrub.Attach(handle, () => _value, step, (v, s) => { SetValue(v); commit(_value, s); });
            _box.InnerLeftContent = handle;
        }
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { CommitText(commit); e.Handled = true; }
            else if (e.Key == Key.Escape) { SetValue(_value, force: true); e.Handled = true; }
        };
        _box.LostFocus += (_, _) => CommitText(commit);
    }

    public double Value => _value;

    private void CommitText(Action<double, long> commit)
    {
        if (Scrub.TryParse(_box.Text, out var v))
        {
            if (_integer) v = Math.Round(v);
            if (v != _value) { _value = v; commit(v, 0); }
        }
        SetValue(_value, force: true);
    }

    public void SetValue(double v, bool force = false)
    {
        _value = _integer ? Math.Round(v) : v;
        if (force || !_box.IsFocused) _box.Text = Scrub.Format(_value, _integer);
    }
}

internal sealed class NumberEditor : IFieldEditor
{
    private readonly NumberBox _box;
    private readonly bool _angle;

    public NumberEditor(FieldKind kind, double step, Commit commit, Control? rowLabel)
    {
        _angle = kind == FieldKind.Angle;
        bool integer = kind == FieldKind.Int;
        _box = new NumberBox(null, Ui.Muted, step, integer, (v, s) => commit(ToJson(v), s));
        if (rowLabel != null) Scrub.Attach(rowLabel, () => _box.Value, step, (v, s) => { _box.SetValue(v); commit(ToJson(_box.Value), s); });
        if (_angle)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            g.Children.Add(_box);
            var deg = Ui.T("deg", 10.5, Ui.Dim, font: Ui.Mono);
            deg.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(deg, 1);
            g.Children.Add(deg);
            View = g;
        }
        else View = _box;
    }

    public Control View { get; }

    private string ToJson(double v) => (_angle ? (float)(v * Math.PI / 180) : (float)v).ToString("R", CultureInfo.InvariantCulture);

    public void SetJson(string json)
    {
        double v = double.Parse(json, CultureInfo.InvariantCulture);
        _box.SetValue(_angle ? Math.Round(v * 180 / Math.PI, 3) : v);
    }
}

internal sealed class VectorEditor : IFieldEditor
{
    private readonly NumberBox[] _boxes;
    private readonly bool _integer;

    /// <summary>Two (Vector2) or four (RectI: X, Y, W, H) components.</summary>
    public VectorEditor(int count, double step, Commit commit)
    {
        _integer = count == 4;
        string[] axes = count == 2 ? ["X", "Y"] : ["X", "Y", "W", "H"];
        Color[] colors = [Ui.Coral, Ui.Green, Ui.Cyan, Ui.Cyan];
        _boxes = new NumberBox[count];
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,4,*"), RowDefinitions = new RowDefinitions(count == 4 ? "Auto,4,Auto" : "Auto") };
        for (int i = 0; i < count; i++)
        {
            _boxes[i] = new NumberBox(axes[i], colors[i], step, _integer, (_, s) => commit(Json(), s));
            Grid.SetColumn(_boxes[i], (i % 2) * 2);
            Grid.SetRow(_boxes[i], (i / 2) * 2);
            g.Children.Add(_boxes[i]);
        }
        View = g;
    }

    public Control View { get; }

    private string Json() => "[" + string.Join(",", _boxes.Select(b => _integer ? Math.Round(b.Value).ToString(CultureInfo.InvariantCulture) : ((float)b.Value).ToString("R", CultureInfo.InvariantCulture))) + "]";

    public void SetJson(string json)
    {
        using var d = JsonDocument.Parse(json);
        int i = 0;
        foreach (var e in d.RootElement.EnumerateArray())
            if (i < _boxes.Length) _boxes[i++].SetValue(e.GetDouble());
    }
}

internal sealed class BoolEditor : IFieldEditor
{
    private readonly CheckBox _check = new() { MinHeight = 22, Padding = new Thickness(4, 0) };
    private bool _setting;

    public BoolEditor(Commit commit)
    {
        _check.IsCheckedChanged += (_, _) => { if (!_setting) commit(_check.IsChecked == true ? "true" : "false", 0); };
        View = _check;
    }

    public Control View { get; }

    public void SetJson(string json)
    {
        _setting = true;
        _check.IsChecked = json == "true";
        _check.Content = Ui.T(json == "true" ? "On" : "Off", 11.5, json == "true" ? Ui.Text : Ui.Muted, font: Ui.Mono);
        _setting = false;
    }
}

internal sealed class TextEditor : IFieldEditor
{
    private readonly TextBox _box;
    private string _value = "";
    private readonly bool _raw;

    /// <summary>A string (or, with <paramref name="rawJson"/>, any JSON value) committed on Enter or focus loss.</summary>
    public TextEditor(Commit commit, bool rawJson = false, bool mono = false)
    {
        _raw = rawJson;
        _box = new TextBox { AcceptsReturn = rawJson, TextWrapping = rawJson ? TextWrapping.Wrap : TextWrapping.NoWrap };
        if (mono || rawJson) _box.Classes.Add("mono");
        void Apply()
        {
            string text = _box.Text ?? "";
            if (text == _value) return;
            string json;
            if (_raw)
            {
                try { using var _ = JsonDocument.Parse(text); json = text; }
                catch (JsonException) { _box.Text = _value; return; }
            }
            else json = JsonSerializer.Serialize(text, EditorJson.Default.String);
            _value = text;
            commit(json, 0);
        }
        _box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && (!_raw || e.KeyModifiers.HasFlag(KeyModifiers.Control))) { Apply(); e.Handled = true; }
            if (e.Key == Key.Escape) { _box.Text = _value; e.Handled = true; }
        };
        _box.LostFocus += (_, _) => Apply();
        View = _box;
    }

    public Control View { get; }

    public TextBox Box => _box;

    public void SetJson(string json)
    {
        if (_raw) _value = json;
        else
        {
            using var d = JsonDocument.Parse(json);
            _value = d.RootElement.ValueKind == JsonValueKind.String ? d.RootElement.GetString() ?? "" : json;
        }
        if (!_box.IsFocused) _box.Text = _value;
    }
}

/// <summary>A project asset path: text box, picker of matching project files, and a drop target for the asset browser.</summary>
internal sealed class AssetPathEditor : IFieldEditor
{
    private readonly TextEditor _text;

    public AssetPathEditor(EditorContext ctx, string[]? extensions, Commit commit)
    {
        _text = new TextEditor(commit, mono: true);
        var pick = new Button { Content = Icons.Make(Icons.Folder, 14), Margin = new Thickness(4, 0, 0, 0) };
        pick.Classes.Add("icon");
        ToolTip.SetTip(pick, "Choose from the project");
        var flyout = new MenuFlyout();
        flyout.Opening += (_, _) =>
        {
            flyout.Items.Clear();
            var items = ctx.Project?.EnumerateAssets().Where(a => extensions == null || extensions.Any(x => a.Path.EndsWith(x, StringComparison.OrdinalIgnoreCase))).ToList() ?? [];
            if (items.Count == 0) flyout.Items.Add(new MenuItem { Header = "No matching files in the project", IsEnabled = false });
            foreach (var a in items)
            {
                var mi = new MenuItem { Header = a.Path };
                mi.Click += (_, _) => commit(JsonSerializer.Serialize(a.Path, EditorJson.Default.String), 0);
                flyout.Items.Add(mi);
            }
        };
        pick.Flyout = flyout;
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        g.Children.Add(_text.View);
        Grid.SetColumn(pick, 1);
        g.Children.Add(pick);
        DragDrop.SetAllowDrop(_text.Box, true);
        _text.Box.AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = e.Data.Contains(Viewport.SceneViewport.AssetDragFormat) ? DragDropEffects.Link : DragDropEffects.None; e.Handled = true; });
        _text.Box.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (e.Data.Get(Viewport.SceneViewport.AssetDragFormat) is string p) commit(JsonSerializer.Serialize(p, EditorJson.Default.String), 0);
            e.Handled = true;
        });
        View = g;
    }

    public Control View { get; }
    public void SetJson(string json) => _text.SetJson(json);
}

/// <summary>Colour field: swatch (opens the picker) plus an editable #RRGGBBAA hex box.</summary>
internal sealed class ColorEditor : IFieldEditor
{
    private readonly Border _swatch = new() { Width = 34, Height = 24, CornerRadius = new CornerRadius(4), BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand) };
    private readonly TextEditor _hex;
    private readonly ColorPicker _picker = new();
    private Color _color;

    public ColorEditor(Commit commit)
    {
        _hex = new TextEditor((json, s) =>
        {
            var text = JsonSerializer.Deserialize(json, EditorJson.Default.String) ?? "";
            if (TryParseRgba(text, out var c)) commit(Quote(ToRgba(c)), s);
            else SetJson(Quote(ToRgba(_color)));
        }, mono: true);
        var flyout = new Flyout { Content = _picker, Placement = PlacementMode.LeftEdgeAlignedTop };
        FlyoutBase.SetAttachedFlyout(_swatch, flyout);
        _swatch.PointerPressed += (_, _) => { _picker.Color = _color; FlyoutBase.ShowAttachedFlyout(_swatch); };
        long session = 0;
        _picker.ColorChanging += c => { if (session == 0) session = DateTime.UtcNow.Ticks; SetColor(c); commit(Quote(ToRgba(c)), session); };
        _picker.ColorCommitted += () => session = 0;
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        g.Children.Add(new Border { Background = Checker(), CornerRadius = new CornerRadius(4), Child = _swatch });
        _hex.View.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(_hex.View, 1);
        g.Children.Add(_hex.View);
        View = g;
    }

    public Control View { get; }

    private static string Quote(string s) => "\"" + s + "\"";

    public void SetJson(string json)
    {
        var text = JsonSerializer.Deserialize(json, EditorJson.Default.String) ?? "#FFFFFFFF";
        if (TryParseRgba(text, out var c)) SetColor(c);
    }

    private void SetColor(Color c)
    {
        _color = c;
        _swatch.Background = new SolidColorBrush(c);
        _hex.SetJson(Quote(ToRgba(c)));
    }

    /// <summary>Blitz colours are #RRGGBB or #RRGGBBAA (alpha last, unlike Avalonia's #AARRGGBB).</summary>
    public static bool TryParseRgba(string s, out Color c)
    {
        c = default;
        s = s.Trim().TrimStart('#');
        if ((s.Length != 6 && s.Length != 8) || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return false;
        c = s.Length == 6 ? Color.FromArgb(255, (byte)(v >> 16), (byte)(v >> 8), (byte)v) : Color.FromArgb((byte)v, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8));
        return true;
    }

    public static string ToRgba(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}";

    public static IBrush Checker()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#3A3468")), Geometry = new RectangleGeometry(new Rect(0, 0, 8, 8)) });
        group.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#26224C")), Geometry = new RectangleGeometry(new Rect(0, 0, 4, 4)) });
        group.Children.Add(new GeometryDrawing { Brush = new SolidColorBrush(Color.Parse("#26224C")), Geometry = new RectangleGeometry(new Rect(4, 4, 4, 4)) });
        return new DrawingBrush(group) { TileMode = TileMode.Tile, DestinationRect = new RelativeRect(0, 0, 8, 8, RelativeUnit.Absolute) };
    }
}

/// <summary>A compact HSV picker: saturation/value square, hue strip and alpha strip.</summary>
internal sealed class ColorPicker : Control
{
    private const double W = 220, SvH = 150, Bar = 14, Gap = 8;
    private double _h, _s, _v, _a = 1;
    private int _drag = -1;

    public ColorPicker()
    {
        Width = W; Height = SvH + Gap + Bar + Gap + Bar;
        Margin = new Thickness(4);
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public event Action<Color>? ColorChanging;
    public event Action? ColorCommitted;

    public Color Color
    {
        get => FromHsv(_h, _s, _v, _a);
        set { ToHsv(value, out _h, out _s, out _v); _a = value.A / 255.0; InvalidateVisual(); }
    }

    public override void Render(DrawingContext ctx)
    {
        var hue = FromHsv(_h, 1, 1, 1);
        var sv = new Rect(0, 0, W, SvH);
        ctx.DrawRectangle(new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative), GradientStops = { new GradientStop(Colors.White, 0), new GradientStop(hue, 1) } }, null, sv, 4, 4);
        ctx.DrawRectangle(new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.FromArgb(0, 0, 0, 0), 0), new GradientStop(Colors.Black, 1) } }, null, sv, 4, 4);
        var p = new Point(_s * W, (1 - _v) * SvH);
        ctx.DrawEllipse(null, new Pen(Brushes.White, 2), p, 6, 6);
        ctx.DrawEllipse(null, new Pen(Brushes.Black, 1), p, 7.5, 7.5);

        var hueRect = new Rect(0, SvH + Gap, W, Bar);
        var hueBrush = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative) };
        for (int i = 0; i <= 6; i++) hueBrush.GradientStops.Add(new GradientStop(FromHsv(i / 6.0, 1, 1, 1), i / 6.0));
        ctx.DrawRectangle(hueBrush, null, hueRect, 3, 3);
        Marker(ctx, hueRect, _h);

        var alphaRect = new Rect(0, SvH + Gap * 2 + Bar, W, Bar);
        ctx.DrawRectangle(ColorEditor.Checker(), null, alphaRect, 3, 3);
        var opaque = FromHsv(_h, _s, _v, 1);
        ctx.DrawRectangle(new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative), GradientStops = { new GradientStop(Color.FromArgb(0, opaque.R, opaque.G, opaque.B), 0), new GradientStop(opaque, 1) } }, null, alphaRect, 3, 3);
        Marker(ctx, alphaRect, _a);
    }

    private static void Marker(DrawingContext ctx, Rect bar, double t)
    {
        double x = bar.X + t * bar.Width;
        ctx.DrawRectangle(null, new Pen(Brushes.White, 2), new Rect(x - 3, bar.Y - 2, 6, bar.Height + 4), 2, 2);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var p = e.GetPosition(this);
        _drag = p.Y < SvH + Gap / 2 ? 0 : p.Y < SvH + Gap + Bar + Gap / 2 ? 1 : 2;
        e.Pointer.Capture(this);
        Update(p);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (_drag >= 0) Update(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _drag = -1;
        e.Pointer.Capture(null);
        ColorCommitted?.Invoke();
    }

    private void Update(Point p)
    {
        double x = Math.Clamp(p.X / W, 0, 1);
        switch (_drag)
        {
            case 0: _s = x; _v = 1 - Math.Clamp(p.Y / SvH, 0, 1); break;
            case 1: _h = Math.Min(x, 0.9999); break;
            case 2: _a = x; break;
        }
        InvalidateVisual();
        ColorChanging?.Invoke(Color);
    }

    private static Color FromHsv(double h, double s, double v, double a)
    {
        double r = v, g = v, b = v;
        if (s > 0)
        {
            double hh = (h % 1) * 6;
            int i = (int)hh;
            double f = hh - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
            (r, g, b) = i switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
        }
        return Color.FromArgb((byte)Math.Round(a * 255), (byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }

    private static void ToHsv(Color c, out double h, out double s, out double v)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        v = max;
        s = max == 0 ? 0 : d / max;
        if (d == 0) h = 0;
        else if (max == r) h = ((g - b) / d % 6 + 6) % 6 / 6;
        else if (max == g) h = ((b - r) / d + 2) / 6;
        else h = ((r - g) / d + 4) / 6;
    }
}

/// <summary>Source-generated JSON for the few strings the editor serializes.</summary>
[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class EditorJson : System.Text.Json.Serialization.JsonSerializerContext;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Blitz.Net.Graphics;
using Path = Avalonia.Controls.Shapes.Path;

namespace Blitz.Net.Editor.Tools.Ui;

/// <summary>
/// The editor's design tokens, mirrored for plugins (the shell's own theme class is internal to the app):
/// ink-indigo surfaces, amber for anything live (playhead, active state, selection), cyan for data (keys, values,
/// paths). Chakra Petch for captions, Inter for UI text, JetBrains Mono for numbers.
/// </summary>
public static class Style
{
    public static readonly Color Deep = Color.Parse("#100D24");
    public static readonly Color Ink = Color.Parse("#16132E");
    public static readonly Color Panel = Color.Parse("#221E44");
    public static readonly Color PanelHi = Color.Parse("#2C2757");
    public static readonly Color Hover = Color.Parse("#353066");
    public static readonly Color Field = Color.Parse("#1A1739");
    public static readonly Color Line = Color.Parse("#3A3468");
    public static readonly Color Amber = Color.Parse("#FFC400");
    public static readonly Color Cyan = Color.Parse("#5EE6D0");
    public static readonly Color Text = Color.Parse("#ECEAF7");
    public static readonly Color Muted = Color.Parse("#9C97C4");
    public static readonly Color Dim = Color.Parse("#6E6998");
    public static readonly Color Coral = Color.Parse("#FF6B81");
    public static readonly Color Green = Color.Parse("#7BD88F");
    public static readonly Color Violet = Color.Parse("#B58CFF");
    public static readonly Color Orange = Color.Parse("#FF8A5B");
    public static readonly Color Sky = Color.Parse("#6CB4FF");

    /// <summary>Fonts live in the editor app's resources; these URIs resolve when running inside the editor.</summary>
    public static readonly FontFamily Display = new("avares://Blitz.Net.Editor/Assets/Fonts#Chakra Petch");
    public static readonly FontFamily Mono = new("avares://Blitz.Net.Editor/Assets/Fonts#JetBrains Mono");
    public static readonly FontFamily Body = new("fonts:Inter#Inter");
    public static readonly Typeface BodyFace = new(Body);
    public static readonly Typeface MonoFace = new(Mono);
    public static readonly Typeface DisplayFace = new(Display, FontStyle.Normal, FontWeight.SemiBold);

    public static IBrush B(Color c) => new SolidColorBrush(c);
    public static IBrush B(Color c, double opacity) => new SolidColorBrush(c, opacity);

    public static TextBlock T(string text, double size = 12.5, Color? color = null, FontWeight weight = FontWeight.Normal, FontFamily? font = null) => new()
    {
        Text = text, FontSize = size, Foreground = B(color ?? Text), FontWeight = weight, FontFamily = font ?? Body,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public static TextBlock MonoText(string text, double size = 11.5, Color? color = null) => T(text, size, color ?? Cyan, font: Mono);

    /// <summary>Chakra Petch uppercase caption (section headers, tabs).</summary>
    public static TextBlock Caption(string text, double size = 10.5, Color? color = null) => new()
    {
        Text = text.ToUpperInvariant(), FontFamily = Display, FontWeight = FontWeight.SemiBold, FontSize = size,
        LetterSpacing = 1.1, Foreground = B(color ?? Muted), VerticalAlignment = VerticalAlignment.Center,
    };

    public static Border Chip(string text, Color color, double size = 9.5) => new()
    {
        Background = B(color, 0.14), BorderBrush = B(color, 0.5), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 0, 4, 1), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontFamily = Display, FontWeight = FontWeight.Bold, FontSize = size, LetterSpacing = 0.8, Foreground = B(color) },
    };

    /// <summary>Section header in the inspector's style: caption plus a hairline rule.</summary>
    public static Control Section(string title, Control? trailing = null)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(12, 12, 12, 4) };
        g.Children.Add(Caption(title));
        var rule = new Border { Height = 1, Background = B(Line), Margin = new Thickness(8, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(rule, 1);
        g.Children.Add(rule);
        if (trailing != null) { Grid.SetColumn(trailing, 2); g.Children.Add(trailing); }
        return g;
    }

    public static Border Separator() => new() { Width = 1, Height = 18, Background = B(Line), Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A panel toolbar strip (bottom hairline), like the profiler's.</summary>
    public static Border Toolbar(Control content) => new()
    {
        Child = content, Padding = new Thickness(8, 5), BorderBrush = B(Line), BorderThickness = new Thickness(0, 0, 0, 1), Background = B(Panel),
    };

    public static Button IconButton(string path, string tooltip, Action onClick, bool stroke = true, string cls = "icon")
    {
        var b = new Button { Content = Icons.Make(path, 16, stroke) };
        b.Classes.Add(cls);
        ToolTip.SetTip(b, tooltip);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static ToggleButton IconToggle(string path, string tooltip, bool stroke = true)
    {
        var b = new ToggleButton { Content = Icons.Make(path, 16, stroke) };
        b.Classes.Add("icon");
        ToolTip.SetTip(b, tooltip);
        return b;
    }

    /// <summary>Icon plus label button (toolbar actions).</summary>
    public static Button LabelButton(string icon, string text, Action onClick, string? tooltip = null, bool stroke = true)
    {
        var b = new Button
        {
            Padding = new Thickness(8, 2), MinHeight = 24,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { Icons.Make(icon, 12, stroke), new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center } } },
        };
        if (tooltip != null) ToolTip.SetTip(b, tooltip);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static TextBox Box(string text = "", double width = double.NaN, bool mono = false)
    {
        var t = new TextBox { Text = text, Width = width, MinWidth = 0 };
        if (mono) t.Classes.Add("mono");
        return t;
    }

    public static ComboBox Combo(IEnumerable<string> items, string? selected = null, double width = double.NaN)
    {
        var c = new ComboBox { Width = width, MinHeight = 26, FontSize = 12 };
        foreach (var i in items) c.Items.Add(i);
        c.SelectedItem = selected;
        return c;
    }

    /// <summary>Empty-state message used when a panel has nothing to edit.</summary>
    public static Control EmptyState(string icon, string title, string text)
    {
        var s = new StackPanel { Margin = new Thickness(20, 28), Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        s.Children.Add(Icons.Make(icon, 32, brush: B(Line)));
        s.Children.Add(new TextBlock { Text = title, FontFamily = Display, FontSize = 15, Foreground = B(Text), HorizontalAlignment = HorizontalAlignment.Center });
        s.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = B(Muted), MaxWidth = 300 });
        return s;
    }

    /// <summary>Formats a float for display and JSON (invariant, up to 3 decimals).</summary>
    public static string F(double v, string format = "0.###") => v.ToString(format, System.Globalization.CultureInfo.InvariantCulture);

    public static bool TryParse(string? s, out float v) =>
        float.TryParse(s?.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v);

    /// <summary>
    /// Copies a premultiplied RGBA engine texture (or part of it) into an Avalonia bitmap, for palettes and thumbnails.
    /// </summary>
    public static WriteableBitmap ToBitmap(Texture2D texture, Mathematics.RectI? region = null)
    {
        var r = region ?? texture.Bounds;
        int w = Math.Max(1, r.Width), h = Math.Max(1, r.Height);
        var bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Premul);
        using var fb = bmp.Lock();
        unsafe
        {
            for (int y = 0; y < h; y++)
            {
                var dst = new Span<uint>((byte*)fb.Address + y * fb.RowBytes, w);
                int sy = r.Y + y;
                if (sy < 0 || sy >= texture.Height) { dst.Clear(); continue; }
                for (int x = 0; x < w; x++)
                {
                    int sx = r.X + x;
                    dst[x] = sx >= 0 && sx < texture.Width ? texture.Pixels[sy * texture.Width + sx] : 0;
                }
            }
        }
        return bmp;
    }

    /// <summary>Draws a checkerboard (transparency backdrop) in a rectangle.</summary>
    public static void Checker(DrawingContext ctx, Rect r, double cell = 8)
    {
        ctx.FillRectangle(B(Color.Parse("#1C1940")), r);
        var alt = B(Color.Parse("#232050"));
        for (double y = r.Y; y < r.Bottom; y += cell)
        for (double x = r.X; x < r.Right; x += cell)
            if (((int)((x - r.X) / cell) + (int)((y - r.Y) / cell)) % 2 == 0)
                ctx.FillRectangle(alt, new Rect(x, y, Math.Min(cell, r.Right - x), Math.Min(cell, r.Bottom - y)));
    }

    public static FormattedText Format(string s, double size, Color c, Typeface? face = null) =>
        new(s, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face ?? BodyFace, size, B(c));
}

/// <summary>Icon geometry (24×24 boxes), in the editor's line style.</summary>
public static class Icons
{
    public const string Pencil = "M4,20 L5,15.5 L15.5,5 L19,8.5 L8.5,19 Z M13.5,7 L17,10.5";
    public const string Rect = "M5,5 H19 V19 H5 Z";
    public const string Bucket = "M6,11 L12,5 L19,12 L13,18 Z M6,11 H19 M20,15 C21,17 21,18.5 20,19.5 C19,18.5 19,17 20,15 Z";
    public const string Line = "M5,19 L19,5 M5,19 A1.5,1.5 0 1 0 5,18.9 M19,5 A1.5,1.5 0 1 0 19,4.9";
    public const string Eraser = "M4,16 L12,8 L18,14 L12,20 H7 Z M9,11 L15,17 M12,20 H20";
    public const string Picker = "M14,4 L20,10 L17,13 L11,7 Z M13,9 L5,17 V19 H7 L15,11";
    public const string Terrain = "M3,19 L9,10 L13,15 L16,11 L21,19 Z M9,10 L11,13";
    public const string Layers = "M12,4 L21,9 L12,14 L3,9 Z M3,13.5 L12,18.5 L21,13.5";
    public const string Eye = "M2.5,12 C5.5,6.5 18.5,6.5 21.5,12 C18.5,17.5 5.5,17.5 2.5,12 Z M12,9.5 A2.5,2.5 0 1 0 12,14.5 A2.5,2.5 0 1 0 12,9.5 Z";
    public const string EyeOff = "M2.5,12 C5.5,6.5 18.5,6.5 21.5,12 C18.5,17.5 5.5,17.5 2.5,12 Z M4,4 L20,20";
    public const string Lock = "M7.5,11 V8 A4.5,4.5 0 0 1 16.5,8 V11 M5.5,11 H18.5 V20 H5.5 Z";
    public const string Unlock = "M7.5,11 V8 A4.5,4.5 0 0 1 16,6 M5.5,11 H18.5 V20 H5.5 Z";
    public const string Plus = "M12,5 V19 M5,12 H19";
    public const string Minus = "M5,12 H19";
    public const string Trash = "M5,7 H19 M10,7 V4.5 H14 V7 M7,7 L8,20 H16 L17,7";
    public const string Close = "M7,7 L17,17 M17,7 L7,17";
    public const string Play = "M7,4 L20,12 L7,20 Z";
    public const string Pause = "M6,4 H10 V20 H6 Z M14,4 H18 V20 H14 Z";
    public const string Stop = "M6,6 H18 V18 H6 Z";
    public const string ToStart = "M6,5 V19 M19,5 L9,12 L19,19 Z";
    public const string Loop = "M4,12 A6,6 0 0 1 10,6 H18 M15,3 L18,6 L15,9 M20,12 A6,6 0 0 1 14,18 H6 M9,21 L6,18 L9,15";
    public const string Key = "M12,4 L18,12 L12,20 L6,12 Z";
    public const string KeyPlus = "M10,5 L15,12 L10,19 L5,12 Z M18,8 V14 M15,11 H21";
    public const string Film = "M4,5 H20 V19 H4 Z M8,5 V19 M16,5 V19 M4,9 H8 M4,15 H8 M16,9 H20 M16,15 H20";
    public const string Graph = "M5,6 A2,2 0 1 0 5,10 A2,2 0 1 0 5,6 Z M19,4 A2,2 0 1 0 19,8 A2,2 0 1 0 19,4 Z M19,16 A2,2 0 1 0 19,20 A2,2 0 1 0 19,16 Z M7,8 L17,6 M7,8 L17,18";
    public const string Bone = "M6,18 L18,6 M4.5,16 A2.5,2.5 0 1 0 8,19.5 M16,4.5 A2.5,2.5 0 1 1 19.5,8";
    public const string Frame = "M4,9 V4 H9 M15,4 H20 V9 M20,15 V20 H15 M9,20 H4 V15";
    public const string Grid = "M4,4 H20 V20 H4 Z M4,9.3 H20 M4,14.6 H20 M9.3,4 V20 M14.6,4 V20";
    public const string Tiles = "M4,4 H20 V20 H4 Z M4,9.3 H20 M4,14.6 H20 M9.3,4 V20 M14.6,4 V20";
    public const string Entry = "M4,12 H16 M12,7 L17,12 L12,17 M20,5 V19";
    public const string Bolt = "M 9,0 L 0,13 L 7,13 L 4,24 L 15,9 L 8,9 L 12,0 Z";
    public const string Arrow = "M5,12 H19 M14,7 L19,12 L14,17";
    public const string ChevronLeft = "M15,6 L9,12 L15,18";
    public const string ChevronRight = "M9,6 L15,12 L9,18";
    public const string Rename = "M4,20 H20 M6,16 L15,7 L18,10 L9,19 H6 Z";
    public const string Layout = "M4,4 H10 V10 H4 Z M14,14 H20 V20 H14 Z M14,4 H20 V10 H14 Z M10,7 H14 M17,10 V14";
    public const string Ik = "M4,20 L10,12 L18,14 M10,12 A1.6,1.6 0 1 0 10,11.9 M18,14 A2.4,2.4 0 1 0 18,13.9 M4,20 A1.6,1.6 0 1 0 4,19.9";
    public const string Pose = "M12,4 A2,2 0 1 0 12,8 A2,2 0 1 0 12,4 Z M12,8 V15 M12,10 L7,13 M12,10 L17,8 M12,15 L8,20 M12,15 L16,20";

    /// <summary>A sized path icon; without an explicit brush it follows the hosting control's foreground.</summary>
    public static Control Make(string data, double size = 16, bool stroke = true, IBrush? brush = null)
    {
        var p = new Path { Data = Geometry.Parse(data), Width = 24, Height = 24, Stretch = Stretch.None };
        if (stroke)
        {
            p.StrokeThickness = 1.7;
            p.StrokeLineCap = PenLineCap.Round;
            p.StrokeJoin = PenLineJoin.Round;
        }
        var prop = stroke ? Shape.StrokeProperty : Shape.FillProperty;
        if (brush != null) p.SetValue(prop, brush);
        else
        {
            p[!prop] = new global::Avalonia.Data.Binding("Foreground")
            {
                RelativeSource = new global::Avalonia.Data.RelativeSource(global::Avalonia.Data.RelativeSourceMode.FindAncestor) { AncestorType = typeof(TemplatedControl) },
            };
        }
        return new Viewbox { Width = size, Height = size, Child = p, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    }
}

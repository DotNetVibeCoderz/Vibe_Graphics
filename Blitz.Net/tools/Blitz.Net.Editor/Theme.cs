using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Path = Avalonia.Controls.Shapes.Path;

namespace Blitz.Net.Editor.App;

/// <summary>
/// Design tokens shared with the gallery: ink-indigo surfaces, amber for anything live (play mode, selection,
/// the engine), cyan for code and data (numbers, paths, prefabs). Chakra Petch is reserved for panel tabs and the
/// wordmark; Inter carries the UI; JetBrains Mono carries values, paths and the console.
/// </summary>
internal static class Ui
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

    public static IBrush B(Color c) => new SolidColorBrush(c);
    public static IBrush B(Color c, double opacity) => new SolidColorBrush(c, opacity);

    public static readonly FontFamily Display = new("avares://Blitz.Net.Editor/Assets/Fonts#Chakra Petch");
    public static readonly FontFamily Mono = new("avares://Blitz.Net.Editor/Assets/Fonts#JetBrains Mono");
    public static readonly FontFamily Body = new("fonts:Inter#Inter");

    public const double BodySize = 12.5;

    public static void Apply(Application app)
    {
        var r = app.Resources;
        r["SystemAccentColor"] = Amber;
        r["SystemAccentColorDark1"] = Color.Parse("#E0AC00");
        r["SystemAccentColorDark2"] = Color.Parse("#B88E00");
        r["SystemAccentColorDark3"] = Color.Parse("#8F6E00");
        r["SystemAccentColorLight1"] = Color.Parse("#FFD340");
        r["SystemAccentColorLight2"] = Color.Parse("#FFE07A");
        r["SystemAccentColorLight3"] = Color.Parse("#FFEDB3");
        // Selection highlights: quiet indigo rather than full accent, so text stays readable.
        r["SystemControlHighlightListAccentLowBrush"] = B(PanelHi);
        r["SystemControlHighlightListAccentMediumBrush"] = B(Hover);
        r["SystemControlHighlightListAccentHighBrush"] = B(Hover);
        r["SystemControlHighlightListLowBrush"] = B(Color.Parse("#26224C"));
        r["SystemControlHighlightListMediumBrush"] = B(PanelHi);
        r["TreeViewItemBackgroundSelected"] = B(PanelHi);
        r["TreeViewItemBackgroundSelectedPointerOver"] = B(Hover);
        r["TreeViewItemBackgroundPointerOver"] = B(Color.Parse("#26224C"));
        r["TreeViewItemBackgroundSelectedPressed"] = B(Hover);
        r["TreeViewItemForegroundSelected"] = B(Text);
        r["TreeViewItemForegroundSelectedPointerOver"] = B(Text);
        r["MenuFlyoutPresenterBackground"] = B(Panel);
        r["MenuFlyoutPresenterBorderBrush"] = B(Line);
        r["FlyoutPresenterBackground"] = B(Panel);
        r["FlyoutBorderThemeBrush"] = B(Line);
        r["TextControlBackground"] = B(Field);
        r["TextControlBackgroundPointerOver"] = B(Field);
        r["TextControlBackgroundFocused"] = B(Deep);
        r["TextControlBorderBrush"] = B(Line);
        r["TextControlBorderBrushPointerOver"] = B(Color.Parse("#4A4384"));
        r["TextControlBorderBrushFocused"] = B(Cyan);
        r["TextControlForeground"] = B(Text);
        r["TextControlForegroundFocused"] = B(Text);
        r["TextControlPlaceholderForeground"] = B(Dim);
        r["TextControlPlaceholderForegroundFocused"] = B(Dim);
        r["TextControlThemeMinHeight"] = 26.0;
        r["TextControlThemePadding"] = new Thickness(7, 3, 7, 3);
        r["ButtonBackground"] = B(PanelHi);
        r["ButtonBackgroundPointerOver"] = B(Hover);
        r["ButtonBackgroundPressed"] = B(Line);
        r["ButtonForeground"] = B(Text);
        r["ButtonForegroundPointerOver"] = B(Text);
        r["ButtonForegroundPressed"] = B(Text);
        r["ButtonBorderBrush"] = Brushes.Transparent;
        r["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        r["ToggleButtonBackground"] = B(PanelHi);
        r["ToggleButtonBackgroundPointerOver"] = B(Hover);
        r["ToggleButtonBackgroundChecked"] = B(Amber, 0.16);
        r["ToggleButtonBackgroundCheckedPointerOver"] = B(Amber, 0.24);
        r["ToggleButtonBackgroundCheckedPressed"] = B(Amber, 0.3);
        r["ToggleButtonForegroundChecked"] = B(Amber);
        r["ToggleButtonForegroundCheckedPointerOver"] = B(Amber);
        r["ToggleButtonBorderBrushChecked"] = Brushes.Transparent;
        r["ComboBoxBackground"] = B(Field);
        r["ComboBoxBackgroundPointerOver"] = B(PanelHi);
        r["ComboBoxBorderBrush"] = B(Line);
        r["ComboBoxDropDownBackground"] = B(Panel);
        r["CheckBoxCheckBackgroundFillChecked"] = B(Cyan);
        r["CheckBoxCheckBackgroundFillCheckedPointerOver"] = B(Cyan);
        r["CheckBoxCheckGlyphForegroundChecked"] = B(Ink);
        r["CheckBoxCheckGlyphForegroundCheckedPointerOver"] = B(Ink);
        r["CheckBoxCheckBackgroundStrokeUnchecked"] = B(Muted);
        r["ControlCornerRadius"] = new CornerRadius(4);
        r["OverlayCornerRadius"] = new CornerRadius(6);

        app.Styles.Add(new Style(x => x.OfType<Window>())
        {
            Setters = { new Setter(TemplatedControl.FontFamilyProperty, Body), new Setter(TemplatedControl.FontSizeProperty, BodySize) },
        });
        app.Styles.Add(new Style(x => x.OfType<Button>())
        {
            Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(10, 4)), new Setter(Layoutable.MinHeightProperty, 26.0), new Setter(TemplatedControl.FontSizeProperty, BodySize) },
        });
        foreach (var t in new[] { typeof(Button), typeof(ToggleButton) })
        {
            app.Styles.Add(new Style(x => x.OfType(t).Class("ghost"))
            {
                Setters = { new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent) },
            });
            app.Styles.Add(new Style(x => x.OfType(t).Class("icon"))
            {
                Setters =
                {
                    new Setter(TemplatedControl.PaddingProperty, new Thickness(5)),
                    new Setter(Layoutable.WidthProperty, 30.0), new Setter(Layoutable.HeightProperty, 28.0),
                    new Setter(Layoutable.MinHeightProperty, 0.0),
                    new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent),
                    new Setter(TemplatedControl.ForegroundProperty, B(Muted)),
                },
            });
            app.Styles.Add(new Style(x => x.OfType(t).Class("icon").Class(":pointerover"))
            {
                Setters = { new Setter(TemplatedControl.ForegroundProperty, B(Text)) },
            });
            app.Styles.Add(new Style(x => x.OfType(t).Class("small"))
            {
                Setters =
                {
                    new Setter(TemplatedControl.PaddingProperty, new Thickness(3)),
                    new Setter(Layoutable.WidthProperty, 22.0), new Setter(Layoutable.HeightProperty, 22.0),
                    new Setter(Layoutable.MinHeightProperty, 0.0),
                },
            });
        }
        app.Styles.Add(new Style(x => x.OfType<ToggleButton>().Class("icon").Class(":checked"))
        {
            Setters = { new Setter(TemplatedControl.ForegroundProperty, B(Amber)), new Setter(TemplatedControl.BackgroundProperty, B(Amber, 0.14)) },
        });
        app.Styles.Add(new Style(x => x.OfType<Button>().Class("accent"))
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, B(Amber)), new Setter(TemplatedControl.ForegroundProperty, B(Ink)), new Setter(TemplatedControl.FontWeightProperty, FontWeight.SemiBold) },
        });
        app.Styles.Add(new Style(x => x.OfType<TextBox>())
        {
            Setters = { new Setter(TemplatedControl.FontSizeProperty, 12.0), new Setter(TextBox.SelectionBrushProperty, B(Cyan, 0.35)), new Setter(TextBox.CaretBrushProperty, B(Cyan)) },
        });
        app.Styles.Add(new Style(x => x.OfType<TextBox>().Class("mono"))
        {
            Setters = { new Setter(TemplatedControl.FontFamilyProperty, Mono), new Setter(TemplatedControl.FontSizeProperty, 11.5) },
        });
        app.Styles.Add(new Style(x => x.OfType<MenuItem>())
        {
            Setters = { new Setter(TemplatedControl.FontSizeProperty, BodySize) },
        });
        app.Styles.Add(new Style(x => x.OfType<TreeViewItem>())
        {
            Setters = { new Setter(TreeViewItem.MinHeightProperty, 24.0), new Setter(TemplatedControl.PaddingProperty, new Thickness(0)) },
        });
        app.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(0)), new Setter(Layoutable.MinHeightProperty, 0.0) },
        });
        app.Styles.Add(new Style(x => x.OfType<ToolTip>())
        {
            Setters = { new Setter(TemplatedControl.BackgroundProperty, B(Panel)), new Setter(TemplatedControl.BorderBrushProperty, B(Line)), new Setter(TemplatedControl.FontSizeProperty, 12.0) },
        });
    }

    // ------------------------------------------------------------------ small builders

    public static TextBlock T(string text, double size = BodySize, Color? color = null, FontWeight weight = FontWeight.Normal, FontFamily? font = null) => new()
    {
        Text = text, FontSize = size, Foreground = B(color ?? Text), FontWeight = weight, FontFamily = font ?? Body,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    public static TextBlock MonoText(string text, double size = 11.5, Color? color = null) => T(text, size, color ?? Cyan, font: Mono);

    /// <summary>Chakra Petch uppercase caption, used for panel tabs and section headers.</summary>
    public static TextBlock Caption(string text, double size = 11, Color? color = null) => new()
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

    public static Border HRule() => new() { Height = 1, Background = B(Line) };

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

    public static Border Separator() => new() { Width = 1, Height = 18, Background = B(Line), Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };
}

/// <summary>Icon geometry (24×24 boxes). Stroke icons inherit the parent's foreground.</summary>
internal static class Icons
{
    public const string Bolt = "M 9,0 L 0,13 L 7,13 L 4,24 L 15,9 L 8,9 L 12,0 Z";
    public const string Select = "M6,3 L6,19 L10,15 L13,21.5 L15.5,20.4 L12.6,14 L18,14 Z";
    public const string Move = "M12,2 L15,5.5 H13 V11 H18.5 V9 L22,12 L18.5,15 V13 H13 V18.5 H15 L12,22 L9,18.5 H11 V13 H5.5 V15 L2,12 L5.5,9 V11 H11 V5.5 H9 Z";
    public const string Rotate = "M19,12 A7,7 0 1 1 15.5,5.9 M15.5,2 V6.2 H19.7";
    public const string Scale = "M4,4 H10 M4,4 V10 M4,4 L11,11 M20,20 H14 M20,20 V14 M20,20 L13,13 M14,4 H20 V10 M4,14 V20 H10";
    public const string Play = "M7,4 L20,12 L7,20 Z";
    public const string Pause = "M6,4 H10 V20 H6 Z M14,4 H18 V20 H14 Z";
    public const string Stop = "M6,6 H18 V18 H6 Z";
    public const string Step = "M5,4 L14,12 L5,20 Z M16,4 H19 V20 H16 Z";
    public const string Undo = "M9,5 L4,10 L9,15 M4,10 H15 A5,5 0 0 1 15,20 H11";
    public const string Redo = "M15,5 L20,10 L15,15 M20,10 H9 A5,5 0 0 0 9,20 H13";
    public const string Magnet = "M6,3 V12 A6,6 0 0 0 18,12 V3 M6,7 H10 M14,7 H18 M10,3 V12 A2,2 0 0 0 14,12 V3";
    public const string Grid = "M4,4 H20 V20 H4 Z M4,9.3 H20 M4,14.6 H20 M9.3,4 V20 M14.6,4 V20";
    public const string Plus = "M12,5 V19 M5,12 H19";
    public const string Eye = "M2.5,12 C5.5,6.5 18.5,6.5 21.5,12 C18.5,17.5 5.5,17.5 2.5,12 Z M12,9.5 A2.5,2.5 0 1 0 12,14.5 A2.5,2.5 0 1 0 12,9.5 Z";
    public const string EyeOff = "M2.5,12 C5.5,6.5 18.5,6.5 21.5,12 C18.5,17.5 5.5,17.5 2.5,12 Z M4,4 L20,20";
    public const string Lock = "M7.5,11 V8 A4.5,4.5 0 0 1 16.5,8 V11 M5.5,11 H18.5 V20 H5.5 Z";
    public const string Unlock = "M7.5,11 V8 A4.5,4.5 0 0 1 16,6 M5.5,11 H18.5 V20 H5.5 Z";
    public const string Close = "M7,7 L17,17 M17,7 L7,17";
    public const string ChevronDown = "M6,9 L12,15 L18,9";
    public const string ChevronRight = "M9,6 L15,12 L9,18";
    public const string ChevronLeft = "M15,6 L9,12 L15,18";
    public const string ChevronUp = "M6,15 L12,9 L18,15";
    public const string Search = "M10.5,4 A6.5,6.5 0 1 0 10.5,17 A6.5,6.5 0 1 0 10.5,4 Z M15.5,15.5 L20.5,20.5";
    public const string Trash = "M5,7 H19 M10,7 V4.5 H14 V7 M7,7 L8,20 H16 L17,7";
    public const string Duplicate = "M9,9 H20 V20 H9 Z M5,15 V4 H15";
    public const string Capture = "M4,8 H8 L10,5 H14 L16,8 H20 V19 H4 Z M12,10 A3.5,3.5 0 1 0 12,17 A3.5,3.5 0 1 0 12,10 Z";
    public const string Record = "M12,5 A7,7 0 1 0 12,19 A7,7 0 1 0 12,5 Z";
    public const string Flame = "M12,2.5 C14.5,6.5 18,8.5 18,14 A6,6 0 0 1 6,14 C6,10.5 8.5,9.5 9,6 C10.5,7.5 11,9.5 11.5,10.5 C13,8.5 13,5.5 12,2.5 Z";
    public const string Frame = "M4,9 V4 H9 M15,4 H20 V9 M20,15 V20 H15 M9,20 H4 V15";
    public const string Reload = "M19,12 A7,7 0 1 1 15.5,5.9 M15.5,2 V6.2 H19.7";
    public const string Folder = "M3,6 H9.5 L11.5,8 H21 V19 H3 Z";
    public const string Clear = "M5,5 L19,19 M12,3 A9,9 0 1 0 12,21 A9,9 0 1 0 12,3 Z";

    // Node and asset kinds.
    public const string NodeGeneric = "M12,5 A7,7 0 1 0 12,19 A7,7 0 1 0 12,5 Z";
    public const string Node2D = "M12,4 V20 M4,12 H20 M12,8 A4,4 0 1 0 12,16 A4,4 0 1 0 12,8 Z";
    public const string Sprite = "M4,5 H20 V19 H4 Z M4,16 L9,11 L13,15 L16,12 L20,16 M15.5,8 A1.5,1.5 0 1 0 15.5,11 A1.5,1.5 0 1 0 15.5,8 Z";
    public const string Text = "M5,6 V4.5 H19 V6 M12,4.5 V19.5 M9,19.5 H15";
    public const string Light = "M12,3 A6,6 0 0 1 16,13.5 V16 H8 V13.5 A6,6 0 0 1 12,3 Z M9,19.5 H15 M10,22 H14";
    public const string TileMap = "M4,4 H20 V20 H4 Z M4,9.3 H20 M4,14.6 H20 M9.3,4 V20 M14.6,4 V20";
    public const string Camera = "M3,7 H15 V17 H3 Z M15,10.5 L21,7 V17 L15,13.5";
    public const string Prefab = "M12,3 L20,7.5 V16.5 L12,21 L4,16.5 V7.5 Z M4,7.5 L12,12 L20,7.5 M12,12 V21";
    public const string Rect = "M5,5 H19 V19 H5 Z";
    public const string Layers = "M12,4 L21,9 L12,14 L3,9 Z M3,13.5 L12,18.5 L21,13.5";
    public const string Timer = "M12,6 A7,7 0 1 0 12,20 A7,7 0 1 0 12,6 Z M12,9.5 V13 L14.5,15 M10,3 H14";
    public const string Sun = "M12,8.5 A3.5,3.5 0 1 0 12,15.5 A3.5,3.5 0 1 0 12,8.5 Z M12,2.5 V5 M12,19 V21.5 M2.5,12 H5 M19,12 H21.5 M5.3,5.3 L7,7 M17,17 L18.7,18.7 M5.3,18.7 L7,17 M17,7 L18.7,5.3";
    public const string Body = "M5,5 H19 V19 H5 Z M5,12 H19";
    public const string Audio = "M4,10 H8 L13,5 V19 L8,14 H4 Z M16,9 A4,4 0 0 1 16,15 M18.5,6.5 A7.5,7.5 0 0 1 18.5,17.5";
    public const string Atlas = "M4,4 H20 V20 H4 Z M4,12 H12 V20 M12,4 V12 H20";
    public const string Bone = "M6,18 L18,6 M4.5,16 A2.5,2.5 0 1 0 8,19.5 M16,4.5 A2.5,2.5 0 1 1 19.5,8";
    public const string Scene = "M4,5 H20 V19 H4 Z M4,9 H20 M8,5 V9";

    /// <summary>
    /// A sized path icon. Geometry is authored in a 24×24 box and scaled by a viewbox. Without an explicit brush the
    /// icon follows the foreground of the button (or other templated control) it sits in.
    /// </summary>
    public static Control Make(string data, double size = 16, bool stroke = true, IBrush? brush = null)
    {
        var p = new Path { Data = Geometry.Parse(data), Width = 24, Height = 24, Stretch = Stretch.None };
        if (stroke)
        {
            p.StrokeThickness = 1.7;
            p.StrokeLineCap = PenLineCap.Round;
            p.StrokeJoin = PenLineJoin.Round;
        }
        var binding = new global::Avalonia.Data.Binding("Foreground")
        {
            RelativeSource = new global::Avalonia.Data.RelativeSource(global::Avalonia.Data.RelativeSourceMode.FindAncestor) { AncestorType = typeof(TemplatedControl) },
        };
        var prop = stroke ? Shape.StrokeProperty : Shape.FillProperty;
        if (brush != null) p.SetValue(prop, brush);
        else p[!prop] = binding;
        return new Viewbox { Width = size, Height = size, Child = p, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    }

}

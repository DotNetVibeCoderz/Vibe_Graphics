using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Blitz.Net.Gallery;

/// <summary>
/// Design tokens. Ink indigo surfaces; amber means "live / engine", cyan means "code / data".
/// Chakra Petch for headings (game HUD flavour), Inter for reading, JetBrains Mono for code and numbers.
/// </summary>
internal static class Ui
{
    public static readonly Color Ink = Color.Parse("#16132E");
    public static readonly Color Panel = Color.Parse("#221E44");
    public static readonly Color PanelHi = Color.Parse("#2C2757");
    public static readonly Color Line = Color.Parse("#3A3468");
    public static readonly Color Amber = Color.Parse("#FFC400");
    public static readonly Color Cyan = Color.Parse("#5EE6D0");
    public static readonly Color Text = Color.Parse("#ECEAF7");
    public static readonly Color Muted = Color.Parse("#9C97C4");

    public static IBrush B(Color c) => new SolidColorBrush(c);

    public static readonly FontFamily Display = new("avares://Blitz.Net.Gallery/Assets#Chakra Petch");
    public static readonly FontFamily Mono = new("avares://Blitz.Net.Gallery/Assets#JetBrains Mono");
    public static readonly FontFamily Body = new("fonts:Inter#Inter");

    /// <summary>Category stripe colours; derived from the hue wheel so each category is recognisable in the list.</summary>
    public static Color CategoryColor(string category) => category switch
    {
        "Rendering" => Color.Parse("#FF8A5B"),
        "Effects" => Color.Parse("#FF5FA2"),
        "World" => Color.Parse("#7BD88F"),
        "Animation" => Color.Parse("#B58CFF"),
        "ECS" => Color.Parse("#5EE6D0"),
        "Physics" => Color.Parse("#6CB4FF"),
        "AI" => Color.Parse("#FFC400"),
        "Audio" => Color.Parse("#F2E36B"),
        "Networking" => Color.Parse("#9AE3FF"),
        _ => Color.Parse("#9C97C4"),
    };

    public static void Apply(Application app)
    {
        app.Resources["SystemAccentColor"] = Amber;
        // Visible keyboard focus everywhere.
        app.Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(":focus-visible"))
        {
            Setters = { new Setter(TemplatedControl.BorderBrushProperty, B(Cyan)), new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(1)) },
        });
        foreach (var state in new[] { ":selected", ":pointerover" })
            app.Styles.Add(new Style(x => x.OfType<ListBoxItem>().Class(state).Template().OfType<ContentPresenter>())
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, B(state == ":selected" ? PanelHi : Color.Parse("#28234F"))) },
            });
        app.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(TemplatedControl.PaddingProperty, new Thickness(0)), new Setter(Layoutable.MarginProperty, new Thickness(0, 1)) },
        });
    }
}

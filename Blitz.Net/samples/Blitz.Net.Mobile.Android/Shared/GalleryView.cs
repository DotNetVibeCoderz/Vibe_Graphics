using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Blitz.Net.Audio;
using Blitz.Net.Mobile.Hosting;
using Blitz.Net.Samples.Shared;
using Button = Avalonia.Controls.Button;
using Orientation = Avalonia.Layout.Orientation;

namespace Blitz.Net.Mobile.Gallery;

/// <summary>Design tokens of the Blitz.Net galleries.</summary>
internal static class Tokens
{
    public static readonly Color Ink = Color.Parse("#16132E");
    public static readonly Color Panel = Color.Parse("#221E44");
    public static readonly Color PanelHi = Color.Parse("#2C2757");
    public static readonly Color Line = Color.Parse("#3A3468");
    public static readonly Color Amber = Color.Parse("#FFC400");
    public static readonly Color Cyan = Color.Parse("#5EE6D0");
    public static readonly Color Text = Color.Parse("#ECEAF7");
    public static readonly Color Muted = Color.Parse("#9C97C4");

    private static readonly string Asm = typeof(Tokens).Assembly.GetName().Name!;
    public static readonly FontFamily Display = new($"avares://{Asm}/Assets#Chakra Petch");
    public static readonly FontFamily Mono = new($"avares://{Asm}/Assets#JetBrains Mono");
    public static readonly FontFamily Body = new("fonts:Inter#Inter");

    public static IBrush B(Color c) => new SolidColorBrush(c);

    public static Color CategoryColor(string category) => category switch
    {
        "Rendering" => Color.Parse("#FF8A5B"),
        "Effects" => Color.Parse("#FF5FA2"),
        "World" => Color.Parse("#7BD88F"),
        "Animation" => Color.Parse("#B58CFF"),
        "ECS" => Color.Parse("#5EE6D0"),
        "Physics" => Color.Parse("#6CB4FF"),
        "Audio" => Color.Parse("#F2E36B"),
        "Mobile" => Color.Parse("#FFC400"),
        _ => Color.Parse("#9C97C4"),
    };
}

/// <summary>
/// The mobile gallery: a touch-sized card picker of the touch-capable demos, and a full-screen play page that hosts the
/// demo in a <see cref="MobileGameView"/> with its touch controls. The system back gesture returns to the picker.
/// </summary>
public sealed class GalleryView : Panel
{
    private readonly Grid _picker;
    private readonly WrapPanel _cards = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Grid _play = new() { IsVisible = false };
    private readonly MobileGameView _game = new();
    private readonly TextBlock _playTitle = new() { FontFamily = Tokens.Display, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Tokens.B(Tokens.Text), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _playHint = new() { FontFamily = Tokens.Body, FontSize = 11, Foreground = Tokens.B(Tokens.Muted), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _playBar;
    private readonly Button _langButton;
    private IAudioOutput? _audio;
    private bool _indonesian;
    private TopLevel? _top;

    public GalleryView(string? startDemo = null)
    {
        Current = this;
        Background = Tokens.B(Tokens.Ink);

        // ---------------------------------------------------------------- picker
        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(new Border { Width = 6, Height = 26, CornerRadius = new CornerRadius(2), Background = Tokens.B(Tokens.Amber) });
        brand.Children.Add(new TextBlock { Text = "BLITZ.NET", FontFamily = Tokens.Display, FontWeight = FontWeight.Bold, FontSize = 24, Foreground = Tokens.B(Tokens.Text), VerticalAlignment = VerticalAlignment.Center });
        brand.Children.Add(new TextBlock { Text = "MOBILE GALLERY", FontFamily = Tokens.Mono, FontSize = 12, Foreground = Tokens.B(Tokens.Cyan), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 6, 0, 0) });

        _langButton = Chip("ID", () => { _indonesian = !_indonesian; BuildCards(); });
        var header = new DockPanel { Margin = new Thickness(20, 14, 20, 8) };
        DockPanel.SetDock(_langButton, Dock.Right);
        header.Children.Add(_langButton);
        header.Children.Add(brand);

        var footer = new TextBlock
        {
            Text = "Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil  ·  Made by Gravicode Studios, led by Kang Fadhil",
            FontFamily = Tokens.Body, FontSize = 10.5, Foreground = Tokens.B(Tokens.Muted),
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(12, 4, 12, 10), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        };

        _picker = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        _picker.Children.Add(header);
        var scroll = new ScrollViewer { Content = _cards, HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Padding = new Thickness(12, 0) };
        Grid.SetRow(scroll, 1);
        _picker.Children.Add(scroll);
        Grid.SetRow(footer, 2);
        _picker.Children.Add(footer);
        Children.Add(_picker);

        // ---------------------------------------------------------------- play page
        _play.Children.Add(_game);
        var back = Chip("<  BACK", ShowPicker);
        var barContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        barContent.Children.Add(back);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(_playTitle);
        titles.Children.Add(_playHint);
        // Titles stay in the picker: during play the screen belongs to the game and its HUD; only BACK floats bottom-centre.
        _ = titles;
        _playBar = new Border
        {
            Child = barContent, Background = new SolidColorBrush(Tokens.Ink, 0.72), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(5), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 8), BorderBrush = Tokens.B(Tokens.Line), BorderThickness = new Thickness(1),
        };
        _play.Children.Add(_playBar);
        Children.Add(_play);

        BuildCards();
        Console.WriteLine($"BLITZ_GALLERY_OK picker demos={_cards.Children.Count}");
        if (startDemo != null && DemoCatalog.Find(startDemo) != null)
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => Open(startDemo));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _top = TopLevel.GetTopLevel(this);
        if (_top == null) return;
        _top.BackRequested += OnBack;
        if (_top.InsetsManager is { } insets)
        {
            insets.SafeAreaChanged += (_, _) => ApplySafeArea();
            ApplySafeArea();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_top != null) _top.BackRequested -= OnBack;
    }

    private void ApplySafeArea()
    {
        var pad = _top?.InsetsManager?.SafeAreaPadding ?? default;
        _picker.Margin = pad;
        _playBar.Margin = new Thickness(0, 0, 0, 8 + pad.Bottom);
    }

    /// <summary>The live gallery (one per process), for platform back-button hooks.</summary>
    public static GalleryView? Current { get; private set; }

    /// <summary>Leaves the running demo; false when already on the picker (let the system handle back).</summary>
    /// <summary>True while a demo is running.</summary>
    public bool IsPlaying => _play.IsVisible;

    public bool TryGoBack()
    {
        if (!_play.IsVisible) return false;
        ShowPicker();
        return true;
    }

    private void OnBack(object? sender, RoutedEventArgs e)
    {
        if (!_play.IsVisible) return;
        ShowPicker();
        e.Handled = true;
    }

    private void BuildCards()
    {
        _langButton.Content = _indonesian ? "EN" : "ID";
        _cards.Children.Clear();
        foreach (var (entry, info) in MobileDemos.Available())
            _cards.Children.Add(Card(entry, info));
    }

    private Control Card(MobileDemos.Entry entry, DemoInfo info)
    {
        var accent = Tokens.CategoryColor(info.Category);
        var body = new StackPanel { Spacing = 4, Margin = new Thickness(16, 12, 14, 12) };
        body.Children.Add(new TextBlock { Text = info.Category.ToUpperInvariant(), FontFamily = Tokens.Mono, FontSize = 10, Foreground = Tokens.B(accent) });
        body.Children.Add(new TextBlock { Text = info.GetTitle(_indonesian), FontFamily = Tokens.Display, FontWeight = FontWeight.SemiBold, FontSize = 17, Foreground = Tokens.B(Tokens.Text), TextTrimming = TextTrimming.CharacterEllipsis });
        body.Children.Add(new TextBlock { Text = info.GetDescription(_indonesian), FontFamily = Tokens.Body, FontSize = 11.5, Foreground = Tokens.B(Tokens.Muted), TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 15 });
        var hint = new TextBlock { Text = _indonesian ? entry.TouchHintId : entry.TouchHint, FontFamily = Tokens.Body, FontSize = 11, Foreground = Tokens.B(Tokens.Cyan), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        body.Children.Add(hint);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("4,*") };
        grid.Children.Add(new Border { Background = Tokens.B(accent), CornerRadius = new CornerRadius(10, 0, 0, 10) });
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);

        var card = new Border
        {
            Child = grid, Width = 250, Height = 168, Margin = new Thickness(8), CornerRadius = new CornerRadius(10), ClipToBounds = true,
            Background = Tokens.B(Tokens.Panel), BorderBrush = Tokens.B(Tokens.Line), BorderThickness = new Thickness(1), Cursor = new Cursor(StandardCursorType.Hand),
        };
        card.PointerPressed += (_, _) => card.Background = Tokens.B(Tokens.PanelHi);
        card.PointerReleased += (_, _) => card.Background = Tokens.B(Tokens.Panel);
        card.PointerCaptureLost += (_, _) => card.Background = Tokens.B(Tokens.Panel);
        card.Tapped += (_, _) => Open(entry.Id);
        return card;
    }

    private static Button Chip(string text, Action onClick)
    {
        var b = new Button
        {
            Content = text, FontFamily = Tokens.Display, FontWeight = FontWeight.SemiBold, FontSize = 13, MinWidth = 48, MinHeight = 40,
            Foreground = Tokens.B(Tokens.Ink), Background = Tokens.B(Tokens.Amber), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 6),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    private void Open(string id)
    {
        var entry = MobileDemos.All.FirstOrDefault(e => e.Id == id);
        var info = DemoCatalog.Find(id);
        if (entry == null || info == null) return;
        StopGame();
        var game = info.Create();
        _game.Overlay = entry.Controls();
        _game.Game = game;
        if (game is IAudioDemo audio && App.AudioFactory != null)
        {
            try { _audio = App.AudioFactory(audio.Mixer); } catch (Exception ex) { Console.WriteLine("Audio unavailable: " + ex.Message); }
        }
        _playTitle.Text = info.GetTitle(_indonesian);
        _playHint.Text = _indonesian ? entry.TouchHintId : entry.TouchHint;
        _picker.IsVisible = false;
        _play.IsVisible = true;
        _game.View.IsRunning = true;
        _game.View.Focus();
        Console.WriteLine($"BLITZ_GALLERY_OK demo={id}");
    }

    private void ShowPicker()
    {
        StopGame();
        _play.IsVisible = false;
        _picker.IsVisible = true;
    }

    private void StopGame()
    {
        if (_audio != null)
        {
            MobilePlatform.Lifecycle.UntrackAudio(_audio);
            _audio.Dispose();
            _audio = null;
        }
        _game.View.IsRunning = false;
        var old = _game.Game;
        _game.Game = null;
        _game.Overlay = null;
        old?.Dispose();
    }
}

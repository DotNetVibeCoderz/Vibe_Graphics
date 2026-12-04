using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Blitz.Net.Avalonia;
using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Gallery;

/// <summary>Pick a demo, play it live, read the code that is running.</summary>
internal sealed class MainWindow : Window
{
    private readonly ListBox _list = new();
    private readonly TextBox _search = new();
    private readonly BlitzView _view = new() { ScaleMode = ScaleMode.Fit };
    private readonly FrameStrip _strip = new() { Height = 64 };
    private readonly TextBlock _eyebrow = new(), _title = new(), _description = new(), _controls = new(), _codeHeader = new(), _credit = new(), _subtitle = new();
    private readonly SelectableTextBlock _code = new();
    private readonly WrapPanel _chips = new();
    private readonly Button _pause = new(), _restart = new(), _langEn = new(), _langId = new(), _copy = new();
    private readonly ScrollViewer _codeScroll = new();
    private DemoInfo? _current;
    private Blitz.Net.Audio.IAudioOutput? _audio;
    private bool _indonesian;
    private readonly string? _captureDir;

    public MainWindow(string[] args)
    {
        int c = Array.IndexOf(args, "--capture");
        _captureDir = c >= 0 && c + 1 < args.Length ? args[c + 1] : null;
        int d = Array.IndexOf(args, "--demo");
        string? startDemo = d >= 0 && d + 1 < args.Length ? args[d + 1] : null;

        Title = "Blitz.Net — Game & Animation Gallery";
        Icon = new WindowIcon(global::Avalonia.Platform.AssetLoader.Open(new Uri("avares://Blitz.Net.Gallery/Assets/icon.ico")));
        Width = 1440; Height = 860; MinWidth = 980; MinHeight = 640;
        Background = Ui.B(Ui.Ink);
        FontFamily = Ui.Body;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Content = BuildLayout();

        _strip.Attach(null);
        _view.Ticked += g => _strip.Attach(g);
        RefreshList();
        _list.SelectionChanged += (_, _) => { if (_list.SelectedItem is ListBoxItem { Tag: DemoInfo demo }) Show(demo); };
        _search.TextChanged += (_, _) => RefreshList();
        Select(startDemo ?? DemoCatalog.All[0].Id);
        ApplyLanguage();

        if (_captureDir != null) Opened += async (_, _) => await CaptureAllAsync(_captureDir);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.F1) { _view.Focus(); e.Handled = true; }
        };
    }

    // ------------------------------------------------------------------ layout

    private Control BuildLayout()
    {
        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("288,*,6,440") };

        // Sidebar ------------------------------------------------------------
        var brand = new StackPanel { Spacing = 2, Margin = new Thickness(20, 22, 20, 14) };
        var bolt = new global::Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 9,0 L 0,13 L 7,13 L 4,24 L 15,9 L 8,9 L 12,0 Z"),
            Fill = Ui.B(Ui.Amber), Width = 15, Height = 24, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center,
        };
        var wordmark = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        wordmark.Children.Add(bolt);
        wordmark.Children.Add(new TextBlock { Text = "BLITZ.NET", FontFamily = Ui.Display, FontWeight = FontWeight.Bold, FontSize = 26, Foreground = Ui.B(Ui.Text), LetterSpacing = 1.5 });
        brand.Children.Add(wordmark);
        _subtitle.FontFamily = Ui.Mono; _subtitle.FontSize = 11; _subtitle.Foreground = Ui.B(Ui.Muted); _subtitle.Margin = new Thickness(25, 0, 0, 0);
        brand.Children.Add(_subtitle);

        _search.Watermark = "Search demos";
        _search.Margin = new Thickness(16, 0, 16, 10);
        _search.Background = Ui.B(Ui.PanelHi);
        _search.BorderThickness = new Thickness(0);
        _list.Background = Brushes.Transparent;
        _list.Margin = new Thickness(10, 0);

        _credit.FontSize = 11; _credit.Foreground = Ui.B(Ui.Muted); _credit.TextWrapping = TextWrapping.Wrap;
        _credit.Margin = new Thickness(20, 12, 20, 18);

        var sidebar = new DockPanel { Background = Ui.B(Ui.Panel) };
        DockPanel.SetDock(brand, Dock.Top); sidebar.Children.Add(brand);
        DockPanel.SetDock(_search, Dock.Top); sidebar.Children.Add(_search);
        DockPanel.SetDock(_credit, Dock.Bottom); sidebar.Children.Add(_credit);
        sidebar.Children.Add(_list);
        Grid.SetColumn(sidebar, 0);
        root.Children.Add(sidebar);

        // Main column ----------------------------------------------------------
        _eyebrow.FontFamily = Ui.Mono; _eyebrow.FontSize = 12; _eyebrow.LetterSpacing = 2;
        _title.FontFamily = Ui.Display; _title.FontWeight = FontWeight.SemiBold; _title.FontSize = 32; _title.Foreground = Ui.B(Ui.Text);
        _description.FontSize = 14; _description.Foreground = Ui.B(Ui.Muted); _description.TextWrapping = TextWrapping.Wrap; _description.MaxWidth = 760;
        _description.HorizontalAlignment = HorizontalAlignment.Left;

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Top };
        StyleButton(_langEn, "EN"); StyleButton(_langId, "ID"); StyleButton(_pause, "Pause"); StyleButton(_restart, "Restart");
        _langEn.Click += (_, _) => { _indonesian = false; ApplyLanguage(); };
        _langId.Click += (_, _) => { _indonesian = true; ApplyLanguage(); };
        _pause.Click += (_, _) => { _view.IsRunning = !_view.IsRunning; ApplyLanguage(); };
        _restart.Click += (_, _) => { if (_current != null) Show(_current); };
        actions.Children.Add(_langEn); actions.Children.Add(_langId);
        actions.Children.Add(new Border { Width = 12 });
        actions.Children.Add(_pause); actions.Children.Add(_restart);

        // Row 1: category eyebrow + actions; then the title and description get the full width.
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        _eyebrow.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(_eyebrow);
        Grid.SetColumn(actions, 1); top.Children.Add(actions);
        _title.TextWrapping = TextWrapping.Wrap;
        var header = new StackPanel { Spacing = 4 };
        header.Children.Add(top); header.Children.Add(_title); header.Children.Add(_description);

        // The "cartridge": live viewport in a frame with an amber LIVE tab.
        var live = new Border
        {
            Background = Ui.B(Ui.Amber), CornerRadius = new CornerRadius(6, 6, 0, 0), Padding = new Thickness(10, 3),
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(18, 0, 0, 0),
            Child = new TextBlock { Text = "● LIVE", FontFamily = Ui.Mono, FontWeight = FontWeight.Bold, FontSize = 11, Foreground = Ui.B(Ui.Ink) },
        };
        var frame = new Border
        {
            BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Background = Brushes.Black, ClipToBounds = true,
            Child = new DockPanel { Children = { Docked(_strip, global::Avalonia.Controls.Dock.Bottom), _view } },
        };
        var cartridge = new DockPanel { Children = { Docked(live, global::Avalonia.Controls.Dock.Top), frame } };

        _controls.FontFamily = Ui.Mono; _controls.FontSize = 12; _controls.Foreground = Ui.B(Ui.Cyan); _controls.TextWrapping = TextWrapping.Wrap;
        _chips.Orientation = Orientation.Horizontal;
        var below = new StackPanel { Spacing = 10, Margin = new Thickness(0, 12, 0, 0) };
        below.Children.Add(_controls); below.Children.Add(_chips);

        var main = new DockPanel { Margin = new Thickness(28, 22, 20, 20) };
        main.Children.Add(Docked(new Border { Child = header, Margin = new Thickness(0, 0, 0, 16) }, global::Avalonia.Controls.Dock.Top));
        main.Children.Add(Docked(below, global::Avalonia.Controls.Dock.Bottom));
        main.Children.Add(cartridge);
        Grid.SetColumn(main, 1);
        root.Children.Add(main);

        var splitter = new GridSplitter { Background = Ui.B(Ui.Line), ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(splitter, 2);
        root.Children.Add(splitter);

        // Code column ----------------------------------------------------------
        _codeHeader.FontFamily = Ui.Mono; _codeHeader.FontSize = 12; _codeHeader.Foreground = Ui.B(Ui.Cyan); _codeHeader.LetterSpacing = 1;
        _codeHeader.VerticalAlignment = VerticalAlignment.Center;
        StyleButton(_copy, "Copy");
        _copy.Click += async (_, _) =>
        {
            if (_current != null && Clipboard != null) await Clipboard.SetTextAsync(DemoCatalog.GetSource(_current));
            _copy.Content = _indonesian ? "Tersalin" : "Copied";
        };
        var codeTop = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(18, 22, 18, 12) };
        codeTop.Children.Add(_codeHeader);
        Grid.SetColumn(_copy, 1); codeTop.Children.Add(_copy);
        _code.FontFamily = Ui.Mono; _code.FontSize = 12.5; _code.Foreground = Ui.B(Ui.Text); _code.LineHeight = 19;
        _code.Margin = new Thickness(18, 0, 18, 24);
        _codeScroll.Content = _code;
        _codeScroll.HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        var codePanel = new DockPanel { Background = Ui.B(Color.Parse("#110F24")) };
        codePanel.Children.Add(Docked(codeTop, global::Avalonia.Controls.Dock.Top));
        codePanel.Children.Add(_codeScroll);
        Grid.SetColumn(codePanel, 3);
        root.Children.Add(codePanel);
        return root;
    }

    private static Control Docked(Control c, global::Avalonia.Controls.Dock d) { DockPanel.SetDock(c, d); return c; }

    private static void StyleButton(Button b, string text)
    {
        b.Content = text;
        b.FontFamily = Ui.Mono; b.FontSize = 12;
        b.Padding = new Thickness(12, 6);
        b.Background = Ui.B(Ui.PanelHi);
        b.Foreground = Ui.B(Ui.Text);
        b.CornerRadius = new CornerRadius(6);
    }

    // ------------------------------------------------------------------ behaviour

    private void RefreshList()
    {
        string q = _search.Text?.Trim() ?? "";
        var selected = _current;
        _list.Items.Clear();
        foreach (var demo in DemoCatalog.All.OrderBy(d => d.Category).ThenBy(d => d.Title))
        {
            if (q.Length > 0 && !(demo.Title + demo.TitleId + demo.Category + string.Join(' ', demo.Features)).Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            _list.Items.Add(MakeItem(demo));
        }
        if (selected != null) Select(selected.Id, raise: false);
    }

    private ListBoxItem MakeItem(DemoInfo demo)
    {
        var stripe = new Border { Width = 3, Background = Ui.B(Ui.CategoryColor(demo.Category)), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 6, 10, 6) };
        var text = new StackPanel { Spacing = 1, Margin = new Thickness(0, 7) };
        text.Children.Add(new TextBlock { Text = demo.GetTitle(_indonesian), FontSize = 14, Foreground = Ui.B(Ui.Text) });
        text.Children.Add(new TextBlock
        {
            Text = demo.Category.ToUpperInvariant() + (demo.RunsInBrowser ? "" : "  ·  DESKTOP"), FontFamily = Ui.Mono, FontSize = 10,
            LetterSpacing = 1.5, Foreground = Ui.B(Ui.Muted),
        });
        var row = new DockPanel { Children = { Docked(stripe, global::Avalonia.Controls.Dock.Left), text } };
        return new ListBoxItem { Content = row, Tag = demo, Padding = new Thickness(10, 0), CornerRadius = new CornerRadius(8) };
    }

    private void Select(string id, bool raise = true)
    {
        foreach (var item in _list.Items.OfType<ListBoxItem>())
            if (item.Tag is DemoInfo d && d.Id == id)
            {
                if (raise) _list.SelectedItem = item;
                else { _list.SelectionChanged -= null; _list.SelectedItem = item; }
                return;
            }
    }

    private void Show(DemoInfo demo)
    {
        var old = _view.Game;
        _current = demo;
        var game = demo.Create();
        _view.Game = game;
        _view.IsRunning = true;
        _strip.Attach(game);
        _audio?.Dispose();
        _audio = null;
        // Demos that make sound get a speaker; capture runs stay silent.
        if (game is IAudioDemo audible && _captureDir is null)
            _audio = Blitz.Net.Audio.OpenAL.OpenALAudioOutput.CreateOrFallback(audible.Mixer);
        old?.Dispose();
        ApplyLanguage();
        _code.Inlines = Highlight(DemoCatalog.GetSource(demo));
        _codeScroll.Offset = default;
        _view.Focus();
    }

    protected override void OnClosed(EventArgs e)
    {
        _audio?.Dispose();
        _view.Game?.Dispose();
        base.OnClosed(e);
    }

    private void ApplyLanguage()
    {
        bool id = _indonesian;
        _subtitle.Text = id ? "Galeri Game & Animasi" : "Game & Animation Gallery";
        _credit.Text = id ? "Dibuat oleh Gravicode Studios\ndipimpin oleh Kang Fadhil" : "Made by Gravicode Studios\nled by Kang Fadhil";
        _search.Watermark = id ? "Cari demo" : "Search demos";
        _pause.Content = _view.IsRunning ? (id ? "Jeda" : "Pause") : (id ? "Lanjut" : "Resume");
        _restart.Content = id ? "Ulangi" : "Restart";
        _copy.Content = id ? "Salin" : "Copy";
        _langEn.Foreground = Ui.B(id ? Ui.Muted : Ui.Amber);
        _langId.Foreground = Ui.B(id ? Ui.Amber : Ui.Muted);
        foreach (var item in _list.Items.OfType<ListBoxItem>())
            if (item.Tag is DemoInfo d && item.Content is DockPanel p && p.Children[1] is StackPanel s && s.Children[0] is TextBlock t)
                t.Text = d.GetTitle(id);
        if (_current is not { } demo) return;
        _eyebrow.Text = demo.Category.ToUpperInvariant();
        _eyebrow.Foreground = Ui.B(Ui.CategoryColor(demo.Category));
        _title.Text = demo.GetTitle(id);
        _description.Text = demo.GetDescription(id);
        _controls.Text = (id ? "KONTROL  " : "CONTROLS  ") + demo.GetControls(id);
        _codeHeader.Text = (id ? "KODE SUMBER · " : "SOURCE · ") + demo.SourceFile;
        _chips.Children.Clear();
        foreach (var f in demo.Features)
            _chips.Children.Add(new Border
            {
                BorderBrush = Ui.B(Ui.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 3), Margin = new Thickness(0, 0, 6, 6),
                Child = new TextBlock { Text = f, FontFamily = Ui.Mono, FontSize = 11, Foreground = Ui.B(Ui.Text) },
            });
    }

    private static InlineCollection Highlight(string code)
    {
        var inlines = new InlineCollection();
        foreach (var (kind, text) in CodeHighlighter.Tokenize(code))
        {
            var color = kind switch
            {
                TokenKind.Keyword => Color.Parse("#B58CFF"),
                TokenKind.Type => Ui.Cyan,
                TokenKind.String => Color.Parse("#F2C38B"),
                TokenKind.Number => Color.Parse("#FF8A5B"),
                TokenKind.Comment => Color.Parse("#6E6A96"),
                TokenKind.Method => Ui.Amber,
                _ => Ui.Text,
            };
            inlines.Add(new Run(text) { Foreground = Ui.B(color), FontStyle = kind == TokenKind.Comment ? FontStyle.Italic : FontStyle.Normal });
        }
        return inlines;
    }

    // ------------------------------------------------------------------ screenshots

    private async Task CaptureAllAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var lang in new[] { false, true })
        {
            _indonesian = lang;
            foreach (var demo in DemoCatalog.All)
            {
                if (lang && demo != DemoCatalog.All[0]) continue; // one Indonesian page is enough for the docs
                Select(demo.Id);
                ApplyLanguage();
                _view.Game?.Input.SetMousePosition(new System.Numerics.Vector2(320, 180));
                await Task.Delay(2500);
                var size = new PixelSize((int)Bounds.Width, (int)Bounds.Height);
                using var bmp = new RenderTargetBitmap(size);
                bmp.Render(this);
                string file = System.IO.Path.Combine(dir, $"gallery-{demo.Id}{(lang ? "-id" : "")}.png");
                bmp.Save(file);
                _view.Game?.SaveScreenshot(System.IO.Path.Combine(dir, $"demo-{demo.Id}.png"));
                Console.WriteLine($"captured {file}");
            }
        }
        Close();
    }
}

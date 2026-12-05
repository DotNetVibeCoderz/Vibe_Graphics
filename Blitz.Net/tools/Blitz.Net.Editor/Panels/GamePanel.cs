using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Blitz.Net.Avalonia;

namespace Blitz.Net.Editor.App.Panels;

internal sealed class GamePanelFactory(Func<GamePanel> create) : IEditorPanel
{
    public string Id => "game";
    public string Title => "Game";
    public DockArea DefaultDock => DockArea.Center;
    public Control CreateControl(EditorContext context) => create();
}

/// <summary>
/// Hosts the play-mode game. While playing, an amber "live" rim and notch frame the view — the editor's signal
/// that what you see is running code, not the edit state.
/// </summary>
internal sealed class GamePanel : Grid
{
    private readonly EditorContext _ctx;
    private readonly BlitzView _view = new() { ScaleMode = ScaleMode.Fit };
    private readonly Border _rim;
    private readonly Border _notch;
    private readonly TextBlock _notchText = new() { FontFamily = Ui.Display, FontWeight = FontWeight.Bold, FontSize = 10.5, LetterSpacing = 1.2, Foreground = Ui.B(Ui.Ink) };
    private readonly TextBlock _info = Ui.MonoText("", 11, Ui.Muted);
    private readonly Control _empty;

    public GamePanel(EditorContext ctx, Action play)
    {
        _ctx = ctx;
        Background = Ui.B(Ui.Deep);
        _view.Margin = new Thickness(12, 30, 12, 12);
        Children.Add(_view);
        _rim = new Border { BorderBrush = Ui.B(Ui.Amber), BorderThickness = new Thickness(2), IsHitTestVisible = false, Margin = new Thickness(10, 28, 10, 10), CornerRadius = new CornerRadius(2) };
        Children.Add(_rim);
        _notch = new Border
        {
            Background = Ui.B(Ui.Amber), CornerRadius = new CornerRadius(3, 3, 0, 0), Padding = new Thickness(10, 3, 10, 2),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 9, 0, 0),
            Child = _notchText,
        };
        Children.Add(_notch);
        _info.HorizontalAlignment = HorizontalAlignment.Right;
        _info.VerticalAlignment = VerticalAlignment.Top;
        _info.Margin = new Thickness(0, 9, 14, 0);
        Children.Add(_info);

        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 10 };
        s.Children.Add(Icons.Make(Icons.Play, 36, stroke: false, brush: Ui.B(Ui.Line)));
        s.Children.Add(new TextBlock { Text = "The game is not running", FontFamily = Ui.Display, FontSize = 17, Foreground = Ui.B(Ui.Text), HorizontalAlignment = HorizontalAlignment.Center });
        s.Children.Add(new TextBlock { Text = "Play runs a copy of the scene here. Stopping throws the copy away, so the scene you are editing never changes.", Foreground = Ui.B(Ui.Muted), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 360 });
        var btn = new Button { Content = "Play scene  (F5)", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        btn.Classes.Add("accent");
        btn.Click += (_, _) => play();
        s.Children.Add(btn);
        _empty = s;
        Children.Add(_empty);

        _view.Ticked += g => _info.Text = $"{g.Width}×{g.Height}   {g.Stats.Fps:0} fps   {g.Stats.AverageFrameMs:0.00} ms";
        ctx.PlayStateChanged += Update;
        Update();
    }

    public BlitzView View => _view;

    private void Update()
    {
        var state = _ctx.PlayState;
        bool running = state != PlayState.Editing;
        _view.Game = _ctx.PlayGame;
        _view.IsRunning = state == PlayState.Playing;
        _view.IsVisible = running;
        _rim.IsVisible = running;
        _notch.IsVisible = running;
        _info.IsVisible = running;
        _empty.IsVisible = !running;
        _notchText.Text = state == PlayState.Paused ? "PAUSED" : "LIVE";
        _rim.BorderBrush = Ui.B(state == PlayState.Paused ? Ui.Cyan : Ui.Amber);
        _notch.Background = Ui.B(state == PlayState.Paused ? Ui.Cyan : Ui.Amber);
        if (running) _view.Focus();
    }
}

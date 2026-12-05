using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace Blitz.Net.Editor.App;

/// <summary>About Blitz.Net Editor, with the studio credit in English and Bahasa Indonesia.</summary>
internal sealed class AboutDialog : Window
{
    public AboutDialog()
    {
        Title = "About Blitz.Net Editor";
        Width = 480; Height = 400; CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ui.B(Ui.Ink);
        ShowInTaskbar = false;

        var s = new StackPanel { Margin = new Thickness(32, 28), Spacing = 6 };
        var word = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        word.Children.Add(new Path { Data = Geometry.Parse(Icons.Bolt), Fill = Ui.B(Ui.Amber), Width = 20, Height = 32, Stretch = Stretch.Uniform });
        var name = new StackPanel();
        name.Children.Add(new TextBlock { Text = "BLITZ.NET", FontFamily = Ui.Display, FontWeight = FontWeight.Bold, FontSize = 30, LetterSpacing = 2, Foreground = Ui.B(Ui.Text) });
        name.Children.Add(new TextBlock { Text = "EDITOR  ·  0.2 PREVIEW", FontFamily = Ui.Mono, FontSize = 11, Foreground = Ui.B(Ui.Cyan) });
        word.Children.Add(name);
        s.Children.Add(word);
        s.Children.Add(new TextBlock
        {
            Text = "Modern 2D Game Engine for .NET, Supercharged by Rust. Scene editing, prefabs, play mode, a CPU profiler, a frame debugger and a C# console, on Avalonia.",
            TextWrapping = TextWrapping.Wrap, Foreground = Ui.B(Ui.Muted), Margin = new Thickness(0, 16, 0, 10), LineHeight = 19,
        });
        var credit = new Border
        {
            Background = Ui.B(Ui.Panel), BorderBrush = Ui.B(Ui.Amber, 0.5), BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(14, 10), CornerRadius = new CornerRadius(0, 6, 6, 0),
        };
        var cs = new StackPanel { Spacing = 4 };
        cs.Children.Add(new TextBlock { Text = "Made by Gravicode Studios, led by Kang Fadhil", Foreground = Ui.B(Ui.Text), FontWeight = FontWeight.SemiBold });
        cs.Children.Add(new TextBlock { Text = "Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil", Foreground = Ui.B(Ui.Muted), FontStyle = FontStyle.Italic });
        credit.Child = cs;
        s.Children.Add(credit);
        s.Children.Add(new TextBlock { Text = ".NET 10  ·  Avalonia 11  ·  Roslyn scripting  ·  MIT licence", FontFamily = Ui.Mono, FontSize = 10.5, Foreground = Ui.B(Ui.Dim), Margin = new Thickness(0, 14, 0, 0) });
        var ok = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0), Padding = new Thickness(20, 5) };
        ok.Classes.Add("accent");
        ok.Click += (_, _) => Close();
        s.Children.Add(ok);
        Content = s;
    }
}

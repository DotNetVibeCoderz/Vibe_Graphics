using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Blitz.Net.Editor.App;

internal static class Program
{
    static Program() => Blitz.Net.Editor.VisualScripting.VisualScriptEditor.Register(); // Visual Script panel (*.bvs.json)
    private static readonly bool ShaderGraphPanel = Blitz.Net.Editor.Shading.ShaderGraphEditor.Register(); // Shader Graph panel (*.shadergraph.json)
    private static readonly bool AiAssetsPanel = Blitz.Net.Editor.AiAssets.AiAssetsEditor.Register(); // AI Assets panel (sprites, tilesets, sheets)

    /// <summary>
    /// Blitz.Net Editor.
    /// <code>
    /// Blitz.Net.Editor [--project DIR]                    open a project folder (default: the sample project)
    /// Blitz.Net.Editor --screenshot FILE [--project DIR] [--panel main|profiler|framedebugger|console] [--select NODE]
    ///     [--show-panel ID] [--tool ID] [--sizes L,R,B] [--frame x,y,w,h] [--play SECONDS] [--stage tiles|timeline|statemachine|bones]
    /// Blitz.Net.Editor --no-layout                         ignore and do not save the saved panel layout
    /// </code>
    /// </summary>
    [STAThread]
    public static int Main(string[] args) =>
        AppBuilder.Configure(() => new App(EditorOptions.Parse(args))).UsePlatformDetect().WithInterFont().StartWithClassicDesktopLifetime(args);
}

internal sealed class App(EditorOptions options) : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
        Ui.Apply(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow(options);
        base.OnFrameworkInitializationCompleted();
    }
}

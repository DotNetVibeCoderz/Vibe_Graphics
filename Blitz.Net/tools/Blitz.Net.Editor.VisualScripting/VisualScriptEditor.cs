using Avalonia.Controls;
using Avalonia.Threading;

namespace Blitz.Net.Editor.VisualScripting;

/// <summary>
/// The visual scripting editor plugin. Register once at startup:
/// <code>Blitz.Net.Editor.VisualScripting.VisualScriptEditor.Register();</code>
/// It adds the "Visual Script" panel (id <see cref="PanelId"/>), which opens <c>*.bvs.json</c> files.
/// </summary>
public static class VisualScriptEditor
{
    /// <summary>Panel id.</summary>
    public const string PanelId = "visualscript";
    private static bool _registered;

    /// <summary>The panel's view once created (the editor creates it the first time the panel is shown).</summary>
    public static VisualScriptView? View { get; internal set; }

    /// <summary>Registers the panel (idempotent).</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EditorPlugins.Register(new VisualScriptPanel());
    }

    /// <summary>Shows the panel and opens a graph file.</summary>
    public static void Open(EditorContext ctx, string path)
    {
        ctx.Host?.ShowPanel(PanelId);
        View?.OpenFile(path);
    }

    /// <summary>Folder of the example graphs shipped next to the plugin.</summary>
    public static string ExamplesFolder => Path.Combine(AppContext.BaseDirectory, "Examples");

    /// <summary>
    /// Screenshot staging (<c>--panel vscript</c>): opens the flow example, runs it in the sandbox with a breakpoint on the
    /// "fizz" print so the capture shows flowing links, the paused node and the pin inspector.
    /// </summary>
    public static async Task StageScreenshotAsync(EditorContext ctx)
    {
        ctx.Host?.ShowPanel(PanelId);
        for (int i = 0; i < 20 && View == null; i++) await Task.Delay(100);
        if (View is not { } v) return;
        v.OpenFile(Path.Combine(ExamplesFolder, "flow.bvs.json"));
        await Task.Delay(400);
        v.Canvas.FitToContent(24);
        v.ToggleBreakpoint("p_fizz");
        v.StartSimulation();
        for (int i = 0; i < 60 && !v.IsPaused; i++) await Task.Delay(50);
        await Dispatcher.UIThread.InvokeAsync(() => v.SelectNode("p_fizz"));
        await Task.Delay(300);
        // Frame the per-frame part of the graph (sequence, branch, loop, switch) at a readable zoom.
        v.Canvas.Zoom = 0.62;
        v.Canvas.Pan = new Avalonia.Vector(24, 64);
        v.Canvas.InvalidateVisual();
        await Task.Delay(300);
    }
}

internal sealed class VisualScriptPanel : IEditorPanel
{
    public string Id => VisualScriptEditor.PanelId;
    public string Title => "Visual Script";
    public DockArea DefaultDock => DockArea.Center;
    public Control CreateControl(EditorContext context) => VisualScriptEditor.View = new VisualScriptView(context);
}

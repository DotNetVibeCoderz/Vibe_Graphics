using Avalonia.Controls;
using Avalonia.Threading;

namespace Blitz.Net.Editor.Shading;

/// <summary>
/// The Shader Graph editor plugin. <see cref="Register"/> once at editor start-up; it adds the
/// <c>shadergraph</c> panel (center dock).
/// </summary>
public static class ShaderGraphEditor
{
    public const string PanelId = "shadergraph";
    private static bool _registered;

    /// <summary>The live view, once the panel has been shown.</summary>
    public static ShaderGraphView? View { get; internal set; }

    /// <summary>Registers the panel with <see cref="EditorPlugins"/> (idempotent). Returns true, so it can initialise a static field.</summary>
    public static bool Register()
    {
        if (_registered) return true;
        _registered = true;
        EditorPlugins.Register(new ShaderGraphPanel());
        return true;
    }

    /// <summary>Screenshot staging: shows the panel with the dissolve sample graph, framed, and the dissolve node selected.</summary>
    public static async Task StageScreenshotAsync(EditorContext ctx, string sample = "Dissolve")
    {
        ctx.Host?.ShowPanel(PanelId);
        for (int i = 0; i < 30 && View == null; i++) await Task.Delay(100);
        if (View is not { } v) return;
        await Dispatcher.UIThread.InvokeAsync(() => v.LoadSample(sample));
        await Task.Delay(500);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            v.Canvas.FitToContent(30);
            v.SelectByKind("effect.dissolve");
        });
        await Task.Delay(800);
    }
}

internal sealed class ShaderGraphPanel : IEditorPanel
{
    public string Id => ShaderGraphEditor.PanelId;
    public string Title => "Shader Graph";
    public DockArea DefaultDock => DockArea.Center;

    public Control CreateControl(EditorContext context)
    {
        var v = new ShaderGraphView(context);
        ShaderGraphEditor.View = v;
        return v;
    }
}

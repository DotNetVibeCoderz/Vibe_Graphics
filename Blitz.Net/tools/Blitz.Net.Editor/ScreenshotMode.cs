using Avalonia;
using Avalonia.Media.Imaging;
using Blitz.Net.Diagnostics;
using Blitz.Net.Editor.App.Panels;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor.App;

/// <summary>
/// <c>--screenshot FILE</c>: opens the project, selects a node, stages the requested panel, waits for layout and
/// a few rendered frames, renders the whole window with <see cref="RenderTargetBitmap"/> and exits. This is how
/// the documentation screenshots are made.
/// </summary>
internal static class ScreenshotMode
{
    public static async Task RunAsync(MainWindow w, EditorOptions o)
    {
        try
        {
            w.WindowState = global::Avalonia.Controls.WindowState.Maximized;
            await Task.Delay(900);
            var ctx = w.Context;
            string select = o.Select ?? "Hero";
            var node = ctx.SceneRoot?.FindChildren<Node>().FirstOrDefault(n => n.Name == select);
            w.SceneView.ActivateTool("move");
            if (ctx.Project is { } proj) w.SceneView.Frame(new Blitz.Net.Mathematics.Rect(0, 0, proj.Settings.Width, proj.Settings.Height));
            if (node != null) ctx.Selection.Set(node);

            switch (o.Panel)
            {
                case "profiler":
                    Profiler.Enabled = true;
                    Profiler.NodeTiming = true;
                    w.Play();
                    w.Docks.Show("profiler");
                    w.Docks.SetSizes(290, 350, 400);
                    await Task.Delay(3500);
                    Profiler.Enabled = false;
                    if (Panel<ProfilerPanel>(w, "profiler") is { } pp) pp.Refresh();
                    break;
                case "framedebugger":
                    w.Play();
                    await Task.Delay(1500);
                    w.Pause();
                    w.Docks.Show("framedebugger");
                    w.Docks.SetSizes(290, 350, 430);
                    await Task.Delay(300);
                    if (Panel<FrameDebuggerPanel>(w, "framedebugger") is { } fd)
                    {
                        fd.CaptureNow();
                        fd.ShowFirst(c => c.Texture?.Name?.Contains("hero", StringComparison.OrdinalIgnoreCase) == true);
                    }
                    break;
                case "console":
                    w.Docks.Show("console");
                    w.Docks.SetSizes(290, 350, 380);
                    await Task.Delay(300);
                    if (Panel<ConsolePanel>(w, "console") is { } cp)
                    {
                        await cp.RunAsync("Scene.Root.Children.Count");
                        await cp.RunAsync("var hero = (Node2D)Selection[0]; hero.Position");
                        await cp.RunAsync("hero.Position += new Vector2(16, 0); hero.Position");
                        await cp.RunAsync("Scene.Root.FindChildren<Sprite2D>().Select(s => s.Name)");
                        await cp.RunAsync("Selection[0].Nmae");
                        Log.Warn("Example warning: texture 'sprites/missing.png' not found; using a placeholder.", "assets");
                    }
                    break;
                case "shadergraph":
                    foreach (var area in new[] { DockArea.Left, DockArea.Right, DockArea.Bottom }) w.Docks.SetCollapsed(area, true);
                    await Blitz.Net.Editor.Shading.ShaderGraphEditor.StageScreenshotAsync(w.Context);
                    break;
                case "aiassets":
                    foreach (var area in new[] { DockArea.Left, DockArea.Right, DockArea.Bottom }) w.Docks.SetCollapsed(area, true);
                    await Blitz.Net.Editor.AiAssets.AiAssetsEditor.StageScreenshotAsync(w.Context);
                    break;
                case "vscript":
                    foreach (var area in new[] { DockArea.Left, DockArea.Right, DockArea.Bottom }) w.Docks.SetCollapsed(area, true);
                    await Blitz.Net.Editor.VisualScripting.VisualScriptEditor.StageScreenshotAsync(w.Context);
                    break;
                default:
                    w.Docks.Show("console");
                    w.Docks.SetSizes(290, 350, 190);
                    await Task.Delay(300);
                    w.SceneView.Frame(new Blitz.Net.Mathematics.Rect(40, 150, 300, 150));
                    break;
            }
            await StageExtrasAsync(w, o);
            await Task.Delay(1200);
            double scale = w.RenderScaling;
            var size = new PixelSize((int)(w.Bounds.Width * scale), (int)(w.Bounds.Height * scale));
            using var bmp = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
            bmp.Render(w);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(o.Screenshot!))!);
            bmp.Save(o.Screenshot!);
            Console.WriteLine($"captured {o.Screenshot}");
        }
        catch (Exception ex) { Console.Error.WriteLine("screenshot failed: " + ex); }
        w.Close();
    }

    /// <summary>
    /// Generic extras for plugin screenshots: <c>--select</c> applies after the panel step, then <c>--sizes L,R,B</c>,
    /// <c>--frame x,y,w,h</c>, <c>--show-panel ID</c>, <c>--tool ID</c>, <c>--play SECONDS</c> and <c>--stage NAME</c>
    /// (a staging step of the content editors plugin, see <c>Blitz.Net.Editor.Tools.ScreenshotStaging</c>).
    /// </summary>
    private static async Task StageExtrasAsync(MainWindow w, EditorOptions o)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        if (o.Sizes?.Split(',') is { Length: 3 } sz) w.Docks.SetSizes(double.Parse(sz[0], inv), double.Parse(sz[1], inv), double.Parse(sz[2], inv));
        if (o.ShowPanel != null) { w.Docks.Show(o.ShowPanel); await Task.Delay(300); }
        if (o.Tool != null) w.SceneView.ActivateTool(o.Tool);
        if (o.Select != null && w.Context.SceneRoot?.FindChildren<Node>().FirstOrDefault(n => n.Name == o.Select) is { } sel) w.Context.Selection.Set(sel);
        await Task.Delay(300);
        if (o.Stage != null) await Blitz.Net.Editor.Tools.ScreenshotStaging.ApplyAsync(w.Context, o.Stage);
        if (o.FrameRect?.Split(',') is { Length: 4 } fr)
        {
            await Task.Delay(400); // let the dock sizes settle so the viewport size is final
            w.SceneView.Frame(new Blitz.Net.Mathematics.Rect(float.Parse(fr[0], inv), float.Parse(fr[1], inv), float.Parse(fr[2], inv), float.Parse(fr[3], inv)));
        }
        if (o.PlaySeconds > 0)
        {
            w.Play();
            await Task.Delay(TimeSpan.FromSeconds(o.PlaySeconds));
            w.Pause();
        }
    }

    private static T? Panel<T>(MainWindow w, string id) where T : class =>
        w.Docks.Panels.FirstOrDefault(p => p.Panel.Id == id)?.Content as T;
}

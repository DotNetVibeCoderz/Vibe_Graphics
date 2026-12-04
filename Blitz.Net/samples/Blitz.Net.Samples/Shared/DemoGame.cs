using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Samples.Shared;

/// <summary>Base for gallery demos: 640×360, a consistent HUD and a stats line.</summary>
public abstract class DemoGame : Game
{
    protected DemoGame(string title, int width = 640, int height = 360) : base(new GameSettings { Title = title, Width = width, Height = height })
    {
    }

    /// <summary>Lines shown in the HUD box (top-left). Update every frame as needed.</summary>
    protected List<string> HudLines { get; } = [];
    public bool ShowHud { get; set; } = true;

    /// <summary>Draws the HUD box; call at the end of Draw.</summary>
    protected void DrawHud()
    {
        if (!ShowHud) return;
        Batch.Begin(Framebuffer);
        var font = BitmapFont.Default;
        float width = 0;
        string fps = $"{Settings.Title}  |  {Stats.Fps:0} FPS  {Stats.AverageFrameMs:0.0} ms";
        width = Math.Max(width, font.MeasureString(fps).X);
        foreach (var l in HudLines) width = Math.Max(width, font.MeasureString(l).X);
        float height = font.LineHeight * (HudLines.Count + 1) + 8;
        Batch.FillRect(new Rect(6, 6, width + 12, height), new Color(10, 12, 20, 170));
        Batch.FillRect(new Rect(6, 6, 3, height), Color.Blitz);
        Batch.DrawString(font, fps, new Vector2(14, 9), Color.Blitz);
        for (int i = 0; i < HudLines.Count; i++)
            Batch.DrawString(font, HudLines[i], new Vector2(14, 9 + font.LineHeight * (i + 1)), Color.White);
        Batch.End();
    }
}

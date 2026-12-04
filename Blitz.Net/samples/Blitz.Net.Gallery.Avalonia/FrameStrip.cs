using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Blitz.Net.Gallery;

/// <summary>
/// The strip under the viewport: a pixel ruler for the framebuffer width and a live sparkline of frame
/// times with the 60 FPS budget line — real numbers from <see cref="FrameStats"/>, not decoration.
/// </summary>
internal sealed class FrameStrip : Control
{
    private Game? _game;
    public void Attach(Game? game) { _game = game; InvalidateVisual(); }

    private static readonly IPen Tick = new Pen(Ui.B(Ui.Line), 1);
    private static readonly IPen Spark = new Pen(Ui.B(Ui.Amber), 1.5);
    private static readonly IPen Budget = new Pen(Ui.B(Color.FromArgb(120, 94, 230, 208)), 1, new DashStyle([3, 3], 0));
    private static readonly Typeface Mono = new(Ui.Mono);

    public override void Render(DrawingContext ctx)
    {
        double w = Bounds.Width, h = Bounds.Height;
        ctx.FillRectangle(Ui.B(Ui.Panel), new Rect(0, 0, w, h));
        var game = _game;
        if (game == null) return;

        // Ruler: one minor tick per 16 framebuffer pixels, labels every 160.
        int fbw = game.Width;
        for (int px = 0; px <= fbw; px += 16)
        {
            double x = px / (double)fbw * (w - 1);
            bool major = px % 160 == 0;
            ctx.DrawLine(Tick, new Point(x, 0), new Point(x, major ? 8 : 4));
            if (major && px < fbw) Label(ctx, px.ToString(), x + 3, 0, Ui.Muted, 9);
        }

        // Sparkline of the last 120 frames; the dashed line is 16.7 ms.
        var hist = game.Stats.History.ToArray();
        double top = 14, bottom = h - 6, maxMs = 33.3;
        double yBudget = bottom - 16.7 / maxMs * (bottom - top);
        double sx0 = 150, sx1 = w - 8;
        ctx.DrawLine(Budget, new Point(sx0, yBudget), new Point(sx1, yBudget));
        if (hist.Length > 1)
        {
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                for (int i = 0; i < hist.Length; i++)
                {
                    double x = sx0 + i / 119.0 * (sx1 - sx0);
                    double y = bottom - Math.Min(hist[i], maxMs) / maxMs * (bottom - top);
                    if (i == 0) g.BeginFigure(new Point(x, y), false); else g.LineTo(new Point(x, y));
                }
            }
            ctx.DrawGeometry(null, Spark, geo);
        }
        var s = game.Stats;
        Label(ctx, $"{s.Fps,4:0} FPS", 8, 14, Ui.Amber, 13, bold: true);
        Label(ctx, $"{s.AverageFrameMs:0.0} ms · {s.DrawCalls} draws", 8, 32, Ui.Muted, 10);
        Label(ctx, $"{game.Width}×{game.Height}", 8, 46, Ui.Cyan, 10);
    }

    private static void Label(DrawingContext ctx, string text, double x, double y, Color c, double size, bool bold = false)
    {
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            bold ? new Typeface(Ui.Mono, FontStyle.Normal, FontWeight.Bold) : Mono, size, Ui.B(c));
        ctx.DrawText(ft, new Point(x, y));
    }
}

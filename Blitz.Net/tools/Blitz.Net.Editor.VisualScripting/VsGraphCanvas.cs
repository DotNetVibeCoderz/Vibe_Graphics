using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Blitz.Net.Editor.Tools.Graph;
using Blitz.Net.Editor.Tools.Ui;
using Blitz.Net.VisualScripting;

namespace Blitz.Net.Editor.VisualScripting;

/// <summary>
/// <see cref="GraphCanvas"/> plus what blueprints need on top: group frames and comment boxes, a breakpoint dot in
/// each node's top-left corner (click it to toggle), validation errors under nodes, and the paused-node marker.
/// </summary>
public sealed class VsGraphCanvas : GraphCanvas
{
    private const double DotR = 5;

    /// <summary>The graph whose comments and groups are drawn.</summary>
    public VsGraphDef? Graph { get; set; }
    /// <summary>Node ids with a breakpoint.</summary>
    public HashSet<string> Breakpoints { get; } = [];
    /// <summary>Error text per node id.</summary>
    public Dictionary<string, string> Errors { get; } = [];
    /// <summary>Node id where the debugger is paused.</summary>
    public string? PausedNode { get; set; }
    /// <summary>True when breakpoints can be set (event graph, instruction nodes).</summary>
    public Func<string, bool> CanBreak { get; set; } = _ => true;

    /// <summary>Raised when the user clicks a node's breakpoint corner.</summary>
    public event Action<string>? BreakpointToggled;

    private GraphNode? Find(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    private static Color Parse(string? hex, Color fallback)
    {
        try { return hex != null ? Color.Parse(hex.Length == 9 ? "#" + hex[7..9] + hex[1..7] : hex) : fallback; }
        catch (FormatException) { return fallback; }
    }

    /// <inheritdoc/>
    public override void Render(DrawingContext ctx)
    {
        base.Render(ctx);
        if (Graph == null) return;
        using (ctx.PushTransform(Matrix.CreateScale(Zoom, Zoom) * Matrix.CreateTranslation(Pan.X, Pan.Y)))
        {
            foreach (var g in Graph.Groups)
            {
                var members = g.Nodes.Select(Find).Where(n => n != null).Select(n => n!.Bounds).ToList();
                if (members.Count == 0) continue;
                var r = members.Aggregate((a, b) => a.Union(b)).Inflate(new Thickness(16, 34, 16, 16));
                var c = Parse(g.Color, Style.Muted);
                ctx.DrawRectangle(null, new Pen(Style.B(c, 0.55), 1.2 / Zoom, new DashStyle([6, 4], 0)), r, 10, 10);
                var t = Style.Format(g.Title.ToUpperInvariant(), 11, c, Style.DisplayFace);
                ctx.DrawRectangle(Style.B(c, 0.14), null, new Rect(r.X + 10, r.Y + 7, t.Width + 14, t.Height + 4), 4, 4);
                ctx.DrawText(t, new Point(r.X + 17, r.Y + 9));
            }
            foreach (var cm in Graph.Comments)
            {
                var c = Parse(cm.Color, Style.Cyan);
                var r = new Rect(cm.X, cm.Y, Math.Max(60, cm.W), Math.Max(24, cm.H));
                ctx.DrawRectangle(Style.B(c, 0.07), new Pen(Style.B(c, 0.45), 1 / Zoom), r, 6, 6);
                ctx.FillRectangle(Style.B(c, 0.8), new Rect(r.X, r.Y, 3, r.Height));
                var t = Style.Format(cm.Text, 12, Style.Text);
                t.MaxTextWidth = Math.Max(20, r.Width - 18);
                ctx.DrawText(t, new Point(r.X + 10, r.Y + 6));
            }
            foreach (var n in Nodes)
            {
                var r = n.Bounds;
                if (CanBreak(n.Id))
                {
                    bool on = Breakpoints.Contains(n.Id);
                    var c = new Point(r.X + 1, r.Y + 1);
                    ctx.DrawEllipse(on ? Style.B(Style.Coral) : Style.B(Style.Deep), new Pen(Style.B(on ? Style.Coral : Style.Line), 1.2), c, DotR, DotR);
                }
                if (n.Id == PausedNode)
                {
                    ctx.DrawRectangle(null, new Pen(Style.B(Style.Cyan), 2.5), r.Inflate(4), 11, 11);
                    var t = Style.Format("PAUSED", 9, Style.Ink, Style.DisplayFace);
                    var tag = new Rect(r.X, r.Y - t.Height - 9, t.Width + 12, t.Height + 4);
                    ctx.DrawRectangle(Style.B(Style.Cyan), null, tag, 3, 3);
                    ctx.DrawText(t, new Point(tag.X + 6, tag.Y + 2));
                }
                if (Errors.TryGetValue(n.Id, out var err))
                {
                    ctx.DrawRectangle(null, new Pen(Style.B(Style.Coral), 1.6), r.Inflate(1), 9, 9);
                    var t = Style.Format("⚠ " + err, 10.5, Style.Coral);
                    t.MaxTextWidth = Math.Max(140, r.Width + 60);
                    t.MaxLineCount = 2;
                    t.Trimming = TextTrimming.CharacterEllipsis;
                    var box = new Rect(r.X, r.Bottom + 4, t.Width + 10, t.Height + 6);
                    ctx.DrawRectangle(Style.B(Style.Coral, 0.12), new Pen(Style.B(Style.Coral, 0.5), 1), box, 4, 4);
                    ctx.DrawText(t, new Point(box.X + 5, box.Y + 3));
                }
            }
        }
    }

    /// <inheritdoc/>
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this);
        if (pt.Properties.IsLeftButtonPressed)
        {
            var g = ToGraph(e.GetPosition(this));
            foreach (var n in Nodes)
            {
                var r = n.Bounds;
                double dx = g.X - (r.X + 1), dy = g.Y - (r.Y + 1);
                if (dx * dx + dy * dy <= (DotR + 3) * (DotR + 3) && CanBreak(n.Id))
                {
                    BreakpointToggled?.Invoke(n.Id);
                    e.Handled = true;
                    InvalidateVisual();
                    return;
                }
            }
        }
        base.OnPointerPressed(e);
    }

    /// <summary>Formats a number for labels.</summary>
    internal static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}

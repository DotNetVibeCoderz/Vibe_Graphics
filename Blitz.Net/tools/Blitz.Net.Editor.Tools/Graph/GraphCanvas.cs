using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Blitz.Net.Editor.Tools.Ui;

namespace Blitz.Net.Editor.Tools.Graph;

/// <summary>Which side of a node a port sits on.</summary>
public enum PortDirection : byte { Input, Output }

/// <summary>
/// A connection point on a <see cref="GraphNode"/>. Inputs are drawn on the left edge, outputs on the right. Links
/// may only join an output to an input whose <see cref="Type"/> is compatible (see <see cref="GraphCanvas.CanConnect"/>).
/// </summary>
public sealed class GraphPort(string id, string name, PortDirection direction, string type = "any")
{
    public string Id { get; } = id;
    public string Name { get; set; } = name;
    public PortDirection Direction { get; } = direction;
    /// <summary>Data type name ("exec", "float", "bool"…); links between different types are refused by default ("any" matches all).</summary>
    public string Type { get; set; } = type;
    /// <summary>Colour of the port dot and of links leaving it; defaults to a colour derived from <see cref="Type"/>.</summary>
    public Color? Color { get; set; }
    /// <summary>Allow more than one link on this port (default: outputs yes, inputs no).</summary>
    public bool Multiple { get; set; } = direction == PortDirection.Output;
}

/// <summary>
/// A box on the canvas. A node with no <see cref="Ports"/> is "port-less": links attach to its border and are created by
/// dragging from the link handle on its right edge (state machines). Position and size are in graph units.
/// </summary>
public class GraphNode(string id, string title)
{
    public string Id { get; } = id;
    public string Title { get; set; } = title;
    /// <summary>Second line under the title (for example a clip name), or null.</summary>
    public string? Subtitle { get; set; }
    /// <summary>Top-left corner in graph units.</summary>
    public Point Position { get; set; }
    /// <summary>Box size; the height grows automatically to fit ports.</summary>
    public Size Size { get; set; } = new(170, 56);
    /// <summary>Header stripe colour.</summary>
    public Color Accent { get; set; } = Style.Cyan;
    public List<GraphPort> Ports { get; } = [];
    /// <summary>Small chip in the header ("ENTRY", "BLEND"…), or null.</summary>
    public string? Badge { get; set; }
    public Color BadgeColor { get; set; } = Style.Green;
    /// <summary>Live state (amber glow), for example the active state while the game runs.</summary>
    public bool Highlighted { get; set; }
    /// <summary>0..1 progress bar along the bottom edge (live playback), or negative for none.</summary>
    public double Progress { get; set; } = -1;
    /// <summary>Draws the box with a dashed outline (pseudo nodes such as "Any state").</summary>
    public bool Dashed { get; set; }
    /// <summary>Host data.</summary>
    public object? Tag { get; set; }

    public Rect Bounds => new(Position, new Size(Size.Width, Math.Max(Size.Height, PortsHeight)));
    internal double PortsHeight => Ports.Count == 0 ? 0 : 36 + Math.Max(Ports.Count(p => p.Direction == PortDirection.Input), Ports.Count(p => p.Direction == PortDirection.Output)) * 22 + 8;

    /// <summary>Port centre in graph units.</summary>
    public Point PortPosition(GraphPort port)
    {
        var list = Ports.Where(p => p.Direction == port.Direction).ToList();
        int i = list.IndexOf(port);
        double y = Position.Y + 36 + 11 + i * 22;
        return new Point(port.Direction == PortDirection.Input ? Position.X : Position.X + Size.Width, y);
    }
}

/// <summary>A directed link. Port ids are null for port-less nodes.</summary>
public sealed class GraphLink(GraphNode from, GraphNode to, string? fromPort = null, string? toPort = null)
{
    public GraphNode From { get; } = from;
    public GraphNode To { get; } = to;
    public string? FromPort { get; } = fromPort;
    public string? ToPort { get; } = toPort;
    /// <summary>Text on a pill at the link's midpoint (conditions), or null.</summary>
    public string? Label { get; set; }
    public Color? Color { get; set; }
    /// <summary>Animated/emphasised (for example the transition just taken).</summary>
    public bool Highlighted { get; set; }
    public object? Tag { get; set; }
}

/// <summary>Arguments of <see cref="GraphCanvas.LinkRequested"/>: the user dragged a new link.</summary>
public sealed record LinkRequest(GraphNode From, GraphPort? FromPort, GraphNode To, GraphPort? ToPort);

/// <summary>
/// A reusable node-graph canvas: nodes with optional typed ports, links (bezier between ports, or straight arrows
/// between borders for port-less nodes), selection, box select, pan and zoom, a grid, and an optional minimap.
/// </summary>
/// <remarks>
/// The canvas never changes the graph's meaning itself: it raises <see cref="LinkRequested"/>, <see cref="NodesMoved"/>,
/// <see cref="DeleteRequested"/> and friends, and the host updates its model (with undo) and calls
/// <c>InvalidateVisual()</c>. Node positions do move live while dragging, so hosts should record the final
/// positions from <see cref="NodesMoved"/>.
/// <code>
/// var canvas = new GraphCanvas { ShowMinimap = true };
/// var a = canvas.AddNode(new GraphNode("idle", "Idle") { Position = new Point(40, 40) });
/// var b = canvas.AddNode(new GraphNode("run", "Run") { Position = new Point(280, 40) });
/// canvas.Links.Add(new GraphLink(a, b) { Label = "speed &gt; 0.1" });
/// canvas.LinkRequested += r =&gt; { canvas.Links.Add(new GraphLink(r.From, r.To)); canvas.InvalidateVisual(); };
/// </code>
/// </remarks>
public class GraphCanvas : Control
{
    private enum Drag { None, Pan, Nodes, Box, Link }

    private const double HeaderH = 26, HandleR = 6, PortR = 5;
    private Drag _drag;
    private Point _dragStart, _last;
    private readonly List<(GraphNode Node, Point Start)> _moving = [];
    private GraphNode? _linkFrom;
    private GraphPort? _linkFromPort;
    private Point _linkEnd;
    private GraphNode? _hoverNode;
    private GraphLink? _hoverLink;
    private bool _spaceHeld;

    public GraphCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
    }

    public List<GraphNode> Nodes { get; } = [];
    public List<GraphLink> Links { get; } = [];
    public HashSet<GraphNode> SelectedNodes { get; } = [];
    public GraphLink? SelectedLink { get; private set; }

    /// <summary>Screen offset of the graph origin, in pixels.</summary>
    public Vector Pan { get; set; } = new(40, 40);
    public double Zoom { get; set; } = 1;
    public double MinZoom { get; set; } = 0.25;
    public double MaxZoom { get; set; } = 2.5;
    public bool ShowMinimap { get; set; } = true;
    public bool ShowGrid { get; set; } = true;
    /// <summary>Snap dragged nodes to this many graph units (0 = off).</summary>
    public double SnapSize { get; set; } = 10;
    /// <summary>Text shown when the graph is empty.</summary>
    public string? EmptyText { get; set; }

    /// <summary>Decides whether a dragged link may connect (default: output → input with matching or "any" types; any pair of different port-less nodes).</summary>
    public Func<LinkRequest, bool>? CanConnect { get; set; }

    public event Action? SelectionChanged;
    /// <summary>Raised once when a node drag ends, with each moved node's start position.</summary>
    public event Action<IReadOnlyList<(GraphNode Node, Point From)>>? NodesMoved;
    public event Action<LinkRequest>? LinkRequested;
    public event Action<GraphNode>? NodeDoubleClicked;
    public event Action<GraphLink>? LinkDoubleClicked;
    /// <summary>Delete or Backspace with a selection.</summary>
    public event Action? DeleteRequested;
    /// <summary>Right-click (without dragging) at a graph position; the node or link under the cursor if any.</summary>
    public event Action<Point, GraphNode?, GraphLink?>? GraphContextRequested;

    public GraphNode AddNode(GraphNode node) { Nodes.Add(node); InvalidateVisual(); return node; }

    public Point ToScreen(Point g) => new(g.X * Zoom + Pan.X, g.Y * Zoom + Pan.Y);
    public Point ToGraph(Point s) => new((s.X - Pan.X) / Zoom, (s.Y - Pan.Y) / Zoom);

    public void Select(GraphNode? node, bool additive = false)
    {
        if (!additive) SelectedNodes.Clear();
        if (node != null) SelectedNodes.Add(node);
        SelectedLink = null;
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void Select(GraphLink? link)
    {
        SelectedNodes.Clear();
        SelectedLink = link;
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void ClearSelection()
    {
        if (SelectedNodes.Count == 0 && SelectedLink == null) return;
        SelectedNodes.Clear();
        SelectedLink = null;
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Zooms and pans so every node is visible.</summary>
    public void FitToContent(double margin = 28)
    {
        if (Nodes.Count == 0 || Bounds.Width < 10 || Bounds.Height < 10) return;
        var r = Nodes.Select(n => n.Bounds).Aggregate((a, b) => a.Union(b));
        double z = Math.Min((Bounds.Width - margin * 2) / Math.Max(1, r.Width), (Bounds.Height - margin * 2) / Math.Max(1, r.Height));
        Zoom = Math.Clamp(z, MinZoom, 1.25);
        Pan = new Vector(Bounds.Width / 2 - r.Center.X * Zoom, Bounds.Height / 2 - r.Center.Y * Zoom);
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ hit testing

    public GraphNode? NodeAt(Point graph)
    {
        for (int i = Nodes.Count - 1; i >= 0; i--)
            if (Nodes[i].Bounds.Inflate(2).Contains(graph)) return Nodes[i];
        return null;
    }

    private (GraphNode Node, GraphPort Port)? PortAt(Point graph)
    {
        foreach (var n in Nodes)
            foreach (var p in n.Ports)
                if (Distance(n.PortPosition(p), graph) <= (PortR + 4) / Math.Min(1, Zoom)) return (n, p);
        return null;
    }

    private static Point LinkHandle(GraphNode n) => new(n.Bounds.Right, n.Bounds.Y + n.Bounds.Height / 2);

    private GraphNode? LinkHandleAt(Point graph)
    {
        foreach (var n in Nodes)
            if (n.Ports.Count == 0 && Distance(LinkHandle(n), graph) <= (HandleR + 5) / Math.Min(1, Zoom)) return n;
        return null;
    }

    public GraphLink? LinkAt(Point graph)
    {
        double best = 8 / Zoom;
        GraphLink? hit = null;
        foreach (var l in Links)
        {
            var pts = LinkPoints(l);
            for (int i = 0; i + 1 < pts.Count; i++)
            {
                double d = SegmentDistance(graph, pts[i], pts[i + 1]);
                if (d < best) { best = d; hit = l; }
            }
        }
        return hit;
    }

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double SegmentDistance(Point p, Point a, Point b)
    {
        var ab = b - a;
        double len2 = ab.X * ab.X + ab.Y * ab.Y;
        double t = len2 < 1e-9 ? 0 : Math.Clamp(((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / len2, 0, 1);
        return Distance(p, a + ab * t);
    }

    // ------------------------------------------------------------------ link geometry

    /// <summary>The polyline of a link in graph units (a sampled bezier for ports, a straight segment for port-less nodes).</summary>
    public List<Point> LinkPoints(GraphLink l)
    {
        var fp = l.FromPort != null ? l.From.Ports.FirstOrDefault(p => p.Id == l.FromPort) : null;
        var tp = l.ToPort != null ? l.To.Ports.FirstOrDefault(p => p.Id == l.ToPort) : null;
        if (fp != null && tp != null) return Bezier(l.From.PortPosition(fp), l.To.PortPosition(tp));
        if (l.From == l.To) return SelfLoop(l.From);
        var (a, b) = BorderSegment(l.From.Bounds, l.To.Bounds, Links.Any(o => o.From == l.To && o.To == l.From) ? 7 : 0);
        return [a, b];
    }

    private static List<Point> Bezier(Point a, Point b)
    {
        double dx = Math.Max(40, Math.Abs(b.X - a.X) * 0.5);
        Point c1 = new(a.X + dx, a.Y), c2 = new(b.X - dx, b.Y);
        var pts = new List<Point>(25);
        for (int i = 0; i <= 24; i++)
        {
            double t = i / 24.0, u = 1 - t;
            pts.Add(new Point(u * u * u * a.X + 3 * u * u * t * c1.X + 3 * u * t * t * c2.X + t * t * t * b.X,
                u * u * u * a.Y + 3 * u * u * t * c1.Y + 3 * u * t * t * c2.Y + t * t * t * b.Y));
        }
        return pts;
    }

    private static List<Point> SelfLoop(GraphNode n)
    {
        var r = n.Bounds;
        var pts = new List<Point>();
        for (int i = 0; i <= 16; i++)
        {
            double a = Math.PI * (1.15 + 1.7 * i / 16.0);
            pts.Add(new Point(r.Center.X + 26 + Math.Cos(a) * 18, r.Y - 4 + Math.Sin(a) * 18));
        }
        return pts;
    }

    /// <summary>Segment from box <paramref name="a"/>'s border towards box <paramref name="b"/>, offset sideways so A→B and B→A don't overlap.</summary>
    private static (Point, Point) BorderSegment(Rect a, Rect b, double side)
    {
        var ca = a.Center; var cb = b.Center;
        var d = cb - ca;
        double len = Math.Max(1e-6, Math.Sqrt(d.X * d.X + d.Y * d.Y));
        var n = new Vector(-d.Y / len, d.X / len) * side;
        return (ClipToRect(a, ca + n, cb + n), ClipToRect(b, cb + n, ca + n));
    }

    /// <summary>Where the segment from <paramref name="inside"/> towards <paramref name="toward"/> leaves rectangle <paramref name="r"/>.</summary>
    private static Point ClipToRect(Rect r, Point inside, Point toward)
    {
        var d = toward - inside;
        double t = 1;
        if (d.X > 1e-9) t = Math.Min(t, (r.Right - inside.X) / d.X);
        if (d.X < -1e-9) t = Math.Min(t, (r.X - inside.X) / d.X);
        if (d.Y > 1e-9) t = Math.Min(t, (r.Bottom - inside.Y) / d.Y);
        if (d.Y < -1e-9) t = Math.Min(t, (r.Y - inside.Y) / d.Y);
        return inside + d * Math.Clamp(t, 0, 1);
    }

    private static Color TypeColor(string type) => type switch
    {
        "exec" => Style.Text,
        "float" or "number" => Style.Cyan,
        "bool" => Style.Coral,
        "int" => Style.Green,
        "string" => Style.Violet,
        "vector" => Style.Amber,
        "any" => Style.Muted,
        _ => Style.Sky,
    };

    private bool DefaultCanConnect(LinkRequest r)
    {
        if (r.From == r.To && r.FromPort != null) return false;
        if (r.FromPort == null || r.ToPort == null) return r.FromPort == null && r.ToPort == null;
        if (r.FromPort.Direction != PortDirection.Output || r.ToPort.Direction != PortDirection.Input) return false;
        return r.FromPort.Type == r.ToPort.Type || r.FromPort.Type == "any" || r.ToPort.Type == "any";
    }

    // ------------------------------------------------------------------ rendering

    public override void Render(DrawingContext ctx)
    {
        var bounds = new Rect(Bounds.Size);
        ctx.FillRectangle(Style.B(Style.Deep), bounds);
        if (ShowGrid) DrawGrid(ctx, bounds);

        using (ctx.PushTransform(Matrix.CreateScale(Zoom, Zoom) * Matrix.CreateTranslation(Pan.X, Pan.Y)))
        {
            foreach (var l in Links) DrawLink(ctx, l);
            if (_drag == Drag.Link && _linkFrom != null)
            {
                var start = _linkFromPort != null ? _linkFrom.PortPosition(_linkFromPort) : LinkHandle(_linkFrom);
                var pts = _linkFromPort != null ? Bezier(start, _linkEnd) : [start, _linkEnd];
                DrawPolyline(ctx, pts, new Pen(Style.B(Style.Amber), 2 / Zoom, new DashStyle([4, 3], 0)));
            }
            foreach (var n in Nodes) DrawNode(ctx, n);
        }

        if (_drag == Drag.Box)
        {
            var r = new Rect(_dragStart, _last).Normalize();
            ctx.DrawRectangle(Style.B(Style.Amber, 0.08), new Pen(Style.B(Style.Amber, 0.7), 1), r);
        }
        if (Nodes.Count == 0 && EmptyText != null)
        {
            var t = Style.Format(EmptyText, 12.5, Style.Muted);
            t.MaxTextWidth = Math.Max(100, bounds.Width - 80);
            t.TextAlignment = TextAlignment.Center;
            ctx.DrawText(t, new Point((bounds.Width - t.MaxTextWidth) / 2, bounds.Height / 2 - t.Height / 2));
        }
        if (ShowMinimap && Nodes.Count > 0 && bounds.Width > 480 && bounds.Height > 300) DrawMinimap(ctx, bounds);
        var zoom = Style.Format($"{Zoom * 100:0}%", 10, Style.Dim, Style.MonoFace);
        ctx.DrawText(zoom, new Point(10, bounds.Height - zoom.Height - 8));
    }

    private void DrawGrid(DrawingContext ctx, Rect bounds)
    {
        double step = 20 * Zoom;
        while (step < 12) step *= 2;
        var minor = Style.B(Color.Parse("#1B1740"));
        var major = Style.B(Color.Parse("#241F52"));
        double ox = Pan.X % step, oy = Pan.Y % step;
        int ix = (int)Math.Floor(-Pan.X / step);
        for (double x = ox; x < bounds.Width; x += step, ix++)
            ctx.FillRectangle(ix % 5 == 0 ? major : minor, new Rect(Math.Round(x), 0, 1, bounds.Height));
        int iy = (int)Math.Floor(-Pan.Y / step);
        for (double y = oy; y < bounds.Height; y += step, iy++)
            ctx.FillRectangle(iy % 5 == 0 ? major : minor, new Rect(0, Math.Round(y), bounds.Width, 1));
    }

    private static void DrawPolyline(DrawingContext ctx, List<Point> pts, IPen pen)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(pts[0], false);
            for (int i = 1; i < pts.Count; i++) c.LineTo(pts[i]);
            c.EndFigure(false);
        }
        ctx.DrawGeometry(null, pen, g);
    }

    private void DrawLink(DrawingContext ctx, GraphLink l)
    {
        var pts = LinkPoints(l);
        if (pts.Count < 2) return;
        bool sel = l == SelectedLink, hov = l == _hoverLink;
        var fp = l.FromPort != null ? l.From.Ports.FirstOrDefault(p => p.Id == l.FromPort) : null;
        var color = l.Highlighted ? Style.Amber : sel ? Style.Amber : l.Color ?? (fp != null ? fp.Color ?? TypeColor(fp.Type) : Style.Muted);
        double w = (sel || l.Highlighted ? 2.4 : hov ? 2 : 1.6);
        if (sel || l.Highlighted) DrawPolyline(ctx, pts, new Pen(Style.B(color, 0.25), w + 5, lineCap: PenLineCap.Round));
        DrawPolyline(ctx, pts, new Pen(Style.B(color, sel || hov || l.Highlighted ? 1 : 0.8), w, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round));

        // Arrowhead at the end (port-less links; port links end in a port dot).
        if (fp == null)
        {
            var b = pts[^1]; var a = pts[^2];
            var d = b - a;
            double len = Math.Max(1e-6, Math.Sqrt(d.X * d.X + d.Y * d.Y));
            var u = d / len; var n = new Vector(-u.Y, u.X);
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(b, true);
                c.LineTo(b - u * 10 + n * 5);
                c.LineTo(b - u * 10 - n * 5);
                c.EndFigure(true);
            }
            ctx.DrawGeometry(Style.B(color), null, g);
        }

        if (!string.IsNullOrEmpty(l.Label))
        {
            var mid = pts[pts.Count / 2];
            if (pts.Count == 2) mid = new Point((pts[0].X + pts[1].X) / 2, (pts[0].Y + pts[1].Y) / 2);
            var t = Style.Format(l.Label, 10, sel ? Style.Ink : Style.Text, Style.MonoFace);
            var r = new Rect(mid.X - t.Width / 2 - 6, mid.Y - t.Height / 2 - 2, t.Width + 12, t.Height + 4);
            ctx.DrawRectangle(Style.B(sel ? Style.Amber : Style.Panel), new Pen(Style.B(sel ? Style.Amber : Style.Line), 1), r, 4, 4);
            ctx.DrawText(t, new Point(r.X + 6, r.Y + 2));
        }
    }

    private void DrawNode(DrawingContext ctx, GraphNode n)
    {
        var r = n.Bounds;
        bool sel = SelectedNodes.Contains(n), hov = n == _hoverNode;
        if (n.Highlighted)
        {
            ctx.DrawRectangle(null, new Pen(Style.B(Style.Amber, 0.18), 10), r.Inflate(3), 11, 11);
            ctx.DrawRectangle(null, new Pen(Style.B(Style.Amber, 0.35), 4), r.Inflate(1.5), 9, 9);
        }
        ctx.DrawRectangle(Style.B(n.Dashed ? Style.Ink : Style.Panel), null, r, 8, 8);
        // Header stripe.
        using (ctx.PushClip(new RoundedRect(r, 8)))
        {
            ctx.FillRectangle(Style.B(n.Accent, n.Dashed ? 0.08 : 0.16), new Rect(r.X, r.Y, r.Width, HeaderH));
            ctx.FillRectangle(Style.B(n.Accent), new Rect(r.X, r.Y, 3, r.Height));
            if (n.Progress >= 0) ctx.FillRectangle(Style.B(Style.Amber), new Rect(r.X, r.Bottom - 3, r.Width * Math.Clamp(n.Progress, 0, 1), 3));
        }
        var borderColor = n.Highlighted ? Style.Amber : sel ? Style.Amber : hov ? Style.Muted : Style.Line;
        ctx.DrawRectangle(null, new Pen(Style.B(borderColor), sel || n.Highlighted ? 2 : 1, n.Dashed ? new DashStyle([4, 3], 0) : null), r, 8, 8);

        var title = Style.Format(n.Title, 12.5, Style.Text, new Typeface(Style.Body, FontStyle.Normal, FontWeight.SemiBold));
        title.MaxTextWidth = Math.Max(10, r.Width - 22 - (n.Badge != null ? 50 : 0));
        title.MaxLineCount = 1;
        title.Trimming = TextTrimming.CharacterEllipsis;
        ctx.DrawText(title, new Point(r.X + 12, r.Y + (HeaderH - title.Height) / 2));
        if (n.Badge != null)
        {
            var bt = Style.Format(n.Badge, 8.5, n.BadgeColor, Style.DisplayFace);
            var br = new Rect(r.Right - bt.Width - 16, r.Y + (HeaderH - bt.Height - 2) / 2, bt.Width + 8, bt.Height + 2);
            ctx.DrawRectangle(Style.B(n.BadgeColor, 0.14), new Pen(Style.B(n.BadgeColor, 0.55), 1), br, 3, 3);
            ctx.DrawText(bt, new Point(br.X + 4, br.Y + 1));
        }
        if (n.Subtitle != null && n.Ports.Count == 0)
        {
            var st = Style.Format(n.Subtitle, 11, Style.Cyan, Style.MonoFace);
            st.MaxTextWidth = Math.Max(10, r.Width - 22);
            st.MaxLineCount = 1;
            st.Trimming = TextTrimming.CharacterEllipsis;
            ctx.DrawText(st, new Point(r.X + 12, r.Y + HeaderH + (r.Height - HeaderH - st.Height) / 2 - 1));
        }

        foreach (var p in n.Ports)
        {
            var c = n.PortPosition(p);
            var col = p.Color ?? TypeColor(p.Type);
            bool linked = Links.Any(l => (l.From == n && l.FromPort == p.Id) || (l.To == n && l.ToPort == p.Id));
            ctx.DrawEllipse(linked ? Style.B(col) : Style.B(Style.Deep), new Pen(Style.B(col), 1.5), c, PortR, PortR);
            var label = Style.Format(p.Name, 11, Style.Muted);
            ctx.DrawText(label, p.Direction == PortDirection.Input ? new Point(c.X + 10, c.Y - label.Height / 2) : new Point(c.X - 10 - label.Width, c.Y - label.Height / 2));
        }

        if (n.Ports.Count == 0 && (sel || hov || _drag == Drag.Link))
        {
            var h = LinkHandle(n);
            ctx.DrawEllipse(Style.B(Style.Deep), new Pen(Style.B(Style.Amber), 1.5), h, HandleR, HandleR);
            ctx.DrawLine(new Pen(Style.B(Style.Amber), 1.5), h + new Vector(-3, 0), h + new Vector(3, 0));
            ctx.DrawLine(new Pen(Style.B(Style.Amber), 1.5), h + new Vector(0, -3), h + new Vector(0, 3));
        }
    }

    private void DrawMinimap(DrawingContext ctx, Rect bounds)
    {
        var content = Nodes.Select(n => n.Bounds).Aggregate((a, b) => a.Union(b));
        var view = new Rect(ToGraph(new Point(0, 0)), ToGraph(new Point(bounds.Width, bounds.Height)));
        var all = content.Union(view).Inflate(20);
        const double w = 132, h = 80;
        var box = new Rect(bounds.Width - w - 10, bounds.Height - h - 10, w, h);
        ctx.DrawRectangle(Style.B(Style.Ink, 0.9), new Pen(Style.B(Style.Line), 1), box, 5, 5);
        double s = Math.Min((w - 8) / all.Width, (h - 8) / all.Height);
        Point M(Point g) => new(box.X + 4 + (g.X - all.X) * s, box.Y + 4 + (g.Y - all.Y) * s);
        foreach (var n in Nodes)
        {
            var a = M(n.Bounds.TopLeft); var b = M(n.Bounds.BottomRight);
            ctx.FillRectangle(Style.B(n.Highlighted ? Style.Amber : SelectedNodes.Contains(n) ? Style.Text : n.Accent, 0.8), new Rect(a, b));
        }
        ctx.DrawRectangle(null, new Pen(Style.B(Style.Amber, 0.8), 1), new Rect(M(view.TopLeft), M(view.BottomRight)));
    }

    // ------------------------------------------------------------------ input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var pt = e.GetCurrentPoint(this);
        var s = e.GetPosition(this);
        var g = ToGraph(s);
        _dragStart = _last = s;
        e.Pointer.Capture(this);
        e.Handled = true;

        if (pt.Properties.IsMiddleButtonPressed || (pt.Properties.IsLeftButtonPressed && _spaceHeld) || pt.Properties.IsRightButtonPressed)
        {
            _drag = Drag.Pan;
            return;
        }
        if (!pt.Properties.IsLeftButtonPressed) return;
        bool additive = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.KeyModifiers.HasFlag(KeyModifiers.Control);

        if (PortAt(g) is { } port)
        {
            // Inputs that allow one link: dragging from them re-routes the existing link's source.
            _linkFrom = port.Node; _linkFromPort = port.Port; _linkEnd = g;
            if (port.Port.Direction == PortDirection.Input)
            {
                var existing = Links.FirstOrDefault(l => l.To == port.Node && l.ToPort == port.Port.Id);
                if (existing == null) { _drag = Drag.None; return; }
                _linkFrom = existing.From;
                _linkFromPort = existing.From.Ports.FirstOrDefault(p => p.Id == existing.FromPort);
            }
            _drag = Drag.Link;
            InvalidateVisual();
            return;
        }
        if (LinkHandleAt(g) is { } handleNode)
        {
            _linkFrom = handleNode; _linkFromPort = null; _linkEnd = g;
            _drag = Drag.Link;
            InvalidateVisual();
            return;
        }
        if (NodeAt(g) is { } node)
        {
            if (e.ClickCount == 2) { NodeDoubleClicked?.Invoke(node); return; }
            if (additive) { if (!SelectedNodes.Remove(node)) SelectedNodes.Add(node); SelectedLink = null; SelectionChanged?.Invoke(); }
            else if (!SelectedNodes.Contains(node)) Select(node);
            _moving.Clear();
            foreach (var n in SelectedNodes) _moving.Add((n, n.Position));
            _drag = Drag.Nodes;
            InvalidateVisual();
            return;
        }
        if (LinkAt(g) is { } link)
        {
            if (e.ClickCount == 2) { LinkDoubleClicked?.Invoke(link); return; }
            Select(link);
            _drag = Drag.None;
            return;
        }
        if (!additive) ClearSelection();
        _drag = Drag.Box;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var s = e.GetPosition(this);
        var g = ToGraph(s);
        switch (_drag)
        {
            case Drag.Pan:
                Pan += s - _last;
                break;
            case Drag.Nodes:
                var delta = (s - _dragStart) / Zoom;
                foreach (var (n, start) in _moving)
                {
                    var p = start + delta;
                    if (SnapSize > 0) p = new Point(Math.Round(p.X / SnapSize) * SnapSize, Math.Round(p.Y / SnapSize) * SnapSize);
                    n.Position = p;
                }
                break;
            case Drag.Link:
                _linkEnd = g;
                _hoverNode = NodeAt(g);
                break;
            case Drag.Box:
                break;
            default:
                var hn = NodeAt(g);
                var hl = hn == null ? LinkAt(g) : null;
                if (hn != _hoverNode || hl != _hoverLink) { _hoverNode = hn; _hoverLink = hl; InvalidateVisual(); }
                Cursor = PortAt(g) != null || LinkHandleAt(g) != null ? new Cursor(StandardCursorType.Cross) : hn != null ? new Cursor(StandardCursorType.SizeAll) : Cursor.Default;
                _last = s;
                return;
        }
        _last = s;
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var s = e.GetPosition(this);
        var g = ToGraph(s);
        var drag = _drag;
        _drag = Drag.None;
        e.Pointer.Capture(null);
        switch (drag)
        {
            case Drag.Pan when e.InitialPressMouseButton == MouseButton.Right && Distance(s, _dragStart) < 4:
                var node = NodeAt(g);
                GraphContextRequested?.Invoke(g, node, node == null ? LinkAt(g) : null);
                break;
            case Drag.Nodes:
                var moved = _moving.Where(m => m.Node.Position != m.Start).Select(m => (m.Node, m.Start)).ToList();
                if (moved.Count > 0) NodesMoved?.Invoke(moved);
                break;
            case Drag.Link when _linkFrom != null:
                GraphNode? target = null; GraphPort? targetPort = null;
                if (_linkFromPort != null) { if (PortAt(g) is { } tp) { target = tp.Node; targetPort = tp.Port; } }
                else target = NodeAt(g);
                if (target != null)
                {
                    var req = new LinkRequest(_linkFrom, _linkFromPort, target, targetPort);
                    if ((CanConnect ?? DefaultCanConnect)(req)) LinkRequested?.Invoke(req);
                }
                _linkFrom = null; _linkFromPort = null;
                break;
            case Drag.Box:
                var r = new Rect(ToGraph(_dragStart), g).Normalize();
                foreach (var n in Nodes) if (r.Intersects(n.Bounds)) SelectedNodes.Add(n);
                SelectionChanged?.Invoke();
                break;
        }
        InvalidateVisual();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var s = e.GetPosition(this);
        var before = ToGraph(s);
        Zoom = Math.Clamp(Zoom * Math.Pow(1.15, e.Delta.Y), MinZoom, MaxZoom);
        var after = ToGraph(s);
        Pan += (after - before) * Zoom;
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key is Key.Delete or Key.Back && (SelectedNodes.Count > 0 || SelectedLink != null)) { DeleteRequested?.Invoke(); e.Handled = true; }
        else if (e.Key == Key.Space) _spaceHeld = true;
        else if (e.Key == Key.F) { FitToContent(); e.Handled = true; }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.Key == Key.Space) _spaceHeld = false;
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width, double.IsInfinity(availableSize.Height) ? 300 : availableSize.Height);
}

internal static class RectExtensions
{
    public static Rect Normalize(this Rect r) =>
        new(Math.Min(r.X, r.Right), Math.Min(r.Y, r.Bottom), Math.Abs(r.Width), Math.Abs(r.Height));
}

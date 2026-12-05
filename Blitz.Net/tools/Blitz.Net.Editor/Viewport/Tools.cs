using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor.App.Viewport;

/// <summary>
/// Shared behaviour of the built-in viewport tools: click to select (Shift/Ctrl toggle), drag on empty space to
/// box-select, drag a selected node's body to move it, and gizmo handles defined by each subclass. A drag changes
/// the nodes live and is recorded as a single <see cref="TransformCommand"/> on release.
/// </summary>
internal abstract class TransformTool : IEditorTool
{
    protected const float Arm = 70f;
    protected static readonly Color XColor = new(255, 107, 129), YColor = new(123, 216, 143), Center = new(255, 196, 0), Hot = new(255, 255, 255);

    private enum Mode { None, Handle, Body, Box }

    private Mode _mode;
    private ToolPointer _start;
    private bool _additive;
    private readonly List<(Node2D Node, NodeTransform Local, Vector2 Global)> _targets = [];
    protected Vector2 PivotStart;
    protected int ActiveHandle = -1, HoverHandle = -1;
    protected string? Readout;
    private Vector2 _boxEnd;
    private bool _moved;

    public abstract string Id { get; }
    public abstract string Title { get; }
    public abstract string? Shortcut { get; }
    public abstract string? IconPath { get; }

    public virtual void Activate(EditorContext context) { }
    public virtual void Deactivate(EditorContext context) { _mode = Mode.None; }

    /// <summary>Handle index under a screen point, or -1.</summary>
    protected virtual int HitHandle(EditorContext ctx, Vector2 pivotScreen, Vector2 screen) => -1;

    /// <summary>Applies a handle drag to every target.</summary>
    protected virtual void ApplyHandle(EditorContext ctx, int handle, in ToolPointer start, in ToolPointer now, IReadOnlyList<(Node2D Node, NodeTransform Local, Vector2 Global)> targets) { }

    protected virtual void DrawGizmo(SpriteBatch b, Vector2 pivotScreen) { }
    protected virtual string CommandName => "Move";

    /// <summary>Nodes a transform applies to: selected, top-level, 2D, not the root, not locked, not inside a prefab instance.</summary>
    protected static List<Node2D> Targets(EditorContext ctx) => ctx.Selection.TopLevel().OfType<Node2D>()
        .Where(n => n != ctx.SceneRoot && !EditorOps.IsLocked(n) && EditorOps.OwningInstance(n) == null).ToList();

    protected static Vector2 Pivot(IReadOnlyList<Node2D> nodes)
    {
        if (nodes.Count == 0) return Vector2.Zero;
        Vector2 sum = Vector2.Zero;
        foreach (var n in nodes) sum += n.GlobalPosition;
        return sum / nodes.Count;
    }

    public bool OnPointerPressed(EditorContext ctx, in ToolPointer p)
    {
        if (p.Button != ToolButton.Left || ctx.Viewport is not { } vp) return false;
        _start = p;
        _moved = false;
        var targets = Targets(ctx);
        if (targets.Count > 0)
        {
            int h = HitHandle(ctx, vp.WorldToScreen(Pivot(targets)), p.Screen);
            if (h >= 0) { Begin(ctx, targets, Mode.Handle, h); return true; }
        }
        var hit = vp.Pick(p.World);
        if (hit != null)
        {
            if (p.Shift || p.Control) { ctx.Selection.Toggle(hit); return true; }
            if (!ctx.Selection.Contains(hit)) ctx.Selection.Set(hit);
            Begin(ctx, Targets(ctx), Mode.Body, 0);
            return true;
        }
        _additive = p.Shift || p.Control;
        if (!_additive) ctx.Selection.Clear();
        _mode = Mode.Box;
        _boxEnd = p.World;
        return true;
    }

    private void Begin(EditorContext ctx, List<Node2D> targets, Mode mode, int handle)
    {
        _targets.Clear();
        foreach (var n in targets) _targets.Add((n, NodeTransform.Of(n), n.GlobalPosition));
        PivotStart = Pivot(targets);
        _mode = mode;
        ActiveHandle = handle;
    }

    public bool OnPointerMoved(EditorContext ctx, in ToolPointer p)
    {
        if (ctx.Viewport is not { } vp) return false;
        switch (_mode)
        {
            case Mode.None:
                var targets = Targets(ctx);
                HoverHandle = targets.Count > 0 ? HitHandle(ctx, vp.WorldToScreen(Pivot(targets)), p.Screen) : -1;
                return false;
            case Mode.Box:
                _boxEnd = p.World;
                return true;
            default:
                if (!_moved && Vector2.Distance(p.Screen, _start.Screen) < 3) return true;
                _moved = true;
                if (_mode == Mode.Body) MoveTool.ApplyMove(ctx, 0, _start, p, _targets, PivotStart, out Readout);
                else ApplyHandle(ctx, ActiveHandle, _start, p, _targets);
                foreach (var t in _targets) ctx.Document?.NotifyChanged(SceneChangeKind.Properties, t.Node);
                return true;
        }
    }

    public bool OnPointerReleased(EditorContext ctx, in ToolPointer p)
    {
        var mode = _mode;
        _mode = Mode.None;
        ActiveHandle = -1;
        Readout = null;
        if (mode == Mode.Box)
        {
            var rect = Rect.FromMinMax(Vector2.Min(_start.World, p.World), Vector2.Max(_start.World, p.World));
            if (rect.Width * (ctx.Viewport?.Camera.Zoom ?? 1) < 3 && rect.Height * (ctx.Viewport?.Camera.Zoom ?? 1) < 3) return true;
            if (ctx.SceneRoot is { } root)
            {
                var hits = EditorOps.PickableNodes(root).Where(n => EditorOps.GetBounds(n) is { } b ? b.Intersects(rect) : rect.Contains(n.GlobalPosition));
                ctx.Selection.Set(_additive ? ctx.Selection.Nodes.Concat(hits) : hits);
            }
            return true;
        }
        if (mode is Mode.Handle or Mode.Body && _moved && ctx.Document is { } doc)
        {
            var cmd = new TransformCommand(doc, mode == Mode.Body ? "Move" : CommandName, _targets.Select(t => (t.Node, t.Local)));
            if (!cmd.IsEmpty) doc.Undo.Push(cmd);
        }
        _targets.Clear();
        return mode != Mode.None;
    }

    public void DrawOverlay(EditorContext ctx, SpriteBatch b)
    {
        if (ctx.Viewport is not { } vp) return;
        if (_mode == Mode.Box)
        {
            var a = vp.WorldToScreen(_start.World);
            var c = vp.WorldToScreen(_boxEnd);
            var r = Rect.FromMinMax(Vector2.Min(a, c), Vector2.Max(a, c));
            b.FillRect(r, new Color(94, 230, 208, 28));
            b.DrawRect(r, new Color(94, 230, 208, 200));
            return;
        }
        var targets = Targets(ctx);
        if (targets.Count == 0) return;
        var pivot = vp.WorldToScreen(Pivot(targets));
        DrawGizmo(b, new Vector2(MathF.Round(pivot.X), MathF.Round(pivot.Y)));
        if (Readout != null)
        {
            var size = BitmapFont.Default.MeasureString(Readout);
            var at = pivot + new Vector2(14, 14);
            b.FillRect(new Rect(at.X, at.Y, size.X + 8, size.Y + 4), new Color(16, 13, 36, 220));
            b.DrawString(Readout, at + new Vector2(4, 2), new Color(94, 230, 208));
        }
    }

    protected static Color Pick(int handle, int hover, int active, Color normal) => handle == active || (active < 0 && handle == hover) ? Hot : normal;

    protected static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float t = Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    protected static void Arrow(SpriteBatch b, Vector2 from, Vector2 dir, Color c)
    {
        var tip = from + dir * Arm;
        b.DrawLine(from + dir * 8, tip - dir * 8, c, 2f);
        var n = new Vector2(-dir.Y, dir.X);
        b.FillTriangle(tip, tip - dir * 11 + n * 5, tip - dir * 11 - n * 5, c);
    }
}

/// <summary>Q: select only (body drags still move).</summary>
internal sealed class SelectTool : TransformTool
{
    public override string Id => "select";
    public override string Title => "Select";
    public override string? Shortcut => "Q";
    public override string? IconPath => Icons.Select;
}

/// <summary>W: move along X, Y or freely; snaps to the grid.</summary>
internal sealed class MoveTool : TransformTool
{
    public override string Id => "move";
    public override string Title => "Move";
    public override string? Shortcut => "W";
    public override string? IconPath => Icons.Move;

    protected override int HitHandle(EditorContext ctx, Vector2 pivot, Vector2 s)
    {
        if (MathF.Abs(s.X - pivot.X) <= 8 && MathF.Abs(s.Y - pivot.Y) <= 8) return 0;
        if (DistanceToSegment(s, pivot, pivot + new Vector2(Arm, 0)) <= 6) return 1;
        if (DistanceToSegment(s, pivot, pivot + new Vector2(0, Arm)) <= 6) return 2;
        return -1;
    }

    protected override void ApplyHandle(EditorContext ctx, int handle, in ToolPointer start, in ToolPointer now, IReadOnlyList<(Node2D Node, NodeTransform Local, Vector2 Global)> targets) =>
        ApplyMove(ctx, handle, start, now, targets, PivotStart, out Readout);

    internal static void ApplyMove(EditorContext ctx, int handle, in ToolPointer start, in ToolPointer now, IReadOnlyList<(Node2D Node, NodeTransform Local, Vector2 Global)> targets, Vector2 pivot, out string? readout)
    {
        var delta = now.World - start.World;
        if (handle == 1) delta.Y = 0;
        if (handle == 2) delta.X = 0;
        if (ctx.Viewport is { SnapEnabled: true } vp)
        {
            var snapped = vp.Snap(pivot + delta) - pivot;
            delta = new Vector2(handle == 2 ? 0 : snapped.X, handle == 1 ? 0 : snapped.Y);
        }
        foreach (var t in targets) t.Node.GlobalPosition = t.Global + delta;
        readout = $"{delta.X:0.#}, {delta.Y:0.#}";
    }

    protected override void DrawGizmo(SpriteBatch b, Vector2 p)
    {
        Arrow(b, p, Vector2.UnitX, Pick(1, HoverHandle, ActiveHandle, XColor));
        Arrow(b, p, Vector2.UnitY, Pick(2, HoverHandle, ActiveHandle, YColor));
        var c = Pick(0, HoverHandle, ActiveHandle, Center);
        b.FillRect(new Rect(p.X - 6, p.Y - 6, 12, 12), c.WithAlpha((byte)70));
        b.DrawRect(new Rect(p.X - 6, p.Y - 6, 12, 12), c, 1.5f);
    }
}

/// <summary>E: rotate around the selection pivot; 15° steps when snapping.</summary>
internal sealed class RotateTool : TransformTool
{
    private const float Radius = 58f;
    public override string Id => "rotate";
    public override string Title => "Rotate";
    public override string? Shortcut => "E";
    public override string? IconPath => Icons.Rotate;
    protected override string CommandName => "Rotate";

    protected override int HitHandle(EditorContext ctx, Vector2 pivot, Vector2 s) =>
        MathF.Abs(Vector2.Distance(s, pivot) - Radius) <= 7 ? 0 : -1;

    protected override void ApplyHandle(EditorContext ctx, int handle, in ToolPointer start, in ToolPointer now, IReadOnlyList<(Node2D Node, NodeTransform Local, Vector2 Global)> targets)
    {
        float a0 = MathF.Atan2(start.World.Y - PivotStart.Y, start.World.X - PivotStart.X);
        float a1 = MathF.Atan2(now.World.Y - PivotStart.Y, now.World.X - PivotStart.X);
        float d = a1 - a0;
        while (d > MathF.PI) d -= MathF.Tau;
        while (d < -MathF.PI) d += MathF.Tau;
        if (ctx.Viewport is { SnapEnabled: true }) d = MathF.Round(d / (MathF.PI / 12)) * (MathF.PI / 12);
        var rot = Matrix3x2.CreateRotation(d);
        foreach (var t in targets)
        {
            t.Node.Rotation = t.Local.Rotation + d;
            if (targets.Count > 1) t.Node.GlobalPosition = PivotStart + Vector2.Transform(t.Global - PivotStart, rot);
        }
        Readout = $"{d * 180 / MathF.PI:0.#} deg";
    }

    protected override void DrawGizmo(SpriteBatch b, Vector2 p)
    {
        var c = Pick(0, HoverHandle, ActiveHandle, Center);
        b.DrawCircle(p, Radius + 1, c, 2.2f);
        b.DrawCircle(p, Radius - 6, new Color(255, 196, 0, 40), 1f);
        b.FillCircle(p, 3, c);
    }
}

/// <summary>R: scale along X, Y or uniformly; 0.1 steps when snapping.</summary>
internal sealed class ScaleTool : TransformTool
{
    public override string Id => "scale";
    public override string Title => "Scale";
    public override string? Shortcut => "R";
    public override string? IconPath => Icons.Scale;
    protected override string CommandName => "Scale";

    protected override int HitHandle(EditorContext ctx, Vector2 pivot, Vector2 s)
    {
        if (MathF.Abs(s.X - pivot.X) <= 8 && MathF.Abs(s.Y - pivot.Y) <= 8) return 0;
        if (DistanceToSegment(s, pivot, pivot + new Vector2(Arm, 0)) <= 6) return 1;
        if (DistanceToSegment(s, pivot, pivot + new Vector2(0, Arm)) <= 6) return 2;
        return -1;
    }

    protected override void ApplyHandle(EditorContext ctx, int handle, in ToolPointer start, in ToolPointer now, IReadOnlyList<(Node2D Node, NodeTransform Local, Vector2 Global)> targets)
    {
        var d = (now.Screen - start.Screen) / Arm;
        bool snap = ctx.Viewport is { SnapEnabled: true };
        Vector2 last = Vector2.One;
        foreach (var t in targets)
        {
            var s = t.Local.Scale;
            float fx = handle is 0 or 1 ? 1 + (handle == 0 ? (d.X + d.Y) * 0.5f : d.X) : 1;
            float fy = handle is 0 or 2 ? 1 + (handle == 0 ? (d.X + d.Y) * 0.5f : d.Y) : 1;
            var ns = new Vector2(s.X * fx, s.Y * fy);
            if (snap) ns = new Vector2(MathF.Round(ns.X * 10) / 10, MathF.Round(ns.Y * 10) / 10);
            if (MathF.Abs(ns.X) < 0.01f) ns.X = 0.01f * MathF.Sign(s.X == 0 ? 1 : s.X);
            if (MathF.Abs(ns.Y) < 0.01f) ns.Y = 0.01f * MathF.Sign(s.Y == 0 ? 1 : s.Y);
            t.Node.Scale = ns;
            last = ns;
        }
        Readout = $"x{last.X:0.##}, {last.Y:0.##}";
    }

    protected override void DrawGizmo(SpriteBatch b, Vector2 p)
    {
        foreach (var (h, dir, col) in new[] { (1, Vector2.UnitX, XColor), (2, Vector2.UnitY, YColor) })
        {
            var c = Pick(h, HoverHandle, ActiveHandle, col);
            var end = p + dir * Arm;
            b.DrawLine(p + dir * 8, end, c, 2f);
            b.FillRect(new Rect(end.X - 5, end.Y - 5, 10, 10), c);
        }
        var cc = Pick(0, HoverHandle, ActiveHandle, Center);
        b.FillRect(new Rect(p.X - 6, p.Y - 6, 12, 12), cc.WithAlpha((byte)70));
        b.DrawRect(new Rect(p.X - 6, p.Y - 6, 12, 12), cc, 1.5f);
    }
}

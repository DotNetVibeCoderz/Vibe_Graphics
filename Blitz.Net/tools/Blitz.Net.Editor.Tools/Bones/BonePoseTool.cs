using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Editor.Tools.Animation;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor.Tools.Bones;

/// <summary>Analytic two-bone inverse kinematics (law of cosines), as a posing aid.</summary>
public static class TwoBoneIK
{
    /// <summary>
    /// Angles (radians, in the parent space of the first bone) of two segments of lengths <paramref name="l1"/> and
    /// <paramref name="l2"/> starting at <paramref name="root"/>, so the chain's end reaches <paramref name="target"/>
    /// (or points at it when out of reach). <paramref name="bendPositive"/> picks which way the middle joint bends.
    /// </summary>
    public static (float A1, float A2) Solve(Vector2 root, float l1, float l2, Vector2 target, bool bendPositive)
    {
        var d = target - root;
        float dist = Math.Clamp(d.Length(), MathF.Abs(l1 - l2) + 1e-4f, l1 + l2 - 1e-4f);
        float baseAngle = MathF.Atan2(d.Y, d.X);
        float cosA = Math.Clamp((l1 * l1 + dist * dist - l2 * l2) / (2 * l1 * dist), -1, 1);
        float a = MathF.Acos(cosA);
        float a1 = baseAngle + (bendPositive ? -a : a);
        var joint = root + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * l1;
        var toTarget = root + Vector2.Normalize(d.LengthSquared() > 1e-9f ? d : Vector2.UnitX) * dist - joint;
        float a2 = MathF.Atan2(toTarget.Y, toTarget.X);
        return (a1, a2);
    }
}

/// <summary>A finished pose edit on a skeleton: the poses of every bone before and after (one undo step).</summary>
public sealed class BonePoseCommand : EditorCommand
{
    private readonly SceneDocument _doc;
    private readonly int[] _path;
    private readonly (Vector2 P, float R)[] _before, _after;

    public BonePoseCommand(SceneDocument doc, Skeleton2D skeleton, (Vector2 P, float R)[] before, string name)
    {
        _doc = doc; _path = NodePaths.Of(doc.Root, skeleton); _before = before; Name = name;
        _after = Capture(skeleton);
    }

    public override string Name { get; }
    public bool IsEmpty => _before.SequenceEqual(_after);

    public static (Vector2 P, float R)[] Capture(Skeleton2D s) => s.Bones.Select(b => (b.Position, b.Rotation)).ToArray();

    public override void Do() => Apply(_after);
    public override void Undo() => Apply(_before);

    private void Apply((Vector2 P, float R)[] pose)
    {
        var s = (Skeleton2D)NodePaths.Resolve(_doc.Root, _path);
        for (int i = 0; i < pose.Length && i < s.Bones.Count; i++) { s.Bones[i].Position = pose[i].P; s.Bones[i].Rotation = pose[i].R; }
        _doc.NotifyChanged(SceneChangeKind.Properties, s);
    }
}

/// <summary>
/// Poses a <see cref="Skeleton2D"/> in the viewport: drag a bone to rotate it about its joint, drag the root joint to
/// move the skeleton's root bone, Ctrl+drag a bone to pull its tip with two-bone IK (it and its parent rotate), and
/// right-click a bone to key it at the timeline's playhead. Each drag is one undo step.
/// </summary>
public sealed class BonePoseTool(AnimationSession session) : IEditorTool
{
    public const string ToolId = "bones";
    private static readonly Color BoneFill = new(94, 230, 208, 70), BoneLine = new(94, 230, 208, 220), Amber = new(255, 196, 0), Hot = new(255, 255, 255, 230), Ink = new(16, 13, 36, 220);

    private enum Mode { None, Rotate, MoveRoot, Ik }
    private Mode _mode;
    private Bone? _selected, _hover;
    private (Vector2 P, float R)[]? _before;
    private bool _bendPositive;
    private Vector2 _grabOffset;

    public string Id => ToolId;
    public string Title => "Bone pose";
    public string? Shortcut => "B";
    public string? IconPath => Ui.Icons.Bone;

    public static Skeleton2D? Target(EditorContext ctx) =>
        ctx.Selection.Primary as Skeleton2D ?? ctx.Selection.Primary?.FindChild<Skeleton2D>();

    public void Activate(EditorContext ctx)
    {
        if (Target(ctx) == null && ctx.SceneRoot?.FindChild<Skeleton2D>() is { } s) ctx.Selection.Set(s);
        ctx.Host?.SetStatus("Bone pose: drag a bone to rotate, drag the root joint to move, Ctrl+drag for 2-bone IK, right-click to key.");
    }

    public void Deactivate(EditorContext ctx) { _mode = Mode.None; _selected = null; }

    /// <summary>The bone whose handle and readout are shown.</summary>
    public Bone? SelectedBone => _selected;

    /// <summary>Selects a bone (as clicking it would).</summary>
    public void Select(Bone? bone) => _selected = bone;

    /// <summary>World transform of a bone's parent space (the parent bone, or the skeleton node with its flip).</summary>
    private static Matrix3x2 ParentWorld(Skeleton2D s, Bone b)
    {
        if (b.Parent != null) return s.GetBoneWorldTransform(b.Parent);
        var root = s.GlobalTransform;
        return s.FlipH ? Matrix3x2.CreateScale(-1, 1) * root : root;
    }

    private static Vector2 ToParent(Skeleton2D s, Bone b, Vector2 world) =>
        Matrix3x2.Invert(ParentWorld(s, b), out var inv) ? Vector2.Transform(world, inv) : world;

    private static (Vector2 A, Vector2 B) Segment(Skeleton2D s, Bone b)
    {
        var m = s.GetBoneWorldTransform(b);
        return (m.Translation, Vector2.Transform(new Vector2(b.Length, 0), m));
    }

    private Bone? BoneAt(IEditorViewport vp, Skeleton2D s, Vector2 screen)
    {
        Bone? best = null;
        float bestD = 9;
        foreach (var b in s.Bones)
        {
            var (a, e) = Segment(s, b);
            float d = DistToSegment(screen, vp.WorldToScreen(a), vp.WorldToScreen(e));
            if (d < bestD) { bestD = d; best = b; }
        }
        return best;
    }

    private static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float t = ab.LengthSquared() < 1e-6f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / ab.LengthSquared(), 0, 1);
        return Vector2.Distance(p, a + ab * t);
    }

    public bool OnPointerPressed(EditorContext ctx, in ToolPointer p)
    {
        if (ctx.Viewport is not { } vp || Target(ctx) is not { } s || ctx.Document is null) return false;
        var root = s.Bones.FirstOrDefault(b => b.Parent == null);
        bool onRootJoint = root != null && Vector2.Distance(vp.WorldToScreen(s.GetBoneWorldTransform(root).Translation), p.Screen) <= 8;
        var bone = onRootJoint ? root : BoneAt(vp, s, p.Screen);
        if (bone == null) return false;
        _selected = bone;
        if (p.Button == ToolButton.Right)
        {
            var props = new List<string> { $"bone:{bone.Name}:rotation" };
            if (bone.Parent == null) props.Add($"bone:{bone.Name}:position");
            if (session.Key(ctx, s, [.. props])) ctx.Host?.SetStatus($"Keyed {bone.Name} at {session.Time:0.00}s in \"{session.ClipName}\".");
            return true;
        }
        _before = BonePoseCommand.Capture(s);
        if (onRootJoint) { _mode = Mode.MoveRoot; _grabOffset = bone.Position - ToParent(s, bone, p.World); }
        else if (p.Control && bone.Parent != null)
        {
            _mode = Mode.Ik;
            // Keep the elbow bending the way it currently bends.
            // Solve() with bendPositive puts the elbow on the negative side of root→target; measure the current side.
            var (_, elbowW) = (0, s.GetBoneWorldTransform(bone).Translation);
            var (_, tipW) = Segment(s, bone);
            var rootP = bone.Parent.Position;
            var elbow = ToParent(s, bone.Parent, elbowW) - rootP;
            var tip = ToParent(s, bone.Parent, tipW) - rootP;
            _bendPositive = tip.X * elbow.Y - tip.Y * elbow.X < 0;
        }
        else _mode = Mode.Rotate;
        return true;
    }

    public bool OnPointerMoved(EditorContext ctx, in ToolPointer p)
    {
        if (ctx.Viewport is not { } vp || Target(ctx) is not { } s) return false;
        if (_mode == Mode.None) { _hover = BoneAt(vp, s, p.Screen); return false; }
        var b = _selected!;
        switch (_mode)
        {
            case Mode.Rotate:
            {
                var local = ToParent(s, b, p.World) - b.Position;
                float angle = MathF.Atan2(local.Y, local.X);
                if (vp.SnapEnabled && !p.Alt) angle = MathF.Round(angle / (MathF.PI / 36)) * (MathF.PI / 36); // 5° steps
                b.Rotation = angle;
                break;
            }
            case Mode.MoveRoot:
                var np = ToParent(s, b, p.World) + _grabOffset;
                b.Position = vp.SnapEnabled && !p.Alt ? new Vector2(MathF.Round(np.X), MathF.Round(np.Y)) : np;
                break;
            case Mode.Ik:
            {
                var parent = b.Parent!;
                var target = ToParent(s, parent, p.World);
                float l1 = b.Position.Length(), l2 = b.Length;
                var (a1, a2) = TwoBoneIK.Solve(parent.Position, l1, l2, target, _bendPositive);
                float jointOffset = MathF.Atan2(b.Position.Y, b.Position.X);
                parent.Rotation = a1 - jointOffset;
                b.Rotation = a2 - parent.Rotation;
                break;
            }
        }
        ctx.Document?.NotifyChanged(SceneChangeKind.Properties, s);
        return true;
    }

    public bool OnPointerReleased(EditorContext ctx, in ToolPointer p)
    {
        var mode = _mode;
        _mode = Mode.None;
        if (mode == Mode.None || _before == null || Target(ctx) is not { } s || ctx.Document is not { } doc) return false;
        var cmd = new BonePoseCommand(doc, s, _before, mode switch { Mode.Ik => "IK pose", Mode.MoveRoot => "Move root bone", _ => "Rotate bone" });
        if (!cmd.IsEmpty) doc.Undo.Push(cmd);
        _before = null;
        return true;
    }

    public void DrawOverlay(EditorContext ctx, SpriteBatch batch)
    {
        if (ctx.Viewport is not { } vp || Target(ctx) is not { } s) return;
        foreach (var b in s.Bones)
        {
            var (wa, wb) = Segment(s, b);
            Vector2 a = vp.WorldToScreen(wa), e = vp.WorldToScreen(wb);
            var dir = e - a;
            float len = dir.Length();
            if (len < 1) continue;
            var u = dir / len;
            var n = new Vector2(-u.Y, u.X);
            float w = Math.Clamp(len * 0.14f, 3, 9);
            var mid = a + u * MathF.Min(len * 0.22f, 14);
            bool sel = b == _selected, hov = b == _hover;
            var fill = sel ? new Color(255, 196, 0, 110) : hov ? new Color(255, 255, 255, 60) : BoneFill;
            var line = sel ? Amber : hov ? Hot : BoneLine;
            batch.FillQuad(a, mid + n * w, e, mid - n * w, fill);
            batch.DrawLine(a, mid + n * w, line, 1.4f); batch.DrawLine(mid + n * w, e, line, 1.4f);
            batch.DrawLine(e, mid - n * w, line, 1.4f); batch.DrawLine(mid - n * w, a, line, 1.4f);
            batch.FillCircle(a, b.Parent == null ? 5 : 3.5f, b.Parent == null ? Amber : line);
            batch.DrawCircle(a, b.Parent == null ? 8 : 5.5f, line, 1);
        }
        if (_selected is { } sb)
        {
            var (wa, _) = Segment(s, sb);
            var a = vp.WorldToScreen(wa);
            // Rotation handle ring and readout.
            batch.DrawCircle(a, 22, new Color(255, 196, 0, 120), 1);
            float deg = sb.Rotation * 180 / MathF.PI;
            string label = $"{sb.Name}  {deg:0.0} deg" + (_mode == Mode.Ik ? "  IK" : _mode == Mode.MoveRoot ? $"  ({sb.Position.X:0},{sb.Position.Y:0})" : "");
            var ts = BitmapFont.Default.MeasureString(label);
            var at = a + new Vector2(14, -30);
            batch.FillRect(new Rect(at.X, at.Y, ts.X + 8, ts.Y + 4), Ink);
            batch.DrawString(label, at + new Vector2(4, 2), Amber);
        }
    }
}

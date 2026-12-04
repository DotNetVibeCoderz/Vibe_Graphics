using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Scene;

/// <summary>
/// A node with a 2D transform relative to its parent, a draw order (<see cref="ZIndex"/>), visibility and
/// a color modulation inherited by children. The global transform is cached and recomputed lazily when
/// this node or an ancestor moves.
/// </summary>
public class Node2D : Node
{
    private Vector2 _position, _scale = Vector2.One;
    private float _rotation;
    private Matrix3x2 _global;
    private bool _dirty = true;

    public Node2D(string? name = null) : base(name) { }

    public Vector2 Position { get => _position; set { if (_position != value) { _position = value; MarkDirty(); } } }
    public float Rotation { get => _rotation; set { if (_rotation != value) { _rotation = value; MarkDirty(); } } }
    public Vector2 Scale { get => _scale; set { if (_scale != value) { _scale = value; MarkDirty(); } } }

    public float RotationDegrees { get => _rotation * MathB.Rad2Deg; set => Rotation = value * MathB.Deg2Rad; }

    /// <summary>Draw order: higher draws on top. Children inherit their parent's value unless <see cref="ZAsRelative"/> is false.</summary>
    public int ZIndex { get; set; }
    public bool ZAsRelative { get; set; } = true;
    public bool Visible { get; set; } = true;
    public Color Modulate { get; set; } = Color.White;

    public int EffectiveZ => ZAsRelative && Parent is Node2D p ? p.EffectiveZ + ZIndex : ZIndex;

    public bool IsVisibleInTree
    {
        get
        {
            for (Node? n = this; n != null; n = n.Parent)
                if (n is Node2D { Visible: false }) return false;
            return true;
        }
    }

    public Color EffectiveModulate
    {
        get
        {
            var c = Modulate;
            for (var p = Parent; p != null; p = p.Parent)
                if (p is Node2D n && n.Modulate != Color.White) c *= n.Modulate;
            return c;
        }
    }

    public Matrix3x2 LocalTransform =>
        Matrix3x2.CreateScale(_scale) * Matrix3x2.CreateRotation(_rotation) * Matrix3x2.CreateTranslation(_position);

    public Matrix3x2 GlobalTransform
    {
        get
        {
            if (_dirty)
            {
                var parent = FindParent2D();
                _global = parent == null ? LocalTransform : LocalTransform * parent.GlobalTransform;
                _dirty = false;
            }
            return _global;
        }
    }

    public Vector2 GlobalPosition
    {
        get => GlobalTransform.Translation;
        set
        {
            var parent = FindParent2D();
            Position = parent != null && Matrix3x2.Invert(parent.GlobalTransform, out var inv) ? Vector2.Transform(value, inv) : value;
        }
    }

    public float GlobalRotation => MathF.Atan2(GlobalTransform.M12, GlobalTransform.M11);

    public Vector2 ToGlobal(Vector2 local) => Vector2.Transform(local, GlobalTransform);
    public Vector2 ToLocal(Vector2 global) => Matrix3x2.Invert(GlobalTransform, out var inv) ? Vector2.Transform(global, inv) : global;

    public void Translate(Vector2 offset) => Position += offset;
    public void LookAt(Vector2 globalPoint) => Rotation = MathB.Angle(globalPoint - GlobalPosition) - (Parent is Node2D p ? p.GlobalRotation : 0);

    private Node2D? FindParent2D()
    {
        for (var p = Parent; p != null; p = p.Parent)
        {
            if (p is CanvasLayer) return null;
            if (p is Node2D n) return n;
        }
        return null;
    }

    private void MarkDirty()
    {
        if (_dirty) return;
        _dirty = true;
        foreach (var c in Children) PropagateDirty(c);
    }

    private static void PropagateDirty(Node n)
    {
        if (n is Node2D n2) n2.MarkDirty();
        else foreach (var c in n.Children) PropagateDirty(c);
    }

    protected override void OnEnterTree() => MarkDirtyForce();
    internal void MarkDirtyForce() { _dirty = false; MarkDirty(); }

    /// <summary>Draws this node. The batch is already transformed to world space (or screen space inside a <see cref="CanvasLayer"/>).</summary>
    public virtual void Draw(SpriteBatch batch) { }

    /// <summary>World-space bounds used for culling; return null to always draw.</summary>
    public virtual Rect? GetBounds() => null;

    public override void Save(NodeWriter w)
    {
        base.Save(w);
        w.Write("position", Position);
        if (Rotation != 0) w.Write("rotation", Rotation);
        if (Scale != Vector2.One) w.Write("scale", Scale);
        if (ZIndex != 0) w.Write("z", ZIndex);
        if (!Visible) w.Write("visible", false);
        if (Modulate != Color.White) w.Write("modulate", Modulate);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        Position = r.ReadVector2("position", Position);
        Rotation = r.ReadFloat("rotation", Rotation);
        Scale = r.ReadVector2("scale", Scale);
        ZIndex = r.ReadInt("z", ZIndex);
        Visible = r.ReadBool("visible", Visible);
        Modulate = r.ReadColor("modulate", Modulate);
    }
}

/// <summary>Children of a canvas layer are drawn in screen space after the world (HUDs, menus).</summary>
public class CanvasLayer : Node
{
    public CanvasLayer(string? name = null) : base(name) { }
    /// <summary>Layers draw in ascending order.</summary>
    public int Layer { get; set; }
    public bool Visible { get; set; } = true;
}

using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Animation;

/// <summary>A bone: a transform relative to its parent bone, with an optional sprite attached.</summary>
public sealed class Bone
{
    public required string Name { get; init; }
    public Bone? Parent { get; internal set; }
    public Vector2 Position { get; set; }
    public float Rotation { get; set; }
    public Vector2 Scale { get; set; } = Vector2.One;
    public float Length { get; set; } = 20f;
    /// <summary>Rest pose, restored by <see cref="Skeleton2D.ResetPose"/>.</summary>
    public Vector2 RestPosition { get; set; }
    public float RestRotation { get; set; }

    public TextureRegion? Attachment { get; set; }
    /// <summary>Pivot of the attachment in its own pixels (e.g. the shoulder end of an arm sprite).</summary>
    public Vector2 AttachmentPivot { get; set; }
    public int DrawOrder { get; set; }
    public Color Tint { get; set; } = Color.White;

    internal Matrix3x2 World;
}

/// <summary>
/// Cut-out skeletal animation: a hierarchy of bones carrying sprites, posed by keyframed bone rotations
/// and positions (the technique behind Spine and DragonBones, without mesh deformation). Build bones in
/// code, then animate with <see cref="AnimationClip"/> tracks from <see cref="BoneTracks"/>.
/// </summary>
public class Skeleton2D : Node2D
{
    private readonly List<Bone> _bones = [];
    private readonly Dictionary<string, Bone> _byName = new(StringComparer.Ordinal);
    private Bone[] _drawOrder = [];

    public Skeleton2D(string? name = null) : base(name) { }

    public IReadOnlyList<Bone> Bones => _bones;
    public bool DrawBones { get; set; }
    public bool FlipH { get; set; }

    public Bone AddBone(string name, string? parent, Vector2 position, float rotation = 0, float length = 20f)
    {
        var bone = new Bone
        {
            Name = name, Parent = parent == null ? null : _byName[parent], Position = position, Rotation = rotation,
            Length = length, RestPosition = position, RestRotation = rotation,
        };
        _bones.Add(bone); _byName[name] = bone;
        _drawOrder = [.. _bones.OrderBy(b => b.DrawOrder)];
        return bone;
    }

    public Bone GetBone(string name) => _byName[name];

    public void ResetPose()
    {
        foreach (var b in _bones) { b.Position = b.RestPosition; b.Rotation = b.RestRotation; b.Scale = Vector2.One; }
    }

    /// <summary>Re-sorts attachments after changing <see cref="Bone.DrawOrder"/>.</summary>
    public void RefreshDrawOrder() => _drawOrder = [.. _bones.OrderBy(b => b.DrawOrder)];

    private void UpdateWorld()
    {
        var root = GlobalTransform;
        if (FlipH) root = Matrix3x2.CreateScale(-1, 1) * root;
        // Bones are added parent-first, so one pass in insertion order resolves the hierarchy.
        foreach (var b in _bones)
        {
            var local = Matrix3x2.CreateScale(b.Scale) * Matrix3x2.CreateRotation(b.Rotation) * Matrix3x2.CreateTranslation(b.Position);
            b.World = local * (b.Parent?.World ?? root);
        }
    }

    public Vector2 GetBoneWorldPosition(string name) { UpdateWorld(); return _byName[name].World.Translation; }

    public override void Draw(SpriteBatch batch)
    {
        UpdateWorld();
        var mod = EffectiveModulate;
        foreach (var b in _drawOrder)
        {
            if (b.Attachment is not { } r) continue;
            batch.DrawTransformed(r, Matrix3x2.CreateTranslation(-b.AttachmentPivot) * b.World, b.Tint * mod);
        }
        if (!DrawBones) return;
        foreach (var b in _bones)
        {
            var a = b.World.Translation;
            var e = Vector2.Transform(new Vector2(b.Length, 0), b.World);
            batch.DrawLine(a, e, Color.Cyan, 2);
            batch.FillCircle(a, 3, Color.Yellow);
        }
    }

    public override Rect? GetBounds() => null;
}

/// <summary>Track factories bound to bones.</summary>
public static class BoneTracks
{
    public static KeyframeTrack<float> Rotation(Bone b) => Tracks.Angle(v => b.Rotation = v);
    public static KeyframeTrack<Vector2> Position(Bone b) => Tracks.Vector(v => b.Position = v);
    public static KeyframeTrack<Vector2> Scale(Bone b) => Tracks.Vector(v => b.Scale = v);
}

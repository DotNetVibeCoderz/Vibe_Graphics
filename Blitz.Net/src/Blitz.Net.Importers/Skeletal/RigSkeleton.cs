using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Importers.Skeletal;

/// <summary>Local pose of one bone in rig units (y down, degrees clockwise).</summary>
public struct RigBonePose
{
    public float X, Y, Rotation, ScaleX, ScaleY, ShearX, ShearY;
}

/// <summary>
/// Cut-out skeleton runtime for imported Spine and DragonBones rigs. Extends <see cref="Skeleton2D"/> with what those
/// formats need and the core lacks: slots with switchable attachments, skins, shear, per-slot colour and blend mode,
/// animated draw order and bone inheritance modes.
/// </summary>
/// <remarks>
/// <para>Bones are also created as core <see cref="Bone"/>s, which are the pose the skeleton draws from, so
/// <see cref="BoneTracks"/> and code that rotates <see cref="Bone"/>s keep working. Imported animations evaluate
/// into <see cref="Pose"/> and copy it to the bones.</para>
/// <para>Play animations through an <see cref="AnimationPlayer"/>: <see cref="CreatePlayer"/> builds one holding an
/// <see cref="AnimationClip"/> per animation, whose single track resets to the setup pose and applies every timeline.
/// Clip events raise <see cref="EventFired"/>.</para>
/// <para>Drawing allocates nothing: world matrices live in a preallocated array.</para>
/// </remarks>
public class RigSkeleton : Skeleton2D
{
    private readonly Bone[] _bones;
    private readonly Matrix3x2[] _world;

    public RigSkeleton(RigData data, string? skin = null, string? name = null) : base(name ?? (data.Name.Length > 0 ? data.Name : "Rig"))
    {
        Data = data ?? throw new ArgumentNullException(nameof(data));
        _bones = new Bone[data.Bones.Count];
        foreach (var b in data.Bones)
        {
            var parent = b.ParentIndex >= 0 ? data.Bones[b.ParentIndex].Name : null;
            _bones[b.Index] = AddBone(b.Name, parent, new Vector2(b.X, b.Y), b.Rotation * MathB.Deg2Rad, b.Length);
        }
        _world = new Matrix3x2[data.Bones.Count];
        Pose = new RigBonePose[data.Bones.Count];
        SlotColors = new Color[data.Slots.Count];
        SlotAttachments = new RigAttachment?[data.Slots.Count];
        DrawOrder = new int[data.Slots.Count];
        Skin = skin != null ? data.FindSkin(skin) ?? throw new KeyNotFoundException($"Skin '{skin}' not found.") : null;
        SetToSetupPose();
    }

    public RigData Data { get; }
    /// <summary>The active skin (attachments missing from it fall back to the default skin).</summary>
    public RigSkin? Skin { get; private set; }
    /// <summary>Per-bone local pose written by animations (copied to <see cref="Skeleton2D.Bones"/>).</summary>
    public RigBonePose[] Pose { get; }
    public Color[] SlotColors { get; }
    public RigAttachment?[] SlotAttachments { get; }
    /// <summary>Slot indices in draw order (back to front).</summary>
    public int[] DrawOrder { get; }
    /// <summary>Raised by clip events from <see cref="CreateClip"/>.</summary>
    public event Action<RigEvent>? EventFired;

    /// <summary>Switches skin and re-applies setup attachments.</summary>
    public void SetSkin(string? name)
    {
        Skin = name == null ? null : Data.FindSkin(name) ?? throw new KeyNotFoundException($"Skin '{name}' not found.");
        SetSlotsToSetupPose();
    }

    public void SetToSetupPose() { SetBonesToSetupPose(); SetSlotsToSetupPose(); }

    public void SetBonesToSetupPose()
    {
        foreach (var b in Data.Bones)
            Pose[b.Index] = new RigBonePose { X = b.X, Y = b.Y, Rotation = b.Rotation, ScaleX = b.ScaleX, ScaleY = b.ScaleY, ShearX = b.ShearX, ShearY = b.ShearY };
        SyncBones();
    }

    public void SetSlotsToSetupPose()
    {
        foreach (var s in Data.Slots)
        {
            SlotColors[s.Index] = s.Color;
            SetAttachment(s.Index, s.Attachment);
            DrawOrder[s.Index] = s.Index;
        }
    }

    /// <summary>Shows the named attachment in a slot (null hides the slot).</summary>
    public void SetAttachment(int slot, string? attachment) =>
        SlotAttachments[slot] = attachment == null ? null : Skin?.Get(slot, attachment) ?? Data.DefaultSkin?.Get(slot, attachment);

    public void SetAttachment(string slot, string? attachment) => SetAttachment(Data.SlotIndex(slot), attachment);

    /// <summary>Copies <see cref="Pose"/> into the core bones (after applying timelines).</summary>
    public void SyncBones()
    {
        for (int i = 0; i < _bones.Length; i++)
        {
            ref var p = ref Pose[i];
            var b = _bones[i];
            b.Position = new Vector2(p.X, p.Y);
            b.Rotation = p.Rotation * MathB.Deg2Rad;
            b.Scale = new Vector2(p.ScaleX, p.ScaleY);
        }
    }

    /// <summary>Poses the skeleton at <paramref name="time"/> of an animation (setup pose + every timeline).</summary>
    public void Apply(RigAnimation animation, float time)
    {
        SetBonesToSetupPose();
        SetSlotsToSetupPose();
        foreach (var t in animation.Timelines) t.Apply(this, time);
        SyncBones();
    }

    public void Apply(string animation, float time) => Apply(Data.Animations[animation], time);

    /// <summary>Wraps an animation as an <see cref="AnimationClip"/> for <see cref="AnimationPlayer"/>.</summary>
    public AnimationClip CreateClip(string animation)
    {
        var anim = Data.Animations[animation];
        var clip = new AnimationClip(anim.Name)
        {
            Loop = anim.PlayTimes == 1 ? LoopMode.Once : LoopMode.Loop,
            LengthOverride = MathF.Max(anim.Duration, 1e-3f),
        };
        clip.Add(new RigAnimationTrack(this, anim));
        foreach (var e in anim.Events)
        {
            var evt = e;
            clip.CallAt(evt.Time, () => EventFired?.Invoke(evt));
        }
        return clip;
    }

    /// <summary>Creates an <see cref="AnimationPlayer"/> with a clip per animation, added as a child of this node.</summary>
    public AnimationPlayer CreatePlayer(string? play = null)
    {
        var player = AddChild(new AnimationPlayer());
        foreach (var name in Data.Animations.Keys) player.Add(CreateClip(name));
        var first = play ?? Data.Animations.Keys.FirstOrDefault();
        if (first != null) player.Play(first);
        return player;
    }

    /// <summary>World matrix of a bone as of the last draw or <see cref="UpdateWorldTransforms"/>.</summary>
    public Matrix3x2 GetBoneWorld(int bone) => _world[bone];

    /// <summary>World position of a bone's origin (updates transforms).</summary>
    public Vector2 GetBonePosition(string bone)
    {
        UpdateWorldTransforms();
        return _world[Data.BoneIndex(bone)].Translation;
    }

    /// <summary>Recomputes bone world matrices from the bones' current local transforms.</summary>
    public void UpdateWorldTransforms()
    {
        var root = GlobalTransform;
        if (FlipH) root = Matrix3x2.CreateScale(-1, 1) * root;
        var rootLinear = root with { M31 = 0, M32 = 0 };
        Matrix3x2.Invert(rootLinear, out var rootInv);
        foreach (var d in Data.Bones)
        {
            var b = _bones[d.Index];
            ref var p = ref Pose[d.Index];
            float rot = b.Rotation * MathB.Rad2Deg;
            var local = Local(b.Position.X, b.Position.Y, rot, b.Scale.X, b.Scale.Y, p.ShearX, p.ShearY);
            if (d.ParentIndex < 0) { _world[d.Index] = local * root; continue; }
            var parent = _world[d.ParentIndex];
            if (d.Inherit == RigInherit.Normal) { _world[d.Index] = local * parent; continue; }

            // Inheritance modes: keep the parent's translation, then rebuild the linear part.
            var pos = Vector2.Transform(new Vector2(local.M31, local.M32), parent);
            var lin = local with { M31 = 0, M32 = 0 };
            var parentRel = (parent with { M31 = 0, M32 = 0 }) * rootInv; // parent linear without the root
            Matrix3x2 result;
            switch (d.Inherit)
            {
                case RigInherit.OnlyTranslation:
                    result = lin * rootLinear;
                    break;
                case RigInherit.NoRotationOrReflection:
                {
                    float sx = new Vector2(parentRel.M11, parentRel.M12).Length(), sy = new Vector2(parentRel.M21, parentRel.M22).Length();
                    result = lin * Matrix3x2.CreateScale(sx, sy) * rootLinear;
                    break;
                }
                default: // NoScale, NoScaleOrReflection
                {
                    var ax = Vector2.Normalize(new Vector2(parentRel.M11, parentRel.M12));
                    var ay = Vector2.Normalize(new Vector2(parentRel.M21, parentRel.M22));
                    if (d.Inherit == RigInherit.NoScaleOrReflection && ax.X * ay.Y - ax.Y * ay.X < 0) ay = -ay;
                    result = lin * new Matrix3x2(ax.X, ax.Y, ay.X, ay.Y, 0, 0) * rootLinear;
                    break;
                }
            }
            _world[d.Index] = result with { M31 = pos.X, M32 = pos.Y };
        }
    }

    /// <summary>Local bone matrix with shear: x axis at rotation+shearX, y axis at rotation+90+shearY (degrees, y down).</summary>
    public static Matrix3x2 Local(float x, float y, float rotation, float scaleX, float scaleY, float shearX, float shearY)
    {
        float rx = (rotation + shearX) * MathB.Deg2Rad, ry = (rotation + 90 + shearY) * MathB.Deg2Rad;
        return new Matrix3x2(MathF.Cos(rx) * scaleX, MathF.Sin(rx) * scaleX, MathF.Cos(ry) * scaleY, MathF.Sin(ry) * scaleY, x, y);
    }

    public override void Draw(SpriteBatch batch)
    {
        UpdateWorldTransforms();
        var mod = EffectiveModulate;
        var prevBlend = batch.Blend;
        for (int i = 0; i < DrawOrder.Length; i++)
        {
            int slot = DrawOrder[i];
            if (SlotAttachments[slot] is not { } att) continue;
            var sd = Data.Slots[slot];
            var color = SlotColors[slot] * att.Color * mod;
            if (color.A == 0) continue;
            batch.Blend = sd.Blend;
            batch.DrawTransformed(att.Region, att.LocalMatrix * _world[sd.BoneIndex], color);
        }
        batch.Blend = prevBlend;
        if (!DrawBones) return;
        foreach (var d in Data.Bones)
        {
            var w = _world[d.Index];
            var a = w.Translation;
            var e = Vector2.Transform(new Vector2(MathF.Max(d.Length, 4), 0), w);
            batch.DrawLine(a, e, new Color(94, 230, 208), 1.5f);
            batch.FillCircle(a, 2.5f, Color.Blitz);
        }
    }

    /// <summary>World-space bounds of all visible attachments.</summary>
    public override Rect? GetBounds()
    {
        UpdateWorldTransforms();
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        for (int slot = 0; slot < SlotAttachments.Length; slot++)
        {
            if (SlotAttachments[slot] is not { } att) continue;
            var m = att.LocalMatrix * _world[Data.Slots[slot].BoneIndex];
            var r = att.Region;
            foreach (var c in (ReadOnlySpan<Vector2>)[Vector2.Zero, new(r.Width, 0), new(0, r.Height), r.Size])
            {
                var p = Vector2.Transform(c, m);
                min = Vector2.Min(min, p); max = Vector2.Max(max, p);
            }
        }
        return min.X == float.MaxValue ? null : Rect.FromMinMax(min, max);
    }
}

/// <summary>An <see cref="AnimationTrack"/> that poses a <see cref="RigSkeleton"/> from a <see cref="RigAnimation"/>.</summary>
public sealed class RigAnimationTrack(RigSkeleton skeleton, RigAnimation animation) : AnimationTrack
{
    public RigAnimation Animation { get; } = animation;
    public override float Length => Animation.Duration;
    public override void Evaluate(float time) => skeleton.Apply(Animation, time);
}

using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Skeletal;

/// <summary>How a bone inherits its parent's transform (Spine's transform modes; DragonBones' inherit flags).</summary>
public enum RigInherit : byte { Normal, OnlyTranslation, NoRotationOrReflection, NoScale, NoScaleOrReflection }

/// <summary>
/// Setup pose of a bone. All rig data uses engine conventions: y points down, angles are degrees clockwise.
/// The Spine importer converts from Spine's y-up space; DragonBones is already y-down.
/// </summary>
public sealed class RigBoneData
{
    public required string Name { get; init; }
    public int Index { get; internal set; }
    public int ParentIndex { get; init; } = -1;
    public float X { get; set; }
    public float Y { get; set; }
    public float Rotation { get; set; }
    public float ScaleX { get; set; } = 1;
    public float ScaleY { get; set; } = 1;
    public float ShearX { get; set; }
    public float ShearY { get; set; }
    public float Length { get; set; }
    public RigInherit Inherit { get; set; }
}

/// <summary>A slot: a draw-order entry attached to a bone that shows one attachment at a time.</summary>
public sealed class RigSlotData
{
    public required string Name { get; init; }
    public int Index { get; internal set; }
    public int BoneIndex { get; init; }
    public Color Color { get; set; } = Color.White;
    /// <summary>Attachment shown in the setup pose (null = none).</summary>
    public string? Attachment { get; set; }
    public BlendMode Blend { get; set; } = BlendMode.Alpha;
    /// <summary>DragonBones: attachment names by display index.</summary>
    public List<string?> DisplayList { get; } = [];
}

/// <summary>
/// A textured quad attached to a slot. <see cref="LocalMatrix"/> maps region pixels to bone space, so drawing is one
/// <see cref="SpriteBatch.DrawTransformed"/> per attachment.
/// </summary>
public sealed class RigAttachment
{
    public required string Name { get; init; }
    public required TextureRegion Region { get; init; }
    /// <summary>Atlas region name the attachment was resolved from.</summary>
    public string Path { get; init; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Rotation { get; set; }
    public float ScaleX { get; set; } = 1;
    public float ScaleY { get; set; } = 1;
    /// <summary>Displayed size (defaults to the original image size).</summary>
    public float Width { get; set; }
    public float Height { get; set; }
    public Color Color { get; set; } = Color.White;
    /// <summary>Where the packed region sits inside the original (untrimmed) image, from its top-left.</summary>
    public Vector2 PackedOffset { get; set; }
    /// <summary>Original image size before whitespace stripping.</summary>
    public Vector2 OriginalSize { get; set; }
    /// <summary>Pivot as a fraction of the original size (0.5, 0.5 = centre, Spine's convention).</summary>
    public Vector2 Pivot { get; set; } = new(0.5f, 0.5f);
    /// <summary>True when this quad approximates a mesh attachment (meshes are not deformed; see the docs).</summary>
    public bool FromMesh { get; init; }
    /// <summary>Pixel → bone-space matrix, overriding the computed one (used for mesh approximations).</summary>
    public Matrix3x2? Override { get; set; }

    /// <summary>Pixel → bone space; call <see cref="Refresh"/> after changing placement properties.</summary>
    public Matrix3x2 LocalMatrix { get; private set; } = Matrix3x2.Identity;

    /// <summary>Recomputes <see cref="LocalMatrix"/>.</summary>
    public RigAttachment Refresh()
    {
        if (Override is { } o) { LocalMatrix = o; return this; }
        var orig = OriginalSize == Vector2.Zero ? Region.Size : OriginalSize;
        float w = Width > 0 ? Width : orig.X, h = Height > 0 ? Height : orig.Y;
        LocalMatrix =
            Matrix3x2.CreateTranslation(PackedOffset - Pivot * orig) *
            Matrix3x2.CreateScale(w / MathF.Max(1e-4f, orig.X), h / MathF.Max(1e-4f, orig.Y)) *
            Matrix3x2.CreateScale(ScaleX, ScaleY) *
            Matrix3x2.CreateRotation(Rotation * MathB.Deg2Rad) *
            Matrix3x2.CreateTranslation(X, Y);
        return this;
    }
}

/// <summary>A named set of attachments keyed by (slot, attachment name).</summary>
public sealed class RigSkin(string name)
{
    public string Name { get; } = name;
    public Dictionary<(int Slot, string Name), RigAttachment> Attachments { get; } = [];

    public RigAttachment? Get(int slot, string name) => Attachments.GetValueOrDefault((slot, name));
    public void Set(int slot, RigAttachment attachment) => Attachments[(slot, attachment.Name)] = attachment;
}

/// <summary>An event key (footsteps, hit frames, sounds).</summary>
public sealed record RigEvent(float Time, string Name, int Int = 0, float Float = 0, string? String = null);

/// <summary>Immutable skeleton definition shared by every <see cref="RigSkeleton"/> instance.</summary>
public sealed class RigData
{
    public string Name { get; set; } = "";
    /// <summary>"spine" or "dragonbones".</summary>
    public string Format { get; set; } = "";
    public string? Version { get; set; }
    public List<RigBoneData> Bones { get; } = [];
    public List<RigSlotData> Slots { get; } = [];
    public List<RigSkin> Skins { get; } = [];
    public RigSkin? DefaultSkin { get; set; }
    public Dictionary<string, RigAnimation> Animations { get; } = new(StringComparer.Ordinal);
    /// <summary>Things the importer skipped or approximated (IK, paths, deform, …).</summary>
    public List<string> Warnings { get; } = [];
    public float FrameRate { get; set; } = 30;

    public RigBoneData? FindBone(string name) => Bones.FirstOrDefault(b => b.Name == name);
    public int BoneIndex(string name) => Bones.FindIndex(b => b.Name == name);
    public int SlotIndex(string name) => Slots.FindIndex(s => s.Name == name);
    public RigSkin? FindSkin(string name) => Skins.FirstOrDefault(s => s.Name == name);

    internal void AddBone(RigBoneData b) { b.Index = Bones.Count; Bones.Add(b); }
    internal void AddSlot(RigSlotData s) { s.Index = Slots.Count; Slots.Add(s); }
}

/// <summary>Interpolation of one key segment.</summary>
public readonly struct RigCurve
{
    public const byte LinearKind = 0, SteppedKind = 1, BezierKind = 2;
    public readonly byte Kind;
    /// <summary>Normalised cubic bezier control points (time and value both 0..1 over the segment).</summary>
    public readonly float Cx1, Cy1, Cx2, Cy2;

    private RigCurve(byte kind, float cx1, float cy1, float cx2, float cy2) { Kind = kind; Cx1 = cx1; Cy1 = cy1; Cx2 = cx2; Cy2 = cy2; }

    public static RigCurve Linear => default;
    public static RigCurve Stepped => new(SteppedKind, 0, 0, 0, 0);
    public static RigCurve Bezier(float cx1, float cy1, float cx2, float cy2) => new(BezierKind, Math.Clamp(cx1, 0, 1), cy1, Math.Clamp(cx2, 0, 1), cy2);

    /// <summary>Maps segment progress (0..1) to value progress.</summary>
    public float Evaluate(float t)
    {
        switch (Kind)
        {
            case SteppedKind: return t >= 1 ? 1 : 0;
            case BezierKind:
            {
                // Solve x(s) = t for s by bisection (x is monotonic because control x stays in 0..1), then return y(s).
                float lo = 0, hi = 1, s = t;
                for (int i = 0; i < 20; i++)
                {
                    s = (lo + hi) * 0.5f;
                    float x = Cubic(Cx1, Cx2, s);
                    if (MathF.Abs(x - t) < 1e-5f) break;
                    if (x < t) lo = s; else hi = s;
                }
                return Cubic(Cy1, Cy2, s);
            }
            default: return t;
        }
    }

    private static float Cubic(float p1, float p2, float s)
    {
        float u = 1 - s;
        return 3 * u * u * s * p1 + 3 * u * s * s * p2 + s * s * s;
    }
}

/// <summary>A keyed property inside a <see cref="RigAnimation"/>.</summary>
public abstract class RigTimeline
{
    public abstract float Duration { get; }
    /// <summary>Applies the timeline's value at <paramref name="time"/> on top of the skeleton's current pose.</summary>
    public abstract void Apply(RigSkeleton skeleton, float time);

    /// <summary>Index of the last key with time ≤ <paramref name="time"/> (−1 before the first key).</summary>
    protected static int Search(float[] times, float time)
    {
        int lo = 0, hi = times.Length - 1, found = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (times[mid] <= time) { found = mid; lo = mid + 1; } else hi = mid - 1;
        }
        return found;
    }
}

/// <summary>Keys with <see cref="Components"/> float values each and a curve per component per segment.</summary>
public abstract class RigCurveTimeline : RigTimeline
{
    protected RigCurveTimeline(float[] times, float[] values, RigCurve[] curves, int components)
    {
        if (values.Length != times.Length * components || curves.Length != times.Length * components)
            throw new ArgumentException("Values and curves must hold one entry per key per component.");
        Times = times; Values = values; Curves = curves; Components = components;
    }

    public float[] Times { get; }
    public float[] Values { get; }
    public RigCurve[] Curves { get; }
    public int Components { get; }
    public override float Duration => Times.Length == 0 ? 0 : Times[^1];

    /// <summary>Samples component <paramref name="c"/> at <paramref name="time"/>.</summary>
    public float Sample(float time, int c)
    {
        int n = Times.Length, k = Components;
        if (n == 0) return 0;
        int i = Search(Times, time);
        if (i < 0) return Values[c];
        if (i >= n - 1) return Values[(n - 1) * k + c];
        float t0 = Times[i], t1 = Times[i + 1];
        float p = t1 > t0 ? (time - t0) / (t1 - t0) : 1;
        float a = Values[i * k + c], b = Values[(i + 1) * k + c];
        return a + (b - a) * Curves[i * k + c].Evaluate(p);
    }
}

/// <summary>Which bone property a <see cref="RigBoneTimeline"/> drives.</summary>
public enum RigBoneProperty : byte { Rotate, Translate, TranslateX, TranslateY, Scale, ScaleX, ScaleY, Shear, ShearX, ShearY }

/// <summary>
/// Bone timeline. Values are relative to the setup pose: rotation, translation and shear are added, scale is multiplied.
/// </summary>
public sealed class RigBoneTimeline(int bone, RigBoneProperty property, float[] times, float[] values, RigCurve[] curves)
    : RigCurveTimeline(times, values, curves, property is RigBoneProperty.Translate or RigBoneProperty.Scale or RigBoneProperty.Shear ? 2 : 1)
{
    public int BoneIndex { get; } = bone;
    public RigBoneProperty Property { get; } = property;

    public override void Apply(RigSkeleton s, float time)
    {
        var setup = s.Data.Bones[BoneIndex];
        ref var p = ref s.Pose[BoneIndex];
        switch (Property)
        {
            case RigBoneProperty.Rotate: p.Rotation = setup.Rotation + Sample(time, 0); break;
            case RigBoneProperty.Translate: p.X = setup.X + Sample(time, 0); p.Y = setup.Y + Sample(time, 1); break;
            case RigBoneProperty.TranslateX: p.X = setup.X + Sample(time, 0); break;
            case RigBoneProperty.TranslateY: p.Y = setup.Y + Sample(time, 0); break;
            case RigBoneProperty.Scale: p.ScaleX = setup.ScaleX * Sample(time, 0); p.ScaleY = setup.ScaleY * Sample(time, 1); break;
            case RigBoneProperty.ScaleX: p.ScaleX = setup.ScaleX * Sample(time, 0); break;
            case RigBoneProperty.ScaleY: p.ScaleY = setup.ScaleY * Sample(time, 0); break;
            case RigBoneProperty.Shear: p.ShearX = setup.ShearX + Sample(time, 0); p.ShearY = setup.ShearY + Sample(time, 1); break;
            case RigBoneProperty.ShearX: p.ShearX = setup.ShearX + Sample(time, 0); break;
            case RigBoneProperty.ShearY: p.ShearY = setup.ShearY + Sample(time, 0); break;
        }
    }
}

/// <summary>Slot colour (RGBA, 0..1 each), absolute.</summary>
public sealed class RigSlotColorTimeline(int slot, float[] times, float[] rgba, RigCurve[] curves) : RigCurveTimeline(times, rgba, curves, 4)
{
    public int SlotIndex { get; } = slot;

    public override void Apply(RigSkeleton s, float time) =>
        s.SlotColors[SlotIndex] = new Color(Math.Clamp(Sample(time, 0), 0, 1), Math.Clamp(Sample(time, 1), 0, 1), Math.Clamp(Sample(time, 2), 0, 1), Math.Clamp(Sample(time, 3), 0, 1));
}

/// <summary>Switches a slot's attachment (stepped).</summary>
public sealed class RigSlotAttachmentTimeline(int slot, float[] times, string?[] names) : RigTimeline
{
    public int SlotIndex { get; } = slot;
    public float[] Times { get; } = times;
    public string?[] Names { get; } = names;
    public override float Duration => Times.Length == 0 ? 0 : Times[^1];

    public override void Apply(RigSkeleton s, float time)
    {
        int i = Search(Times, time);
        if (i < 0) return; // before the first key the setup attachment stays
        s.SetAttachment(SlotIndex, Names[i]);
    }
}

/// <summary>Reorders slots (stepped). A null order restores the setup order.</summary>
public sealed class RigDrawOrderTimeline(float[] times, int[]?[] orders) : RigTimeline
{
    public float[] Times { get; } = times;
    public int[]?[] Orders { get; } = orders;
    public override float Duration => Times.Length == 0 ? 0 : Times[^1];

    public override void Apply(RigSkeleton s, float time)
    {
        int i = Search(Times, time);
        if (i < 0) return;
        var order = Orders[i];
        var dst = s.DrawOrder;
        if (order == null) for (int k = 0; k < dst.Length; k++) dst[k] = k;
        else order.AsSpan().CopyTo(dst);
    }

    /// <summary>
    /// Builds a full draw order from (slot, offset) pairs: listed slots move by their offset relative to the setup order,
    /// the remaining slots keep their relative order and fill the gaps.
    /// </summary>
    public static int[] FromOffsets(int slotCount, IReadOnlyList<(int Slot, int Offset)> offsets)
    {
        var order = new int[slotCount];
        Array.Fill(order, -1);
        var unchanged = new int[Math.Max(0, slotCount - offsets.Count)];
        int original = 0, u = 0;
        foreach (var (slot, offset) in offsets.OrderBy(o => o.Slot))
        {
            while (original != slot && original < slotCount) unchanged[u++] = original++;
            int target = Math.Clamp(original + offset, 0, slotCount - 1);
            order[target] = original++;
        }
        while (original < slotCount && u < unchanged.Length) unchanged[u++] = original++;
        for (int i = slotCount - 1; i >= 0; i--)
            if (order[i] == -1) order[i] = u > 0 ? unchanged[--u] : 0;
        return order;
    }
}

/// <summary>A named animation: timelines plus events.</summary>
public sealed class RigAnimation(string name)
{
    public string Name { get; } = name;
    public List<RigTimeline> Timelines { get; } = [];
    public List<RigEvent> Events { get; } = [];
    /// <summary>Length in seconds (the last key, or the explicit duration from the file).</summary>
    public float Duration { get; set; }
    /// <summary>DragonBones playTimes (0 = loop); Spine animations loop by default.</summary>
    public int PlayTimes { get; set; }
}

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

    // ------------------------------------------------------------------ editing and serialization

    /// <summary>Asset path of the sheet that saved bone attachments are cut from.</summary>
    public string? TexturePath { get; set; }

    /// <summary>Removes every bone.</summary>
    public void ClearBones()
    {
        _bones.Clear();
        _byName.Clear();
        _drawOrder = [];
    }

    /// <summary>World transform of a bone (origin at its joint, +X along the bone), after updating the hierarchy.</summary>
    public Matrix3x2 GetBoneWorldTransform(Bone bone) { UpdateWorld(); return bone.World; }

    /// <summary>
    /// Saves <c>"bones"</c>: per bone its name, parent, rest pose, current pose (when it differs from the rest pose),
    /// length, draw order, tint and attachment rectangle/pivot in <see cref="TexturePath"/>'s texture.
    /// </summary>
    public override void Save(NodeWriter w)
    {
        base.Save(w);
        if (TexturePath != null) w.Write("texture", TexturePath);
        if (DrawBones) w.Write("drawBones", true);
        if (FlipH) w.Write("flipH", true);
        w.WriteJson("bones", WriteBones);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        TexturePath = r.ReadString("texture", TexturePath);
        if (TexturePath == "") TexturePath = null;
        DrawBones = r.ReadBool("drawBones", DrawBones);
        FlipH = r.ReadBool("flipH", FlipH);
        if (r.TryReadJson("bones", out var bones))
        {
            Texture2D? sheet = TexturePath != null && r.Assets != null && r.Assets.Exists(TexturePath) ? r.Assets.Load<Texture2D>(TexturePath) : null;
            ReadBones(bones, sheet);
        }
    }

    private static void WriteVec(System.Text.Json.Utf8JsonWriter w, string key, Vector2 v)
    {
        w.WriteStartArray(key); w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y); w.WriteEndArray();
    }

    private void WriteBones(System.Text.Json.Utf8JsonWriter w)
    {
        w.WriteStartArray();
        foreach (var b in _bones)
        {
            w.WriteStartObject();
            w.WriteString("name", b.Name);
            if (b.Parent != null) w.WriteString("parent", b.Parent.Name);
            WriteVec(w, "rest", b.RestPosition);
            if (b.RestRotation != 0) w.WriteNumber("restRotation", b.RestRotation);
            if (b.Position != b.RestPosition) WriteVec(w, "position", b.Position);
            if (b.Rotation != b.RestRotation) w.WriteNumber("rotation", b.Rotation);
            if (b.Scale != Vector2.One) WriteVec(w, "scale", b.Scale);
            w.WriteNumber("length", b.Length);
            if (b.DrawOrder != 0) w.WriteNumber("drawOrder", b.DrawOrder);
            if (b.Tint != Color.White) w.WriteString("tint", b.Tint.ToString());
            if (b.Attachment is { } a)
            {
                w.WriteStartArray("region");
                w.WriteNumberValue(a.Source.X); w.WriteNumberValue(a.Source.Y); w.WriteNumberValue(a.Source.Width); w.WriteNumberValue(a.Source.Height);
                w.WriteEndArray();
                if (b.AttachmentPivot != Vector2.Zero) WriteVec(w, "pivot", b.AttachmentPivot);
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static Vector2 ReadVec(System.Text.Json.JsonElement e, string key, Vector2 fallback) =>
        e.TryGetProperty(key, out var v) ? new Vector2(v[0].GetSingle(), v[1].GetSingle()) : fallback;

    private void ReadBones(System.Text.Json.JsonElement e, Texture2D? sheet)
    {
        if (e.ValueKind != System.Text.Json.JsonValueKind.Array) return;
        var items = e.EnumerateArray().ToList();
        // Same bone names and parents: update in place, so references held by animation tracks stay valid.
        bool sameShape = items.Count == _bones.Count;
        for (int i = 0; sameShape && i < items.Count; i++)
        {
            string? parent = items[i].TryGetProperty("parent", out var p) ? p.GetString() : null;
            sameShape = items[i].GetProperty("name").GetString() == _bones[i].Name && parent == _bones[i].Parent?.Name;
        }
        if (!sameShape) ClearBones();
        Texture2D? placeholder = null;
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            string name = it.GetProperty("name").GetString() ?? $"bone{i}";
            string? parent = it.TryGetProperty("parent", out var p) ? p.GetString() : null;
            var rest = ReadVec(it, "rest", Vector2.Zero);
            float restRot = it.TryGetProperty("restRotation", out var rr) ? rr.GetSingle() : 0;
            float length = it.TryGetProperty("length", out var l) ? l.GetSingle() : 20f;
            var bone = sameShape ? _bones[i] : AddBone(name, parent != null && _byName.ContainsKey(parent) ? parent : null, rest, restRot, length);
            bone.RestPosition = rest;
            bone.RestRotation = restRot;
            bone.Length = length;
            bone.Position = ReadVec(it, "position", rest);
            bone.Rotation = it.TryGetProperty("rotation", out var rot) ? rot.GetSingle() : restRot;
            bone.Scale = ReadVec(it, "scale", Vector2.One);
            bone.DrawOrder = it.TryGetProperty("drawOrder", out var d) ? d.GetInt32() : 0;
            bone.Tint = it.TryGetProperty("tint", out var t) ? Color.FromHex(t.GetString()!) : Color.White;
            bone.AttachmentPivot = ReadVec(it, "pivot", Vector2.Zero);
            if (it.TryGetProperty("region", out var reg))
            {
                var rect = new RectI(reg[0].GetInt32(), reg[1].GetInt32(), reg[2].GetInt32(), reg[3].GetInt32());
                var tex = sheet ?? (placeholder ??= new Texture2D(Math.Max(1, rect.Right), Math.Max(1, rect.Bottom)));
                if (tex.Width < rect.Right || tex.Height < rect.Bottom) tex = new Texture2D(Math.Max(tex.Width, rect.Right), Math.Max(tex.Height, rect.Bottom));
                bone.Attachment = new TextureRegion(tex, rect);
            }
            else bone.Attachment = null;
        }
        RefreshDrawOrder();
    }
}

/// <summary>Track factories bound to bones.</summary>
public static class BoneTracks
{
    public static KeyframeTrack<float> Rotation(Bone b) => Tracks.Angle(v => b.Rotation = v);
    public static KeyframeTrack<Vector2> Position(Bone b) => Tracks.Vector(v => b.Position = v);
    public static KeyframeTrack<Vector2> Scale(Bone b) => Tracks.Vector(v => b.Scale = v);
}

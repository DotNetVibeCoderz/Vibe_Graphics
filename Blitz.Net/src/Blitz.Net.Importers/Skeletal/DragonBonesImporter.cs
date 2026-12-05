using System.Numerics;
using System.Text.Json;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Skeletal;

/// <summary>
/// Reads DragonBones JSON (5.x, <c>*_ske.json</c>) into <see cref="RigData"/>, played by the same
/// <see cref="RigSkeleton"/> runtime as Spine rigs.
/// </summary>
/// <remarks>
/// Supported: one armature (the first, or a named one), bones with transform and inherit flags, slots with colour and
/// display index, image displays from a DragonBones texture atlas, skins, and animations with bone frames
/// (translateFrame/rotateFrame/scaleFrame, and the older combined <c>frame</c> list with <c>transform</c>), slot
/// displayFrame/colorFrame, zOrder and frame events. Tweening: <c>tweenEasing</c> 0 = linear, absent = stepped, other
/// values map to quadratic ease-in/out curves; <c>curve</c> arrays use their first and last control points.
/// Not supported: mesh displays (drawn as their image), IK, armature displays, FFD.
/// </remarks>
public static class DragonBonesImporter
{
    /// <summary>Loads <c>name_ske.json</c> and <c>name_tex.json</c> (+ its PNG) from the same folder.</summary>
    public static RigData Load(string skeletonPath, string? atlasPath = null, string? armature = null, ImportContext? context = null)
    {
        context ??= ImportContext.FileSystem();
        skeletonPath = skeletonPath.Replace('\\', '/');
        atlasPath ??= skeletonPath.EndsWith("_ske.json", StringComparison.OrdinalIgnoreCase)
            ? skeletonPath[..^"_ske.json".Length] + "_tex.json"
            : Path.ChangeExtension(skeletonPath, null) + "_tex.json";
        var atlas = RigAtlas.LoadDragonBonesAtlas(atlasPath, context);
        return Parse(context.ReadAllBytes(skeletonPath), atlas, armature);
    }

    public static RigData Parse(string json, RigAtlas atlas, string? armature = null) => Parse(System.Text.Encoding.UTF8.GetBytes(json), atlas, armature);

    public static RigData Parse(byte[] json, RigAtlas atlas, string? armature = null)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        var root = doc.RootElement;
        float rootRate = Float(root, "frameRate", 24);
        JsonElement arm = default;
        foreach (var a in Arr(root, "armature"))
            if (armature == null || Str(a, "name") == armature) { arm = a; break; }
        if (arm.ValueKind != JsonValueKind.Object) throw new InvalidDataException(armature == null ? "No armature in the DragonBones file." : $"Armature '{armature}' not found.");

        var data = new RigData { Name = Str(arm, "name") ?? "", Format = "dragonbones", Version = Str(root, "version"), FrameRate = Float(arm, "frameRate", rootRate) };
        if (data.FrameRate <= 0) data.FrameRate = 24;

        foreach (var b in Arr(arm, "bone"))
        {
            var t = b.TryGetProperty("transform", out var tr) ? tr : default;
            float skX = Float(t, "skX"), skY = Float(t, "skY");
            bool inheritRotation = Bool(b, "inheritRotation", true), inheritScale = Bool(b, "inheritScale", true);
            string? parent = Str(b, "parent");
            data.AddBone(new RigBoneData
            {
                Name = Str(b, "name") ?? "",
                ParentIndex = parent == null ? -1 : data.BoneIndex(parent),
                X = Float(t, "x"), Y = Float(t, "y"),
                // DragonBones skews: x axis at skY, y axis at 90° + skX. Map onto rotation + shearY.
                Rotation = skY, ShearX = 0, ShearY = skX - skY,
                ScaleX = Float(t, "scX", 1), ScaleY = Float(t, "scY", 1),
                Length = Float(b, "length"),
                Inherit = (inheritRotation, inheritScale) switch
                {
                    (true, true) => RigInherit.Normal,
                    (false, true) => RigInherit.NoRotationOrReflection,
                    (true, false) => RigInherit.NoScale,
                    _ => RigInherit.OnlyTranslation,
                },
            });
        }

        var displayIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in Arr(arm, "slot"))
        {
            var slot = new RigSlotData
            {
                Name = Str(s, "name") ?? "",
                BoneIndex = Math.Max(0, data.BoneIndex(Str(s, "parent") ?? "")),
                Color = s.TryGetProperty("color", out var c) ? ColorTransform(c) : Color.White,
                Blend = Str(s, "blendMode") switch { "add" => BlendMode.Additive, "multiply" => BlendMode.Multiply, _ => BlendMode.Alpha },
            };
            displayIndex[slot.Name] = Int(s, "displayIndex", 0);
            data.AddSlot(slot);
        }

        foreach (var skinEl in Arr(arm, "skin"))
        {
            string skinName = Str(skinEl, "name") is { Length: > 0 } n ? n : "default";
            var skin = new RigSkin(skinName);
            data.Skins.Add(skin);
            foreach (var ss in Arr(skinEl, "slot"))
            {
                int slot = data.SlotIndex(Str(ss, "name") ?? "");
                if (slot < 0) continue;
                var slotData = data.Slots[slot];
                bool fillList = slotData.DisplayList.Count == 0;
                foreach (var d in Arr(ss, "display"))
                {
                    string type = Str(d, "type") ?? "image";
                    string name = Str(d, "name") ?? "";
                    string path = Str(d, "path") ?? name;
                    if (fillList) slotData.DisplayList.Add(name);
                    if (type is not ("image" or "mesh"))
                    {
                        Warn(data, $"'{type}' displays are not supported.");
                        continue;
                    }
                    if (type == "mesh") Warn(data, "Mesh displays are drawn as their image (no deformation).");
                    if (!atlas.TryGet(path, out var region)) { Warn(data, $"Texture '{path}' is missing from the atlas."); continue; }
                    var t = d.TryGetProperty("transform", out var tr) ? tr : default;
                    float pivX = 0.5f, pivY = 0.5f;
                    if (d.TryGetProperty("pivot", out var pv)) { pivX = Float(pv, "x", 0.5f); pivY = Float(pv, "y", 0.5f); }
                    var att = new RigAttachment
                    {
                        Name = name, Path = path, Region = region.Region, FromMesh = type == "mesh",
                        X = Float(t, "x"), Y = Float(t, "y"), Rotation = Float(t, "skY"),
                        ScaleX = Float(t, "scX", 1), ScaleY = Float(t, "scY", 1),
                        PackedOffset = region.PackedOffset, OriginalSize = region.OriginalSize,
                        Pivot = new Vector2(pivX, pivY),
                    };
                    skin.Set(slot, att.Refresh());
                }
            }
        }
        data.DefaultSkin = data.FindSkin("default") ?? data.Skins.FirstOrDefault();
        foreach (var s in data.Slots)
        {
            int idx = displayIndex.GetValueOrDefault(s.Name);
            s.Attachment = idx >= 0 && idx < s.DisplayList.Count ? s.DisplayList[idx] : null;
        }
        if (Arr(arm, "ik").Any()) Warn(data, "IK constraints are not supported and were ignored.");

        foreach (var a in Arr(arm, "animation"))
        {
            var anim = ReadAnimation(data, a);
            data.Animations[anim.Name] = anim;
        }
        return data;
    }

    private static void Warn(RigData data, string msg) { if (!data.Warnings.Contains(msg)) data.Warnings.Add(msg); }

    private static Color ColorTransform(JsonElement c)
    {
        // Multipliers are percentages (100 = unchanged); offsets are ignored.
        float r = Float(c, "rM", 100) / 100f, g = Float(c, "gM", 100) / 100f, b = Float(c, "bM", 100) / 100f, a = Float(c, "aM", 100) / 100f;
        return new Color(Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1), Math.Clamp(a, 0, 1));
    }

    private static RigAnimation ReadAnimation(RigData data, JsonElement a)
    {
        float fps = data.FrameRate;
        var anim = new RigAnimation(Str(a, "name") ?? "") { PlayTimes = Int(a, "playTimes", 1) };
        anim.Duration = Int(a, "duration", 1) / fps;

        foreach (var b in Arr(a, "bone"))
        {
            int bone = data.BoneIndex(Str(b, "name") ?? "");
            if (bone < 0) continue;
            if (b.TryGetProperty("translateFrame", out var tf))
                anim.Timelines.Add(BoneTimeline(bone, RigBoneProperty.Translate, tf, fps, f => [Float(f, "x"), Float(f, "y")]));
            if (b.TryGetProperty("rotateFrame", out var rf))
            {
                anim.Timelines.Add(RotateTimeline(bone, rf, fps));
                if (rf.EnumerateArray().Any(f => f.TryGetProperty("skew", out _)))
                    anim.Timelines.Add(BoneTimeline(bone, RigBoneProperty.ShearY, rf, fps, f => [Float(f, "skew")]));
            }
            if (b.TryGetProperty("scaleFrame", out var sf))
                anim.Timelines.Add(BoneTimeline(bone, RigBoneProperty.Scale, sf, fps, f => [Float(f, "x", 1), Float(f, "y", 1)]));
            if (b.TryGetProperty("frame", out var legacy))
            {
                // DragonBones 5.0-5.3: one frame list with full transforms.
                anim.Timelines.Add(BoneTimeline(bone, RigBoneProperty.Translate, legacy, fps, f => [Float(Tr(f), "x"), Float(Tr(f), "y")]));
                anim.Timelines.Add(BoneTimeline(bone, RigBoneProperty.Rotate, legacy, fps, f => [Float(Tr(f), "skY")]));
                anim.Timelines.Add(BoneTimeline(bone, RigBoneProperty.ShearY, legacy, fps, f => [Float(Tr(f), "skX") - Float(Tr(f), "skY")]));
                anim.Timelines.Add(BoneTimeline(bone, RigBoneProperty.Scale, legacy, fps, f => [Float(Tr(f), "scX", 1), Float(Tr(f), "scY", 1)]));
            }
        }

        foreach (var s in Arr(a, "slot"))
        {
            int slot = data.SlotIndex(Str(s, "name") ?? "");
            if (slot < 0) continue;
            var list = data.Slots[slot].DisplayList;
            if (s.TryGetProperty("displayFrame", out var df))
            {
                var (times, frames) = Times(df, fps);
                var names = frames.Select(f =>
                {
                    int idx = Int(f, "value", Int(f, "displayIndex", 0));
                    return idx >= 0 && idx < list.Count ? list[idx] : null;
                }).ToArray();
                anim.Timelines.Add(new RigSlotAttachmentTimeline(slot, times, names));
            }
            if (s.TryGetProperty("colorFrame", out var cf))
            {
                var (times, frames) = Times(cf, fps);
                var values = new float[frames.Length * 4];
                var curves = new RigCurve[frames.Length * 4];
                for (int i = 0; i < frames.Length; i++)
                {
                    var c = frames[i].TryGetProperty("value", out var v) ? ColorTransform(v) : frames[i].TryGetProperty("color", out var v2) ? ColorTransform(v2) : Color.White;
                    values[i * 4] = c.R / 255f; values[i * 4 + 1] = c.G / 255f; values[i * 4 + 2] = c.B / 255f; values[i * 4 + 3] = c.A / 255f;
                    var curve = Curve(frames[i]);
                    for (int k = 0; k < 4; k++) curves[i * 4 + k] = curve;
                }
                anim.Timelines.Add(new RigSlotColorTimeline(slot, times, values, curves));
            }
        }

        if (a.TryGetProperty("zOrder", out var z) && z.TryGetProperty("frame", out var zf))
        {
            var (times, frames) = Times(zf, fps);
            var orders = new int[]?[frames.Length];
            for (int i = 0; i < frames.Length; i++)
            {
                if (!frames[i].TryGetProperty("zOrder", out var zo)) continue;
                var vals = zo.EnumerateArray().Select(v => (int)v.GetDouble()).ToArray();
                var pairs = new List<(int, int)>();
                for (int k = 0; k + 1 < vals.Length; k += 2) pairs.Add((vals[k], vals[k + 1]));
                orders[i] = RigDrawOrderTimeline.FromOffsets(data.Slots.Count, pairs);
            }
            anim.Timelines.Add(new RigDrawOrderTimeline(times, orders));
        }

        // Events: 5.5 puts them in the animation's "frame" list; older files use "event"/"events" per frame.
        if (a.TryGetProperty("frame", out var frameList))
        {
            var (times, frames) = Times(frameList, fps);
            for (int i = 0; i < frames.Length; i++)
            {
                foreach (var e in Arr(frames[i], "events")) anim.Events.Add(Event(times[i], e));
                if (Str(frames[i], "event") is { } legacyEvent) anim.Events.Add(new RigEvent(times[i], legacyEvent));
            }
        }
        foreach (var t in anim.Timelines) anim.Duration = MathF.Max(anim.Duration, t.Duration);
        return anim;
    }

    private static JsonElement Tr(JsonElement frame) => frame.TryGetProperty("transform", out var t) ? t : default;

    private static RigEvent Event(float time, JsonElement e)
    {
        int ival = 0; float fval = 0; string? sval = null;
        if (e.TryGetProperty("ints", out var ints) && ints.GetArrayLength() > 0) ival = (int)ints[0].GetDouble();
        if (e.TryGetProperty("floats", out var floats) && floats.GetArrayLength() > 0) fval = floats[0].GetSingle();
        if (e.TryGetProperty("strings", out var strs) && strs.GetArrayLength() > 0) sval = strs[0].GetString();
        return new RigEvent(time, Str(e, "name") ?? "", ival, fval, sval);
    }

    // Frame lists store durations in frames; keys sit at the cumulative start of each frame.
    private static (float[] Times, JsonElement[] Frames) Times(JsonElement list, float fps)
    {
        var frames = list.EnumerateArray().ToArray();
        var times = new float[frames.Length];
        int acc = 0;
        for (int i = 0; i < frames.Length; i++)
        {
            times[i] = acc / fps;
            acc += Int(frames[i], "duration", 1);
        }
        return (times, frames);
    }

    private static RigBoneTimeline BoneTimeline(int bone, RigBoneProperty prop, JsonElement list, float fps, Func<JsonElement, float[]> read)
    {
        var (times, frames) = Times(list, fps);
        int comps = prop is RigBoneProperty.Translate or RigBoneProperty.Scale or RigBoneProperty.Shear ? 2 : 1;
        var values = new float[frames.Length * comps];
        var curves = new RigCurve[frames.Length * comps];
        for (int i = 0; i < frames.Length; i++)
        {
            var v = read(frames[i]);
            for (int c = 0; c < comps; c++) values[i * comps + c] = c < v.Length ? v[c] : (prop is RigBoneProperty.Scale ? 1 : 0);
            var curve = Curve(frames[i]);
            for (int c = 0; c < comps; c++) curves[i * comps + c] = curve;
        }
        return new RigBoneTimeline(bone, prop, times, values, curves);
    }

    // Rotations take the shortest arc between keys unless "clockwise" asks for extra turns.
    private static RigBoneTimeline RotateTimeline(int bone, JsonElement list, float fps)
    {
        var (times, frames) = Times(list, fps);
        var values = new float[frames.Length];
        var curves = new RigCurve[frames.Length];
        float prev = 0;
        for (int i = 0; i < frames.Length; i++)
        {
            float raw = Float(frames[i], "rotate");
            float v = raw;
            if (i > 0)
            {
                float delta = raw - prev;
                delta -= 360 * MathF.Round(delta / 360);
                int spins = Int(frames[i - 1], "clockwise", 0);
                if (spins > 0 && delta < 0) delta += 360;
                else if (spins < 0 && delta > 0) delta -= 360;
                delta += 360 * Math.Sign(spins) * Math.Max(0, Math.Abs(spins) - 1);
                v = values[i - 1] + delta;
            }
            values[i] = v;
            prev = raw;
            curves[i] = Curve(frames[i]);
        }
        return new RigBoneTimeline(bone, RigBoneProperty.Rotate, times, values, curves);
    }

    private static RigCurve Curve(JsonElement f)
    {
        if (f.TryGetProperty("curve", out var c) && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() >= 4)
        {
            int n = c.GetArrayLength();
            return RigCurve.Bezier(c[0].GetSingle(), c[1].GetSingle(), c[n - 2].GetSingle(), c[n - 1].GetSingle());
        }
        if (!f.TryGetProperty("tweenEasing", out var te) || te.ValueKind != JsonValueKind.Number) return RigCurve.Stepped;
        float e = te.GetSingle();
        if (e == 0) return RigCurve.Linear;
        if (e < 0) return RigCurve.Bezier(0.42f, 0, 1, 1);      // ease in
        if (e <= 1) return RigCurve.Bezier(0, 0, 0.58f, 1);     // ease out
        return RigCurve.Bezier(0.42f, 0, 0.58f, 1);             // ease in-out
    }

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static float Float(JsonElement e, string name, float fallback = 0) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : fallback;

    private static int Int(JsonElement e, string name, int fallback = 0) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : fallback;

    private static bool Bool(JsonElement e, string name, bool fallback) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.True || (v.ValueKind != JsonValueKind.False && fallback) : fallback;
}

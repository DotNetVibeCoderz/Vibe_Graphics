using System.Numerics;
using System.Text.Json;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Skeletal;

/// <summary>
/// Reads Spine skeleton JSON (4.x, with 3.8 curve syntax accepted) into <see cref="RigData"/>. This is an independent
/// reader of the documented JSON format, not the official Spine Runtime; exporting from Spine requires a Spine Editor
/// license.
/// </summary>
/// <remarks>
/// Supported: bones (with transform modes), slots (colour, setup attachment, blend), skins (default and named), region
/// attachments from a Spine atlas, bone rotate/translate/scale/shear timelines (including the split x/y forms), slot
/// rgba/rgb/alpha and attachment timelines, draw order and events, with linear, stepped and bezier curves.
/// Approximated: mesh and linked-mesh attachments are drawn as their region, placed by a least-squares fit of the
/// mesh's setup-pose vertices (deform timelines are ignored). Not supported: IK, transform, path and physics
/// constraints, path/clipping/point/bounding-box attachments, two-colour tinting. Skipped features are listed in
/// <see cref="RigData.Warnings"/>.
/// </remarks>
public static class SpineImporter
{
    /// <summary>Loads a skeleton JSON and its atlas (default: same name with <c>.atlas</c>).</summary>
    public static RigData Load(string jsonPath, string? atlasPath = null, ImportContext? context = null)
    {
        context ??= ImportContext.FileSystem();
        jsonPath = jsonPath.Replace('\\', '/');
        atlasPath ??= Path.ChangeExtension(jsonPath, ".atlas").Replace('\\', '/');
        var atlas = RigAtlas.LoadSpineAtlas(atlasPath, context);
        return Parse(context.ReadAllBytes(jsonPath), atlas, Path.GetFileNameWithoutExtension(jsonPath));
    }

    /// <summary>Parses skeleton JSON against an atlas.</summary>
    public static RigData Parse(string json, RigAtlas atlas, string? name = null) => Parse(System.Text.Encoding.UTF8.GetBytes(json), atlas, name);

    public static RigData Parse(byte[] json, RigAtlas atlas, string? name = null)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        var data = new RigData { Name = name ?? "", Format = "spine" };
        if (root.TryGetProperty("skeleton", out var sk))
        {
            data.Version = Str(sk, "spine");
            data.FrameRate = Float(sk, "fps", 30);
        }
        bool v3 = data.Version != null && data.Version.StartsWith('3');

        // --- bones (y up, CCW degrees in the file → y down, CW degrees here)
        foreach (var b in Arr(root, "bones"))
        {
            string? parent = Str(b, "parent");
            var bone = new RigBoneData
            {
                Name = Str(b, "name") ?? "",
                ParentIndex = parent == null ? -1 : data.BoneIndex(parent),
                X = Float(b, "x"), Y = -Float(b, "y"),
                Rotation = -Float(b, "rotation"),
                ScaleX = Float(b, "scaleX", 1), ScaleY = Float(b, "scaleY", 1),
                ShearX = -Float(b, "shearX"), ShearY = -Float(b, "shearY"),
                Length = Float(b, "length"),
                Inherit = (Str(b, "inherit") ?? Str(b, "transform")) switch
                {
                    "onlyTranslation" => RigInherit.OnlyTranslation,
                    "noRotationOrReflection" => RigInherit.NoRotationOrReflection,
                    "noScale" => RigInherit.NoScale,
                    "noScaleOrReflection" => RigInherit.NoScaleOrReflection,
                    _ => RigInherit.Normal,
                },
            };
            data.AddBone(bone);
        }

        // --- slots
        foreach (var s in Arr(root, "slots"))
        {
            var slot = new RigSlotData
            {
                Name = Str(s, "name") ?? "",
                BoneIndex = Math.Max(0, data.BoneIndex(Str(s, "bone") ?? "")),
                Color = Str(s, "color") is { } c ? Color.FromHex(c) : Color.White,
                Attachment = Str(s, "attachment"),
                Blend = Str(s, "blend") switch { "additive" => BlendMode.Additive, "multiply" => BlendMode.Multiply, _ => BlendMode.Alpha },
            };
            if (Str(s, "dark") != null) Warn(data, "Two-colour tinting (dark colour) is ignored.");
            if (Str(s, "blend") == "screen") Warn(data, "Screen blending falls back to normal.");
            data.AddSlot(slot);
        }

        foreach (var key in (ReadOnlySpan<string>)["ik", "transform", "path", "physics"])
            if (root.TryGetProperty(key, out var c) && c.GetArrayLength() > 0) Warn(data, $"{key} constraints are not supported and were ignored.");

        // --- skins (4.x: array of {name, attachments}; 3.x: object of name → slots)
        var setupWorld = SetupWorld(data);
        if (root.TryGetProperty("skins", out var skins))
        {
            if (skins.ValueKind == JsonValueKind.Array)
                foreach (var s in skins.EnumerateArray())
                    ReadSkin(data, atlas, Str(s, "name") ?? "default", s.TryGetProperty("attachments", out var a) ? a : default, setupWorld);
            else
                foreach (var p in skins.EnumerateObject()) ReadSkin(data, atlas, p.Name, p.Value, setupWorld);
        }
        data.DefaultSkin = data.FindSkin("default") ?? data.Skins.FirstOrDefault();

        // --- events
        var eventDefaults = new Dictionary<string, (int I, float F, string? S)>(StringComparer.Ordinal);
        if (root.TryGetProperty("events", out var evs))
            foreach (var e in evs.EnumerateObject()) eventDefaults[e.Name] = (Int(e.Value, "int"), Float(e.Value, "float"), Str(e.Value, "string"));

        // --- animations
        if (root.TryGetProperty("animations", out var anims))
            foreach (var a in anims.EnumerateObject())
                data.Animations[a.Name] = ReadAnimation(data, a.Name, a.Value, v3, eventDefaults);
        return data;
    }

    private static void Warn(RigData data, string msg) { if (!data.Warnings.Contains(msg)) data.Warnings.Add(msg); }

    private static void ReadSkin(RigData data, RigAtlas atlas, string name, JsonElement slots, Matrix3x2[] setupWorld)
    {
        var skin = new RigSkin(name);
        data.Skins.Add(skin);
        if (slots.ValueKind != JsonValueKind.Object) return;
        foreach (var slotProp in slots.EnumerateObject())
        {
            int slot = data.SlotIndex(slotProp.Name);
            if (slot < 0) continue;
            foreach (var att in slotProp.Value.EnumerateObject())
            {
                var e = att.Value;
                string type = Str(e, "type") ?? "region";
                string path = Str(e, "path") ?? Str(e, "name") ?? att.Name;
                if (type is not ("region" or "mesh" or "linkedmesh"))
                {
                    Warn(data, $"'{type}' attachments are not supported and were skipped.");
                    continue;
                }
                if (!atlas.TryGet(path, out var region))
                {
                    Warn(data, $"Atlas region '{path}' is missing.");
                    continue;
                }
                RigAttachment attachment;
                if (type == "region")
                {
                    attachment = new RigAttachment
                    {
                        Name = att.Name, Path = path, Region = region.Region,
                        X = Float(e, "x"), Y = -Float(e, "y"), Rotation = -Float(e, "rotation"),
                        ScaleX = Float(e, "scaleX", 1), ScaleY = Float(e, "scaleY", 1),
                        Width = Float(e, "width", region.OriginalSize.X), Height = Float(e, "height", region.OriginalSize.Y),
                        Color = Str(e, "color") is { } c ? Color.FromHex(c) : Color.White,
                        PackedOffset = region.PackedOffset, OriginalSize = region.OriginalSize,
                    };
                }
                else
                {
                    Warn(data, "Mesh attachments are drawn as their region (no deformation).");
                    attachment = new RigAttachment
                    {
                        Name = att.Name, Path = path, Region = region.Region, FromMesh = true,
                        Width = Float(e, "width", region.OriginalSize.X), Height = Float(e, "height", region.OriginalSize.Y),
                        Color = Str(e, "color") is { } c ? Color.FromHex(c) : Color.White,
                        PackedOffset = region.PackedOffset, OriginalSize = region.OriginalSize,
                    };
                    if (type == "mesh") attachment.Override = FitMesh(data, slot, e, region, setupWorld);
                }
                skin.Set(slot, attachment.Refresh());
            }
        }
    }

    // Least-squares affine fit from region pixels to the mesh's setup-pose vertex positions in slot-bone space.
    private static Matrix3x2? FitMesh(RigData data, int slot, JsonElement e, RigAtlasRegion region, Matrix3x2[] setupWorld)
    {
        if (!e.TryGetProperty("uvs", out var uvsEl) || !e.TryGetProperty("vertices", out var vertsEl)) return null;
        var uvs = uvsEl.EnumerateArray().Select(v => v.GetSingle()).ToArray();
        var verts = vertsEl.EnumerateArray().Select(v => v.GetSingle()).ToArray();
        int count = uvs.Length / 2;
        if (count < 3) return null;
        var pos = new Vector2[count];
        int boneIndex = data.Slots[slot].BoneIndex;
        if (verts.Length == uvs.Length)
        {
            for (int i = 0; i < count; i++) pos[i] = new Vector2(verts[i * 2], -verts[i * 2 + 1]);
        }
        else
        {
            // Weighted: [boneCount, (bone, x, y, weight)*] per vertex, in each bone's space → world → slot bone space.
            Matrix3x2.Invert(setupWorld[boneIndex], out var toSlot);
            int k = 0;
            for (int i = 0; i < count && k < verts.Length; i++)
            {
                int n = (int)verts[k++];
                Vector2 world = default;
                for (int j = 0; j < n && k + 3 < verts.Length + 1; j++)
                {
                    int bone = (int)verts[k]; float x = verts[k + 1], y = -verts[k + 2], w = verts[k + 3];
                    k += 4;
                    if (bone < setupWorld.Length) world += Vector2.Transform(new Vector2(x, y), setupWorld[bone]) * w;
                }
                pos[i] = Vector2.Transform(world, toSlot);
            }
        }
        // Region pixel p → original pixel (p + offset) → uv = original / size; fit pos = A·uv + t.
        double suu = 0, suv = 0, svv = 0, su = 0, sv = 0, n1 = count;
        double sxu = 0, sxv = 0, sx = 0, syu = 0, syv = 0, sy = 0;
        for (int i = 0; i < count; i++)
        {
            double u = uvs[i * 2], v = uvs[i * 2 + 1], x = pos[i].X, y = pos[i].Y;
            suu += u * u; suv += u * v; svv += v * v; su += u; sv += v;
            sxu += x * u; sxv += x * v; sx += x; syu += y * u; syv += y * v; sy += y;
        }
        // Solve the 3x3 normal equations [suu suv su; suv svv sv; su sv n] [a b c]^T = [sxu sxv sx]^T (and the same for y).
        double det = suu * (svv * n1 - sv * sv) - suv * (suv * n1 - sv * su) + su * (suv * sv - svv * su);
        if (Math.Abs(det) < 1e-12) return null;
        (double, double, double) Solve(double r0, double r1, double r2)
        {
            double a = (r0 * (svv * n1 - sv * sv) - suv * (r1 * n1 - sv * r2) + su * (r1 * sv - svv * r2)) / det;
            double b = (suu * (r1 * n1 - sv * r2) - r0 * (suv * n1 - sv * su) + su * (suv * r2 - r1 * su)) / det;
            double c = (suu * (svv * r2 - r1 * sv) - suv * (suv * r2 - r1 * su) + r0 * (suv * sv - svv * su)) / det;
            return (a, b, c);
        }
        var (ax, bx, cx) = Solve(sxu, sxv, sx);
        var (ay, by, cy) = Solve(syu, syv, sy);
        var uvToBone = new Matrix3x2((float)ax, (float)ay, (float)bx, (float)by, (float)cx, (float)cy);
        var size = region.OriginalSize;
        var pixelToUv = Matrix3x2.CreateTranslation(region.PackedOffset) * Matrix3x2.CreateScale(1 / MathF.Max(1, size.X), 1 / MathF.Max(1, size.Y));
        return pixelToUv * uvToBone;
    }

    /// <summary>Setup-pose world matrices (root at the origin), used to resolve weighted meshes.</summary>
    internal static Matrix3x2[] SetupWorld(RigData data)
    {
        var w = new Matrix3x2[data.Bones.Count];
        foreach (var b in data.Bones)
        {
            var local = RigSkeleton.Local(b.X, b.Y, b.Rotation, b.ScaleX, b.ScaleY, b.ShearX, b.ShearY);
            w[b.Index] = b.ParentIndex < 0 ? local : local * w[b.ParentIndex];
        }
        return w;
    }

    private static RigAnimation ReadAnimation(RigData data, string name, JsonElement a, bool v3, Dictionary<string, (int I, float F, string? S)> eventDefaults)
    {
        var anim = new RigAnimation(name);
        if (a.TryGetProperty("bones", out var bones))
            foreach (var bp in bones.EnumerateObject())
            {
                int bone = data.BoneIndex(bp.Name);
                if (bone < 0) continue;
                foreach (var tl in bp.Value.EnumerateObject())
                {
                    var (prop, comps, names, sign, dflt) = tl.Name switch
                    {
                        "rotate" => (RigBoneProperty.Rotate, 1, new[] { v3 ? "angle" : "value" }, new[] { -1f }, 0f),
                        "translate" => (RigBoneProperty.Translate, 2, new[] { "x", "y" }, new[] { 1f, -1f }, 0f),
                        "translatex" => (RigBoneProperty.TranslateX, 1, new[] { "value" }, new[] { 1f }, 0f),
                        "translatey" => (RigBoneProperty.TranslateY, 1, new[] { "value" }, new[] { -1f }, 0f),
                        "scale" => (RigBoneProperty.Scale, 2, new[] { "x", "y" }, new[] { 1f, 1f }, 1f),
                        "scalex" => (RigBoneProperty.ScaleX, 1, new[] { "value" }, new[] { 1f }, 1f),
                        "scaley" => (RigBoneProperty.ScaleY, 1, new[] { "value" }, new[] { 1f }, 1f),
                        "shear" => (RigBoneProperty.Shear, 2, new[] { "x", "y" }, new[] { -1f, -1f }, 0f),
                        "shearx" => (RigBoneProperty.ShearX, 1, new[] { "value" }, new[] { -1f }, 0f),
                        "sheary" => (RigBoneProperty.ShearY, 1, new[] { "value" }, new[] { -1f }, 0f),
                        _ => ((RigBoneProperty)255, 0, Array.Empty<string>(), Array.Empty<float>(), 0f),
                    };
                    if (comps == 0) { Warn(data, $"Bone timeline '{tl.Name}' is not supported."); continue; }
                    var (times, values, curves) = ReadCurveKeys(tl.Value, names, dflt, sign, v3);
                    anim.Timelines.Add(new RigBoneTimeline(bone, prop, times, values, curves));
                }
            }
        if (a.TryGetProperty("slots", out var slots))
            foreach (var sp in slots.EnumerateObject())
            {
                int slot = data.SlotIndex(sp.Name);
                if (slot < 0) continue;
                foreach (var tl in sp.Value.EnumerateObject())
                {
                    switch (tl.Name)
                    {
                        case "attachment":
                        {
                            var keys = tl.Value.EnumerateArray().ToArray();
                            anim.Timelines.Add(new RigSlotAttachmentTimeline(slot, keys.Select(k => Float(k, "time")).ToArray(), keys.Select(k => Str(k, "name")).ToArray()));
                            break;
                        }
                        case "rgba" or "color" or "rgb" or "alpha" or "rgba2" or "rgb2":
                            anim.Timelines.Add(ReadColor(data, slot, tl.Name, tl.Value, v3));
                            break;
                        default:
                            Warn(data, $"Slot timeline '{tl.Name}' is not supported.");
                            break;
                    }
                }
            }
        if (a.TryGetProperty("drawOrder", out var dro) || a.TryGetProperty("draworder", out dro))
        {
            var keys = dro.EnumerateArray().ToArray();
            var orders = new int[]?[keys.Length];
            for (int i = 0; i < keys.Length; i++)
            {
                if (!keys[i].TryGetProperty("offsets", out var offs)) continue;
                var list = offs.EnumerateArray().Select(o => (data.SlotIndex(Str(o, "slot") ?? ""), Int(o, "offset"))).Where(o => o.Item1 >= 0).ToList();
                orders[i] = RigDrawOrderTimeline.FromOffsets(data.Slots.Count, list);
            }
            anim.Timelines.Add(new RigDrawOrderTimeline(keys.Select(k => Float(k, "time")).ToArray(), orders));
        }
        if (a.TryGetProperty("events", out var evs))
            foreach (var e in evs.EnumerateArray())
            {
                string ename = Str(e, "name") ?? "";
                eventDefaults.TryGetValue(ename, out var d);
                anim.Events.Add(new RigEvent(Float(e, "time"), ename,
                    e.TryGetProperty("int", out _) ? Int(e, "int") : d.I,
                    e.TryGetProperty("float", out _) ? Float(e, "float") : d.F,
                    Str(e, "string") ?? d.S));
            }
        foreach (var key in (ReadOnlySpan<string>)["ik", "transform", "path", "deform", "attachments", "physics"])
            if (a.TryGetProperty(key, out _)) Warn(data, $"'{key}' animation timelines are not supported and were ignored.");

        float duration = 0;
        foreach (var t in anim.Timelines) duration = MathF.Max(duration, t.Duration);
        foreach (var e in anim.Events) duration = MathF.Max(duration, e.Time);
        anim.Duration = duration;
        return anim;
    }

    private static RigSlotColorTimeline ReadColor(RigData data, int slot, string kind, JsonElement keysEl, bool v3)
    {
        var keys = keysEl.EnumerateArray().ToArray();
        int n = keys.Length;
        var times = new float[n];
        var values = new float[n * 4];
        var curves = new RigCurve[n * 4];
        var setup = data.Slots[slot].Color;
        for (int i = 0; i < n; i++)
        {
            var k = keys[i];
            times[i] = Float(k, "time");
            float r = setup.R / 255f, g = setup.G / 255f, b = setup.B / 255f, al = setup.A / 255f;
            if (kind == "alpha") al = Float(k, "value", 1);
            else if (Str(k, kind is "rgba2" or "rgb2" ? "light" : "color") is { } hex)
            {
                var c = Color.FromHex(hex);
                r = c.R / 255f; g = c.G / 255f; b = c.B / 255f;
                if (kind is "rgba" or "color" or "rgba2") al = c.A / 255f;
            }
            values[i * 4] = r; values[i * 4 + 1] = g; values[i * 4 + 2] = b; values[i * 4 + 3] = al;
        }
        // Map the file's per-channel curves onto our four channels.
        int[] channels = kind switch { "alpha" => [3], "rgb" or "rgb2" => [0, 1, 2], _ => [0, 1, 2, 3] };
        for (int i = 0; i < n - 1; i++)
        {
            for (int c = 0; c < 4; c++) curves[i * 4 + c] = RigCurve.Linear;
            if (!keys[i].TryGetProperty("curve", out var curve)) continue;
            for (int ci = 0; ci < channels.Length; ci++)
            {
                int c = channels[ci];
                curves[i * 4 + c] = ParseCurve(curve, keys[i], ci, times[i], times[i + 1], values[i * 4 + c], values[(i + 1) * 4 + c], v3);
            }
        }
        return new RigSlotColorTimeline(slot, times, values, curves);
    }

    private static (float[] Times, float[] Values, RigCurve[] Curves) ReadCurveKeys(JsonElement keysEl, string[] names, float dflt, float[] sign, bool v3)
    {
        var keys = keysEl.EnumerateArray().ToArray();
        int n = keys.Length, comps = names.Length;
        var times = new float[n];
        var values = new float[n * comps];
        var curves = new RigCurve[n * comps];
        for (int i = 0; i < n; i++)
        {
            times[i] = Float(keys[i], "time");
            for (int c = 0; c < comps; c++) values[i * comps + c] = Float(keys[i], names[c], dflt) * sign[c];
        }
        for (int i = 0; i < n - 1; i++)
        {
            if (!keys[i].TryGetProperty("curve", out var curve)) continue;
            for (int c = 0; c < comps; c++)
                curves[i * comps + c] = ParseCurve(curve, keys[i], c, times[i], times[i + 1], values[i * comps + c], values[(i + 1) * comps + c], v3, sign[c]);
        }
        return (times, values, curves);
    }

    /// <summary>
    /// Spine 4.x: <c>"stepped"</c> or 4 numbers per component (cx1, cy1, cx2, cy2) in absolute time/value units.
    /// Spine 3.x: <c>"stepped"</c>, or <c>curve</c>/<c>c2</c>/<c>c3</c>/<c>c4</c> (or a 4-number array) already normalised.
    /// </summary>
    private static RigCurve ParseCurve(JsonElement curve, JsonElement key, int component, float t0, float t1, float v0, float v1, bool v3, float sign = 1)
    {
        if (curve.ValueKind == JsonValueKind.String) return curve.GetString() == "stepped" ? RigCurve.Stepped : RigCurve.Linear;
        if (v3)
        {
            if (curve.ValueKind == JsonValueKind.Number)
                return RigCurve.Bezier(curve.GetSingle(), Float(key, "c2"), Float(key, "c3", 1), Float(key, "c4", 1));
            if (curve.ValueKind == JsonValueKind.Array && curve.GetArrayLength() >= 4)
                return RigCurve.Bezier(curve[0].GetSingle(), curve[1].GetSingle(), curve[2].GetSingle(), curve[3].GetSingle());
            return RigCurve.Linear;
        }
        if (curve.ValueKind != JsonValueKind.Array || curve.GetArrayLength() < component * 4 + 4) return RigCurve.Linear;
        float cx1 = curve[component * 4].GetSingle(), cy1 = curve[component * 4 + 1].GetSingle() * sign;
        float cx2 = curve[component * 4 + 2].GetSingle(), cy2 = curve[component * 4 + 3].GetSingle() * sign;
        float dt = t1 - t0, dv = v1 - v0;
        if (dt <= 1e-6f) return RigCurve.Stepped;
        if (MathF.Abs(dv) < 1e-6f) return RigCurve.Linear; // constant segment: the curve shape has no effect
        return RigCurve.Bezier((cx1 - t0) / dt, (cy1 - v0) / dv, (cx2 - t0) / dt, (cy2 - v0) / dv);
    }

    private static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static float Float(JsonElement e, string name, float fallback = 0) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : fallback;
    private static int Int(JsonElement e, string name, int fallback = 0) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : fallback;
}

using System.Numerics;
using System.Text.Json;
using Blitz.Net.Animation;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Aseprite;

/// <summary>A slice resolved against the imported atlas.</summary>
public sealed record AsepriteSliceInfo(string Name, RectI Bounds, RectI? Center, Vector2? Pivot, TextureRegion Region, Color? Color)
{
    /// <summary>Border width for <see cref="SpriteBatch.DrawNineSlice"/> (smallest side of the centre inset).</summary>
    public int NineSliceBorder => Center is { } c ? Math.Max(1, Math.Min(Math.Min(c.X, c.Y), Math.Min(Bounds.Width - c.Right, Bounds.Height - c.Bottom))) : 0;
}

/// <summary>
/// The result of importing an Aseprite document or JSON sheet: one atlas holding every frame, per-frame durations,
/// a <see cref="SpriteAnimation"/> per tag, and slices.
/// </summary>
public sealed class AsepriteSprite
{
    internal AsepriteSprite(TextureAtlas atlas, TextureRegion[] frames, float[] durations)
    {
        Atlas = atlas; Frames = frames; Durations = durations;
    }

    /// <summary>All frames packed into one texture; regions are named <c>frame_0</c>.. and slices by name.</summary>
    public TextureAtlas Atlas { get; }
    public TextureRegion[] Frames { get; }
    /// <summary>Seconds per frame.</summary>
    public float[] Durations { get; }
    /// <summary>One animation per tag (or a single <c>"default"</c> animation when the file has no tags).</summary>
    public Dictionary<string, SpriteAnimation> Animations { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, AsepriteSliceInfo> Slices { get; } = new(StringComparer.Ordinal);
    /// <summary>The parsed document (binary import only).</summary>
    public AsepriteFile? Document { get; internal set; }

    public int FrameWidth => Frames.Length > 0 ? Frames[0].Width : 0;
    public int FrameHeight => Frames.Length > 0 ? Frames[0].Height : 0;

    /// <summary>Adds every animation to an animator.</summary>
    public SpriteAnimator AddTo(SpriteAnimator animator)
    {
        foreach (var a in Animations.Values) animator.Add(a);
        return animator;
    }

    /// <summary>Creates a sprite node with all animations, playing <paramref name="play"/> (or the first tag).</summary>
    public AnimatedSprite2D CreateSprite(string? play = null, string? name = null)
    {
        var s = new AnimatedSprite2D(name ?? "AsepriteSprite");
        AddTo(s.Animator);
        var first = play ?? Animations.Keys.FirstOrDefault();
        if (first != null) s.Play(first);
        return s;
    }
}

/// <summary>Options for <see cref="AsepriteImporter"/>.</summary>
public sealed class AsepriteImportOptions
{
    /// <summary>Include layers hidden in Aseprite (default false).</summary>
    public bool IncludeHiddenLayers { get; set; }
    /// <summary>Optional layer filter, e.g. to export one layer as its own sprite.</summary>
    public Func<AsepriteLayer, bool>? LayerFilter { get; set; }
    /// <summary>Pixels of transparent padding between frames in the atlas (default 1).</summary>
    public int Padding { get; set; } = 1;
}

/// <summary>
/// Turns Aseprite data into engine assets. <see cref="Import(AsepriteFile, AsepriteImportOptions?)"/> composites visible
/// layers per frame; <see cref="ImportSheet(string, Texture2D)"/> reads Aseprite's JSON export (<c>--sheet</c> + <c>--data</c>, hash or array).
/// </summary>
/// <remarks>
/// <b>Blending:</b> layers are composited with the Normal blend mode using layer × cel opacity. Other blend modes
/// (Multiply, Screen, …) fall back to Normal. Export a flattened sheet if a sprite depends on them.
/// </remarks>
public static class AsepriteImporter
{
    /// <summary>Loads and imports a <c>.aseprite</c>/<c>.ase</c> file.</summary>
    public static AsepriteSprite Load(string path, AsepriteImportOptions? options = null) => Import(AsepriteFile.Load(path), options);

    /// <summary>Imports from a stream.</summary>
    public static AsepriteSprite Load(Stream stream, AsepriteImportOptions? options = null) => Import(AsepriteFile.Read(stream), options);

    /// <summary>Composites every frame of the document into an atlas and builds animations from its tags.</summary>
    public static AsepriteSprite Import(AsepriteFile file, AsepriteImportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        options ??= new AsepriteImportOptions();
        int n = file.Frames.Count, w = file.Width, h = file.Height, pad = Math.Max(0, options.Padding);
        int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(n)));
        int rows = Math.Max(1, (n + cols - 1) / cols);
        var sheet = new Texture2D(cols * (w + pad), rows * (h + pad));
        var atlas = new TextureAtlas(sheet);
        var frames = new TextureRegion[n];
        var durations = new float[n];
        for (int f = 0; f < n; f++)
        {
            int ox = f % cols * (w + pad), oy = f / cols * (h + pad);
            CompositeFrame(file, f, sheet, ox, oy, options);
            var rect = new RectI(ox, oy, w, h);
            atlas.Add($"frame_{f}", rect);
            frames[f] = new TextureRegion(sheet, rect);
            durations[f] = Math.Max(1, file.Frames[f].DurationMs) / 1000f;
        }
        sheet.MarkDirty();
        var sprite = new AsepriteSprite(atlas, frames, durations) { Document = file };
        var tags = file.Tags.Select(t => (t.Name, t.From, t.To, t.Direction, t.Repeat)).ToList();
        BuildAnimations(sprite, tags);
        foreach (var s in file.Slices)
        {
            var key = s.KeyAt(0);
            if (key == null) continue;
            var b = key.Bounds;
            var clipped = RectI.Intersect(new RectI(b.X, b.Y, b.Width, b.Height), new RectI(0, 0, w, h));
            var region = new TextureRegion(sheet, new RectI(frames[0].Source.X + clipped.X, frames[0].Source.Y + clipped.Y, clipped.Width, clipped.Height));
            atlas.Add(s.Name, region.Source);
            sprite.Slices[s.Name] = new AsepriteSliceInfo(s.Name, b, key.Center, key.Pivot is { } p ? new Vector2(p.X, p.Y) : null, region, s.UserData?.Color);
        }
        return sprite;
    }

    /// <summary>
    /// Composites one frame into <paramref name="target"/> at (ox, oy): visible layers bottom to top, cels ordered by
    /// layer index plus z-index, Normal blend with layer × cel opacity.
    /// </summary>
    public static void CompositeFrame(AsepriteFile file, int frameIndex, Texture2D target, int ox = 0, int oy = 0, AsepriteImportOptions? options = null)
    {
        options ??= new AsepriteImportOptions();
        var frame = file.Frames[frameIndex];
        var order = new List<(int Order, int Z, AsepriteCel Cel, AsepriteLayer Layer)>();
        foreach (var cel in frame.Cels)
        {
            if (cel.LayerIndex >= file.Layers.Count) continue;
            var layer = file.Layers[cel.LayerIndex];
            if (layer.Type != AsepriteLayerType.Normal || layer.IsReference) continue;
            if (!options.IncludeHiddenLayers && !layer.IsVisibleInTree) continue;
            if (options.LayerFilter != null && !options.LayerFilter(layer)) continue;
            var source = cel;
            if (cel.LinkedFrame is int lf && lf < file.Frames.Count)
                source = file.Frames[lf].Cels.FirstOrDefault(c => c.LayerIndex == cel.LayerIndex && c.LinkedFrame == null) ?? cel;
            if (source.Pixels.Length == 0) continue;
            order.Add((cel.LayerIndex + cel.ZIndex, cel.ZIndex, source, layer));
        }
        order.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : a.Z.CompareTo(b.Z));

        var px = target.Pixels;
        int tw = target.Width;
        foreach (var (_, _, cel, layer) in order)
        {
            int opacity = layer.Opacity * cel.Opacity / 255;
            if (opacity == 0) continue;
            for (int y = 0; y < cel.Height; y++)
            {
                int fy = cel.Y + y;
                if (fy < 0 || fy >= file.Height) continue;
                for (int x = 0; x < cel.Width; x++)
                {
                    int fx = cel.X + x;
                    if (fx < 0 || fx >= file.Width) continue;
                    int s = (y * cel.Width + x) * 4;
                    int a = cel.Pixels[s + 3] * opacity / 255;
                    if (a == 0) continue;
                    // Source over destination, both premultiplied.
                    uint sr = (uint)(cel.Pixels[s] * a / 255), sg = (uint)(cel.Pixels[s + 1] * a / 255), sb = (uint)(cel.Pixels[s + 2] * a / 255);
                    ref uint d = ref px[(oy + fy) * tw + ox + fx];
                    uint inv = (uint)(255 - a);
                    uint dr = d & 0xFF, dg = (d >> 8) & 0xFF, db = (d >> 16) & 0xFF, da = d >> 24;
                    dr = sr + dr * inv / 255; dg = sg + dg * inv / 255; db = sb + db * inv / 255; da = (uint)a + da * inv / 255;
                    d = dr | dg << 8 | db << 16 | da << 24;
                }
            }
        }
    }

    private static void BuildAnimations(AsepriteSprite sprite, List<(string Name, int From, int To, AsepriteLoopDirection Dir, int Repeat)> tags)
    {
        int n = sprite.Frames.Length;
        if (tags.Count == 0)
        {
            var all = Enumerable.Range(0, n).ToList();
            sprite.Animations["default"] = MakeAnimation("default", sprite, all, LoopMode.Loop);
            return;
        }
        foreach (var t in tags)
        {
            int from = Math.Clamp(t.From, 0, n - 1), to = Math.Clamp(t.To, from, n - 1);
            var fwd = Enumerable.Range(from, to - from + 1).ToList();
            var seq = new List<int>();
            LoopMode loop;
            bool reverse = t.Dir is AsepriteLoopDirection.Reverse or AsepriteLoopDirection.PingPongReverse;
            if (reverse) fwd.Reverse();
            if (t.Dir is AsepriteLoopDirection.PingPong or AsepriteLoopDirection.PingPongReverse)
            {
                if (t.Repeat <= 0) { seq.AddRange(fwd); loop = LoopMode.PingPong; }
                else
                {
                    // Each direction counts as one repeat; turning points are not doubled.
                    seq.AddRange(fwd);
                    for (int r = 1; r < t.Repeat; r++)
                    {
                        var leg = r % 2 == 1 ? Enumerable.Reverse(fwd).ToList() : fwd;
                        seq.AddRange(leg.Skip(1));
                    }
                    loop = LoopMode.Once;
                }
            }
            else if (t.Repeat <= 0) { seq.AddRange(fwd); loop = LoopMode.Loop; }
            else
            {
                for (int r = 0; r < t.Repeat; r++) seq.AddRange(fwd);
                loop = LoopMode.Once;
            }
            if (seq.Count == 0) seq.Add(from);
            sprite.Animations[t.Name] = MakeAnimation(t.Name, sprite, seq, loop);
        }
    }

    private static SpriteAnimation MakeAnimation(string name, AsepriteSprite sprite, List<int> seq, LoopMode loop)
    {
        var regions = seq.Select(i => sprite.Frames[i]).ToArray();
        var anim = new SpriteAnimation(name, regions, 10f, loop);
        for (int i = 0; i < seq.Count; i++) anim.WithFrameDuration(i, sprite.Durations[seq[i]]);
        return anim;
    }

    // ===================================================================== JSON sheet export

    /// <summary>Loads an Aseprite JSON export and its sheet image (resolved from <c>meta.image</c>).</summary>
    public static AsepriteSprite LoadSheet(string jsonPath, ImportContext? context = null)
    {
        context ??= ImportContext.FileSystem();
        jsonPath = jsonPath.Replace('\\', '/');
        var bytes = context.ReadAllBytes(jsonPath);
        using var doc = JsonDocument.Parse(bytes);
        string image = doc.RootElement.TryGetProperty("meta", out var meta) && meta.TryGetProperty("image", out var img) ? img.GetString() ?? "" : "";
        if (image.Length == 0) image = Path.ChangeExtension(Path.GetFileName(jsonPath), ".png");
        var tex = context.LoadTexture(ImportContext.Resolve(jsonPath, image));
        return ImportSheet(doc.RootElement, tex);
    }

    /// <summary>Parses an Aseprite JSON export (hash or array <c>frames</c>) against an already loaded sheet texture.</summary>
    public static AsepriteSprite ImportSheet(string json, Texture2D sheet)
    {
        using var doc = JsonDocument.Parse(json);
        return ImportSheet(doc.RootElement, sheet);
    }

    private static AsepriteSprite ImportSheet(JsonElement root, Texture2D sheet)
    {
        var entries = new List<(string Name, RectI Frame, bool Rotated, bool Trimmed, RectI SpriteSource, int SourceW, int SourceH, int Duration)>();
        var frames = root.GetProperty("frames");
        if (frames.ValueKind == JsonValueKind.Array)
            foreach (var f in frames.EnumerateArray()) entries.Add(ReadEntry(f.TryGetProperty("filename", out var fn) ? fn.GetString() ?? "" : "", f));
        else
            foreach (var p in frames.EnumerateObject()) entries.Add(ReadEntry(p.Name, p.Value));

        int n = entries.Count;
        if (n == 0) throw new InvalidDataException("The Aseprite JSON has no frames.");
        bool needsRebuild = entries.Any(e => e.Rotated || e.Trimmed);
        TextureAtlas atlas;
        var regions = new TextureRegion[n];
        if (!needsRebuild)
        {
            atlas = new TextureAtlas(sheet);
            for (int i = 0; i < n; i++) { atlas.Add($"frame_{i}", entries[i].Frame); regions[i] = new TextureRegion(sheet, entries[i].Frame); }
        }
        else
        {
            // Trimmed or rotated frames: rebuild a grid of full-size cells so every frame lines up again.
            int w = entries.Max(e => e.SourceW), h = entries.Max(e => e.SourceH);
            int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(n)));
            var tex = new Texture2D(cols * (w + 1), (n + cols - 1) / cols * (h + 1));
            atlas = new TextureAtlas(tex);
            for (int i = 0; i < n; i++)
            {
                var e = entries[i];
                int ox = i % cols * (w + 1), oy = i / cols * (h + 1);
                int fw = e.Rotated ? e.Frame.Height : e.Frame.Width, fh = e.Rotated ? e.Frame.Width : e.Frame.Height;
                for (int y = 0; y < fh; y++)
                for (int x = 0; x < fw; x++)
                {
                    // Aseprite rotates packed frames 90° clockwise; undo it when reading.
                    int sx = e.Rotated ? e.Frame.X + (e.Frame.Width - 1 - y) : e.Frame.X + x;
                    int sy = e.Rotated ? e.Frame.Y + x : e.Frame.Y + y;
                    int dx = ox + e.SpriteSource.X + x, dy = oy + e.SpriteSource.Y + y;
                    if (dx < ox + w && dy < oy + h) tex.Pixels[dy * tex.Width + dx] = sheet.Pixels[sy * sheet.Width + sx];
                }
                var rect = new RectI(ox, oy, e.SourceW, e.SourceH);
                atlas.Add($"frame_{i}", rect);
                regions[i] = new TextureRegion(tex, rect);
            }
        }
        var sprite = new AsepriteSprite(atlas, regions, entries.Select(e => Math.Max(1, e.Duration) / 1000f).ToArray());
        var tags = new List<(string, int, int, AsepriteLoopDirection, int)>();
        if (root.TryGetProperty("meta", out var meta))
        {
            if (meta.TryGetProperty("frameTags", out var ft))
                foreach (var t in ft.EnumerateArray())
                {
                    var dir = (t.TryGetProperty("direction", out var d) ? d.GetString() : "forward") switch
                    {
                        "reverse" => AsepriteLoopDirection.Reverse,
                        "pingpong" => AsepriteLoopDirection.PingPong,
                        "pingpong_reverse" => AsepriteLoopDirection.PingPongReverse,
                        _ => AsepriteLoopDirection.Forward,
                    };
                    int repeat = 0;
                    if (t.TryGetProperty("repeat", out var rep))
                        repeat = rep.ValueKind == JsonValueKind.Number ? rep.GetInt32() : int.TryParse(rep.GetString(), out var rv) ? rv : 0;
                    tags.Add((t.GetProperty("name").GetString() ?? "", t.GetProperty("from").GetInt32(), t.GetProperty("to").GetInt32(), dir, repeat));
                }
            if (meta.TryGetProperty("slices", out var slices))
                foreach (var s in slices.EnumerateArray())
                {
                    string name = s.GetProperty("name").GetString() ?? "";
                    if (!s.TryGetProperty("keys", out var keys) || keys.GetArrayLength() == 0) continue;
                    var k = keys[0];
                    var b = ReadRect(k.GetProperty("bounds"));
                    RectI? center = k.TryGetProperty("center", out var c) ? ReadRect(c) : null;
                    Vector2? pivot = k.TryGetProperty("pivot", out var pv) ? new Vector2(pv.GetProperty("x").GetInt32(), pv.GetProperty("y").GetInt32()) : null;
                    var f0 = regions[0].Source;
                    var rect = new RectI(f0.X + b.X, f0.Y + b.Y, Math.Min(b.Width, f0.Width - b.X), Math.Min(b.Height, f0.Height - b.Y));
                    var region = new TextureRegion(regions[0].Texture, rect);
                    atlas.Add(name, rect);
                    Color? color = s.TryGetProperty("color", out var col) && col.GetString() is { } cs ? Color.FromHex(cs) : null;
                    sprite.Slices[name] = new AsepriteSliceInfo(name, b, center, pivot, region, color);
                }
        }
        BuildAnimations(sprite, tags);
        return sprite;
    }

    private static (string, RectI, bool, bool, RectI, int, int, int) ReadEntry(string name, JsonElement f)
    {
        var frame = ReadRect(f.GetProperty("frame"));
        bool rotated = f.TryGetProperty("rotated", out var r) && r.ValueKind == JsonValueKind.True;
        bool trimmed = f.TryGetProperty("trimmed", out var t) && t.ValueKind == JsonValueKind.True;
        var sss = f.TryGetProperty("spriteSourceSize", out var s) ? ReadRect(s) : new RectI(0, 0, frame.Width, frame.Height);
        int sw = frame.Width, sh = frame.Height;
        if (f.TryGetProperty("sourceSize", out var ss)) { sw = ss.GetProperty("w").GetInt32(); sh = ss.GetProperty("h").GetInt32(); }
        int duration = f.TryGetProperty("duration", out var d) ? d.GetInt32() : 100;
        return (name, frame, rotated, trimmed, sss, sw, sh, duration);
    }

    private static RectI ReadRect(JsonElement e) =>
        new(e.GetProperty("x").GetInt32(), e.GetProperty("y").GetInt32(), e.GetProperty("w").GetInt32(), e.GetProperty("h").GetInt32());
}

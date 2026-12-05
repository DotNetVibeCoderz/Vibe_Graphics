using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Skeletal;

/// <summary>An image region for a rig attachment, with its placement inside the original (untrimmed) image.</summary>
public sealed record RigAtlasRegion(string Name, TextureRegion Region, Vector2 PackedOffset, Vector2 OriginalSize);

/// <summary>
/// Named images for rig attachments, read from a Spine <c>.atlas</c> text file or a DragonBones <c>_tex.json</c>,
/// or assembled from individual textures. Regions packed rotated by 90° are un-rotated into their own small
/// textures at load time so drawing never has to care.
/// </summary>
public sealed class RigAtlas
{
    private readonly Dictionary<string, RigAtlasRegion> _regions = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, RigAtlasRegion> Regions => _regions;
    public List<Texture2D> Pages { get; } = [];

    public void Add(RigAtlasRegion region) => _regions[region.Name] = region;

    /// <summary>Adds a whole texture as a region.</summary>
    public void Add(string name, Texture2D texture) => Add(new RigAtlasRegion(name, new TextureRegion(texture), Vector2.Zero, new Vector2(texture.Width, texture.Height)));

    public bool TryGet(string name, out RigAtlasRegion region) => _regions.TryGetValue(name, out region!);

    /// <summary>Loads a Spine/libGDX <c>.atlas</c> file and its page images.</summary>
    public static RigAtlas LoadSpineAtlas(string path, ImportContext? context = null)
    {
        context ??= ImportContext.FileSystem();
        path = path.Replace('\\', '/');
        var text = System.Text.Encoding.UTF8.GetString(context.ReadAllBytes(path));
        return ParseSpineAtlas(text, page => context.LoadTexture(ImportContext.Resolve(path, page)));
    }

    /// <summary>
    /// Parses the Spine atlas text format (both the 4.x <c>bounds:/offsets:</c> keys and the older <c>xy:/size:/orig:/offset:</c>
    /// keys). <paramref name="loadPage"/> returns the texture for a page file name.
    /// </summary>
    public static RigAtlas ParseSpineAtlas(string text, Func<string, Texture2D> loadPage)
    {
        var atlas = new RigAtlas();
        var lines = text.Replace("\r", "").Split('\n');
        Texture2D? page = null;
        int i = 0;
        while (i < lines.Length)
        {
            string line = lines[i].TrimEnd();
            if (line.Trim().Length == 0) { page = null; i++; continue; }
            if (page == null)
            {
                // Page header: file name followed by key: value lines.
                page = loadPage(line.Trim());
                atlas.Pages.Add(page);
                i++;
                while (i < lines.Length && lines[i].Contains(':') && !char.IsWhiteSpace(lines[i], 0) && IsPageKey(lines[i])) i++;
                continue;
            }
            // Region: a name line, then indented (4.x may not indent) key: value lines.
            string name = line.Trim();
            i++;
            int x = 0, y = 0, w = 0, h = 0, ox = 0, oy = 0, ow = -1, oh = -1, degrees = 0;
            while (i < lines.Length && lines[i].Contains(':'))
            {
                var kv = lines[i].Split(':', 2);
                string key = kv[0].Trim();
                var vals = kv[1].Split(',').Select(v => v.Trim()).ToArray();
                int V(int k) => k < vals.Length && int.TryParse(vals[k], NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
                switch (key)
                {
                    case "bounds": x = V(0); y = V(1); w = V(2); h = V(3); break;
                    case "xy": x = V(0); y = V(1); break;
                    case "size": w = V(0); h = V(1); break;
                    case "offsets": ox = V(0); oy = V(1); ow = V(2); oh = V(3); break;
                    case "offset": ox = V(0); oy = V(1); break;
                    case "orig": ow = V(0); oh = V(1); break;
                    case "rotate":
                        degrees = vals[0] switch { "true" => 90, "false" => 0, _ => V(0) };
                        break;
                }
                i++;
            }
            if (ow < 0) { ow = w; oh = h; }
            // Sizes in the file are unrotated; a 90°-rotated region occupies h×w pixels in the page.
            var region = degrees is 90 or 270 ? Unrotate(page, x, y, h, w, degrees) : new TextureRegion(page, new RectI(x, y, w, h));
            // Atlas offsets are measured from the bottom-left (y up); convert to a top-left offset.
            atlas.Add(new RigAtlasRegion(name, region, new Vector2(ox, oh - h - oy), new Vector2(ow, oh)));
        }
        return atlas;
    }

    private static bool IsPageKey(string line)
    {
        var key = line.Split(':', 2)[0].Trim();
        return key is "size" or "format" or "filter" or "repeat" or "pma" or "scale";
    }

    // Packers rotate regions 90° counter-clockwise into the page; rotate them back clockwise into a new texture.
    private static TextureRegion Unrotate(Texture2D page, int x, int y, int pw, int ph, int degrees)
    {
        int w = ph, h = pw; // unrotated size
        var tex = new Texture2D(w, h);
        for (int ty = 0; ty < h; ty++)
        for (int tx = 0; tx < w; tx++)
        {
            // Clockwise un-rotation: destination (tx, ty) comes from page (x + ty, y + (ph - 1 - tx)) for 90°.
            int sx = degrees == 90 ? x + ty : x + (pw - 1 - ty);
            int sy = degrees == 90 ? y + (ph - 1 - tx) : y + tx;
            tex.Pixels[ty * w + tx] = page.Pixels[sy * page.Width + sx];
        }
        return new TextureRegion(tex);
    }

    /// <summary>Loads a DragonBones texture atlas JSON (<c>*_tex.json</c>) and its image.</summary>
    public static RigAtlas LoadDragonBonesAtlas(string path, ImportContext? context = null)
    {
        context ??= ImportContext.FileSystem();
        path = path.Replace('\\', '/');
        using var doc = JsonDocument.Parse(context.ReadAllBytes(path));
        var root = doc.RootElement;
        string image = root.TryGetProperty("imagePath", out var ip) ? ip.GetString() ?? "" : Path.ChangeExtension(Path.GetFileName(path), ".png");
        return ParseDragonBonesAtlas(root, context.LoadTexture(ImportContext.Resolve(path, image)));
    }

    /// <summary>Parses a DragonBones texture atlas JSON against its loaded image.</summary>
    public static RigAtlas ParseDragonBonesAtlas(string json, Texture2D texture)
    {
        using var doc = JsonDocument.Parse(json);
        return ParseDragonBonesAtlas(doc.RootElement, texture);
    }

    private static RigAtlas ParseDragonBonesAtlas(JsonElement root, Texture2D texture)
    {
        var atlas = new RigAtlas();
        atlas.Pages.Add(texture);
        foreach (var s in root.GetProperty("SubTexture").EnumerateArray())
        {
            string name = s.GetProperty("name").GetString() ?? "";
            int x = I(s, "x"), y = I(s, "y"), w = I(s, "width"), h = I(s, "height");
            bool rotated = s.TryGetProperty("rotated", out var r) && r.ValueKind == JsonValueKind.True;
            int fx = I(s, "frameX"), fy = I(s, "frameY");
            int fw = s.TryGetProperty("frameWidth", out _) ? I(s, "frameWidth") : w, fh = s.TryGetProperty("frameHeight", out _) ? I(s, "frameHeight") : h;
            // DragonBones stores rotated regions with width/height already swapped to the page footprint.
            var region = rotated ? Unrotate(texture, x, y, w, h, 90) : new TextureRegion(texture, new RectI(x, y, w, h));
            atlas.Add(new RigAtlasRegion(name, region, new Vector2(-fx, -fy), new Vector2(fw, fh)));
        }
        return atlas;

        static int I(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : 0;
    }
}

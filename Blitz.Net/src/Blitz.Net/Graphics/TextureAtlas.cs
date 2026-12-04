using System.Text;
using System.Text.Json;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Graphics;

/// <summary>
/// A texture with named regions. Packing many small images into one atlas keeps them in one block of
/// memory (cache friendly for the rasterizer) and is required for GPU backends to batch draws.
/// </summary>
public sealed class TextureAtlas
{
    private readonly Dictionary<string, RectI> _regions = new(StringComparer.Ordinal);

    public Texture2D Texture { get; }
    public IReadOnlyDictionary<string, RectI> Regions => _regions;

    public TextureAtlas(Texture2D texture) => Texture = texture;

    public void Add(string name, RectI region) => _regions[name] = region;

    public TextureRegion this[string name] => new(Texture, _regions[name]);

    public bool TryGet(string name, out TextureRegion region)
    {
        if (_regions.TryGetValue(name, out var r)) { region = new TextureRegion(Texture, r); return true; }
        region = default; return false;
    }

    /// <summary>Slices a sprite sheet laid out on a uniform grid into regions named <c>prefix_index</c>.</summary>
    public static TextureAtlas FromGrid(Texture2D sheet, int cellWidth, int cellHeight, string prefix = "frame", int spacing = 0, int margin = 0)
    {
        var atlas = new TextureAtlas(sheet);
        int i = 0;
        for (int y = margin; y + cellHeight <= sheet.Height - margin + spacing; y += cellHeight + spacing)
        for (int x = margin; x + cellWidth <= sheet.Width - margin + spacing; x += cellWidth + spacing)
            atlas.Add($"{prefix}_{i++}", new RectI(x, y, cellWidth, cellHeight));
        return atlas;
    }

    /// <summary>Returns regions <c>prefix_0 .. prefix_(count-1)</c> in order.</summary>
    public TextureRegion[] GetSequence(string prefix, int start, int count)
    {
        var r = new TextureRegion[count];
        for (int i = 0; i < count; i++) r[i] = this[$"{prefix}_{start + i}"];
        return r;
    }

    /// <summary>Writes region metadata as JSON (the format <see cref="LoadJson"/> and the CLI packer use).</summary>
    public string ToJson()
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("width", Texture.Width);
            w.WriteNumber("height", Texture.Height);
            w.WriteStartObject("regions");
            foreach (var (name, r) in _regions.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                w.WriteStartArray(name);
                w.WriteNumberValue(r.X); w.WriteNumberValue(r.Y); w.WriteNumberValue(r.Width); w.WriteNumberValue(r.Height);
                w.WriteEndArray();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static TextureAtlas LoadJson(Texture2D texture, string json)
    {
        var atlas = new TextureAtlas(texture);
        using var doc = JsonDocument.Parse(json);
        foreach (var p in doc.RootElement.GetProperty("regions").EnumerateObject())
        {
            var a = p.Value;
            atlas.Add(p.Name, new RectI(a[0].GetInt32(), a[1].GetInt32(), a[2].GetInt32(), a[3].GetInt32()));
        }
        return atlas;
    }
}

/// <summary>
/// Packs images into one atlas using the skyline bottom-left heuristic, which wastes little space for
/// typical sprite sets and runs in O(n·k) for n images and k skyline segments.
/// </summary>
public sealed class AtlasPacker
{
    private readonly List<(string Name, Texture2D Image)> _items = [];

    public int Padding { get; set; } = 1;
    public int MaxSize { get; set; } = 4096;
    /// <summary>Round the atlas size up to powers of two (needed by some GPU backends).</summary>
    public bool PowerOfTwo { get; set; } = true;

    public void Add(string name, Texture2D image) => _items.Add((name, image));

    public TextureAtlas Pack()
    {
        if (_items.Count == 0) throw new InvalidOperationException("Nothing to pack.");
        var order = _items.OrderByDescending(i => i.Image.Height).ThenByDescending(i => i.Image.Width).ToList();
        long area = order.Sum(i => (long)(i.Image.Width + Padding) * (i.Image.Height + Padding));
        int width = Math.Max(order.Max(i => i.Image.Width + Padding), (int)Math.Ceiling(Math.Sqrt(area)));
        if (PowerOfTwo) width = MathB.NextPowerOfTwo(width);

        while (width <= MaxSize)
        {
            if (TryPack(order, width, out var placements, out int height))
            {
                if (PowerOfTwo) height = MathB.NextPowerOfTwo(height);
                var tex = new Texture2D(width, height);
                var atlas = new TextureAtlas(tex);
                for (int i = 0; i < order.Count; i++)
                {
                    tex.Blit(order[i].Image, placements[i].X, placements[i].Y);
                    atlas.Add(order[i].Name, new RectI(placements[i].X, placements[i].Y, order[i].Image.Width, order[i].Image.Height));
                }
                return atlas;
            }
            width *= 2;
        }
        throw new InvalidOperationException($"Images do not fit in a {MaxSize}x{MaxSize} atlas.");
    }

    private bool TryPack(List<(string Name, Texture2D Image)> items, int width, out (int X, int Y)[] placements, out int height)
    {
        var skyline = new List<(int X, int Y, int W)> { (0, 0, width) };
        placements = new (int, int)[items.Count];
        height = 0;
        for (int n = 0; n < items.Count; n++)
        {
            int w = items[n].Image.Width + Padding, h = items[n].Image.Height + Padding;
            int bestY = int.MaxValue, bestIndex = -1, bestX = 0;
            for (int i = 0; i < skyline.Count; i++)
            {
                int x = skyline[i].X;
                if (x + w > width) break;
                int y = 0, remaining = w, j = i;
                while (remaining > 0 && j < skyline.Count) { y = Math.Max(y, skyline[j].Y); remaining -= skyline[j].W; j++; }
                if (remaining > 0) continue;
                if (y < bestY) { bestY = y; bestIndex = i; bestX = x; }
            }
            if (bestIndex < 0 || bestY + h > MaxSize) return false;
            placements[n] = (bestX, bestY);
            height = Math.Max(height, bestY + h);

            // Insert the new segment and trim the ones it covers.
            skyline.Insert(bestIndex, (bestX, bestY + h, w));
            int k = bestIndex + 1;
            while (k < skyline.Count && skyline[k].X < bestX + w)
            {
                var s = skyline[k];
                int overlap = bestX + w - s.X;
                if (overlap >= s.W) skyline.RemoveAt(k);
                else { skyline[k] = (s.X + overlap, s.Y, s.W - overlap); break; }
            }
            // Merge neighbours of equal height.
            for (int m = 0; m < skyline.Count - 1; m++)
                if (skyline[m].Y == skyline[m + 1].Y)
                {
                    skyline[m] = (skyline[m].X, skyline[m].Y, skyline[m].W + skyline[m + 1].W);
                    skyline.RemoveAt(m + 1); m--;
                }
        }
        return true;
    }
}

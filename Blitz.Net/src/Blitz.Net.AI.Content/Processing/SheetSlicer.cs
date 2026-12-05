using Blitz.Net.Animation;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Content;

/// <summary>
/// Cuts generated sprite sheets into frames. Image models rarely respect a pixel grid exactly, so
/// <see cref="DetectFrames"/> finds frames by the transparent gaps between them instead (rows first, then frames
/// within each row); <see cref="Grid"/> is the fallback when a sheet has no clean gaps.
/// </summary>
public static class SheetSlicer
{
    /// <summary>Uniform grid cells, row by row.</summary>
    public static IReadOnlyList<IReadOnlyList<RectI>> Grid(int sheetWidth, int sheetHeight, int columns, int rows)
    {
        var result = new List<IReadOnlyList<RectI>>();
        for (int r = 0; r < rows; r++)
        {
            var row = new List<RectI>();
            int y0 = r * sheetHeight / rows, y1 = (r + 1) * sheetHeight / rows;
            for (int c = 0; c < columns; c++)
            {
                int x0 = c * sheetWidth / columns, x1 = (c + 1) * sheetWidth / columns;
                row.Add(new RectI(x0, y0, x1 - x0, y1 - y0));
            }
            result.Add(row);
        }
        return result;
    }

    /// <summary>
    /// Finds frames separated by fully transparent gaps: horizontal bands of content become rows, and runs of
    /// content inside each band become frames (each trimmed to its own opaque bounds). Gaps narrower than
    /// <paramref name="minGap"/> do not split, and fragments smaller than <paramref name="minSize"/> on either side
    /// are dropped as noise.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<RectI>> DetectFrames(Texture2D sheet, byte alphaThreshold = 16, int minGap = 1, int minSize = 3)
    {
        var rows = new List<IReadOnlyList<RectI>>();
        foreach (var (y0, y1) in Runs(sheet.Height, y => RowHasContent(sheet, y, 0, sheet.Width, alphaThreshold), minGap, minSize))
        {
            var frames = new List<RectI>();
            foreach (var (x0, x1) in Runs(sheet.Width, x => ColumnHasContent(sheet, x, y0, y1, alphaThreshold), minGap, minSize))
            {
                var b = ImageOps.OpaqueBounds(sheet, new RectI(x0, y0, x1 - x0, y1 - y0), alphaThreshold);
                if (!b.IsEmpty && b.Width >= minSize && b.Height >= minSize) frames.Add(b);
            }
            if (frames.Count > 0) rows.Add(frames);
        }
        return rows;
    }

    private static bool RowHasContent(Texture2D t, int y, int x0, int x1, byte thr)
    {
        for (int x = x0; x < x1; x++) if ((t.Pixels[y * t.Width + x] >> 24) > thr) return true;
        return false;
    }

    private static bool ColumnHasContent(Texture2D t, int x, int y0, int y1, byte thr)
    {
        for (int y = y0; y < y1; y++) if ((t.Pixels[y * t.Width + x] >> 24) > thr) return true;
        return false;
    }

    /// <summary>Half-open runs [start, end) where <paramref name="occupied"/> holds, merging gaps shorter than minGap.</summary>
    private static List<(int Start, int End)> Runs(int length, Func<int, bool> occupied, int minGap, int minSize)
    {
        var runs = new List<(int, int)>();
        int start = -1, gap = 0;
        for (int i = 0; i <= length; i++)
        {
            bool on = i < length && occupied(i);
            if (on)
            {
                if (start < 0) start = i;
                gap = 0;
            }
            else if (start >= 0)
            {
                gap++;
                if (gap >= minGap || i == length)
                {
                    int end = i - gap + 1;
                    if (end - start >= minSize) runs.Add((start, end));
                    start = -1; gap = 0;
                }
            }
        }
        return runs;
    }

    /// <summary>True when detection found exactly <paramref name="rows"/> rows of <paramref name="columns"/> frames.</summary>
    public static bool Matches(IReadOnlyList<IReadOnlyList<RectI>> frames, int columns, int rows) =>
        frames.Count == rows && frames.All(r => r.Count == columns);

    /// <summary>
    /// Copies frames out of a sheet onto equal canvases, aligned bottom-centre (feet stay on one baseline), sized to
    /// the largest frame plus <paramref name="padding"/>.
    /// </summary>
    public static Texture2D[] ExtractAligned(Texture2D sheet, IReadOnlyList<RectI> frames, int padding = 0)
    {
        int w = frames.Max(f => f.Width) + padding * 2, h = frames.Max(f => f.Height) + padding * 2;
        return frames.Select(f => ImageOps.PadTo(sheet.Crop(f), w, h, CanvasAnchor.BottomCenter, padding)).ToArray();
    }
}

/// <summary>Packs frames into one <see cref="TextureAtlas"/> and builds <see cref="SpriteAnimation"/>s over it.</summary>
public static class SpriteSheetPacker
{
    /// <summary>
    /// Packs every frame (regions named <c>{animation}_{index}</c>) and returns one looping animation per entry.
    /// Animations whose name contains "die"/"death" play once.
    /// </summary>
    public static (TextureAtlas Atlas, Dictionary<string, SpriteAnimation> Animations) Pack(
        IReadOnlyList<(string Name, IReadOnlyList<Texture2D> Frames)> animations, float fps = 10f, int padding = 1, bool powerOfTwo = false)
    {
        var packer = new AtlasPacker { Padding = padding, PowerOfTwo = powerOfTwo };
        foreach (var (name, frames) in animations)
            for (int i = 0; i < frames.Count; i++) packer.Add($"{name}_{i}", frames[i]);
        var atlas = packer.Pack();
        atlas.Texture.Name = "generated-sheet";
        var anims = new Dictionary<string, SpriteAnimation>(StringComparer.Ordinal);
        foreach (var (name, frames) in animations)
        {
            bool once = name.Contains("die", StringComparison.OrdinalIgnoreCase) || name.Contains("death", StringComparison.OrdinalIgnoreCase);
            anims[name] = new SpriteAnimation(name, atlas.GetSequence(name, 0, frames.Count), fps, once ? LoopMode.Once : LoopMode.Loop);
        }
        return (atlas, anims);
    }
}

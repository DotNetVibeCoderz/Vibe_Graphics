using Blitz.Net.AI.Content;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.AI.Content.Tests;

internal static class Synth
{
    public static uint Px(byte r, byte g, byte b, byte a = 255) => new Color(r, g, b, a).Premultiplied();

    /// <summary>A light vertical-gradient backdrop with a dark ring and a white "eye" inside it.</summary>
    public static Texture2D SubjectOnBackdrop(int size = 64)
    {
        var t = new Texture2D(size, size);
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            byte v = (byte)(240 - y * 20 / size);
            t.SetPixel(x, y, Px(v, v, (byte)(v - 4)));
            float dx = x - size / 2f + 0.5f, dy = y - size / 2f + 0.5f, d = MathF.Sqrt(dx * dx + dy * dy);
            if (d < size * 0.3f) t.SetPixel(x, y, Px(40, 160, 70));        // body
            if (d < size * 0.3f && d > size * 0.26f) t.SetPixel(x, y, Px(20, 20, 30)); // outline
            if (d < size * 0.08f) t.SetPixel(x, y, Px(245, 245, 245));     // white eye, same as the backdrop
        }
        return t;
    }

    public static int CountAlpha(Texture2D t, Func<uint, bool> pred) => t.Pixels.Count(p => pred(p >> 24));
}

public class BackgroundTests
{
    [Fact]
    public void FloodFromCornersRemovesBackdropButKeepsEnclosedWhite()
    {
        var src = Synth.SubjectOnBackdrop();
        var bg = BackgroundRemoval.EstimateBackground(src);
        Assert.InRange(bg.R, 215, 245);

        var result = BackgroundRemoval.FloodFromCorners(src);
        Assert.Equal(0u, result.GetPixel(0, 0) >> 24);
        Assert.Equal(0u, result.GetPixel(63, 63) >> 24);
        Assert.Equal(255u, result.GetPixel(32, 32) >> 24); // the white eye survives: it is not connected to the backdrop
        Assert.Equal(255u, result.GetPixel(32, 16) >> 24); // body
    }

    [Fact]
    public void ColorKeyRemovesTheKeyEverywhere()
    {
        var t = new Texture2D(8, 8);
        for (int i = 0; i < t.Pixels.Length; i++) t.Pixels[i] = Synth.Px(255, 0, 255);
        t.SetPixel(3, 3, Synth.Px(10, 200, 10));
        t.SetPixel(6, 6, Synth.Px(250, 5, 250)); // near the key: also removed
        var r = BackgroundRemoval.ColorKey(t, new Color(255, 0, 255));
        Assert.Equal(1, Synth.CountAlpha(r, a => a > 0));
        Assert.Equal(255u, r.GetPixel(3, 3) >> 24);
    }

    [Fact]
    public void SoftEdgesAreUnblendedFromTheBackdrop()
    {
        // A 50% blend of pure red with a white backdrop should come back as red at ~50% alpha, not pink.
        var t = new Texture2D(5, 5);
        for (int i = 0; i < t.Pixels.Length; i++) t.Pixels[i] = Synth.Px(255, 255, 255);
        t.SetPixel(2, 2, Synth.Px(255, 0, 0));
        t.SetPixel(1, 2, Synth.Px(255, 128, 128));
        var r = BackgroundRemoval.FloodFromCorners(t, tolerance: 0.1f, softness: 0.6f);
        var c = Pixels.Straight(r.GetPixel(1, 2));
        Assert.InRange(c.A, 60, 200);
        Assert.True(c.R > 200 && c.G < 90, $"unblended colour {c}");
    }

    [Fact]
    public void CleanupRemovesIslandsAndBinarisesAlpha()
    {
        var t = new Texture2D(16, 16);
        for (int y = 2; y < 10; y++) for (int x = 2; x < 10; x++) t.SetPixel(x, y, Synth.Px(100, 100, 200, 200));
        t.SetPixel(14, 14, Synth.Px(255, 0, 0)); // a stray speck
        t.SetPixel(0, 15, Synth.Px(255, 0, 0, 10)); // nearly transparent
        var r = BackgroundRemoval.CleanupAlpha(t, new AlphaCleanupOptions { Binary = true, MinIslandArea = 4 });
        Assert.Equal(0u, r.GetPixel(14, 14) >> 24);
        Assert.Equal(0u, r.GetPixel(0, 15) >> 24);
        Assert.Equal(255u, r.GetPixel(5, 5) >> 24);
        Assert.Equal(64, Synth.CountAlpha(r, a => a > 0));
    }

    [Fact]
    public void KeepLargestOnlyDropsSecondaryIslands()
    {
        var t = new Texture2D(16, 16);
        for (int y = 0; y < 6; y++) for (int x = 0; x < 6; x++) t.SetPixel(x, y, Synth.Px(1, 2, 3));
        for (int y = 10; y < 13; y++) for (int x = 10; x < 13; x++) t.SetPixel(x, y, Synth.Px(1, 2, 3));
        var r = BackgroundRemoval.CleanupAlpha(t, new AlphaCleanupOptions { KeepLargestOnly = true, MinIslandArea = 0 });
        Assert.Equal(36, Synth.CountAlpha(r, a => a > 0));
    }
}

public class ImageOpsTests
{
    [Fact]
    public void AutoCropFindsContentAndPads()
    {
        var t = new Texture2D(20, 20);
        t.SetPixel(5, 7, Synth.Px(1, 1, 1));
        t.SetPixel(9, 12, Synth.Px(1, 1, 1));
        Assert.Equal(new RectI(5, 7, 5, 6), ImageOps.OpaqueBounds(t));
        var c = ImageOps.AutoCrop(t, padding: 2);
        Assert.Equal(9, c.Width); Assert.Equal(10, c.Height);
        Assert.Equal(255u, c.GetPixel(2, 2) >> 24);
    }

    [Fact]
    public void PadToBottomCenterKeepsTheBaseline()
    {
        var t = new Texture2D(4, 6);
        Array.Fill(t.Pixels, Synth.Px(9, 9, 9));
        var p = ImageOps.PadTo(t, 10, 10, CanvasAnchor.BottomCenter);
        Assert.Equal(ImageOps.OpaqueBounds(p), new RectI(3, 4, 4, 6));
    }

    [Fact]
    public void BoxResizeAveragesPremultiplied()
    {
        var t = new Texture2D(2, 2);
        t.SetPixel(0, 0, Synth.Px(255, 0, 0)); t.SetPixel(1, 0, Synth.Px(255, 0, 0));
        // two transparent pixels: the average is half-transparent red, not a darkened opaque red
        var r = ImageOps.ResizeBox(t, 1, 1);
        var c = Pixels.Straight(r.Pixels[0]);
        Assert.InRange(c.A, 126, 129);
        Assert.InRange(c.R, 250, 255);
    }
}

public class PixelArtTests
{
    [Fact]
    public void MajorityDownscaleKeepsTheDominantColourAndCoverage()
    {
        var t = new Texture2D(8, 4);
        for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++) t.SetPixel(x, y, Synth.Px(200, 30, 30));
        t.SetPixel(0, 0, Synth.Px(0, 0, 255)); // minority colour in the first block
        t.SetPixel(4, 0, Synth.Px(0, 255, 0)); // second block: one opaque pixel out of 16 -> transparent
        var r = PixelArt.Downscale(t, 2, 1, DownscaleFilter.Majority);
        Assert.Equal(new Color(200, 30, 30).Packed, r.Pixels[0]);
        Assert.Equal(0u, r.Pixels[1]);
    }

    [Fact]
    public void OutlineSurroundsTheShapeAndExpandsTheCanvas()
    {
        var t = new Texture2D(3, 3);
        t.SetPixel(1, 1, Synth.Px(255, 255, 255));
        var o = PixelArt.Outline(t, Color.Black);
        Assert.Equal(5, o.Width);
        Assert.Equal(Color.Black.Packed, o.GetPixel(2, 1)); // above
        Assert.Equal(Color.Black.Packed, o.GetPixel(1, 2)); // left
        Assert.Equal(0u, o.GetPixel(1, 1));                // diagonal stays empty without diagonals
        Assert.Equal(5, Synth.CountAlpha(o, a => a > 0));
        Assert.Equal(9, Synth.CountAlpha(PixelArt.Outline(t, Color.Black, diagonals: true), a => a > 0));
    }
}

public class PaletteTests
{
    private static Texture2D Gradient()
    {
        var t = new Texture2D(32, 32);
        for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++) t.SetPixel(x, y, Synth.Px((byte)(x * 8), (byte)(y * 8), (byte)((x + y) * 4)));
        return t;
    }

    [Fact]
    public void MedianCutLimitsColours()
    {
        var img = Gradient();
        var p = Palette.MedianCut(img, 8);
        Assert.InRange(p.Count, 2, 8);
        var mapped = p.Apply(img);
        Assert.True(Palette.CountColors(mapped) <= 8);
    }

    [Fact]
    public void KMeansIsDeterministicAndNoWorseThanItsStart()
    {
        var img = Gradient();
        var a = Palette.KMeans(img, 6);
        var b = Palette.KMeans(img, 6);
        Assert.Equal(a.Colors, b.Colors);
        Assert.True(Error(img, Palette.MedianCut(img, 6)) >= Error(img, a) - 1e-3);
    }

    private static double Error(Texture2D img, Palette p)
    {
        double e = 0;
        foreach (var px in img.Pixels) { var c = Pixels.Straight(px); var q = p.Nearest(c); e += Pixels.Distance(c, q); }
        return e / img.Pixels.Length;
    }

    [Fact]
    public void FixedPaletteMapsOntoItsColoursAndKeepsAlpha()
    {
        var t = new Texture2D(2, 1);
        t.SetPixel(0, 0, Synth.Px(250, 10, 70));
        t.SetPixel(1, 0, Synth.Px(10, 10, 10, 128));
        var r = Palette.Pico8.Apply(t);
        Assert.Equal(Color.FromHex("#FF004D"), Pixels.Straight(r.GetPixel(0, 0)));
        Assert.Equal(128, Pixels.Straight(r.GetPixel(1, 0)).A);
        Assert.Equal(4, Palette.GameBoy.Count);
        Assert.Same(Palette.Sweetie16, Palette.Named("sweetie-16"));
    }

    [Fact]
    public void OrderedDitherStaysInPalette()
    {
        var r = Palette.GameBoy.Apply(Gradient(), Dither.Ordered);
        Assert.True(Palette.CountColors(r) <= 4);
    }
}

public class SeamlessTests
{
    private static Texture2D Ramp()
    {
        var t = new Texture2D(32, 32);
        for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++)
        {
            byte n = (byte)((x * 37 + y * 91) % 13);
            t.SetPixel(x, y, Synth.Px((byte)(60 + x * 5 + n), (byte)(80 + y * 4), 90));
        }
        return t;
    }

    [Fact]
    public void MeasureFlagsAGradientAsNotSeamless()
    {
        var r = Seamless.Measure(Ramp());
        Assert.False(r.IsSeamless(), r.ToString());
        Assert.True(r.HorizontalSeam > r.Interior);
    }

    [Fact]
    public void MakeTileableHidesTheSeams()
    {
        var src = Ramp();
        var fixedTile = Seamless.MakeTileable(src);
        var r = Seamless.Measure(fixedTile);
        Assert.True(r.IsSeamless(), r.ToString());
        Assert.True(r.Ratio < Seamless.Measure(src).Ratio);
        Assert.Equal(96, Seamless.Repeat(fixedTile).Width);
    }
}

public class SlicingTests
{
    /// <summary>3 columns × 2 rows of blobs on transparency, with uneven spacing like a model would draw.</summary>
    private static Texture2D Sheet()
    {
        var t = new Texture2D(100, 60);
        int[] xs = [4, 38, 70];
        for (int r = 0; r < 2; r++)
        for (int c = 0; c < 3; c++)
            for (int y = 0; y < 18 + c; y++)
            for (int x = 0; x < 20; x++)
                t.SetPixel(xs[c] + x, 6 + r * 30 + y, Synth.Px(200, 100, (byte)(c * 60)));
        return t;
    }

    [Fact]
    public void DetectFramesFindsRowsAndColumnsByAlphaGaps()
    {
        var frames = SheetSlicer.DetectFrames(Sheet());
        Assert.True(SheetSlicer.Matches(frames, 3, 2));
        Assert.Equal(new RectI(38, 6, 20, 19), frames[0][1]);
        Assert.Equal(new RectI(70, 36, 20, 20), frames[1][2]);
    }

    [Fact]
    public void GridSlicesUniformCells()
    {
        var g = SheetSlicer.Grid(90, 40, 3, 2);
        Assert.Equal(2, g.Count);
        Assert.Equal(new RectI(60, 20, 30, 20), g[1][2]);
    }

    [Fact]
    public void ExtractAlignedSharesSizeAndBaseline()
    {
        var sheet = Sheet();
        var frames = SheetSlicer.ExtractAligned(sheet, SheetSlicer.DetectFrames(sheet)[0]);
        Assert.All(frames, f => { Assert.Equal(20, f.Width); Assert.Equal(20, f.Height); });
        Assert.All(frames, f => Assert.Equal(19, ImageOps.OpaqueBounds(f).Bottom - 1)); // feet on the bottom row
    }

    [Fact]
    public void PackerBuildsAtlasAndAnimations()
    {
        var sheet = Sheet();
        var rows = SheetSlicer.DetectFrames(sheet);
        var (atlas, anims) = SpriteSheetPacker.Pack(
        [
            ("idle", SheetSlicer.ExtractAligned(sheet, rows[0])),
            ("die", SheetSlicer.ExtractAligned(sheet, rows[1])),
        ], fps: 8);
        Assert.Equal(6, atlas.Regions.Count);
        Assert.True(atlas.TryGet("die_2", out _));
        Assert.Equal(3, anims["idle"].Frames.Length);
        Assert.Equal(Blitz.Net.Animation.LoopMode.Once, anims["die"].Loop);
        Assert.Equal(0.125f, anims["idle"].Durations[0], 3);
    }
}

public class TerrainTests
{
    private static Texture2D Fill(int size = 16)
    {
        var t = new Texture2D(size, size);
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) t.SetPixel(x, y, Synth.Px((byte)(80 + x), (byte)(150 + y), 70));
        return t;
    }

    [Fact]
    public void Blob47SetHas47TilesInCanonicalOrder()
    {
        var fill = Fill();
        var sheet = TerrainComposer.Compose(fill, AutoTileMode.Blob47);
        Assert.Equal(8 * 16, sheet.Width);
        Assert.Equal(6 * 16, sheet.Height);
        var set = TerrainComposer.CreateTileSet(sheet, 16, AutoTileMode.Blob47);
        Assert.Equal(47, set.Count);

        // The last canonical mask (255, surrounded) is the plain fill.
        Assert.Equal(255, AutoTiler.BlobCanonical[46]);
        var full = sheet.Crop(new RectI(46 % 8 * 16, 46 / 8 * 16, 16, 16));
        Assert.Equal(fill.Pixels, full.Pixels);

        // Mask 0 (isolated) has transparent corners and an opaque centre.
        var lone = sheet.Crop(new RectI(0, 0, 16, 16));
        Assert.Equal(0u, lone.GetPixel(0, 0) >> 24);
        Assert.Equal(255u, lone.GetPixel(8, 8) >> 24);

        // The auto-tiler picks these ids: an isolated cell gets tile 1, a surrounded one tile 47.
        var tiler = AutoTiler.CreateSequential(AutoTileMode.Blob47, 1);
        Assert.Equal(1, tiler.TileForMask(0));
        Assert.Equal(47, tiler.TileForMask(255));
    }

    [Fact]
    public void HorizontalNeighboursJoinWithoutAGap()
    {
        var fill = Fill();
        // E-connected tile and W-connected tile: the shared edge column must be fully opaque in both.
        var east = TerrainComposer.ComposeTile(fill, 4);   // E
        var west = TerrainComposer.ComposeTile(fill, 64);  // W
        for (int y = 6; y < 10; y++)
        {
            Assert.Equal(255u, east.GetPixel(15, y) >> 24);
            Assert.Equal(255u, west.GetPixel(0, y) >> 24);
        }
    }

    [Fact]
    public void Edges16SetHas16Tiles()
    {
        var sheet = TerrainComposer.Compose(Fill(), AutoTileMode.Edges16, columns: 4);
        Assert.Equal(64, sheet.Width);
        Assert.Equal(64, sheet.Height);
        Assert.Equal(0xFF, TerrainComposer.Edges16ToBlob(15));
        Assert.Throws<NotSupportedException>(() => TerrainComposer.Compose(Fill(), AutoTileMode.WangCorners16));
    }
}

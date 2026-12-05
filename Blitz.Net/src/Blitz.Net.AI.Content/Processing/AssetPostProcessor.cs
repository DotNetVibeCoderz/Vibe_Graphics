using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.AI.Content;

/// <summary>How the backdrop is removed.</summary>
public enum BackgroundMode : byte
{
    /// <summary>Keep the image as is.</summary>
    None,
    /// <summary>Flood from the corners unless the image already has transparency (the default).</summary>
    Auto,
    /// <summary>Always flood from the corners (<see cref="BackgroundRemoval.FloodFromCorners"/>).</summary>
    FloodFromCorners,
    /// <summary>Remove one colour everywhere (<see cref="BackgroundRemoval.ColorKey"/>, see <see cref="PostProcessOptions.KeyColor"/>).</summary>
    ColorKey,
}

/// <summary>
/// Settings for <see cref="AssetPostProcessor.Process"/>. Every step is optional; the presets cover the usual
/// cases. Steps run in this order: background → alpha cleanup → seamless fix → crop → downscale → palette → outline → canvas.
/// </summary>
public sealed record PostProcessOptions
{
    public BackgroundMode Background { get; init; } = BackgroundMode.Auto;
    /// <summary>Normalised colour tolerance for background removal.</summary>
    public float BackgroundTolerance { get; init; } = 0.16f;
    /// <summary>The key colour for <see cref="BackgroundMode.ColorKey"/> (null: estimated from the corners).</summary>
    public Color? KeyColor { get; init; }
    /// <summary>Alpha cleanup after keying (null skips it).</summary>
    public AlphaCleanupOptions? Cleanup { get; init; } = new();
    /// <summary>Make the image tile before scaling (terrain tiles).</summary>
    public bool MakeSeamless { get; init; }
    /// <summary>Crop to the opaque content.</summary>
    public bool Crop { get; init; } = true;
    /// <summary>Longest side after downscaling, in pixels (0 keeps the size).</summary>
    public int TargetSize { get; init; }
    public DownscaleFilter Filter { get; init; } = DownscaleFilter.Majority;
    /// <summary>Colours in a generated palette (0 = no palette step). Ignored when <see cref="FixedPalette"/> is set.</summary>
    public int PaletteSize { get; init; }
    public PaletteMethod PaletteMethod { get; init; } = PaletteMethod.MedianCut;
    /// <summary>Map onto this palette instead of building one.</summary>
    public Palette? FixedPalette { get; init; }
    public Dither Dither { get; init; }
    /// <summary>Add a 1-pixel outline in this colour (null = none).</summary>
    public Color? OutlineColor { get; init; }
    /// <summary>Final transparent margin.</summary>
    public int Padding { get; init; }
    /// <summary>Place the result on a square <see cref="TargetSize"/> canvas, feet on the bottom (sprites).</summary>
    public bool SquareCanvas { get; init; }

    /// <summary>Pixel-art sprite: flood the backdrop, binary alpha, crop, majority downscale to <paramref name="size"/>, palette, dark outline.</summary>
    public static PostProcessOptions PixelArtSprite(int size = 32, int colors = 16) => new()
    {
        Cleanup = new AlphaCleanupOptions { Binary = true, Threshold = 96, MinIslandArea = 4 },
        TargetSize = size, PaletteSize = colors, OutlineColor = new Color(24, 18, 36), SquareCanvas = true,
    };

    /// <summary>Smooth illustration sprite: soft alpha, crop and box downscale, no palette.</summary>
    public static PostProcessOptions IllustrationSprite(int size = 64) => new()
    {
        Cleanup = new AlphaCleanupOptions { Threshold = 12 }, TargetSize = size, Filter = DownscaleFilter.Average, SquareCanvas = true,
    };

    /// <summary>Terrain tile: no background removal, seamless fix, box downscale, palette.</summary>
    public static PostProcessOptions Tile(int size = 16, int colors = 12) => new()
    {
        Background = BackgroundMode.None, Cleanup = null, MakeSeamless = true, Crop = false, TargetSize = size,
        Filter = DownscaleFilter.Average, PaletteSize = colors,
    };
}

/// <summary>One named intermediate image of a processing run.</summary>
public sealed record ProcessingStage(string Name, Texture2D Image);

/// <summary>The output of <see cref="AssetPostProcessor.Process"/>: the result, every intermediate stage and diagnostics.</summary>
public sealed record ProcessedImage(Texture2D Result, IReadOnlyList<ProcessingStage> Stages, Palette? Palette, SeamReport? SeamBefore, SeamReport? SeamAfter)
{
    /// <summary>The stage with this name, or null.</summary>
    public Texture2D? Stage(string name) => Stages.FirstOrDefault(s => s.Name == name)?.Image;
}

/// <summary>Runs the post-processing pipeline that turns a raw generation into a game-ready asset.</summary>
public static class AssetPostProcessor
{
    /// <summary>Stage names, in pipeline order.</summary>
    public const string Raw = "raw", Background = "background", Seamless = "seamless", Cropped = "cropped", Pixelated = "pixelated", Paletted = "palette", Outlined = "outline", Final = "final";

    public static ProcessedImage Process(Texture2D raw, PostProcessOptions? options = null)
    {
        var o = options ?? new PostProcessOptions();
        var stages = new List<ProcessingStage> { new(Raw, raw) };
        var img = raw;

        img = RemoveBackground(img, o);
        if (!ReferenceEquals(img, raw)) stages.Add(new(Background, img));

        SeamReport? before = null, after = null;
        if (o.MakeSeamless)
        {
            before = Content.Seamless.Measure(img);
            img = Content.Seamless.MakeTileable(img);
            stages.Add(new(Seamless, img));
        }

        if (o.Crop)
        {
            img = ImageOps.AutoCrop(img);
            stages.Add(new(Cropped, img));
        }

        if (o.TargetSize > 0)
        {
            int inner = o.TargetSize - (o.OutlineColor != null ? 2 : 0) - o.Padding * 2;
            inner = Math.Max(1, inner);
            // Tiles keep their exact square size; sprites fit inside the canvas, leaving room for the outline.
            img = o.MakeSeamless
                ? PixelArt.Downscale(img, o.TargetSize, o.TargetSize, o.Filter)
                : PixelArt.DownscaleToFit(img, o.SquareCanvas ? inner : o.TargetSize, o.Filter);
            stages.Add(new(Pixelated, img));
        }

        Palette? palette = o.FixedPalette;
        if (palette == null && o.PaletteSize > 0) palette = Palette.Build([img], o.PaletteSize, o.PaletteMethod);
        if (palette != null)
        {
            img = palette.Apply(img, o.Dither);
            stages.Add(new(Paletted, img));
        }

        if (o.OutlineColor is { } oc)
        {
            img = PixelArt.Outline(img, oc, diagonals: false, expandCanvas: true);
            stages.Add(new(Outlined, img));
        }

        if (o.SquareCanvas && o.TargetSize > 0)
            img = ImageOps.PadTo(img, Math.Max(o.TargetSize, img.Width), Math.Max(o.TargetSize, img.Height), CanvasAnchor.BottomCenter, o.Padding);
        else if (o.Padding > 0)
            img = ImageOps.Pad(img, o.Padding);
        if (o.MakeSeamless) after = Content.Seamless.Measure(img);

        img.Name = "final";
        stages.Add(new(Final, img));
        return new ProcessedImage(img, stages, palette, before, after);
    }

    /// <summary>The background step on its own.</summary>
    public static Texture2D RemoveBackground(Texture2D image, PostProcessOptions o)
    {
        var mode = o.Background;
        if (mode == BackgroundMode.Auto) mode = Pixels.HasTransparency(image) ? BackgroundMode.None : BackgroundMode.FloodFromCorners;
        var img = mode switch
        {
            BackgroundMode.FloodFromCorners => BackgroundRemoval.FloodFromCorners(image, o.BackgroundTolerance),
            BackgroundMode.ColorKey => BackgroundRemoval.ColorKey(image, o.KeyColor ?? BackgroundRemoval.EstimateBackground(image), o.BackgroundTolerance),
            _ => image,
        };
        if (o.Cleanup != null && mode != BackgroundMode.None) img = BackgroundRemoval.CleanupAlpha(img, o.Cleanup);
        else if (o.Cleanup != null && Pixels.HasTransparency(img)) img = BackgroundRemoval.CleanupAlpha(img, o.Cleanup);
        return img;
    }
}

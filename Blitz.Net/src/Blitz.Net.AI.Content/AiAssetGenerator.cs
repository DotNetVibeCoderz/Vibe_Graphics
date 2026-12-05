using Blitz.Net.AI.Llm;
using Blitz.Net.Animation;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.AI.Content;

/// <summary>Options for <see cref="AiAssetGenerator.GenerateSpriteAsync"/>.</summary>
public sealed record SpriteOptions
{
    /// <summary>Final sprite size in pixels.</summary>
    public int Size { get; init; } = 32;
    /// <summary>Variations to generate (the first is <see cref="GeneratedSprite.Sprite"/>; all are in <see cref="GeneratedSprite.Variations"/>).</summary>
    public int Variations { get; init; } = 1;
    public int? Seed { get; init; }
    /// <summary>Optional pose text ("idle, facing right").</summary>
    public string? Pose { get; init; }
    /// <summary>Override the post-processing (default: pixel-art preset for pixel styles, illustration preset otherwise).</summary>
    public PostProcessOptions? PostProcess { get; init; }
    /// <summary>Ask for an icon prompt instead of a sprite prompt.</summary>
    public bool Icon { get; init; }
}

/// <summary>Options for <see cref="AiAssetGenerator.GenerateTilesetAsync"/>.</summary>
public sealed record TilesetOptions
{
    public int TileSize { get; init; } = 16;
    /// <summary>Blob47 (47 variants, corners) or Edges16 (16 variants).</summary>
    public AutoTileMode Mode { get; init; } = AutoTileMode.Blob47;
    /// <summary>Palette colours for the fill (0 = keep all).</summary>
    public int PaletteSize { get; init; } = 12;
    public Palette? FixedPalette { get; init; }
    public int Columns { get; init; } = 8;
    public int? Seed { get; init; }
    public TerrainComposer.EdgeStyle? Edge { get; init; }
}

/// <summary>Options for <see cref="AiAssetGenerator.GenerateSpriteSheetAsync"/>.</summary>
public sealed record SpriteSheetOptions
{
    /// <summary>Final frame size (the longest side of the largest frame).</summary>
    public int FrameSize { get; init; } = 32;
    public int FramesPerAnimation { get; init; } = 6;
    public float Fps { get; init; } = 10f;
    /// <summary>One palette shared by every frame (0 = none).</summary>
    public int PaletteSize { get; init; } = 16;
    public Palette? FixedPalette { get; init; }
    public Color? OutlineColor { get; init; } = new Color(24, 18, 36);
    public DownscaleFilter Filter { get; init; } = DownscaleFilter.Majority;
    public int? Seed { get; init; }
    /// <summary>Background removal tolerance for the whole sheet.</summary>
    public float BackgroundTolerance { get; init; } = 0.16f;
}

/// <summary>A generated sprite and how it was made.</summary>
public sealed record GeneratedSprite(Texture2D Sprite, ProcessedImage Processing, IReadOnlyList<Texture2D> Variations, AssetPrompt Prompt, string Provider)
{
    /// <summary>The image as the generator returned it.</summary>
    public Texture2D Raw => Processing.Stages[0].Image;
}

/// <summary>A generated auto-tile terrain set.</summary>
public sealed record GeneratedTileset(Texture2D Sheet, TileSet TileSet, AutoTileMode Mode, int TileSize, int Columns, Texture2D Fill, ProcessedImage FillProcessing, AssetPrompt Prompt, string Provider)
{
    /// <summary>An <see cref="AutoTiler"/> for this set, assuming the tiles were added to a tile set starting at <paramref name="firstTileId"/>.</summary>
    public AutoTiler CreateAutoTiler(ushort firstTileId = 1) => AutoTiler.CreateSequential(Mode, firstTileId);
    /// <summary>The raw material image.</summary>
    public Texture2D RawFill => FillProcessing.Stages[0].Image;
}

/// <summary>A generated, sliced, packed and animated sprite sheet.</summary>
public sealed record GeneratedSpriteSheet(
    TextureAtlas Atlas,
    IReadOnlyDictionary<string, SpriteAnimation> Animations,
    IReadOnlyDictionary<string, Texture2D[]> Frames,
    Texture2D Raw,
    Texture2D Cleaned,
    IReadOnlyList<IReadOnlyList<RectI>> FrameRects,
    bool FramesDetected,
    Palette? Palette,
    AssetPrompt Prompt,
    string Provider);

/// <summary>
/// High-level AI asset generation: prompt (via <see cref="AiAssetPrompts"/>) → image generator → post-processing →
/// game-ready <see cref="Texture2D"/>s, <see cref="TileSet"/>s, <see cref="TextureAtlas"/>es and <see cref="SpriteAnimation"/>s.
/// <code>
/// var gen = new AiAssetGenerator();                     // BLITZ_IMAGE_* if set, else the offline generator
/// var slime = await gen.GenerateSpriteAsync("green slime", AssetStyle.PixelArt16);
/// var grass = await gen.GenerateTilesetAsync("grassy meadow");
/// var hero  = await gen.GenerateSpriteSheetAsync("blue knight", ["idle", "walk", "attack"]);
/// </code>
/// </summary>
public sealed class AiAssetGenerator
{
    /// <summary>Uses <paramref name="generator"/>, or <see cref="ImageGeneratorFactory.FromEnvironmentOrOffline"/>.</summary>
    public AiAssetGenerator(IImageGenerator? generator = null, AssetStyle? style = null)
    {
        Generator = generator ?? ImageGeneratorFactory.FromEnvironmentOrOffline();
        Style = style ?? AssetStyle.PixelArt16;
    }

    public IImageGenerator Generator { get; }
    /// <summary>Default art direction when a call does not pass one.</summary>
    public AssetStyle Style { get; set; }

    // ------------------------------------------------------------------ sprites

    public async Task<GeneratedSprite> GenerateSpriteAsync(string description, AssetStyle? style = null, SpriteOptions? options = null, CancellationToken cancellationToken = default)
    {
        var o = options ?? new SpriteOptions();
        var st = style ?? Style;
        var prompts = new AiAssetPrompts(st);
        var prompt = o.Icon ? prompts.Icon(description, o.Size) : prompts.Sprite(description, o.Size, true, o.Pose);
        var request = ImageRequest.From(prompt, o.Icon ? ImageKind.Icon : ImageKind.Sprite, description) with { Count = Math.Max(1, o.Variations), Seed = o.Seed };
        var images = await Generator.GenerateAsync(request, cancellationToken).ConfigureAwait(false);
        var post = o.PostProcess ?? DefaultSpritePost(st, o.Size);
        var processed = images.Select(i => AssetPostProcessor.Process(i.Image, post)).ToList();
        return new GeneratedSprite(processed[0].Result, processed[0], processed.Select(p => p.Result).ToList(), prompt, images[0].Provider);
    }

    /// <summary>The default sprite post-processing for a style: pixel art for pixel styles, smooth otherwise.</summary>
    public static PostProcessOptions DefaultSpritePost(AssetStyle style, int size) =>
        style.PixelPerfect ? PostProcessOptions.PixelArtSprite(size) : PostProcessOptions.IllustrationSprite(size);

    // ------------------------------------------------------------------ tilesets

    /// <summary>
    /// Generates a seamless material tile for <paramref name="theme"/> and composes a full auto-tile terrain set from
    /// it (see <see cref="TerrainComposer"/>). The default is a Blob47 set: 47 tiles in
    /// <see cref="AutoTiler.BlobCanonical"/> order, ready for <c>AutoTiler.CreateSequential(AutoTileMode.Blob47, 1)</c>.
    /// </summary>
    public async Task<GeneratedTileset> GenerateTilesetAsync(string theme, AssetStyle? style = null, TilesetOptions? options = null, CancellationToken cancellationToken = default)
    {
        var o = options ?? new TilesetOptions();
        var prompts = new AiAssetPrompts(style ?? Style);
        var prompt = prompts.Tile(theme + " ground", o.TileSize, seamless: true);
        var request = ImageRequest.From(prompt, ImageKind.Tile, theme) with { Seed = o.Seed };
        var images = await Generator.GenerateAsync(request, cancellationToken).ConfigureAwait(false);
        return ComposeTileset(images[0].Image, o, prompt, images[0].Provider);
    }

    /// <summary>The tileset steps on an existing material image (no generation): seamless fix, downscale, palette, compose.</summary>
    public static GeneratedTileset ComposeTileset(Texture2D rawFill, TilesetOptions? options = null, AssetPrompt? prompt = null, string provider = "local")
    {
        var o = options ?? new TilesetOptions();
        var post = PostProcessOptions.Tile(o.TileSize, o.PaletteSize) with { FixedPalette = o.FixedPalette };
        var fill = AssetPostProcessor.Process(rawFill, post);
        var sheet = TerrainComposer.Compose(fill.Result, o.Mode, o.Columns, o.Edge);
        var set = TerrainComposer.CreateTileSet(sheet, o.TileSize, o.Mode, o.Columns);
        return new GeneratedTileset(sheet, set, o.Mode, o.TileSize, o.Columns, fill.Result, fill, prompt ?? new AssetPrompt("", "", o.TileSize, o.TileSize, false), provider);
    }

    // ------------------------------------------------------------------ sprite sheets

    /// <summary>
    /// Generates a sheet with one row per animation, then: removes the backdrop of the whole sheet, finds frames by
    /// their alpha gaps (falling back to the requested grid), aligns frames on a shared baseline, scales them all by
    /// the same factor, maps them onto one shared palette, outlines them and packs an atlas with one
    /// <see cref="SpriteAnimation"/> per row.
    /// </summary>
    public async Task<GeneratedSpriteSheet> GenerateSpriteSheetAsync(string character, IReadOnlyList<string> animations, AssetStyle? style = null, SpriteSheetOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(animations);
        if (animations.Count == 0) throw new ArgumentException("Give at least one animation.", nameof(animations));
        var o = options ?? new SpriteSheetOptions();
        var prompts = new AiAssetPrompts(style ?? Style);
        var prompt = prompts.SpriteSheet(character, animations, o.FramesPerAnimation, o.FrameSize, transparent: true);
        var request = ImageRequest.From(prompt, ImageKind.SpriteSheet, character) with
        {
            Seed = o.Seed, Layout = new SheetLayout(animations, o.FramesPerAnimation, o.FrameSize),
        };
        var images = await Generator.GenerateAsync(request, cancellationToken).ConfigureAwait(false);
        return ProcessSpriteSheet(images[0].Image, animations, o, prompt, images[0].Provider);
    }

    /// <summary>The sprite-sheet steps on an existing sheet image (no generation).</summary>
    public static GeneratedSpriteSheet ProcessSpriteSheet(Texture2D raw, IReadOnlyList<string> animations, SpriteSheetOptions? options = null, AssetPrompt? prompt = null, string provider = "local")
    {
        var o = options ?? new SpriteSheetOptions();
        var cleaned = AssetPostProcessor.RemoveBackground(raw, new PostProcessOptions
        {
            BackgroundTolerance = o.BackgroundTolerance,
            Cleanup = new AlphaCleanupOptions { Binary = true, Threshold = 96, MinIslandArea = 6 },
        });

        int rows = animations.Count, cols = o.FramesPerAnimation;
        var detected = SheetSlicer.DetectFrames(cleaned, minGap: 2);
        bool ok = SheetSlicer.Matches(detected, cols, rows);
        var rects = ok ? detected : SheetSlicer.Grid(cleaned.Width, cleaned.Height, cols, rows)
            .Select(r => (IReadOnlyList<RectI>)r.Select(cell => Shrink(cleaned, cell)).ToList()).ToList();

        // One scale for every frame, so the character keeps its size across animations.
        int maxW = rects.SelectMany(r => r).Max(r => r.Width), maxH = rects.SelectMany(r => r).Max(r => r.Height);
        int inner = Math.Max(4, o.FrameSize - (o.OutlineColor != null ? 2 : 0));
        double k = Math.Min(1.0, Math.Min((double)inner / maxW, (double)inner / maxH));

        var scaled = new List<(string Name, Texture2D[] Frames)>();
        for (int r = 0; r < rows; r++)
        {
            var aligned = SheetSlicer.ExtractAligned(cleaned, rects[r]);
            var frames = aligned.Select(f => PixelArt.Downscale(f, Math.Max(1, (int)Math.Round(f.Width * k)), Math.Max(1, (int)Math.Round(f.Height * k)), o.Filter)).ToArray();
            scaled.Add((animations[r], frames));
        }

        var palette = o.FixedPalette ?? (o.PaletteSize > 0 ? Palette.MedianCut(scaled.SelectMany(s => s.Frames), o.PaletteSize) : null);
        var final = new Dictionary<string, Texture2D[]>(StringComparer.Ordinal);
        var packList = new List<(string, IReadOnlyList<Texture2D>)>();
        foreach (var (name, frames) in scaled)
        {
            var done = frames.Select(f =>
            {
                var t = palette?.Apply(f) ?? f;
                if (o.OutlineColor is { } oc) t = PixelArt.Outline(t, oc);
                return ImageOps.PadTo(t, o.FrameSize, o.FrameSize, CanvasAnchor.BottomCenter);
            }).ToArray();
            final[name] = done;
            packList.Add((name, done));
        }
        var (atlas, anims) = SpriteSheetPacker.Pack(packList, o.Fps);
        return new GeneratedSpriteSheet(atlas, anims, final, raw, cleaned, rects, ok, palette,
            prompt ?? new AssetPrompt("", "", cols * o.FrameSize, rows * o.FrameSize, true), provider);
    }

    private static RectI Shrink(Texture2D image, RectI cell)
    {
        var b = ImageOps.OpaqueBounds(image, cell);
        return b.IsEmpty ? cell : b;
    }
}

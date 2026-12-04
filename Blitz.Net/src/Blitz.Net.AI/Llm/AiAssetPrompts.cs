using System.Text;

namespace Blitz.Net.AI.Llm;

/// <summary>
/// A shared art direction. Reusing one style object across every prompt is what keeps generated sprites,
/// tiles and backgrounds looking like they belong to the same game.
/// </summary>
public sealed record AssetStyle
{
    /// <summary>Medium, e.g. "16-bit pixel art", "hand-painted", "flat vector".</summary>
    public string ArtStyle { get; init; } = "16-bit pixel art";
    /// <summary>Camera / projection, e.g. "top-down", "side view", "3/4 isometric".</summary>
    public string Perspective { get; init; } = "side view";
    /// <summary>Palette guidance, e.g. "limited 32-colour palette, warm earth tones".</summary>
    public string Palette { get; init; } = "limited 32-colour palette";
    public string Lighting { get; init; } = "soft light from the top-left";
    /// <summary>Outline treatment, e.g. "1px dark outline".</summary>
    public string Outline { get; init; } = "clean 1px dark outline";
    public string Mood { get; init; } = "cheerful fantasy";
    /// <summary>Pixel-art specific: crisp pixels, no anti-aliasing.</summary>
    public bool PixelPerfect { get; init; } = true;

    public static AssetStyle PixelArt16 { get; } = new();
    public static AssetStyle PixelArt32TopDown { get; } = new() { ArtStyle = "32-bit detailed pixel art", Perspective = "top-down 3/4 view", Palette = "rich 64-colour palette" };
    public static AssetStyle HandPainted { get; } = new() { ArtStyle = "hand-painted digital illustration", Palette = "painterly, saturated colours", Outline = "soft painted edges", PixelPerfect = false };
    public static AssetStyle FlatVector { get; } = new() { ArtStyle = "flat vector game art", Palette = "bold flat colours, minimal gradients", Outline = "no outline, crisp shapes", PixelPerfect = false };
    public static AssetStyle DarkFantasy { get; } = new() { ArtStyle = "16-bit pixel art", Palette = "muted desaturated palette with red accents", Lighting = "dim, high-contrast torch light", Mood = "dark gothic fantasy" };

    internal string Describe() =>
        $"{ArtStyle}, {Perspective}, {Palette}, {Lighting}, {Outline}, {Mood} mood" + (PixelPerfect ? ", crisp pixels, no anti-aliasing, no blur" : "");
}

/// <summary>A ready-to-send image prompt.</summary>
public sealed record AssetPrompt(string Prompt, string NegativePrompt, int Width, int Height, bool TransparentBackground)
{
    public override string ToString() => Prompt;
}

/// <summary>
/// Builds high-quality prompts for 2D asset image generation (sprites, sprite sheets, tiles, backgrounds,
/// icons). Text only: send the result to any image model (e.g. the rodin MCP server or an images API).
/// <code>
/// var prompts = new AiAssetPrompts(AssetStyle.PixelArt16);
/// var p = prompts.SpriteSheet("knight", ["idle", "walk", "attack"], framesPerRow: 6, frameSize: 64);
/// </code>
/// </summary>
public sealed class AiAssetPrompts(AssetStyle? style = null)
{
    public AssetStyle Style { get; set; } = style ?? AssetStyle.PixelArt16;

    private const string BaseNegative = "blurry, jpeg artifacts, watermark, signature, text, logo, cropped, extra limbs, deformed, photorealistic, 3d render";

    private string Negative(bool transparent, string? extra = null)
    {
        var n = BaseNegative;
        if (transparent) n += ", background scenery, floor, cast shadow on ground, gradient background";
        if (Style.PixelPerfect) n += ", anti-aliasing, soft edges, mixed pixel sizes";
        return extra == null ? n : n + ", " + extra;
    }

    private static string Background(bool transparent) => transparent
        ? "isolated on a fully transparent background (alpha), no ground, no shadow"
        : "full scene background";

    /// <summary>A single character/object sprite.</summary>
    public AssetPrompt Sprite(string subject, int size = 64, bool transparent = true, string? pose = null)
    {
        var sb = new StringBuilder();
        sb.Append($"Game sprite of {subject}");
        if (pose != null) sb.Append($", {pose}");
        sb.Append($", {Style.Describe()}, centred in a {size}x{size} canvas with a small margin, readable silhouette at small size, ");
        sb.Append(Background(transparent)).Append('.');
        return new AssetPrompt(sb.ToString(), Negative(transparent), size, size, transparent);
    }

    /// <summary>
    /// A sprite sheet laid out on a strict grid: one animation per row, <paramref name="framesPerRow"/> equal
    /// frames per row, character aligned to the same baseline in every frame (so frames can be sliced by
    /// <c>TextureAtlas</c> without manual offsets).
    /// </summary>
    public AssetPrompt SpriteSheet(string subject, IReadOnlyList<string> animations, int framesPerRow = 6, int frameSize = 64, bool transparent = true)
    {
        int rows = Math.Max(1, animations.Count);
        var sb = new StringBuilder();
        sb.Append($"Sprite sheet of {subject}, {Style.Describe()}. Strict grid of {framesPerRow} columns x {rows} rows, each cell exactly {frameSize}x{frameSize} pixels, no gaps, no borders, no labels. ");
        for (int i = 0; i < animations.Count; i++) sb.Append($"Row {i + 1}: {animations[i]} animation, {framesPerRow} sequential frames. ");
        sb.Append("Same character design, size and proportions in every frame, feet on the same baseline, facing right, smooth looping motion. ");
        sb.Append(Background(transparent)).Append('.');
        return new AssetPrompt(sb.ToString(), Negative(transparent, "inconsistent character, varying scale, overlapping frames, grid lines"), framesPerRow * frameSize, rows * frameSize, transparent);
    }

    /// <summary>A seamless, tileable terrain tile.</summary>
    public AssetPrompt Tile(string material, int size = 32, bool seamless = true)
    {
        var sb = new StringBuilder();
        sb.Append($"Single square game tile of {material}, {Style.Describe()}, {size}x{size} pixels, viewed {Style.Perspective}, fills the entire canvas edge to edge");
        if (seamless) sb.Append(", seamless and tileable on all four sides, no visible seams when repeated, even lighting across the tile");
        sb.Append('.');
        return new AssetPrompt(sb.ToString(), Negative(false, "border, frame, vignette, perspective distortion, objects cut at edges"), size, size, false);
    }

    /// <summary>A tileset sheet: several tiles of a theme on a grid (e.g. ground, edges, corners, decorations).</summary>
    public AssetPrompt Tileset(string theme, IReadOnlyList<string> tiles, int columns = 8, int tileSize = 32)
    {
        int rows = Math.Max(1, (tiles.Count + columns - 1) / columns);
        var sb = new StringBuilder();
        sb.Append($"Tileset sheet for a {theme} level, {Style.Describe()}. Grid of {columns} columns x {rows} rows, each tile exactly {tileSize}x{tileSize} pixels, no spacing. Tiles in reading order: ");
        sb.Append(string.Join(", ", tiles)).Append(". Matching edges so neighbouring tiles connect seamlessly; consistent palette and lighting across all tiles.");
        return new AssetPrompt(sb.ToString(), Negative(false, "labels, grid lines, inconsistent scale"), columns * tileSize, rows * tileSize, false);
    }

    /// <summary>A background, optionally as one parallax layer.</summary>
    public AssetPrompt BackgroundScene(string scene, int width = 640, int height = 360, string? parallaxLayer = null, bool horizontallyTileable = true)
    {
        var sb = new StringBuilder();
        sb.Append($"2D game background: {scene}, {Style.Describe()}, {width}x{height}");
        if (parallaxLayer != null) sb.Append($", only the {parallaxLayer} parallax layer, everything else transparent");
        if (horizontallyTileable) sb.Append(", seamlessly tileable horizontally (left and right edges match)");
        sb.Append(", leaves the lower third clear enough for gameplay readability, no characters.");
        return new AssetPrompt(sb.ToString(), Negative(parallaxLayer != null, "characters, UI, text"), width, height, parallaxLayer != null);
    }

    /// <summary>Back-to-front parallax layer prompts (sky, far, mid, near) for one scene.</summary>
    public IReadOnlyList<AssetPrompt> ParallaxLayers(string scene, int width = 640, int height = 360) =>
    [
        BackgroundScene(scene + ", sky and distant light", width, height, null, true),
        BackgroundScene(scene, width, height, "far (distant silhouettes, low contrast)"),
        BackgroundScene(scene, width, height, "middle (main landmarks)"),
        BackgroundScene(scene, width, height, "near foreground (foliage/props framing the bottom edge, high contrast)"),
    ];

    /// <summary>An inventory / UI icon.</summary>
    public AssetPrompt Icon(string item, int size = 32) =>
        new($"Inventory icon of {item}, {Style.Describe()}, {size}x{size}, centred, slight bevel and highlight, strong silhouette, {Background(true)}.",
            Negative(true), size, size, true);
}

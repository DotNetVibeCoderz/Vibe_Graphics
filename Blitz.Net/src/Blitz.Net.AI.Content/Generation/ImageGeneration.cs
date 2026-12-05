using Blitz.Net.AI.Llm;
using Blitz.Net.Graphics;

namespace Blitz.Net.AI.Content;

/// <summary>What an image request is for. Network models only see the prompt; the offline generator and the
/// post-processing defaults use the kind to decide what to draw and which steps make sense.</summary>
public enum ImageKind : byte
{
    /// <summary>One character or object on a plain or transparent background.</summary>
    Sprite,
    /// <summary>A sprite sheet: one animation per row on a grid (see <see cref="SheetLayout"/>).</summary>
    SpriteSheet,
    /// <summary>A square, ideally seamless terrain tile that fills the canvas edge to edge.</summary>
    Tile,
    /// <summary>A full scene background.</summary>
    Background,
    /// <summary>An inventory or UI icon.</summary>
    Icon,
}

/// <summary>Grid layout of a requested sprite sheet: one animation per row, <see cref="Columns"/> frames per row.</summary>
/// <param name="Animations">Row names in order, e.g. <c>["idle", "walk", "attack"]</c>.</param>
/// <param name="Columns">Frames per row.</param>
/// <param name="FrameSize">Size of one cell in pixels at the requested resolution.</param>
public sealed record SheetLayout(IReadOnlyList<string> Animations, int Columns, int FrameSize)
{
    /// <summary>Number of rows (one per animation).</summary>
    public int Rows => Math.Max(1, Animations.Count);
}

/// <summary>
/// One image generation request. <see cref="Width"/> and <see cref="Height"/> are the size you want the
/// <em>asset</em> to be designed for; services that only produce fixed sizes (gpt-image-1 renders 1024 px and up)
/// pick the closest supported size and the post-processing pipeline scales the result down.
/// </summary>
public sealed record ImageRequest
{
    public ImageRequest(string prompt, int width, int height)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Prompt = prompt; Width = width; Height = height;
    }

    public string Prompt { get; init; }
    /// <summary>Things to avoid. Appended to the prompt as "Avoid: ..." for models without a negative prompt field.</summary>
    public string? NegativePrompt { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public ImageKind Kind { get; init; } = ImageKind.Sprite;
    /// <summary>Ask for an alpha background (gpt-image-1 supports it natively; others get a plain backdrop to key out).</summary>
    public bool TransparentBackground { get; init; } = true;
    /// <summary>Number of variations to return (1 to 10).</summary>
    public int Count { get; init; } = 1;
    /// <summary>Seed for generators that support one (the offline generator always does). Null derives one from the prompt.</summary>
    public int? Seed { get; init; }
    /// <summary>Provider quality hint ("low", "medium", "high", "auto"). Null leaves the service default.</summary>
    public string? Quality { get; init; }
    /// <summary>Set for <see cref="ImageKind.SpriteSheet"/> requests.</summary>
    public SheetLayout? Layout { get; init; }
    /// <summary>The subject without the style text (used by the offline generator to pick what to draw).</summary>
    public string? Subject { get; init; }

    /// <summary>Wraps a prompt built by <see cref="AiAssetPrompts"/>.</summary>
    public static ImageRequest From(AssetPrompt prompt, ImageKind kind, string? subject = null) => new(prompt.Prompt, prompt.Width, prompt.Height)
    {
        NegativePrompt = prompt.NegativePrompt, TransparentBackground = prompt.TransparentBackground, Kind = kind, Subject = subject,
    };

    /// <summary>The prompt with the negative prompt folded in, for services that only take one text field.</summary>
    public string FullPrompt => string.IsNullOrWhiteSpace(NegativePrompt) ? Prompt : Prompt + " Avoid: " + NegativePrompt + ".";
}

/// <summary>One image returned by an <see cref="IImageGenerator"/>.</summary>
/// <param name="Image">Premultiplied pixels, at whatever size the service produced.</param>
/// <param name="Provider">Which generator made it (e.g. "openai", "azure", "procedural").</param>
/// <param name="Prompt">The prompt that was sent.</param>
/// <param name="RevisedPrompt">The service's rewritten prompt, when it reports one.</param>
public sealed record GeneratedImage(Texture2D Image, string Provider, string Prompt, string? RevisedPrompt = null);

/// <summary>
/// A text-to-image service. Implementations: <see cref="OpenAIImageGenerator"/> (OpenAI and Azure OpenAI) and the
/// offline <see cref="ProceduralImageGenerator"/>. Create one from environment variables with
/// <see cref="ImageGeneratorFactory.FromEnvironment"/>.
/// </summary>
public interface IImageGenerator
{
    /// <summary>"openai", "azure", "procedural", ...</summary>
    string Provider { get; }
    /// <summary>Model or deployment name.</summary>
    string Model { get; }
    /// <summary>True when no network is involved (always available, deterministic).</summary>
    bool IsOffline { get; }
    /// <summary>Generates <see cref="ImageRequest.Count"/> images.</summary>
    Task<IReadOnlyList<GeneratedImage>> GenerateAsync(ImageRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Thrown when an image service answers with an error.</summary>
public sealed class ImageGenerationException(string message, int statusCode = 0) : Exception(message)
{
    /// <summary>HTTP status code, or 0 when the failure was not an HTTP error.</summary>
    public int StatusCode { get; } = statusCode;
}

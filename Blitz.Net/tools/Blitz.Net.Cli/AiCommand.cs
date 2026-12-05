using System.Text;
using Blitz.Net.AI.Content;
using Blitz.Net.AI.Llm;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Cli;

/// <summary>
/// <c>blitz ai "&lt;request&gt;" [-o File.cs] [--provider p] [--model m]</c>: streams engine-aware C# from the
/// AI code assistant. The connection comes from BLITZ_LLM_* environment variables; flags override them.
/// Without a configured provider it prints the offline starter template, so the command never dead-ends.
/// </summary>
internal static class AiCommand
{
    public static async Task<int> ExecuteAsync(string[] args)
    {
        if (args.Length > 0 && args[0] == "image") return await AiImageCommand.ExecuteAsync(args[1..]);
        string? request = args.FirstOrDefault(a => !a.StartsWith('-') && !IsOptionValue(args, a));
        if (string.IsNullOrWhiteSpace(request))
            throw new CliException("Usage: blitz ai \"<what to build>\" [-o <File.cs>] [--provider anthropic|azure|openai|deepseek] [--model <name>]");

        string? provider = Cli.Opt(args, "--provider") ?? Environment.GetEnvironmentVariable(LlmClientFactory.ProviderVariable);
        var client = LlmClientFactory.Create(
            provider,
            Cli.Opt(args, "--endpoint") ?? Environment.GetEnvironmentVariable(LlmClientFactory.EndpointVariable),
            Environment.GetEnvironmentVariable(LlmClientFactory.ApiKeyVariable),
            Cli.Opt(args, "--model") ?? Environment.GetEnvironmentVariable(LlmClientFactory.ModelVariable),
            workspaceId: Environment.GetEnvironmentVariable(LlmClientFactory.WorkspaceVariable));

        if (client is null)
        {
            Out.Warn("No AI provider is configured, so this is the offline starter template.");
            Out.Hint($"Set {LlmClientFactory.ProviderVariable} (anthropic, azure, openai or deepseek), {LlmClientFactory.ApiKeyVariable} and, if needed, {LlmClientFactory.ModelVariable} / {LlmClientFactory.EndpointVariable}.");
        }
        else
        {
            Out.Step($"Asking {provider} …");
        }

        var assistant = new AiCodeAssistant(client);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var raw = new StringBuilder();
        try
        {
            await foreach (var chunk in assistant.StreamAsync(request, cts.Token))
            {
                raw.Append(chunk);
                Console.Write(chunk);
            }
        }
        catch (OperationCanceledException)
        {
            Out.Warn("\nStopped.");
            return 130;
        }
        catch (HttpRequestException ex)
        {
            throw new CliException($"The AI provider could not be reached: {ex.Message}");
        }
        Console.WriteLine();

        string? output = Cli.Opt(args, "-o");
        if (output is not null)
        {
            var result = AiCodeAssistant.Parse(raw.ToString());
            File.WriteAllText(output, result.Code);
            Out.Ok($"Saved the code to {Path.GetFullPath(output)}");
        }
        return 0;
    }

    private static bool IsOptionValue(string[] args, string value)
    {
        int i = Array.IndexOf(args, value);
        return i > 0 && args[i - 1].StartsWith('-');
    }
}

/// <summary>
/// <c>blitz ai image "&lt;description&gt;" [--kind sprite|icon|tile|tileset|edges16|sheet] [--size 32] [--style pixel|topdown|dark|painted|vector]
/// [--palette auto|N|pico8|sweetie16|gameboy|off] [--animations idle,walk] [--count N] [--seed N] [-o DIR] [--name NAME] [--raw]
/// [--provider openai|azure|procedural] [--model M] [--endpoint URL]</c>: generates game-ready assets with
/// Blitz.Net.AI.Content. The provider comes from BLITZ_IMAGE_* (flags override); without one the offline procedural
/// generator is used, so the command always produces something.
/// </summary>
internal static class AiImageCommand
{
    private const string Usage = "Usage: blitz ai image \"<description>\" [--kind sprite|icon|tile|tileset|edges16|sheet] [--size 32] [--style pixel|topdown|dark|painted|vector] " +
        "[--palette auto|<n>|pico8|sweetie16|gameboy|off] [--animations idle,walk,attack] [--count 1] [--seed <n>] [-o <dir>] [--name <name>] [--raw] [--provider openai|azure|procedural]";

    private static readonly string[] Flags = ["--kind", "--size", "--style", "--palette", "--animations", "--count", "--seed", "-o", "--name", "--provider", "--model", "--endpoint"];

    public static async Task<int> ExecuteAsync(string[] args)
    {
        string? description = args.Where((a, i) => !a.StartsWith('-') && (i == 0 || !Flags.Contains(args[i - 1]))).FirstOrDefault();
        if (string.IsNullOrWhiteSpace(description)) throw new CliException(Usage);

        string? provider = Cli.Opt(args, "--provider") ?? Environment.GetEnvironmentVariable(ImageGeneratorFactory.ProviderVariable);
        var generator = ImageGeneratorFactory.Create(provider,
            Cli.Opt(args, "--endpoint") ?? Environment.GetEnvironmentVariable(ImageGeneratorFactory.EndpointVariable),
            Environment.GetEnvironmentVariable(ImageGeneratorFactory.ApiKeyVariable),
            Cli.Opt(args, "--model") ?? Environment.GetEnvironmentVariable(ImageGeneratorFactory.ModelVariable),
            Environment.GetEnvironmentVariable(ImageGeneratorFactory.ApiVersionVariable));
        if (generator == null)
        {
            generator = new ProceduralImageGenerator();
            Out.Warn("No image provider is configured, so these are offline procedural placeholders.");
            Out.Hint($"Set {ImageGeneratorFactory.ProviderVariable} (openai or azure), {ImageGeneratorFactory.ApiKeyVariable}, {ImageGeneratorFactory.ModelVariable} and for Azure {ImageGeneratorFactory.EndpointVariable}.");
        }
        else Out.Step($"Generating with {generator.Provider} ({generator.Model}) …");

        string kind = (Cli.Opt(args, "--kind") ?? "sprite").ToLowerInvariant();
        int size = Cli.IntOpt(args, "--size", kind is "tile" or "tileset" or "edges16" ? 16 : 32);
        int count = Math.Clamp(Cli.IntOpt(args, "--count", 1), 1, 10);
        int? seed = Cli.Opt(args, "--seed") is { } sd ? Cli.IntOpt(args, "--seed", 0) : null;
        string dir = Path.GetFullPath(Cli.Opt(args, "-o") ?? ".");
        string name = Cli.Opt(args, "--name") ?? Slug(description);
        var style = (Cli.Opt(args, "--style") ?? "pixel").ToLowerInvariant() switch
        {
            "topdown" or "pixel32" => AssetStyle.PixelArt32TopDown,
            "dark" => AssetStyle.DarkFantasy,
            "painted" or "handpainted" => AssetStyle.HandPainted,
            "vector" or "flat" => AssetStyle.FlatVector,
            _ => AssetStyle.PixelArt16,
        };
        string pal = (Cli.Opt(args, "--palette") ?? "auto").ToLowerInvariant();
        Palette? fixedPalette = Palette.Named(pal);
        int colors = fixedPalette != null || pal == "off" ? 0 : int.TryParse(pal, out int n) ? n : 16;

        var assets = new AiAssetGenerator(generator, style);
        var written = new List<string>();
        try
        {
            switch (kind)
            {
                case "tileset" or "edges16":
                {
                    var mode = kind == "edges16" ? AutoTileMode.Edges16 : AutoTileMode.Blob47;
                    var t = await assets.GenerateTilesetAsync(description, style, new TilesetOptions
                    {
                        TileSize = size, Mode = mode, PaletteSize = colors > 0 ? colors : 0, FixedPalette = fixedPalette, Seed = seed, Columns = mode == AutoTileMode.Blob47 ? 8 : 4,
                    });
                    written.AddRange(AssetExport.SaveTileset(t, dir, name));
                    if (Cli.Has(args, "--raw")) written.Add(AssetExport.SavePng(t.RawFill, Path.Combine(dir, name + ".raw.png")));
                    Out.Ok($"{mode} terrain: {TerrainComposer.TileCount(mode)} tiles of {size}px, seams {t.FillProcessing.SeamBefore?.Ratio:0.0} -> {t.FillProcessing.SeamAfter?.Ratio:0.0}");
                    break;
                }
                case "sheet":
                {
                    var anims = (Cli.Opt(args, "--animations") ?? "idle,walk").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var s = await assets.GenerateSpriteSheetAsync(description, anims, style, new SpriteSheetOptions
                    {
                        FrameSize = size, PaletteSize = colors > 0 ? colors : (fixedPalette == null ? 16 : 0), FixedPalette = fixedPalette, Seed = seed,
                    });
                    written.AddRange(AssetExport.SaveSpriteSheet(s, dir, name));
                    if (Cli.Has(args, "--raw")) written.Add(AssetExport.SavePng(s.Raw, Path.Combine(dir, name + ".raw.png")));
                    Out.Ok($"{s.Atlas.Regions.Count} frames in {s.Animations.Count} animation(s), frames {(s.FramesDetected ? "found by alpha gaps" : "cut on the grid")}");
                    break;
                }
                case "tile":
                {
                    var request = ImageRequest.From(new AiAssetPrompts(style).Tile(description, size), ImageKind.Tile, description) with { Count = count, Seed = seed };
                    var images = await generator.GenerateAsync(request);
                    var post = PostProcessOptions.Tile(size, colors) with { FixedPalette = fixedPalette };
                    for (int i = 0; i < images.Count; i++)
                    {
                        var r = AssetPostProcessor.Process(images[i].Image, post);
                        string file = name + (i > 0 ? "-" + (i + 1) : "");
                        written.Add(AssetExport.SavePng(r.Result, Path.Combine(dir, file + ".png")));
                        if (Cli.Has(args, "--raw")) written.Add(AssetExport.SavePng(images[i].Image, Path.Combine(dir, file + ".raw.png")));
                    }
                    break;
                }
                default:
                {
                    var post = AiAssetGenerator.DefaultSpritePost(style, size) with { FixedPalette = fixedPalette };
                    if (style.PixelPerfect && fixedPalette == null) post = post with { PaletteSize = colors };
                    var s = await assets.GenerateSpriteAsync(description, style, new SpriteOptions { Size = size, Variations = count, Seed = seed, Icon = kind == "icon", PostProcess = post });
                    for (int i = 0; i < s.Variations.Count; i++)
                        written.Add(AssetExport.SavePng(s.Variations[i], Path.Combine(dir, name + (i > 0 ? "-" + (i + 1) : "") + ".png")));
                    if (Cli.Has(args, "--raw")) written.Add(AssetExport.SavePng(s.Raw, Path.Combine(dir, name + ".raw.png")));
                    break;
                }
            }
        }
        catch (ImageGenerationException ex) { throw new CliException(ex.Message); }
        catch (HttpRequestException ex) { throw new CliException($"The image provider could not be reached: {ex.Message}"); }

        foreach (var f in written) Out.Ok("Wrote " + f);
        return 0;
    }

    private static string Slug(string s)
    {
        var chars = s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length == 0 ? "asset" : slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
    }
}

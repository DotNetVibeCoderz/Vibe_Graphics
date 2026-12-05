using System.Net;
using System.Text;
using System.Text.Json;
using Blitz.Net.AI.Content;
using Blitz.Net.AI.Llm;
using Blitz.Net.Graphics;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.AI.Content.Tests;

/// <summary>Captures requests and replies with a canned response.</summary>
internal sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add((request, body));
        return reply(request);
    }

    public static string PngBase64(int w = 4, int h = 4)
    {
        var t = new Texture2D(w, h);
        Array.Fill(t.Pixels, new Blitz.Net.Mathematics.Color(10, 200, 30).Packed);
        using var ms = new MemoryStream();
        t.SavePng(ms);
        return Convert.ToBase64String(ms.ToArray());
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}

public class OpenAIImageGeneratorTests
{
    [Fact]
    public async Task OpenAIRequestIsWellFormedAndBase64IsDecoded()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json($$"""{"created":1,"data":[{"b64_json":"{{FakeHandler.PngBase64(6, 5)}}","revised_prompt":"a slime"}]}"""));
        var gen = OpenAIImageGenerator.ForOpenAI("sk-test", http: new HttpClient(handler));
        var images = await gen.GenerateAsync(new ImageRequest("a red slime", 64, 64) { NegativePrompt = "blurry", Quality = "low" });

        Assert.Single(images);
        Assert.Equal(6, images[0].Image.Width);
        Assert.Equal("a slime", images[0].RevisedPrompt);
        Assert.Equal("openai", images[0].Provider);

        var (req, body) = handler.Requests[0];
        Assert.Equal("https://api.openai.com/v1/images/generations", req.RequestUri!.ToString());
        Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
        using var doc = JsonDocument.Parse(body);
        var r = doc.RootElement;
        Assert.Equal("gpt-image-1", r.GetProperty("model").GetString());
        Assert.Equal("1024x1024", r.GetProperty("size").GetString());
        Assert.Equal("transparent", r.GetProperty("background").GetString());
        Assert.Equal("low", r.GetProperty("quality").GetString());
        Assert.Contains("Avoid: blurry", r.GetProperty("prompt").GetString());
        Assert.False(r.TryGetProperty("response_format", out _)); // gpt-image models reject it
    }

    [Fact]
    public async Task AzureUsesDeploymentUrlAndApiKeyHeader()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json($$"""{"data":[{"b64_json":"{{FakeHandler.PngBase64()}}"}]}"""));
        var gen = OpenAIImageGenerator.ForAzure("https://res.openai.azure.com/", "key123", "my-image", http: new HttpClient(handler));
        await gen.GenerateAsync(new ImageRequest("tile", 32, 32) { TransparentBackground = false });
        var (req, body) = handler.Requests[0];
        Assert.Equal($"https://res.openai.azure.com/openai/deployments/my-image/images/generations?api-version={OpenAIImageGenerator.DefaultAzureApiVersion}", req.RequestUri!.ToString());
        Assert.Equal("key123", req.Headers.GetValues("api-key").Single());
        Assert.Null(req.Headers.Authorization);
        using var doc = JsonDocument.Parse(body);
        Assert.False(doc.RootElement.TryGetProperty("model", out _));
        Assert.False(doc.RootElement.TryGetProperty("background", out _));
        Assert.Equal("azure", gen.Provider);
    }

    [Fact]
    public void AzureV1EndpointKeepsTheModelField()
    {
        var gen = OpenAIImageGenerator.ForAzure("https://res.openai.azure.com/openai/v1", "k", "gpt-image-1");
        Assert.Equal("https://res.openai.azure.com/openai/v1/images/generations", gen.Options.RequestUrl);
        Assert.True(gen.Options.SendModel);
    }

    [Fact]
    public void SizeMapsToTheClosestSupportedAspect()
    {
        var gen = OpenAIImageGenerator.ForOpenAI("k");
        Assert.Equal((1536, 1024), gen.ChooseSize(384, 64));   // a wide sprite sheet
        Assert.Equal((1024, 1536), gen.ChooseSize(32, 96));
        Assert.Equal((1024, 1024), gen.ChooseSize(64, 64));
        var dalle = OpenAIImageGenerator.ForOpenAI("k", "dall-e-2");
        Assert.Contains("\"response_format\":\"b64_json\"", dalle.BuildRequestJson(new ImageRequest("x", 64, 64)));
    }

    [Fact]
    public async Task ErrorsCarryTheServiceMessage()
    {
        var handler = new FakeHandler(_ => FakeHandler.Json("""{"error":{"message":"Your request was rejected by the safety system."}}""", HttpStatusCode.BadRequest));
        var gen = OpenAIImageGenerator.ForOpenAI("k", http: new HttpClient(handler));
        var ex = await Assert.ThrowsAsync<ImageGenerationException>(() => gen.GenerateAsync(new ImageRequest("x", 8, 8)));
        Assert.Equal(400, ex.StatusCode);
        Assert.Contains("safety system", ex.Message);
    }

    [Fact]
    public async Task UrlResponsesAreDownloaded()
    {
        string png = FakeHandler.PngBase64(3, 3);
        var handler = new FakeHandler(r => r.Method == HttpMethod.Get
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Convert.FromBase64String(png)) }
            : FakeHandler.Json("""{"data":[{"url":"https://files.example/img.png"}]}"""));
        var gen = OpenAIImageGenerator.ForOpenAI("k", "dall-e-3", http: new HttpClient(handler));
        var images = await gen.GenerateAsync(new ImageRequest("x", 8, 8));
        Assert.Equal(3, images[0].Image.Width);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public void FactoryReadsProviderSettings()
    {
        Assert.Null(ImageGeneratorFactory.Create(null, null, null, null));
        Assert.Null(ImageGeneratorFactory.Create("openai", null, "", null));          // no key
        Assert.Null(ImageGeneratorFactory.Create("azure", null, "k", "dep"));         // no endpoint
        Assert.IsType<ProceduralImageGenerator>(ImageGeneratorFactory.Create("procedural", null, null, null));
        var az = Assert.IsType<OpenAIImageGenerator>(ImageGeneratorFactory.Create("azure", "https://x.openai.azure.com", "k", "img", "2025-01-01"));
        Assert.EndsWith("api-version=2025-01-01", az.Options.RequestUrl);
        Assert.Throws<ArgumentException>(() => ImageGeneratorFactory.Create("midjourney", null, "k", null));
    }
}

public class ProceduralGeneratorTests
{
    [Fact]
    public void SameRequestGivesIdenticalPixels()
    {
        var gen = new ProceduralImageGenerator();
        var req = new ImageRequest("green slime, pixel art", 32, 32) { Subject = "green slime" };
        var a = gen.Generate(req)[0].Image;
        var b = gen.Generate(req)[0].Image;
        Assert.Equal(a.Pixels, b.Pixels);
        var c = gen.Generate(req with { Seed = 99 })[0].Image;
        Assert.NotEqual(a.Pixels, c.Pixels);
        var variations = gen.Generate(req with { Count = 3 });
        Assert.Equal(3, variations.Count);
        Assert.NotEqual(variations[0].Image.Pixels, variations[1].Image.Pixels);
    }

    [Fact]
    public void RawOutputLooksLikeAModelResult()
    {
        var img = new ProceduralImageGenerator().Render(new ImageRequest("knight", 32, 32));
        Assert.Equal(128, img.Width);                 // rendered large (RawScale 4)
        Assert.False(Pixels.HasTransparency(img));    // on a plain backdrop, to be keyed out
        var clean = new ProceduralImageGenerator { SimulateRawOutput = false }.Render(new ImageRequest("knight", 32, 32));
        Assert.Equal(32, clean.Width);
        Assert.True(Pixels.HasTransparency(clean));
    }

    [Theory]
    [InlineData("a cute green slime", ProceduralArchetype.Slime)]
    [InlineData("Blue Knight with sword", ProceduralArchetype.Knight)]
    [InlineData("health potion", ProceduralArchetype.Potion)]
    [InlineData("an unknown thing", ProceduralArchetype.Creature)]
    public void ArchetypesComeFromKeywords(string text, ProceduralArchetype expected) =>
        Assert.Equal(expected, ProceduralImageGenerator.ArchetypeFor(text));

    [Fact]
    public void TilesAreNotSeamlessRawButFixable()
    {
        var raw = new ProceduralImageGenerator().Render(new ImageRequest("grass", 16, 16) { Kind = ImageKind.Tile, TransparentBackground = false });
        var before = Seamless.Measure(raw);
        var after = Seamless.Measure(Seamless.MakeTileable(raw));
        Assert.True(after.Ratio < before.Ratio, $"{before} -> {after}");
    }
}

public class AiAssetGeneratorTests
{
    private static readonly AiAssetGenerator Offline = new(new ProceduralImageGenerator());

    [Fact]
    public async Task SpriteComesOutAsPixelArt()
    {
        var s = await Offline.GenerateSpriteAsync("red mushroom", AssetStyle.PixelArt16, new SpriteOptions { Size = 32 });
        Assert.Equal(32, s.Sprite.Width);
        Assert.Equal(32, s.Sprite.Height);
        Assert.True(Pixels.HasTransparency(s.Sprite));
        Assert.All(s.Sprite.Pixels, p => Assert.True(p >> 24 is 0 or 255)); // binary alpha
        Assert.True(Palette.CountColors(s.Sprite) <= 17);                    // 16 + outline
        Assert.Equal(AssetPostProcessor.Raw, s.Processing.Stages[0].Name);
        Assert.NotNull(s.Processing.Stage(AssetPostProcessor.Outlined));
        Assert.Equal("procedural", s.Provider);
        Assert.Contains("mushroom", s.Prompt.Prompt);
    }

    [Fact]
    public async Task SmoothStylesSkipThePixelArtSteps()
    {
        var s = await Offline.GenerateSpriteAsync("gold coin", AssetStyle.HandPainted, new SpriteOptions { Size = 48 });
        Assert.Equal(48, s.Sprite.Width);
        Assert.Null(s.Processing.Palette);
        Assert.Null(s.Processing.Stage(AssetPostProcessor.Outlined));
    }

    [Fact]
    public async Task TilesetIsABlob47SetOverASeamlessFill()
    {
        var t = await Offline.GenerateTilesetAsync("mossy cobblestone");
        Assert.Equal(AutoTileMode.Blob47, t.Mode);
        Assert.Equal(47, t.TileSet.Count);
        Assert.Equal(16, t.Fill.Width);
        Assert.True(t.FillProcessing.SeamAfter!.Value.IsSeamless(2.0f), t.FillProcessing.SeamAfter.ToString());
        Assert.True(Palette.CountColors(t.Fill) <= 12);
        var tiler = t.CreateAutoTiler();
        var map = new TileMap(t.TileSet);
        for (int y = 2; y < 6; y++) for (int x = 2; x < 6; x++) map.SetTile(x, y, 47);
        tiler.Refresh(map, new Blitz.Net.Mathematics.RectI(0, 0, 8, 8));
        Assert.Equal(47, map.GetTile(3, 3));                     // interior
        Assert.NotEqual(47, map.GetTile(2, 2));                  // corner variant
    }

    [Fact]
    public async Task SpriteSheetIsSlicedPackedAndAnimated()
    {
        var sheet = await Offline.GenerateSpriteSheetAsync("green slime", ["idle", "walk", "attack"], options: new SpriteSheetOptions { FrameSize = 32, FramesPerAnimation = 4 });
        Assert.True(sheet.FramesDetected);
        Assert.Equal(3, sheet.Animations.Count);
        Assert.All(sheet.Animations.Values, a => Assert.Equal(4, a.Frames.Length));
        Assert.Equal(12, sheet.Atlas.Regions.Count);
        Assert.All(sheet.Frames["walk"], f => Assert.Equal(32, f.Width));
        Assert.NotNull(sheet.Palette);
        // One shared palette across every frame.
        var colors = sheet.Palette!.Colors.Select(c => c.Packed).ToHashSet();
        colors.Add(new Blitz.Net.Mathematics.Color(24, 18, 36).Packed);
        Assert.All(sheet.Frames.Values.SelectMany(f => f).SelectMany(f => f.Pixels).Where(p => p >> 24 != 0), p => Assert.Contains(p, colors));
    }

    [Fact]
    public async Task SheetFallsBackToTheGridWithoutGaps()
    {
        // A sheet with no transparent gaps (one solid block) cannot be detected; the grid is used.
        var solid = new Texture2D(64, 32);
        for (int y = 4; y < 28; y++) for (int x = 0; x < 64; x++) solid.SetPixel(x, y, new Blitz.Net.Mathematics.Color(200, 40, 40));
        var sheet = AiAssetGenerator.ProcessSpriteSheet(solid, ["idle"], new SpriteSheetOptions { FramesPerAnimation = 2, FrameSize = 16 });
        Assert.False(sheet.FramesDetected);
        Assert.Equal(2, sheet.Animations["idle"].Frames.Length);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ExportWritesPngAtlasAndAnimationJson()
    {
        var sheet = await Offline.GenerateSpriteSheetAsync("robot", ["idle"], options: new SpriteSheetOptions { FramesPerAnimation = 3 });
        string dir = Path.Combine(Path.GetTempPath(), "blitz-aicontent-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var files = AssetExport.SaveSpriteSheet(sheet, dir, "robot");
            Assert.All(files, f => Assert.True(File.Exists(f)));
            var atlas = TextureAtlas.LoadJson(Texture2D.LoadPng(files[0]), File.ReadAllText(files[1]));
            Assert.Equal(3, atlas.Regions.Count);
            using var anims = JsonDocument.Parse(File.ReadAllText(files[2]));
            Assert.Equal(3, anims.RootElement.GetProperty("animations").GetProperty("idle").GetProperty("frames").GetArrayLength());

            var tiles = await Offline.GenerateTilesetAsync("snow", options: new TilesetOptions { Mode = AutoTileMode.Edges16 });
            var tf = AssetExport.SaveTileset(tiles, dir, "snow");
            Assert.Contains("\"Edges16\"", File.ReadAllText(tf[1]));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}

public class LiveImageTests
{
    /// <summary>Runs only when BLITZ_IMAGE_PROVIDER / _API_KEY (and _ENDPOINT for Azure) are set; otherwise passes as skipped-by-design.</summary>
    [Fact]
    public async Task LiveProviderGeneratesASprite()
    {
        var gen = ImageGeneratorFactory.FromEnvironment();
        if (gen == null || gen.IsOffline) return; // no live provider configured: nothing to check
        var assets = new AiAssetGenerator(gen);
        var s = await assets.GenerateSpriteAsync("green slime", AssetStyle.PixelArt16, new SpriteOptions { Size = 32 });
        Assert.Equal(32, s.Sprite.Width);
        Assert.True(s.Raw.Width >= 256);
        Assert.True(Pixels.HasTransparency(s.Sprite));
        string? dir = Environment.GetEnvironmentVariable("BLITZ_IMAGE_TEST_OUTPUT");
        if (dir != null)
        {
            AssetExport.SavePng(s.Raw, Path.Combine(dir, "live-raw.png"));
            AssetExport.SavePng(s.Sprite, Path.Combine(dir, "live-sprite.png"));
        }
    }
}

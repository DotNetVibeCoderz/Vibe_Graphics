using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Xunit.Abstractions;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Blitz.Net.Content.Tests;

/// <summary>A temporary project folder with generated art.</summary>
internal sealed class TempProject : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "blitz-content-" + Guid.NewGuid().ToString("N")[..8]);

    public TempProject() => Directory.CreateDirectory(Root);

    public string Path_(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));

    public void Png(string rel, int w, int h, int seed)
    {
        var t = new Texture2D(w, h);
        var rng = new Random(seed);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            t.SetPixel(x, y, new Color((x * 255 / w + seed * 40) % 256, (y * 255 / h) % 256, rng.Next(40, 90), (x + y) % 7 == 0 ? 128 : 255));
        t.MarkDirty();
        Directory.CreateDirectory(Path.GetDirectoryName(Path_(rel))!);
        t.SavePng(Path_(rel));
    }

    public void Write(string rel, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path_(rel))!);
        File.WriteAllText(Path_(rel), text);
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}

public class ManifestTests
{
    [Fact]
    public void ParsesEverySection()
    {
        var m = ContentManifest.Parse("""
            {
              // comments and trailing commas are allowed
              "output": "out",
              "atlases": [{ "name": "chars", "inputs": ["art/**/*.png"], "padding": 2, "maxSize": 1024, "compression": "bc7" }],
              "textures": [{ "inputs": ["bg/*.png"], "maxSize": 512, "compression": "bc1", "premultiply": false }],
              "audio": [{ "inputs": ["sfx/*.ogg"], "sampleRate": 48000, "channels": 1, "bits": 32 }],
              "copy": [{ "inputs": ["data/*.json"], "to": "data" },],
            }
            """);
        Assert.Equal("out", m.Output);
        Assert.Equal(("chars", 2, 1024, "bc7"), (m.Atlases[0].Name, m.Atlases[0].Padding, m.Atlases[0].MaxSize, m.Atlases[0].Compression));
        Assert.False(m.Textures[0].Premultiply);
        Assert.Equal((48000, 1, 32), (m.Audio[0].SampleRate, m.Audio[0].Channels, m.Audio[0].Bits));
        Assert.Equal("data", m.Copy[0].To);
        Assert.Equal(m.ToJson(), ContentManifest.Parse(m.ToJson()).ToJson());
    }

    [Theory]
    [InlineData("""{ "atlasses": [] }""", "atlasses")]
    [InlineData("""{ "textures": [{ "inputs": ["a.png"], "compression": "astc" }] }""", "astc")]
    [InlineData("""{ "atlases": [{ "name": "a", "inputs": ["x"] }, { "name": "A", "inputs": ["y"] }] }""", "twice")]
    [InlineData("""{ "atlases": [{ "name": "a", "inputs": [] }] }""", "no \"inputs\"")]
    [InlineData("""{ "audio": [{ "inputs": ["a.ogg"], "bits": 8 }] }""", "16 or 32")]
    public void BadManifestsExplainThemselves(string json, string expected)
    {
        var e = Assert.Throws<ContentException>(() => ContentManifest.Parse(json));
        Assert.Contains(expected, e.Message);
    }

    [Theory]
    [InlineData("art/**/*.png", "art/a.png", true)]
    [InlineData("art/**/*.png", "art/x/y/b.PNG", true)]
    [InlineData("art/*.png", "art/x/b.png", false)]
    [InlineData("./art/?.png", "art/c.png", true)]
    [InlineData("**/*.json", "data/levels/1.json", true)]
    [InlineData("**/*.json", "top.json", true)]
    public void GlobsMatch(string pattern, string path, bool match) => Assert.Equal(match, Glob.ToRegex(pattern).IsMatch(path));
}

public class BuilderTests(ITestOutputHelper output)
{
    private const string Manifest = """
        {
          "output": "bin/Content",
          "atlases": [{ "name": "sprites", "inputs": ["art/sprites/**/*.png"], "padding": 1, "maxSize": 512 }],
          "textures": [{ "inputs": ["art/bg/*.png"], "maxSize": 32 }],
          "copy": [{ "inputs": ["data/*.json"], "to": "data" }]
        }
        """;

    private static TempProject Project()
    {
        var p = new TempProject();
        p.Write("content.json", Manifest);
        p.Png("art/sprites/hero.png", 20, 24, 1);
        p.Png("art/sprites/enemies/bat.png", 16, 12, 2);
        p.Png("art/sprites/enemies/slime.png", 18, 14, 3);
        p.Png("art/bg/sky.png", 64, 40, 4);
        p.Png("art/bg/hills.png", 24, 20, 5);
        p.Write("data/level1.json", "{\"w\":10}");
        return p;
    }

    [Fact]
    public void IncrementalRebuildSkipsUnchangedInputs()
    {
        using var p = Project();
        string manifest = p.Path_("content.json");
        var r1 = ContentBuilder.Build(manifest);
        output.WriteLine($"first: {string.Join(", ", r1.Built)} ({r1.Elapsed.TotalMilliseconds:0} ms, native {AssetsRuntime.IsAvailable})");
        Assert.Equal(4, r1.Built.Count); // atlas + 2 textures + 1 copy
        Assert.Empty(r1.Skipped);
        Assert.Contains("sprites.png", r1.Outputs);
        Assert.Contains("art/bg/sky.png", r1.Outputs);
        Assert.Contains("data/level1.json", r1.Outputs);

        var r2 = ContentBuilder.Build(manifest);
        Assert.Empty(r2.Built);
        Assert.Equal(4, r2.Skipped.Count);
        Assert.Equal(r1.Outputs, r2.Outputs);

        // Change one input: only its item rebuilds (here the atlas that contains it).
        p.Png("art/sprites/enemies/bat.png", 16, 12, 9);
        var r3 = ContentBuilder.Build(manifest);
        Assert.Equal(["atlas:sprites"], r3.Built);
        Assert.Equal(3, r3.Skipped.Count);

        // A deleted output is rebuilt even though the input did not change.
        File.Delete(p.Path_("bin/Content/art/bg/hills.png"));
        var r4 = ContentBuilder.Build(manifest);
        Assert.Equal(["texture:art/bg/hills.png"], r4.Built);

        // A removed input removes its outputs.
        File.Delete(p.Path_("art/bg/hills.png"));
        var r5 = ContentBuilder.Build(manifest);
        Assert.Contains("art/bg/hills.png", r5.Removed);
        Assert.False(File.Exists(p.Path_("bin/Content/art/bg/hills.png")));

        // Settings are part of the hash.
        p.Write("content.json", Manifest.Replace("\"maxSize\": 32", "\"maxSize\": 16"));
        var r6 = ContentBuilder.Build(manifest);
        Assert.Equal(["texture:art/bg/sky.png"], r6.Built);
        var sky = Texture2D.LoadPng(p.Path_("bin/Content/art/bg/sky.png"));
        Assert.Equal((16, 10), (sky.Width, sky.Height));

        Assert.True(ContentBuilder.Clean(manifest) >= 3);
        Assert.False(File.Exists(p.Path_("bin/Content/sprites.png")));
    }

    [Fact]
    public void AtlasMatchesAtlasPacker()
    {
        using var p = Project();
        var result = ContentBuilder.Build(p.Path_("content.json"));
        var built = Texture2D.LoadPng(Path.Combine(result.OutputDirectory, "sprites.png"));
        string json = File.ReadAllText(Path.Combine(result.OutputDirectory, "sprites.json"));

        var packer = new AtlasPacker { Padding = 1, MaxSize = 512 };
        packer.Add("hero", Texture2D.LoadPng(p.Path_("art/sprites/hero.png")));
        packer.Add("enemies/bat", Texture2D.LoadPng(p.Path_("art/sprites/enemies/bat.png")));
        packer.Add("enemies/slime", Texture2D.LoadPng(p.Path_("art/sprites/enemies/slime.png")));
        var expected = packer.Pack();

        Assert.Equal((expected.Texture.Width, expected.Texture.Height), (built.Width, built.Height));
        Assert.Equal(expected.Texture.Pixels, built.Pixels);
        Assert.Equal(expected.ToJson(), json);
    }

    [Fact]
    public void NativeAndManagedDecodeAgree()
    {
        if (!AssetsRuntime.IsAvailable) { output.WriteLine("SKIPPED: " + AssetsRuntime.UnavailableReason); return; }
        using var p = Project();
        var bytes = File.ReadAllBytes(p.Path_("art/bg/sky.png"));
        var native = TextureTools.DecodePng(bytes);
        AssetsRuntime.ForceManaged = true;
        try
        {
            var managed = TextureTools.DecodePng(bytes);
            Assert.Equal(managed.Pixels, native.Pixels);
        }
        finally { AssetsRuntime.ForceManaged = false; }
    }

    [Fact]
    public void ManagedFallbackBuildsEverythingButCompression()
    {
        using var p = Project();
        AssetsRuntime.ForceManaged = true;
        try
        {
            var r = ContentBuilder.Build(p.Path_("content.json"));
            Assert.Equal(4, r.Built.Count);
            Assert.False(TextureTools.CanCompress);
            p.Write("content.json", Manifest.Replace("\"maxSize\": 32", "\"maxSize\": 32, \"compression\": \"bc7\""));
            var e = Assert.Throws<ContentException>(() => ContentBuilder.Build(p.Path_("content.json")));
            Assert.Contains("unavailable", e.Message);
        }
        finally { AssetsRuntime.ForceManaged = false; }
    }
}

public class CompressionTests(ITestOutputHelper output)
{
    private static Texture2D Photo(int w, int h, bool opaque = false)
    {
        // Smooth gradients plus mild noise: typical game art, harder than flat colors.
        var t = new Texture2D(w, h);
        var rng = new Random(11);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int n = rng.Next(-6, 7);
            t.SetPixel(x, y, new Color(Math.Clamp(x * 255 / w + n, 0, 255), Math.Clamp(y * 255 / h + n, 0, 255), Math.Clamp(128 + (int)(60 * Math.Sin(x * 0.2) * Math.Cos(y * 0.15)) + n, 0, 255),
                opaque ? 255 : 255 - (x * 2 + y) % 64));
        }
        t.MarkDirty();
        return t;
    }

    [Theory]
    [InlineData(BcFormat.Bc7, 38.0)]
    [InlineData(BcFormat.Bc3, 30.0)]
    [InlineData(BcFormat.Bc1, 30.0)] // BC1 has 1-bit alpha: measured on opaque art
    public void RoundTripPsnr(BcFormat format, double minimum)
    {
        if (!AssetsRuntime.IsAvailable) { output.WriteLine("SKIPPED: " + AssetsRuntime.UnavailableReason); return; }
        var src = Photo(130, 70, opaque: format == BcFormat.Bc1); // not a multiple of 4 on purpose
        var data = TextureTools.CompressBc(src, format);
        Assert.Equal(TextureTools.CompressedSize(format, 130, 70), data.Length);
        var back = TextureTools.DecompressBc(data, 130, 70, format);
        double psnr = TextureTools.Psnr(src, back);
        output.WriteLine($"{format}: {psnr:0.00} dB, {data.Length} bytes vs {src.Pixels.Length * 4} raw");
        Assert.True(psnr > minimum, $"{format} PSNR {psnr:0.00} dB <= {minimum}");
    }

    [Fact]
    public void CompressedTextureRuleWritesDds()
    {
        if (!AssetsRuntime.IsAvailable) { output.WriteLine("SKIPPED: " + AssetsRuntime.UnavailableReason); return; }
        using var p = new TempProject();
        p.Png("art/a.png", 30, 18, 1);
        p.Write("content.json", """{ "textures": [{ "inputs": ["art/*.png"], "compression": "bc7" }] }""");
        var r = ContentBuilder.Build(p.Path_("content.json"));
        Assert.Contains("art/a.dds", r.Outputs);
        var bytes = File.ReadAllBytes(Path.Combine(r.OutputDirectory, "art/a.dds"));
        Assert.Equal("DDS "u8.ToArray(), bytes[..4]);
        Assert.Equal(148 + TextureTools.CompressedSize(BcFormat.Bc7, 30, 18), bytes.Length);
    }
}

public class AudioTests(ITestOutputHelper output)
{
    private static string Ogg => Path.Combine(AppContext.BaseDirectory, "TestData", "music.ogg");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DecodesOggAndTranscodesToWav(bool managed)
    {
        if (!managed && !AssetsRuntime.IsAvailable) { output.WriteLine("SKIPPED: " + AssetsRuntime.UnavailableReason); return; }
        AssetsRuntime.ForceManaged = managed;
        try
        {
            var a = AudioTools.Decode(File.ReadAllBytes(Ogg), "ogg");
            output.WriteLine($"{(managed ? "managed" : "native")}: {a.Channels} ch, {a.SampleRate} Hz, {a.Frames} frames");
            Assert.InRange(a.Channels, 1, 2);
            Assert.True(a.Frames > a.SampleRate / 2);
            Assert.Contains(a.Samples, s => Math.Abs(s) > 0.01f);

            var r = AudioTools.Resample(a, 22050);
            Assert.InRange(r.Frames, a.Frames * 22050L / a.SampleRate - 2, a.Frames * 22050L / a.SampleRate + 2);
            var wav = AudioTools.EncodeWav(AudioTools.ToChannels(r, 1));
            var back = AudioTools.Decode(wav, "wav");
            Assert.Equal((1, 22050, r.Frames), (back.Channels, back.SampleRate, back.Frames));
        }
        finally { AssetsRuntime.ForceManaged = false; }
    }

    [Fact]
    public void AudioRuleWritesWav()
    {
        using var p = new TempProject();
        Directory.CreateDirectory(p.Path_("sfx"));
        File.Copy(Ogg, p.Path_("sfx/music.ogg"));
        p.Write("content.json", """{ "audio": [{ "inputs": ["sfx/*.ogg"], "sampleRate": 48000 }] }""");
        var r = ContentBuilder.Build(p.Path_("content.json"));
        Assert.Equal(["sfx/music.wav"], r.Outputs);
        var wav = AudioTools.Decode(File.ReadAllBytes(Path.Combine(r.OutputDirectory, "sfx/music.wav")), "wav");
        Assert.Equal(48000, wav.SampleRate);
    }
}

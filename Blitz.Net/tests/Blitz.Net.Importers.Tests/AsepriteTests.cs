using Blitz.Net.Animation;
using Blitz.Net.Graphics;
using Blitz.Net.Importers.Aseprite;
using Blitz.Net.Importers.Tests.Helpers;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Importers.Tests;

public class AsepriteTests
{
    private static AsepriteFile Hero() => AsepriteFile.Load(TestAssets.Get("hero.aseprite"));

    [Fact]
    public void ParsesHeaderLayersTagsSlicesAndUserData()
    {
        var f = Hero();
        Assert.Equal(32, f.Width);
        Assert.Equal(32, f.Height);
        Assert.Equal(AsepriteColorDepth.Rgba, f.ColorDepth);
        Assert.Equal(10, f.Frames.Count);
        Assert.Equal(420, f.Frames[0].DurationMs);
        Assert.Equal(["Shadow", "Body", "Guides"], f.Layers.Select(l => l.Name));
        Assert.Equal(110, f.Layers[0].Opacity);
        Assert.Equal("drop shadow", f.Layers[0].UserData?.Text);
        Assert.False(f.Layers[2].IsVisible);
        Assert.Equal(["idle", "run", "jump", "moonwalk", "hop"], f.Tags.Select(t => t.Name));
        Assert.Equal(AsepriteLoopDirection.PingPong, f.Tags[2].Direction);
        Assert.Equal(2, f.Tags[4].Repeat);
        Assert.Equal("loop", f.Tags[1].UserData?.Text);
        Assert.Equal(new Color(255, 196, 0), f.Tags[1].Color);
        var hit = f.Slices.Single(s => s.Name == "hitbox");
        Assert.Equal(new RectI(9, 2, 15, 28), hit.Keys[0].Bounds);
        Assert.Equal((7, 28), hit.Keys[0].Pivot);
        Assert.Equal(new Color(255, 0, 0), hit.UserData?.Color);
        Assert.True(f.Slices.Single(s => s.Name == "badge").IsNineSlice);
        Assert.Equal(0, f.Frames[3].Cels.First(c => c.LayerIndex == 0).LinkedFrame);
    }

    [Fact]
    public void CompositesVisibleLayersWithOpacityAndLinkedCels()
    {
        var sprite = AsepriteImporter.Import(Hero());
        Assert.Equal(10, sprite.Frames.Length);
        Assert.Equal(32, sprite.FrameWidth);
        // Shadow (layer opacity 110) lands on every frame, frame 0 directly and the rest through linked cels.
        foreach (int frame in new[] { 0, 3, 9 })
            Assert.InRange(TestAssets.Alpha(sprite.Frames[frame], 7, 29), 100, 120);
        // The hidden "Guides" layer draws a red diagonal; it must not be composited.
        Assert.Equal(0, TestAssets.Alpha(sprite.Frames[0], 0, 0));
        var withHidden = AsepriteImporter.Import(Hero(), new AsepriteImportOptions { IncludeHiddenLayers = true });
        Assert.Equal(255, TestAssets.Alpha(withHidden.Frames[0], 0, 0));
        // Layer filter: only the shadow.
        var shadowOnly = AsepriteImporter.Import(Hero(), new AsepriteImportOptions { LayerFilter = l => l.Name == "Shadow" });
        Assert.Equal(0, TestAssets.Alpha(shadowOnly.Frames[2], 16, 10));
        Assert.NotEqual(0, TestAssets.Alpha(sprite.Frames[2], 16, 10));
    }

    [Fact]
    public void BuildsAnimationsFromTagsWithPerFrameDurations()
    {
        var sprite = AsepriteImporter.Import(Hero());
        Assert.Equal(5, sprite.Animations.Count);
        var idle = sprite.Animations["idle"];
        Assert.Equal([0.42f, 0.3f], idle.Durations);
        Assert.Equal(LoopMode.Loop, idle.Loop);
        var run = sprite.Animations["run"];
        Assert.Equal(6, run.Frames.Length);
        Assert.Equal(0.09f, run.Durations[1], 4);
        Assert.Equal(LoopMode.PingPong, sprite.Animations["jump"].Loop);
        var moon = sprite.Animations["moonwalk"];
        Assert.Equal(sprite.Frames[7], moon.Frames[0]);
        Assert.Equal(sprite.Frames[2], moon.Frames[^1]);
        var hop = sprite.Animations["hop"];
        Assert.Equal(LoopMode.Once, hop.Loop);
        Assert.Equal([sprite.Frames[8], sprite.Frames[9], sprite.Frames[8], sprite.Frames[9]], hop.Frames);

        var node = sprite.CreateSprite("run");
        Assert.Equal("run", node.Animator.Current!.Name);
        node.Animator.Update(0.085f);
        Assert.Equal(1, node.Animator.FrameIndex);
    }

    [Fact]
    public void ExposesSlicesAsAtlasRegions()
    {
        var sprite = AsepriteImporter.Import(Hero());
        var badge = sprite.Slices["badge"];
        Assert.Equal(new RectI(2, 2, 8, 7), badge.Center);
        Assert.Equal(2, badge.NineSliceBorder);
        Assert.True(sprite.Atlas.TryGet("badge", out var region));
        Assert.Equal(12, region.Width);
        Assert.Equal(new System.Numerics.Vector2(7, 28), sprite.Slices["hitbox"].Pivot);
        Assert.True(sprite.Atlas.TryGet("frame_9", out _));
    }

    [Fact]
    public void ReadsIndexedAndGrayscaleDocuments()
    {
        var indexed = new AsepriteWriter { Width = 2, Height = 2, Depth = AsepriteColorDepth.Indexed, TransparentIndex = 0 };
        indexed.Palette.AddRange([new Color(0, 0, 0, 255), new Color(255, 0, 0), new Color(0, 255, 0)]);
        indexed.Layers.Add(new AsepriteWriter.Layer { Name = "L" });
        indexed.Frames.Add(new AsepriteWriter.Frame { Cels = { new AsepriteWriter.Cel { Width = 2, Height = 2, Pixels = [0, 1, 2, 1], Compress = false } } });
        var sprite = AsepriteImporter.Import(AsepriteFile.Read(indexed.Write()));
        Assert.Equal(0, TestAssets.Alpha(sprite.Frames[0], 0, 0)); // transparent index
        Assert.Equal(new Color(255, 0, 0).Premultiplied(), TestAssets.Pixel(sprite.Frames[0], 1, 0)); // palette 1
        Assert.Equal(new Color(255, 0, 0).Premultiplied(), TestAssets.Pixel(sprite.Frames[0], 1, 1));
        Assert.Equal(new Color(0, 255, 0).Premultiplied(), TestAssets.Pixel(sprite.Frames[0], 0, 1));
        Assert.Equal("default", Assert.Single(sprite.Animations).Key);

        var gray = new AsepriteWriter { Width = 1, Height = 1, Depth = AsepriteColorDepth.Grayscale };
        gray.Layers.Add(new AsepriteWriter.Layer { Name = "G", Opacity = 255 });
        gray.Frames.Add(new AsepriteWriter.Frame { Cels = { new AsepriteWriter.Cel { Width = 1, Height = 1, Pixels = [128, 255] } } });
        var g = AsepriteImporter.Import(AsepriteFile.Read(gray.Write()));
        Assert.Equal(new Color(128, 128, 128).Premultiplied(), TestAssets.Pixel(g.Frames[0], 0, 0));
    }

    [Fact]
    public void CelZIndexAndGroupVisibilityAreRespected()
    {
        var w = new AsepriteWriter { Width = 1, Height = 1 };
        w.Layers.Add(new AsepriteWriter.Layer { Name = "Bottom" });
        w.Layers.Add(new AsepriteWriter.Layer { Name = "Top" });
        w.Layers.Add(new AsepriteWriter.Layer { Name = "HiddenGroup", Type = AsepriteLayerType.Group, Flags = AsepriteLayerFlags.Editable });
        w.Layers.Add(new AsepriteWriter.Layer { Name = "Child", ChildLevel = 1 });
        // Bottom gets z-index +2, so it draws above Top.
        w.Frames.Add(new AsepriteWriter.Frame
        {
            Cels =
            {
                new AsepriteWriter.Cel { Layer = 0, Width = 1, Height = 1, Pixels = [255, 0, 0, 255], ZIndex = 2 },
                new AsepriteWriter.Cel { Layer = 1, Width = 1, Height = 1, Pixels = [0, 0, 255, 255] },
                new AsepriteWriter.Cel { Layer = 3, Width = 1, Height = 1, Pixels = [0, 255, 0, 255] },
            },
        });
        var file = AsepriteFile.Read(w.Write());
        Assert.Same(file.Layers[2], file.Layers[3].Parent);
        Assert.False(file.Layers[3].IsVisibleInTree);
        var s = AsepriteImporter.Import(file);
        Assert.Equal(new Color(255, 0, 0).Premultiplied(), TestAssets.Pixel(s.Frames[0], 0, 0));
    }

    private static Texture2D TwoFrameSheet()
    {
        var sheet = new Texture2D(64, 32);
        for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++) { sheet.SetPixel(x, y, Color.Red); sheet.SetPixel(32 + x, y, Color.Blue); }
        return sheet;
    }

    [Fact]
    public void ImportsJsonSheetHashFormat()
    {
        const string json = """
            { "frames": {
                "hero 0.aseprite": { "frame": { "x": 0, "y": 0, "w": 32, "h": 32 }, "rotated": false, "trimmed": false,
                  "spriteSourceSize": { "x": 0, "y": 0, "w": 32, "h": 32 }, "sourceSize": { "w": 32, "h": 32 }, "duration": 120 },
                "hero 1.aseprite": { "frame": { "x": 32, "y": 0, "w": 32, "h": 32 }, "rotated": false, "trimmed": false,
                  "spriteSourceSize": { "x": 0, "y": 0, "w": 32, "h": 32 }, "sourceSize": { "w": 32, "h": 32 }, "duration": 80 } },
              "meta": { "app": "https://www.aseprite.org/", "image": "hero.png", "size": { "w": 64, "h": 32 },
                "frameTags": [ { "name": "blink", "from": 0, "to": 1, "direction": "pingpong", "color": "#000000ff" },
                               { "name": "back", "from": 0, "to": 1, "direction": "reverse", "repeat": "3" } ],
                "slices": [ { "name": "panel", "color": "#0000ffff", "keys": [ { "frame": 0, "bounds": { "x": 4, "y": 4, "w": 20, "h": 20 },
                  "center": { "x": 4, "y": 4, "w": 12, "h": 12 }, "pivot": { "x": 10, "y": 20 } } ] } ] } }
            """;
        var s = AsepriteImporter.ImportSheet(json, TwoFrameSheet());
        Assert.Equal(2, s.Frames.Length);
        Assert.Equal([0.12f, 0.08f], s.Durations);
        Assert.Equal(LoopMode.PingPong, s.Animations["blink"].Loop);
        var back = s.Animations["back"];
        Assert.Equal(6, back.Frames.Length);
        Assert.Equal(s.Frames[1], back.Frames[0]);
        Assert.Equal(LoopMode.Once, back.Loop);
        Assert.Equal(4, s.Slices["panel"].NineSliceBorder);
        Assert.Equal(new Color(0, 0, 255), s.Slices["panel"].Color);
    }

    [Fact]
    public void ImportsJsonSheetArrayFormatWithTrimmedFrames()
    {
        // Frame 1 was trimmed to its 16x16 content, which sits at (8, 8) of the 32x32 source.
        const string json = """
            { "frames": [
                { "filename": "a", "frame": { "x": 0, "y": 0, "w": 32, "h": 32 }, "trimmed": false,
                  "spriteSourceSize": { "x": 0, "y": 0, "w": 32, "h": 32 }, "sourceSize": { "w": 32, "h": 32 }, "duration": 100 },
                { "filename": "b", "frame": { "x": 32, "y": 0, "w": 16, "h": 16 }, "trimmed": true,
                  "spriteSourceSize": { "x": 8, "y": 8, "w": 16, "h": 16 }, "sourceSize": { "w": 32, "h": 32 }, "duration": 100 } ],
              "meta": { "image": "x.png", "frameTags": [] } }
            """;
        var s = AsepriteImporter.ImportSheet(json, TwoFrameSheet());
        Assert.Equal(32, s.Frames[1].Width);
        Assert.Equal(0, TestAssets.Alpha(s.Frames[1], 2, 2));          // padding restored
        Assert.Equal(Color.Blue.Premultiplied(), TestAssets.Pixel(s.Frames[1], 10, 10));
        Assert.Equal(Color.Red.Premultiplied(), TestAssets.Pixel(s.Frames[0], 0, 0));
        Assert.True(s.Animations.ContainsKey("default"));
    }

    [Fact]
    public void RejectsNonAsepriteData() =>
        Assert.Throws<InvalidDataException>(() => AsepriteFile.Read(new byte[200]));
}

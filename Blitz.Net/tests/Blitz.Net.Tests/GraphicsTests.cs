using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.Lighting;
using Blitz.Net.Mathematics;
using Xunit;

namespace Blitz.Net.Tests;

public class GraphicsTests
{
    [Fact]
    public void PngRoundTripPreservesPixels()
    {
        var tex = new Texture2D(17, 9);
        var rng = new FastRandom(3);
        for (int i = 0; i < tex.Pixels.Length; i++) tex.Pixels[i] = new Color((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256)).Premultiplied();
        tex.Pixels[5] = Color.Transparent.Packed;
        using var ms = new MemoryStream();
        tex.SavePng(ms);
        ms.Position = 0;
        var back = Texture2D.LoadPng(ms);
        Assert.Equal(tex.Width, back.Width);
        Assert.Equal(tex.Height, back.Height);
        Assert.Equal(tex.Pixels, back.Pixels);
    }

    [Fact]
    public void AlphaBlendHalfWhiteOverBlackGivesMidGray()
    {
        var target = new Texture2D(4, 4);
        target.Clear(Color.Black);
        var src = TextureFactory.Solid(4, 4, new Color(255, 255, 255, 128));
        var batch = new SpriteBatch();
        batch.Begin(target);
        batch.Draw(src, Vector2.Zero, Color.White);
        batch.End();
        var c = new Color(target.Pixels[5]);
        Assert.InRange(c.R, 126, 130);
        Assert.Equal(255, c.A);
    }

    [Fact]
    public void ParallelRenderingMatchesSingleThreaded()
    {
        Texture2D Render(int threshold)
        {
            var target = new Texture2D(320, 240);
            target.Clear(Color.DarkGray);
            var tex = TextureFactory.RoundedRect(24, 24, 6, Color.Orange, Color.Red, 2);
            var batch = new SpriteBatch { ParallelThreshold = threshold };
            var rng = new FastRandom(42);
            batch.Begin(target);
            for (int i = 0; i < 400; i++)
                batch.Draw(tex, new Vector2(rng.NextFloat(0, 320), rng.NextFloat(0, 240)), Color.White.WithAlpha(rng.NextFloat(0.3f, 1f)),
                    rng.NextFloat() * 6, new Vector2(12), rng.NextFloat(0.5f, 2f));
            batch.FillCircle(new Vector2(160, 120), 50, Color.Blue.WithAlpha(0.5f));
            batch.DrawLine(new Vector2(0, 0), new Vector2(320, 240), Color.Green, 3);
            batch.End();
            return target;
        }
        Assert.Equal(Render(int.MaxValue).Pixels, Render(1).Pixels);
    }

    [Fact]
    public void ParallelBatchDoesNotAllocateOnceWarm()
    {
        var target = new Texture2D(320, 240);
        var tex = TextureFactory.Circle(8, Color.White);
        var region = new TextureRegion(tex);
        var batch = new SpriteBatch { ParallelThreshold = 1 };
        void Frame()
        {
            batch.Begin(target);
            for (int i = 0; i < 300; i++) batch.Draw(region, new Vector2(i % 300, i % 230), Color.White);
            batch.End();
        }
        for (int i = 0; i < 5; i++) Frame();   // warm up workers and command storage
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) Frame();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void RotatedSpriteCoversExpectedArea()
    {
        var target = new Texture2D(100, 100);
        var batch = new SpriteBatch();
        batch.Begin(target);
        batch.Draw(TextureFactory.Solid(20, 20, Color.White), new Vector2(50, 50), Color.White, MathF.PI / 4, new Vector2(10), 1f);
        batch.End();
        int covered = target.Pixels.Count(p => p != 0);
        Assert.InRange(covered, 380, 420); // 20x20 = 400 regardless of rotation
        Assert.NotEqual(0u, target.GetPixel(50, 50));
        Assert.Equal(0u, target.GetPixel(41, 41)); // the corner of the unrotated square is now empty
    }

    [Fact]
    public void FlipHorizontallyMirrorsTexture()
    {
        var tex = new Texture2D(2, 1);
        tex.SetPixel(0, 0, Color.Red); tex.SetPixel(1, 0, Color.Blue);
        var target = new Texture2D(2, 1);
        var batch = new SpriteBatch();
        batch.Begin(target);
        batch.Draw(tex, Vector2.Zero, Color.White, 0, Vector2.Zero, Vector2.One, SpriteEffects.FlipHorizontally);
        batch.End();
        Assert.Equal(Color.Blue.Packed, target.GetPixel(0, 0));
        Assert.Equal(Color.Red.Packed, target.GetPixel(1, 0));
    }

    [Fact]
    public void AtlasPackerProducesNonOverlappingRegions()
    {
        var packer = new AtlasPacker();
        var rng = new FastRandom(9);
        for (int i = 0; i < 60; i++) packer.Add($"img{i}", TextureFactory.Solid(rng.Next(4, 40), rng.Next(4, 40), Color.White));
        var atlas = packer.Pack();
        var regions = atlas.Regions.Values.ToList();
        Assert.Equal(60, regions.Count);
        for (int i = 0; i < regions.Count; i++)
        {
            Assert.True(regions[i].Right <= atlas.Texture.Width && regions[i].Bottom <= atlas.Texture.Height);
            for (int j = i + 1; j < regions.Count; j++) Assert.False(regions[i].Intersects(regions[j]), $"{regions[i]} overlaps {regions[j]}");
        }
        var json = atlas.ToJson();
        var reloaded = TextureAtlas.LoadJson(atlas.Texture, json);
        Assert.Equal(atlas.Regions["img7"], reloaded.Regions["img7"]);
    }

    [Fact]
    public void CameraScreenWorldRoundTrip()
    {
        var cam = new Camera2D(320, 180) { Position = new Vector2(500, -40), Zoom = 2.5f, Rotation = 0.3f, PixelSnap = false };
        var world = new Vector2(530, -10);
        var back = cam.ScreenToWorld(cam.WorldToScreen(world));
        Assert.True(Vector2.Distance(world, back) < 1e-3f);
        Assert.True(Vector2.Distance(cam.WorldToScreen(cam.Position), new Vector2(160, 90)) < 1e-3f);
    }

    [Fact]
    public void OccluderCastsShadow()
    {
        var target = new Texture2D(200, 100);
        target.Clear(Color.White);
        var cam = new Camera2D(200, 100) { Position = new Vector2(100, 50) };
        var lighting = new LightingSystem { Ambient = Color.Black, Downscale = 1, ShadowSoftness = 0 };
        lighting.Lights.Add(new PointLight2D { Position = new Vector2(20, 50), Radius = 400, Color = Color.White });
        lighting.AddRectOccluder(new Rect(90, 30, 10, 40));
        lighting.Apply(target, cam);
        var lit = new Color(target.GetPixel(60, 50));
        var shadowed = new Color(target.GetPixel(150, 50));
        Assert.True(lit.R > 100, $"lit={lit}");
        Assert.True(shadowed.R < 10, $"shadowed={shadowed}");
    }

    [Fact]
    public void DefaultFontMeasuresMonospace()
    {
        var font = BitmapFont.Default;
        Assert.Equal(new Vector2(font.Advance * 5, font.LineHeight * 2), font.MeasureString("hello\nhi"));
        Assert.True(font.TryGetGlyph('A', out _));
        Assert.False(font.TryGetGlyph('é', out _));
    }
}

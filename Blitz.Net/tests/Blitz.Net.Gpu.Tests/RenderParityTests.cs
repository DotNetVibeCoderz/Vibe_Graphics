using System.Numerics;
using System.Runtime.InteropServices;
using Blitz.Net.Gpu.Interop;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Xunit.Abstractions;

namespace Blitz.Net.Gpu.Tests;

/// <summary>CPU rasterizer vs GPU backend pixel comparisons.</summary>
[Collection("gpu")]
public sealed class RenderParityTests(GpuFixture fixture, ITestOutputHelper output) : GpuTestBase(fixture, output)
{
    [Fact]
    public void InteropLayoutsMatchRust()
    {
        Assert.Equal(48, Marshal.SizeOf<GpuInstance>());
        Assert.Equal(20, Marshal.SizeOf<GpuBatch>());
        Assert.Equal(24, Marshal.SizeOf<GpuCreateOptions>());
        Assert.Equal(48, Marshal.SizeOf<GpuLightParams>());
        Assert.Equal(64, Marshal.SizeOf<GpuLightDesc>());
        Assert.Equal(32, Marshal.SizeOf<GpuPostEffect>());
        Assert.Equal(48, Marshal.SizeOf<GpuWindowConfig>());
        Assert.Equal(16, Marshal.SizeOf<GpuInputEvent>());
    }

    [Fact]
    public void ReportsAdapter()
    {
        if (Skip()) return;
        Output.WriteLine(Gpu.Info.ToString());
        Assert.False(string.IsNullOrWhiteSpace(Gpu.Info.AdapterName));
        Assert.NotEqual(GpuApi.Unknown, Gpu.Info.Api);
        Assert.StartsWith("wgpu", Gpu.Name);
    }

    [Fact]
    public void SpritesMatchCpu()
    {
        // Rotated and scaled sprites: WARP's texture sampling rounds differently from hardware and from the CPU
        // rasterizer, so this parity check only runs on real adapters (it passes on the Intel/DX12 dev machine).
        if (SkipFragile()) return;
        var tex = Sprite();
        var (cpu, gpu) = RenderBoth((b, t) =>
        {
            b.Begin(t);
            var r = new TextureRegion(tex);
            b.Draw(r, V(4, 4), Color.White);
            b.Draw(r, V(30.4f, 6.6f), new Color(255, 128, 64, 200));
            b.Draw(r, V(60, 10), Color.White, 0f, Vector2.Zero, new Vector2(2.5f, 1.5f));
            b.Draw(r, V(110, 30), Color.White, 0.7f, r.Center, 2f);
            b.Draw(r, V(20, 70), Color.White, 0f, Vector2.Zero, Vector2.One * 2, SpriteEffects.FlipHorizontally | SpriteEffects.FlipVertically);
            b.Draw(new TextureRegion(tex, new RectI(4, 4, 8, 8)), new Rect(70, 70, 40, 30), new Color(200, 255, 200));
            b.Draw(r, V(130, 80), Color.White, -1.2f, r.Center, new Vector2(1.7f, 0.8f));
            b.End();
        });
        AssertSimilar(cpu, gpu, save: "sprites");
    }

    [Theory]
    [InlineData(BlendMode.Alpha)]
    [InlineData(BlendMode.Additive)]
    [InlineData(BlendMode.Multiply)]
    [InlineData(BlendMode.Opaque)]
    public void BlendModesMatchCpu(BlendMode mode)
    {
        if (Skip()) return;
        var tex = Sprite();
        var (cpu, gpu) = RenderBoth((b, t) =>
        {
            b.Begin(t, blend: mode);
            var r = new TextureRegion(tex);
            for (int i = 0; i < 12; i++)
                b.Draw(r, V(8 + i * 12, 10 + i * 7), new Color(255 - i * 15, 100 + i * 10, 200, 255 - i * 12), i * 0.3f, Vector2.Zero, 1.5f);
            b.FillRect(new Rect(10, 80, 60, 30), new Color(255, 40, 40, 140));
            b.FillCircle(V(120, 90), 20, new Color(40, 200, 255, 160));
            b.End();
        });
        AssertSimilar(cpu, gpu, save: $"blend-{mode}");
    }

    [Fact]
    public void ShapesMatchCpu()
    {
        if (Skip()) return;
        var (cpu, gpu) = RenderBoth((b, t) =>
        {
            b.Begin(t);
            b.FillTriangle(V(10, 10), V(70, 20), V(30, 60), new Color(255, 200, 0, 220));
            b.FillQuad(V(80, 10), V(150, 15), V(140, 50), V(90, 45), new Color(0, 180, 255));
            b.FillRect(new Rect(10.5f, 70.25f, 50.5f, 20.75f), new Color(255, 255, 255, 100));
            b.DrawRect(new Rect(70, 60, 80, 50), Color.Black, 3);
            b.DrawLine(V(5, 115), V(155, 65), new Color(255, 0, 128), 2.5f);
            b.DrawLine(V(100, 70), V(101, 118), Color.White, 1f);
            b.End();
        });
        AssertSimilar(cpu, gpu, save: "shapes");
    }

    [Fact]
    public void CirclesAndRingsMatchCpu()
    {
        if (Skip()) return;
        var (cpu, gpu) = RenderBoth((b, t) =>
        {
            b.Begin(t);
            b.FillCircle(V(30, 30), 20, new Color(255, 80, 80));
            b.FillCircle(V(80.3f, 30.7f), 12.4f, new Color(80, 255, 80, 128));
            b.DrawCircle(V(130, 40), 25, new Color(255, 255, 255), 4);
            b.DrawCircle(V(40, 90), 18.5f, new Color(0, 0, 0, 200), 1.5f);
            for (int i = 0; i < 8; i++) b.FillCircle(V(80 + i * 9, 95), 1 + i * 0.6f, Color.Blitz);
            b.End();
        });
        AssertSimilar(cpu, gpu, save: "circles");
    }

    [Fact]
    public void ScissorMatchesCpu()
    {
        if (Skip()) return;
        var tex = Sprite();
        var (cpu, gpu) = RenderBoth((b, t) =>
        {
            b.Begin(t, scissor: new RectI(30, 20, 70, 50));
            b.FillRect(new Rect(0, 0, 160, 120), new Color(20, 20, 20, 200));
            b.Draw(new TextureRegion(tex), V(20, 10), Color.White, 0.4f, Vector2.Zero, 4f);
            b.FillCircle(V(100, 70), 30, Color.White);
            b.End();
        });
        AssertSimilar(cpu, gpu, save: "scissor");
        // Outside the scissor nothing changed.
        var bg = Background();
        Assert.Equal(bg.GetPixel(5, 5), gpu.GetPixel(5, 5));
        Assert.Equal(bg.GetPixel(150, 110), gpu.GetPixel(150, 110));
    }

    [Fact]
    public void TextAndTransformedBatchMatchCpu()
    {
        if (Skip()) return;
        var (cpu, gpu) = RenderBoth((b, t) =>
        {
            b.Begin(t, Matrix3x2.CreateScale(1.5f) * Matrix3x2.CreateTranslation(3, 4));
            b.DrawStringShadowed(BitmapFont.Default, "Blitz.Net GPU 123", V(4, 4), Color.Blitz);
            b.FillRect(new Rect(4, 20, 30, 10), new Color(0, 0, 0, 128));
            b.DrawString("abc xyz", V(10, 40), Color.White, 2f);
            b.End();
        });
        // At a 1.5x scale some pixel centres land exactly on texel boundaries; the CPU walks u incrementally
        // (accumulating rounding) while the GPU interpolates, so a few glyph-edge pixels pick the neighbour texel.
        AssertSimilar(cpu, gpu, maxFraction: 0.015, save: "text");
    }

    [Fact]
    public void MultipleBatchesAndCpuWritesStayInSync()
    {
        if (Skip()) return;
        var tex = Sprite();
        var (cpu, gpu) = RenderBoth((b, t) =>
        {
            b.Begin(t);
            b.Draw(new TextureRegion(tex), V(10, 10), Color.White, 0f, Vector2.Zero, 3f);
            b.End();
            // CPU edits between batches must reach the GPU copy.
            for (int x = 0; x < 160; x++) t.SetPixel(x, 60, new Color(255, 0, 0));
            t.MarkDirty(new RectI(0, 60, 160, 1));
            b.Begin(t, blend: BlendMode.Additive);
            b.FillCircle(V(80, 60), 25, new Color(60, 60, 255, 255));
            b.End();
            t.Clear(new Color(10, 10, 10));
            b.Begin(t);
            b.Draw(new TextureRegion(tex), V(50, 50), Color.White, 0f, Vector2.Zero, 2f);
            b.End();
        });
        AssertSimilar(cpu, gpu);
    }

    [Fact]
    public void SortedBatchesMatchCpu()
    {
        if (Skip()) return;
        var tex = Sprite();
        var (cpu, gpu) = RenderBoth((b, t) =>
        {
            b.Begin(t, sortMode: SpriteSortMode.BackToFront);
            for (int i = 0; i < 40; i++)
                b.Draw(new TextureRegion(tex), V(i * 3.7f, i * 2.3f), Color.White, i * 0.1f, Vector2.Zero, 2f, SpriteEffects.None, depth: (i * 7) % 13);
            b.End();
        });
        AssertSimilar(cpu, gpu);
    }

    [Fact]
    public void ManySpritesAreBatched()
    {
        if (Skip()) return;
        var tex = Sprite();
        var t = Background(320, 240);
        var b = new SpriteBatch { Backend = Gpu };
        b.Begin(t);
        for (int i = 0; i < 5000; i++) b.Draw(new TextureRegion(tex), V(i % 300, i / 25 % 220), Color.White);
        b.FillRect(new Rect(0, 0, 10, 10), Color.Black); // shapes join the sprite run
        b.End();
        Assert.Equal(5001, Gpu.LastInstanceCount);
        Assert.Equal(1, Gpu.LastBatchCount);
    }
}

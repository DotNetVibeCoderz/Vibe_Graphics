using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Xunit.Abstractions;

namespace Blitz.Net.Gpu.Tests;

/// <summary>BC upload (native BC or decompression fallback) and the DDS container.</summary>
[Collection("gpu")]
public class CompressedTextureTests(GpuFixture fixture, ITestOutputHelper output) : GpuTestBase(fixture, output)
{
    /// <summary>BC1 blocks of one solid color: color0 = color1 = RGB565, all indices 0.</summary>
    private static byte[] SolidBc1(int w, int h, ushort rgb565)
    {
        int blocks = ((w + 3) / 4) * ((h + 3) / 4);
        var data = new byte[blocks * 8];
        for (int b = 0; b < blocks; b++)
        {
            data[b * 8] = (byte)rgb565; data[b * 8 + 1] = (byte)(rgb565 >> 8);
            data[b * 8 + 2] = (byte)rgb565; data[b * 8 + 3] = (byte)(rgb565 >> 8);
        }
        return data;
    }

    [Fact]
    public void DdsRoundTrip()
    {
        foreach (var f in new[] { BlockCompression.Bc1, BlockCompression.Bc3, BlockCompression.Bc7 })
        {
            var data = new byte[CompressedTexture.SizeOf(f, 10, 6)];
            new Random(3).NextBytes(data);
            var tex = new CompressedTexture(10, 6, f, data);
            using var ms = new MemoryStream();
            tex.SaveDds(ms);
            ms.Position = 0;
            var back = CompressedTexture.LoadDds(ms);
            Assert.Equal((10, 6, f), (back.Width, back.Height, back.Format));
            Assert.Equal(data, back.Data);
        }
    }

    [Fact]
    public void CompressedTextureDrawsOnTheGpu()
    {
        if (Skip()) return;
        var sprite = new Texture2D(10, 10);
        sprite.Clear(new Color(0, 255, 0)); // CPU pixels differ on purpose: the GPU must use the BC data
        bool native = Gpu.UploadCompressed(sprite, new CompressedTexture(10, 10, BlockCompression.Bc1, SolidBc1(10, 10, 0xF800)));
        Output.WriteLine($"native BC: {native} (adapter support {Gpu.SupportsBlockCompression})");
        Assert.Equal(Gpu.SupportsBlockCompression, native);
        var target = new Texture2D(16, 16);
        var batch = new SpriteBatch { Backend = Gpu };
        batch.Begin(target);
        batch.Draw(new TextureRegion(sprite), new Vector2(3, 3), Color.White);
        batch.End();
        Assert.Null(Gpu.LastError);
        uint p = target.GetPixel(8, 8);
        Assert.Equal(255u, p & 0xFF);
        Assert.Equal(0u, (p >> 8) & 0xFF);
        Assert.Equal(0u, target.GetPixel(1, 1) >> 24);
    }

    [Fact]
    public void SizeMismatchThrows()
    {
        if (Skip()) return;
        Assert.Throws<ArgumentException>(() => Gpu.UploadCompressed(new Texture2D(8, 8), new CompressedTexture(4, 4, BlockCompression.Bc1, SolidBc1(4, 4, 0))));
    }
}

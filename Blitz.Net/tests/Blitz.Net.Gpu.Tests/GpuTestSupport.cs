using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Xunit.Abstractions;

namespace Blitz.Net.Gpu.Tests;

/// <summary>
/// One device for the whole test run. Tests call <see cref="Skip"/> first and return early (passing, with a
/// message) when the native library or a GPU adapter is missing, so CI legs without GPUs stay green.
/// </summary>
public sealed class GpuFixture : IDisposable
{
    public GpuRenderBackend? Backend { get; } = GpuRenderBackend.CreateOrNull(new GpuOptions());

    public void Dispose() => Backend?.Dispose();
}

[CollectionDefinition("gpu")]
public sealed class GpuCollection : ICollectionFixture<GpuFixture>;

public abstract class GpuTestBase(GpuFixture fixture, ITestOutputHelper output)
{
    protected GpuRenderBackend Gpu => fixture.Backend!;
    protected ITestOutputHelper Output { get; } = output;

    /// <summary>True when the test must stop: no native library or adapter.</summary>
    protected bool Skip()
    {
        if (fixture.Backend != null) return false;
        Output.WriteLine($"SKIPPED: no GPU backend ({GpuRenderBackend.LastCreateError ?? GpuRuntime.UnavailableReason})");
        return true;
    }

    /// <summary>On Windows CI only WARP exists, and ThreeNet saw it crash in some passes: set BLITZ_GPU_SKIP_FRAGILE=1 there.</summary>
    protected bool SkipFragile()
    {
        if (Skip()) return true;
        if (Environment.GetEnvironmentVariable("BLITZ_GPU_SKIP_FRAGILE") == "1" && fixture.Backend!.Info.IsSoftware)
        {
            Output.WriteLine("SKIPPED: fragile on the software adapter (BLITZ_GPU_SKIP_FRAGILE=1)");
            return true;
        }
        return false;
    }

    public static Texture2D Background(int w = 160, int h = 120)
    {
        var t = new Texture2D(w, h);
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            t.SetPixel(x, y, new Color(x * 255 / w, y * 255 / h, 128 + (x ^ y) % 64, 255));
        t.MarkDirty();
        return t;
    }

    /// <summary>A 16x16 sprite with opaque, semi-transparent and fully transparent texels.</summary>
    public static Texture2D Sprite()
    {
        var t = new Texture2D(16, 16);
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
        {
            byte a = (byte)((x / 4 + y / 4) % 4 * 85);
            t.SetPixel(x, y, new Color(x * 16, 255 - y * 16, (x + y) * 8, (int)a));
        }
        t.MarkDirty();
        return t;
    }

    /// <summary>Renders the same draw calls with the CPU rasterizer and with the GPU backend.</summary>
    protected (Texture2D Cpu, Texture2D Gpu) RenderBoth(Action<SpriteBatch, Texture2D> draw, int w = 160, int h = 120)
    {
        var cpu = Background(w, h);
        draw(new SpriteBatch(), cpu);
        var gpu = Background(w, h);
        draw(new SpriteBatch { Backend = Gpu }, gpu);
        Assert.Null(Gpu.LastError);
        return (cpu, gpu);
    }

    /// <summary>Asserts that at most <paramref name="maxFraction"/> of pixels differ by more than <paramref name="tolerance"/> in any channel.</summary>
    protected void AssertSimilar(Texture2D a, Texture2D b, int tolerance = 2, double maxFraction = 0.003, string? save = null)
    {
        Assert.Equal(a.Width, b.Width);
        int bad = 0, max = 0;
        double sum = 0;
        for (int i = 0; i < a.Pixels.Length; i++)
        {
            uint p = a.Pixels[i], q = b.Pixels[i];
            int d = 0;
            for (int s = 0; s < 32; s += 8) d = Math.Max(d, Math.Abs((int)((p >> s) & 0xFF) - (int)((q >> s) & 0xFF)));
            sum += d;
            max = Math.Max(max, d);
            if (d > tolerance) bad++;
        }
        double frac = bad / (double)a.Pixels.Length;
        Output.WriteLine($"max channel diff {max}, mean {sum / a.Pixels.Length:0.000}, {bad} px (> {tolerance}) = {frac:P3}");
        if (frac > maxFraction || Environment.GetEnvironmentVariable("BLITZ_GPU_SAVE_IMAGES") == "1")
        {
            string dir = Path.Combine(Path.GetTempPath(), "blitz-gpu-tests");
            Directory.CreateDirectory(dir);
            string name = save ?? "failure";
            a.SavePng(Path.Combine(dir, name + "-cpu.png"));
            b.SavePng(Path.Combine(dir, name + "-gpu.png"));
            Output.WriteLine($"images in {dir}");
        }
        Assert.True(frac <= maxFraction, $"{frac:P3} of pixels differ by more than {tolerance} (max {max})");
    }

    protected static double MeanAbsDiff(Texture2D a, Texture2D b)
    {
        double sum = 0;
        for (int i = 0; i < a.Pixels.Length; i++)
        {
            uint p = a.Pixels[i], q = b.Pixels[i];
            for (int s = 0; s < 24; s += 8) sum += Math.Abs((int)((p >> s) & 0xFF) - (int)((q >> s) & 0xFF));
        }
        return sum / (a.Pixels.Length * 3);
    }

    protected static Vector2 V(float x, float y) => new(x, y);
}

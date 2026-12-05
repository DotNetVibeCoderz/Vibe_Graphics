using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.Lighting;
using Blitz.Net.Mathematics;
using Xunit.Abstractions;

namespace Blitz.Net.Gpu.Tests;

/// <summary>Energy and sanity checks for radiance-cascades GI. Skips without an adapter.</summary>
[Collection("gpu")]
public class GlobalIlluminationTests(GpuFixture fixture, ITestOutputHelper output) : GpuTestBase(fixture, output)
{
    private const int W = 320, H = 180;

    private (Texture2D Target, float[] Fluence, int GW, int GH) Run(LightingSystem lighting, Action<RadianceCascadesSettings>? configure = null, Texture2D? reuse = null)
    {
        var target = reuse ?? new Texture2D(W, H);
        target.Clear(new Color(128, 128, 128));
        var old = Gpu.LightingMode;
        Gpu.LightingMode = GpuLightingMode.RadianceCascades;
        var s = Gpu.GlobalIllumination;
        s.EmissiveMap = null; s.OcclusionMask = null; s.Bounce = 0; s.Intensity = 1;
        configure?.Invoke(s);
        lighting.Backend = Gpu.Lighting;
        try
        {
            lighting.Apply(target, new Camera2D(W, H) { Position = new Vector2(W / 2f, H / 2f) });
            Assert.Null(Gpu.LastError);
            var f = Gpu.ReadGlobalIllumination(target, out int gw, out int gh);
            Assert.NotNull(f);
            return (target, f!, gw, gh);
        }
        finally
        {
            Gpu.LightingMode = old;
            s.EmissiveMap = null; s.OcclusionMask = null;
        }
    }

    private static float Lum(float[] f, int gw, int x, int y)
    {
        int i = (y * gw + x) * 4;
        return (f[i] + f[i + 1] + f[i + 2]) / 3f;
    }

    private static LightingSystem Lit(Vector2 light) => new()
    {
        Ambient = new Color(0, 0, 0),
        Lights = { new PointLight2D { Position = light, Radius = 220, Color = Color.White, Intensity = 1f } },
    };

    [Fact]
    public void LightFallsOffWithDistanceAndIsFinite()
    {
        if (SkipFragile()) return;
        var (target, f, gw, gh) = Run(Lit(new Vector2(60, 90)));
        Assert.Equal(160, gw);
        Assert.Equal(90, gh);
        Assert.All(f, v => Assert.True(float.IsFinite(v) && v >= 0, $"bad fluence {v}"));
        float near = Lum(f, gw, 45, 45), mid = Lum(f, gw, 80, 45), far = Lum(f, gw, 150, 45);
        Output.WriteLine($"near {near:0.000} mid {mid:0.000} far {far:0.000}");
        Assert.True(near > mid && mid > far, "fluence must decrease away from the emitter");
        Assert.True(near > 0.2f, "a pixel near the light must be lit");
        // The final image follows: brighter near the light.
        Assert.True((target.GetPixel(90, 90) & 0xFF) > (target.GetPixel(300, 90) & 0xFF));
    }

    [Fact]
    public void WallBlocksLight()
    {
        if (SkipFragile()) return;
        var open = Lit(new Vector2(100, 90));
        var walled = Lit(new Vector2(100, 90));
        walled.Occluders.Add(new Occluder(new Vector2(160, -10), new Vector2(160, 190)));
        var (_, fo, gw, _) = Run(open);
        var (_, fw, _, _) = Run(walled);
        float sameSideOpen = Lum(fo, gw, 70, 45), sameSideWalled = Lum(fw, gw, 70, 45);
        float behindOpen = Lum(fo, gw, 95, 45), behindWalled = Lum(fw, gw, 95, 45);
        Output.WriteLine($"same side {sameSideOpen:0.000}/{sameSideWalled:0.000}, behind {behindOpen:0.000}/{behindWalled:0.000}");
        Assert.True(behindWalled < behindOpen * 0.15f, "light must be occluded behind the wall");
        Assert.True(sameSideWalled > sameSideOpen * 0.7f, "the lit side keeps its light");
    }

    [Fact]
    public void EmissiveMapEmitsColoredLight()
    {
        if (SkipFragile()) return;
        var emissive = new Texture2D(W, H);
        for (int y = 80; y < 100; y++) for (int x = 150; x < 170; x++) emissive.SetPixel(x, y, new Color(255, 30, 30));
        emissive.MarkDirty();
        var lighting = new LightingSystem { Ambient = new Color(0, 0, 0) };
        var (target, f, gw, _) = Run(lighting, s => { s.EmissiveMap = emissive; s.EmissiveScale = 6; });
        int i = (45 * gw + 65) * 4; // 10 GI px left of the square
        Output.WriteLine($"near emitter rgb {f[i]:0.000} {f[i + 1]:0.000} {f[i + 2]:0.000}");
        Assert.True(f[i] > 0.1f && f[i] > f[i + 1] * 3, "red emitter must cast red light (color bleeding)");
        Assert.True(Lum(f, gw, 10, 10) < f[i] / 3 / 3, "far corner is darker");
        Assert.True((target.GetPixel(120, 90) & 0xFF) > ((target.GetPixel(120, 90) >> 8) & 0xFF));
    }

    [Fact]
    public void BounceAddsLight()
    {
        if (SkipFragile()) return;
        var lighting = Lit(new Vector2(60, 90));
        lighting.AddRectOccluder(new Rect(200, 40, 40, 100));
        var (target, f0, _, _) = Run(lighting);
        // The bounce re-emits the previous frame's light on the same target: run a few frames.
        float[] f1 = f0;
        for (int i = 0; i < 4; i++) f1 = Run(lighting, s => s.Bounce = 0.8f, target).Fluence;
        float sum0 = f0.Sum(), sum1 = f1.Sum();
        Output.WriteLine($"total {sum0:0.0} -> {sum1:0.0}");
        Assert.True(sum1 > sum0 * 1.01f, "bounced light adds energy");
        Assert.True(sum1 < sum0 * 3, "bounce must not blow up");
    }

    [Fact]
    public void ClassicModeIsUnchangedByDefault()
    {
        if (Skip()) return;
        Assert.Equal(GpuLightingMode.Classic, Gpu.LightingMode);
    }
}

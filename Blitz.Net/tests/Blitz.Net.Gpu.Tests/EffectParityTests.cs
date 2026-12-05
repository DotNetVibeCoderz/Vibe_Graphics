using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Graphics.Lighting;
using Blitz.Net.Graphics.PostProcessing;
using Blitz.Net.Mathematics;
using Xunit.Abstractions;

namespace Blitz.Net.Gpu.Tests;

/// <summary>GPU lighting and post effects against the CPU implementations.</summary>
[Collection("gpu")]
public sealed class EffectParityTests(GpuFixture fixture, ITestOutputHelper output) : GpuTestBase(fixture, output)
{
    private static LightingSystem Scene(int softness)
    {
        var l = new LightingSystem { Ambient = new Color(30, 30, 50), ShadowSoftness = softness };
        l.Lights.Add(new PointLight2D { Position = new(60, 50), Radius = 90, Color = new Color(255, 180, 100), Intensity = 1.4f });
        l.Lights.Add(new SpotLight2D { Position = new(150, 10), Radius = 140, Direction = 2.2f, ConeAngle = 0.9f, Color = new Color(120, 180, 255) });
        l.Lights.Add(new PointLight2D { Position = new(130, 100), Radius = 50, Color = new Color(100, 255, 120), CastShadows = false, Falloff = 1 });
        l.Lights.Add(new DirectionalLight2D { Color = new Color(40, 30, 20), Intensity = 0.5f });
        l.AddRectOccluder(new Rect(80, 40, 16, 24));
        l.AddRectOccluder(new Rect(30, 80, 30, 8));
        l.AddPolygonOccluder([new(110, 70), new(125, 60), new(120, 85)]);
        return l;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void LightingMatchesCpu(int softness)
    {
        if (SkipFragile()) return;
        var camera = new Camera2D(160, 120) { Position = new(80, 60) };
        var cpu = Background();
        Scene(softness).Apply(cpu, camera);
        var gpu = Background();
        var lighting = Scene(softness);
        lighting.Backend = Gpu.Lighting;
        lighting.Apply(gpu, camera);
        Assert.Null(Gpu.LastError);
        // Shadow-bin edges can land one bin apart (float rounding of atan2), so allow a few stray pixels.
        AssertSimilar(cpu, gpu, tolerance: 3, maxFraction: 0.02, save: $"lighting-{softness}");
        Assert.True(MeanAbsDiff(cpu, gpu) < 0.5, $"mean diff {MeanAbsDiff(cpu, gpu)}");
    }

    [Fact]
    public void LightingWithZoomedCameraMatchesCpu()
    {
        if (SkipFragile()) return;
        var camera = new Camera2D(160, 120) { Position = new(90, 50), Zoom = 1.5f };
        var cpu = Background();
        Scene(2).Apply(cpu, camera);
        var gpu = Background();
        var lighting = Scene(2);
        lighting.Backend = Gpu.Lighting;
        lighting.Apply(gpu, camera);
        AssertSimilar(cpu, gpu, tolerance: 3, maxFraction: 0.01, save: "lighting-zoom");
    }

    [Fact]
    public void VignetteGradeScanlinesMatchCpu()
    {
        if (Skip()) return;
        PostProcessor Chain()
        {
            var p = new PostProcessor();
            p.Add(new ColorGradeEffect { Brightness = 0.05f, Contrast = 1.2f, Saturation = 0.7f, Tint = new Color(255, 230, 210) });
            p.Add(new VignetteEffect { Strength = 0.6f, Radius = 0.6f });
            p.Add(new ScanlineEffect { Strength = 0.3f });
            return p;
        }
        var cpu = Background();
        Chain().Apply(cpu);
        var gpu = Background();
        var chain = Chain();
        chain.Backend = Gpu.PostProcessing;
        chain.Apply(gpu);
        Assert.Null(Gpu.LastError);
        AssertSimilar(cpu, gpu, tolerance: 2, save: "post");
    }

    private sealed class InvertEffect : IPostEffect
    {
        public bool Enabled { get; set; } = true;
        public void Apply(Texture2D frame)
        {
            for (int i = 0; i < frame.Pixels.Length; i++) frame.Pixels[i] = ~frame.Pixels[i] & 0x00FFFFFFu | frame.Pixels[i] & 0xFF000000u;
        }
    }

    [Fact]
    public void UnknownEffectsRunOnCpuInOrder()
    {
        if (Skip()) return;
        PostProcessor Chain()
        {
            var p = new PostProcessor();
            p.Add(new ScanlineEffect { Strength = 0.5f });
            p.Add(new InvertEffect());
            p.Add(new VignetteEffect());
            return p;
        }
        var cpu = Background();
        Chain().Apply(cpu);
        var gpu = Background();
        var chain = Chain();
        chain.Backend = Gpu.PostProcessing;
        chain.Apply(gpu);
        AssertSimilar(cpu, gpu, tolerance: 2);
    }

    [Fact]
    public void BloomBrightensAroundHighlightsLikeCpu()
    {
        if (SkipFragile()) return;
        Texture2D Frame()
        {
            var t = new Texture2D(160, 120);
            t.Clear(new Color(20, 20, 30));
            var b = new SpriteBatch();
            b.Begin(t);
            b.FillCircle(new Vector2(50, 60), 6, Color.White);
            b.FillCircle(new Vector2(110, 40), 4, new Color(255, 200, 80));
            b.End();
            return t;
        }
        var cpu = Frame();
        new BloomEffect().Apply(cpu);
        var gpu = Frame();
        var chain = new PostProcessor();
        chain.Add(new BloomEffect());
        chain.Backend = Gpu.PostProcessing;
        chain.Apply(gpu);
        Assert.Null(Gpu.LastError);
        var plain = Frame();
        Output.WriteLine($"red at 62,60: plain {plain.GetPixel(62, 60) & 0xFF} cpu {cpu.GetPixel(62, 60) & 0xFF} gpu {gpu.GetPixel(62, 60) & 0xFF}");
        // Both add light just outside the disc and leave far-away pixels alone.
        int Red(Texture2D t, int x, int y) => (int)(t.GetPixel(x, y) & 0xFF);
        Assert.True(Red(gpu, 62, 60) > Red(plain, 62, 60) + 3, $"gpu glow {Red(gpu, 62, 60)} vs {Red(plain, 62, 60)}");
        Assert.True(Red(cpu, 62, 60) > Red(plain, 62, 60) + 3);
        Assert.InRange(Red(gpu, 150, 110) - Red(plain, 150, 110), 0, 2);
        double diff = MeanAbsDiff(cpu, gpu);
        Output.WriteLine($"bloom mean abs diff vs CPU: {diff:0.00}");
        AssertSimilar(cpu, gpu, tolerance: 24, maxFraction: 0.02, save: "bloom");
    }
}

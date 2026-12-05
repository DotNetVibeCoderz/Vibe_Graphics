using System.Numerics;
using Blitz.Net.Gpu;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Xunit.Abstractions;

namespace Blitz.Net.ShaderGraph.Tests;

public sealed class GpuFixture : IDisposable
{
    public GpuRenderBackend? Backend { get; } = GpuRenderBackend.CreateOrNull(new GpuOptions());
    public void Dispose() => Backend?.Dispose();
}

/// <summary>The CPU evaluator against the real GPU material, pixel by pixel. Skips without an adapter.</summary>
public class GpuParityTests(GpuFixture fixture, ITestOutputHelper output) : IClassFixture<GpuFixture>
{
    public static IEnumerable<object[]> Graphs() => SampleGraphs.All.Select(s => new object[] { s.Name });

    [Theory]
    [MemberData(nameof(Graphs))]
    public void CpuPreviewMatchesGpu(string name)
    {
        var gpu = fixture.Backend;
        if (gpu == null) { output.WriteLine($"SKIPPED: no GPU ({GpuRenderBackend.LastCreateError})"); return; }
        var graph = SampleGraphs.All.First(s => s.Name == name).Create();
        AssertParity(gpu, graph);
    }

    [Fact]
    public void ExtraTextureAndParametersMatch()
    {
        var gpu = fixture.Backend;
        if (gpu == null) { output.WriteLine("SKIPPED: no GPU"); return; }
        var g = new ShaderGraph("textured");
        var slot = g.Add("input.texture", ("Slot", "1"));
        var rot = g.Add("uv.rotate");
        g.SetInput(rot, "Angle", 0.6f);
        var s = g.Add("texture.sample");
        g.Connect(slot, "Texture", s, "Texture");
        g.Connect(rot, "UV", s, "UV");
        var tint = g.Add("param.color", ("Name", "tint"), ("Default", "#80FF40FF"));
        var mul = g.Add("math.multiply");
        g.Connect(s, "RGBA", mul, "A");
        g.Connect(tint, "Value", mul, "B");
        var o = g.Add("output");
        g.Connect(mul, "Out", o, "Color");
        var extra = new Texture2D(8, 8);
        for (int y = 0; y < 8; y++) for (int x = 0; x < 8; x++) extra.SetPixel(x, y, (x + y) % 2 == 0 ? new Color(250, 40, 40) : new Color(30, 60, 240));
        extra.MarkDirty();
        AssertParity(gpu, g, extra);
    }

    private void AssertParity(GpuRenderBackend gpu, ShaderGraph graph, Texture2D? extra = null)
    {
        const float time = 1.37f;
        var sprite = TestArt.Sprite();
        var compiled = graph.Compile();
        Assert.True(compiled.Success, string.Join("\n", compiled.Diagnostics));
        using var material = gpu.CreateMaterial(compiled);
        if (extra != null) material.SetTexture(1, extra);

        var gpuTarget = new Texture2D(sprite.Width, sprite.Height);
        gpu.Time = time;
        var batch = new SpriteBatch { Backend = gpu };
        batch.Begin(gpuTarget);
        batch.Draw(new TextureRegion(sprite), Vector2.Zero, Color.White, material);
        batch.End();
        Assert.Null(gpu.LastError);

        var ev = ShaderGraphEvaluator.Create(graph);
        ev.BaseTexture = sprite;
        if (extra != null) ev.Textures[1] = extra;
        var cpuTarget = new Texture2D(sprite.Width, sprite.Height);
        ev.Render(cpuTarget, cpuTarget.Bounds, time);

        int bad = 0, max = 0;
        double sum = 0;
        for (int i = 0; i < cpuTarget.Pixels.Length; i++)
        {
            uint p = cpuTarget.Pixels[i], q = gpuTarget.Pixels[i];
            int d = 0;
            for (int s = 0; s < 32; s += 8) d = Math.Max(d, Math.Abs((int)((p >> s) & 0xFF) - (int)((q >> s) & 0xFF)));
            sum += d; max = Math.Max(max, d);
            if (d > 6) bad++;
        }
        double frac = bad / (double)cpuTarget.Pixels.Length;
        output.WriteLine($"{graph.Name}: max diff {max}, mean {sum / cpuTarget.Pixels.Length:0.000}, {frac:P2} > 6");
        if (frac > 0.02)
        {
            string dir = Path.Combine(Path.GetTempPath(), "blitz-shadergraph-tests");
            Directory.CreateDirectory(dir);
            cpuTarget.SavePng(Path.Combine(dir, graph.Name + "-cpu.png"));
            gpuTarget.SavePng(Path.Combine(dir, graph.Name + "-gpu.png"));
            output.WriteLine("images in " + dir);
        }
        // Hard cuts (step, posterize, dissolve) may flip at exact ties between GPU and CPU float math.
        Assert.True(frac <= 0.02, $"{frac:P2} of pixels differ by more than 6 (max {max})");
        Assert.True(sum / cpuTarget.Pixels.Length < 1.0, "mean difference too high");
    }
}

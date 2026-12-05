using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Xunit.Abstractions;

namespace Blitz.Net.Gpu.Tests;

[Collection("gpu")]
public sealed class CacheAndMaterialTests(GpuFixture fixture, ITestOutputHelper output) : GpuTestBase(fixture, output)
{
    private uint DrawAndSample(Texture2D tex, int x, int y)
    {
        var t = new Texture2D(32, 32);
        t.Clear(Color.Black);
        var b = new SpriteBatch { Backend = Gpu };
        b.Begin(t);
        b.Draw(tex, Vector2.Zero, Color.White);
        b.End();
        return t.GetPixel(x, y);
    }

    [Fact]
    public void TextureCacheInvalidatesOnVersionChange()
    {
        if (Skip()) return;
        var tex = new Texture2D(8, 8);
        tex.Clear(new Color(255, 0, 0));
        Assert.Equal(new Color(255, 0, 0).Premultiplied(), DrawAndSample(tex, 3, 3));

        // Changing pixels without MarkDirty keeps the cached upload (that is the contract).
        tex.Pixels.AsSpan().Fill(new Color(0, 255, 0).Premultiplied());
        Assert.Equal(new Color(255, 0, 0).Premultiplied(), DrawAndSample(tex, 3, 3));

        tex.MarkDirty();
        Assert.Equal(new Color(0, 255, 0).Premultiplied(), DrawAndSample(tex, 3, 3));
    }

    [Fact]
    public void PartialRegionUploads()
    {
        if (Skip()) return;
        var tex = new Texture2D(8, 8);
        tex.Clear(new Color(0, 0, 255));
        DrawAndSample(tex, 0, 0);
        // Change the whole texture in memory but only declare a 2x2 region dirty: only that region uploads.
        tex.Pixels.AsSpan().Fill(new Color(255, 255, 0).Premultiplied());
        tex.MarkDirty(new RectI(2, 2, 2, 2));
        Assert.True(tex.TryGetDirtyRegion(tex.Version - 1, out var r));
        Assert.Equal(new RectI(2, 2, 2, 2), r);
        Assert.Equal(new Color(255, 255, 0).Premultiplied(), DrawAndSample(tex, 3, 3));
        Assert.Equal(new Color(0, 0, 255).Premultiplied(), DrawAndSample(tex, 6, 6));
    }

    [Fact]
    public void ResizedTextureIsRecreated()
    {
        if (Skip()) return;
        var a = new Texture2D(4, 4);
        a.Clear(Color.White);
        DrawAndSample(a, 1, 1);
        var big = new Texture2D(16, 16);
        big.Clear(new Color(10, 20, 30));
        Assert.Equal(new Color(10, 20, 30).Premultiplied(), DrawAndSample(big, 12, 12));
    }

    private static readonly MaterialDescriptor Plasma = new("plasma",
        """
        fn material(input: MaterialInput) -> vec4<f32> {
            let v = sin(input.uv.x * params.freq + input.time) * 0.5 + 0.5;
            return vec4<f32>(v, 0.2, 1.0 - v, 1.0) * input.color.a;
        }
        """)
    { Uniforms = [new MaterialUniform("freq", MaterialUniformType.Float)] };

    [Fact]
    public void MaterialCompilesAndShadesSprites()
    {
        if (Skip()) return;
        using var m = Gpu.CreateMaterial(Plasma);
        m.SetFloat("freq", 12f);
        Gpu.Time = 0f;
        var white = new Texture2D(1, 1);
        white.Clear(Color.White);
        var gpu = new Texture2D(64, 16);
        gpu.Clear(Color.Black);
        var b = new SpriteBatch { Backend = Gpu };
        b.Begin(gpu);
        b.Draw(new TextureRegion(white), new Rect(0, 0, 64, 16), Color.White, m);
        b.End();
        Gpu.Time = null;
        // A gradient appears on the GPU...
        Assert.NotEqual(gpu.GetPixel(1, 8), gpu.GetPixel(10, 8));
        uint left = gpu.GetPixel(0, 8);
        Output.WriteLine($"left pixel {left:X8}");
        Assert.InRange((int)(left & 0xFF), 132, 146); // (sin(12 * 0.5/64) * 0.5 + 0.5) * 255 = 139
        // ...while the CPU rasterizer ignores the material and draws the plain (white) sprite.
        var cpu = new Texture2D(64, 16);
        cpu.Clear(Color.Black);
        var cb = new SpriteBatch();
        cb.Begin(cpu);
        cb.Draw(new TextureRegion(white), new Rect(0, 0, 64, 16), Color.White, m);
        cb.End();
        Assert.Equal(0xFFFFFFFFu, cpu.GetPixel(10, 8));
    }

    [Fact]
    public void MaterialTexturesAndSampleBaseWork()
    {
        if (Skip()) return;
        var desc = new MaterialDescriptor("water", """
            fn material(input: MaterialInput) -> vec4<f32> {
                let shifted = sample_base(input, input.uv + vec2<f32>(0.5, 0.0));
                let tint = textureSample(material_tex0, material_sampler, input.uv);
                return shifted * tint * params.mix_amount.x;
            }
            """)
        { Uniforms = [new MaterialUniform("mix_amount", MaterialUniformType.Vec4)] };
        using var m = Gpu.CreateMaterial(desc);
        m.SetVector4("mix_amount", Vector4.One);
        var tint = new Texture2D(2, 2);
        tint.Clear(new Color(255, 0, 0));
        m.SetTexture(0, tint);
        var src = new Texture2D(2, 1);
        src.SetPixel(0, 0, Color.White);
        src.SetPixel(1, 0, new Color(0, 0, 255));
        src.MarkDirty();
        var t = new Texture2D(2, 1);
        var b = new SpriteBatch { Backend = Gpu };
        b.Begin(t);
        b.Draw(new TextureRegion(src), Vector2.Zero, Color.White, m);
        b.End();
        // Pixel 0 samples base texel 1 (blue) * red tint = black; pixel 1 samples texel 0 (white) * red = red.
        Assert.Equal(0xFF000000u, t.GetPixel(0, 0));
        Assert.Equal(new Color(255, 0, 0).Premultiplied(), t.GetPixel(1, 0));
    }

    [Fact]
    public void BrokenMaterialsReportReadableErrors()
    {
        if (Skip()) return;
        var bad = new MaterialDescriptor("broken", "fn material(input: MaterialInput) -> vec4<f32> {\n    let x = 1.0;\n    return x;\n}");
        var e = Assert.Throws<MaterialCompileException>(() => Gpu.CreateMaterial(bad));
        Output.WriteLine(e.Message);
        Assert.Contains("broken", e.Message);
        // naga points at the offending expression (line 2, `x`) or the return (line 3).
        Assert.Matches("line [23] of the material source", e.Message);
        Assert.Contains("return", e.Message);

        var syntax = new MaterialDescriptor("syntax", "fn material(input: MaterialInput) -> vec4<f32> {\n  return vec4<f32>(1.0, 2.0;\n}");
        var e2 = Assert.Throws<MaterialCompileException>(() => Gpu.CreateMaterial(syntax));
        Assert.Contains("line 2 of the material source", e2.Message);

        var missing = new MaterialDescriptor("missing", "fn shade() -> f32 { return 1.0; }");
        Assert.Contains("fn material", Assert.Throws<MaterialCompileException>(() => Gpu.CreateMaterial(missing)).Message);

        var badUniform = new MaterialDescriptor("u", Plasma.Source) { Uniforms = [new MaterialUniform("not valid", MaterialUniformType.Float)] };
        Assert.Contains("not a valid WGSL identifier", Assert.Throws<MaterialCompileException>(() => Gpu.CreateMaterial(badUniform)).Message);

        // Validation without a device.
        Assert.Null(Plasma.Validate());
        Assert.NotNull(bad.Validate());
    }

    [Fact]
    public void UnknownUniformThrows()
    {
        if (Skip()) return;
        using var m = Gpu.CreateMaterial(Plasma);
        Assert.Throws<ArgumentException>(() => m.SetFloat("nope", 1));
    }

    [Fact]
    public void DeferredReadbackHasOneFrameLatency()
    {
        if (Skip()) return;
        var t = new Texture2D(16, 16);
        var b = new SpriteBatch { Backend = Gpu };
        Gpu.Readback = GpuReadbackMode.Deferred;
        try
        {
            Color[] frames = [new(255, 0, 0), new(0, 255, 0), new(0, 0, 255)];
            var seen = new List<uint>();
            foreach (var c in frames)
            {
                t.Clear(Color.Black);
                b.Begin(t);
                b.FillRect(new Rect(0, 0, 16, 16), c);
                b.End();
                bool wrote = Gpu.EndFrame(t, hostMarksDirtyAfter: false);
                seen.Add(wrote ? t.GetPixel(4, 4) : 0);
            }
            Assert.Equal(0u, seen[0]); // nothing ready on the first frame
            Assert.Equal(frames[0].Premultiplied(), seen[1]);
            Assert.Equal(frames[1].Premultiplied(), seen[2]);
            Assert.True(Gpu.ReadBack(t));
            Assert.Equal(frames[2].Premultiplied(), t.GetPixel(4, 4));
        }
        finally { Gpu.Readback = GpuReadbackMode.Synchronous; }
    }

    [Fact]
    public void HdrBackendClampsLikeCpuForSingleDraws()
    {
        if (Skip()) return;
        using var hdr = GpuRenderBackend.CreateOrNull(new GpuOptions { Hdr = true });
        Assert.NotNull(hdr);
        Assert.True(hdr!.Info.Hdr);
        var tex = Sprite();
        var cpu = Background();
        var gpu = Background();
        foreach (var (t, be) in new[] { (cpu, (IRenderBackend?)null), (gpu, hdr) })
        {
            var b = new SpriteBatch { Backend = be };
            b.Begin(t, blend: BlendMode.Additive);
            for (int i = 0; i < 6; i++) b.Draw(new TextureRegion(tex), V(10 + i * 20, 20), Color.White, 0f, Vector2.Zero, 3f);
            b.End();
        }
        Assert.Null(hdr.LastError);
        AssertSimilar(cpu, gpu);
    }

    [Fact]
    public void UnavailableBackendReturnsNull()
    {
        if (!GpuRuntime.IsAvailable) return;
        // Metal does not exist on Windows/Linux, GL-only on macOS is also refused: CreateOrNull must not throw.
        var backends = OperatingSystem.IsMacOS() ? GpuBackends.Dx12 : GpuBackends.Metal;
        var none = GpuRenderBackend.CreateOrNull(new GpuOptions { Backends = backends });
        Assert.Null(none);
        Assert.False(string.IsNullOrEmpty(GpuRenderBackend.LastCreateError));
        Output.WriteLine(GpuRenderBackend.LastCreateError);
    }
}

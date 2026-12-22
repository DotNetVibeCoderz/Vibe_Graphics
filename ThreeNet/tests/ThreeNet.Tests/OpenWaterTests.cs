using System.Numerics;
using ThreeNet.Effects;
using Xunit;

namespace ThreeNet.Tests;

/// <summary>
/// The large bodies of water: sea, breaking wave, river, wake patch and baked
/// sky. The arithmetic is tested without a GPU; the tests that ask the shader
/// for the same numbers skip themselves when there is no adapter.
/// </summary>
public class OpenWaterTests
{
    private static Renderer? TryCreateRenderer(int size = 32)
    {
        try
        {
            return Renderer.CreateOffscreen(RendererOptions.Default with
            {
                Width = size,
                Height = size,
                MsaaSamples = 1,
                ToneMapping = ToneMapping.None,
            });
        }
        catch (ThreeNetException)
        {
            return null;
        }
    }

    private static OceanWaves Sea() => OceanWaves.FromWind(new Vector2(0.2f, 1f), 1.6f, 48f, new Vector2(1f, 0.4f), 8f);

    [Theory]
    [InlineData(nameof(EffectShaders.Ocean))]
    [InlineData(nameof(EffectShaders.BreakingWave))]
    [InlineData(nameof(EffectShaders.Flow))]
    public void EveryOpenWaterShaderCompiles(string name)
    {
        string source = name switch
        {
            nameof(EffectShaders.Ocean) => EffectShaders.Ocean,
            nameof(EffectShaders.BreakingWave) => EffectShaders.BreakingWave,
            _ => EffectShaders.Flow,
        };

        using Scene scene = new();
        Assert.NotEqual(0u, scene.CreateShader(source, name: name).Id);
        string lean = EffectShaders.Lean(source);
        Assert.NotEqual(source, lean);
        Assert.NotEqual(0u, scene.CreateShader(lean, name: name + ".lean").Id);
    }

    [Fact]
    public void TheSeaKeepsItsLevelAndItsHeight()
    {
        OceanWaves waves = new(new WaveTrain(Vector2.UnitX, 1f, 40f, 1.4f));
        float sum = 0f, low = 0f, high = 0f;
        const int samples = 4000;
        for (int i = 0; i < samples; i++)
        {
            float height = waves.HeightAt(i * 40f / samples, 3f);
            sum += height;
            low = MathF.Min(low, height);
            high = MathF.Max(high, height);
        }

        Assert.Equal(0f, sum / samples, 2);
        Assert.Equal(2f, high - low, 2);
        Assert.True(high > -low, "a peaked wave stands higher above its level than it sinks below it");
    }

    [Fact]
    public void TheSlopeIsTheDerivativeOfTheHeight()
    {
        OceanWaves waves = Sea();
        waves.Advance(12.3f);
        const float e = 0.01f;
        for (int i = 0; i < 40; i++)
        {
            float x = (i * 7.31f) - 100f;
            float z = (i * 3.77f) - 60f;
            Vector3 sample = waves.Sample(x, z);
            Assert.Equal(waves.HeightAt(x, z), sample.X, 4);
            Assert.Equal((waves.HeightAt(x + e, z) - waves.HeightAt(x - e, z)) / (2f * e), sample.Y, 0.004f);
            Assert.Equal((waves.HeightAt(x, z + e) - waves.HeightAt(x, z - e)) / (2f * e), sample.Z, 0.004f);
        }
    }

    [Fact]
    public void TheRiverSlopeIsTheDerivativeOfTheRiverHeight()
    {
        const float e = 0.01f;
        for (int i = 0; i < 40; i++)
        {
            float l = (i * 0.83f) - 12f;
            float d = i * 5.7f;
            Vector3 sample = FlowSurface.Ripple(l, d, 4.2f);
            float across = (FlowSurface.Ripple(l + e, d, 4.2f).X - FlowSurface.Ripple(l - e, d, 4.2f).X) / (2f * e);
            float along = (FlowSurface.Ripple(l, d + e, 4.2f).X - FlowSurface.Ripple(l, d - e, 4.2f).X) / (2f * e);
            Assert.Equal(across, sample.Y, 0.004f);
            Assert.Equal(along, sample.Z, 0.004f);
        }
    }

    /// <summary>
    /// Draws one quad whose colour is the difference between a number from C#
    /// and the same number from the shader, and reads it back. Mid grey is agreement.
    /// </summary>
    private static void AssertShaderAgrees(Renderer renderer, Scene scene, Texture atlas, string library, string expression, Func<Vector2, float> expected)
    {
        Shader shader = scene.CreateShader(library + $$"""

            fn user_surface(context: SurfaceContext, surface: Surface) -> Surface {
                var out = surface;
                let p = context.custom0.xy;
                let value = {{expression}};
                out.albedo = vec3<f32>(0.0);
                out.emissive = vec3<f32>(clamp(0.5 + (value - context.custom0.z) * 10.0, 0.0, 1.0));
                return out;
            }
            """);
        Material material = scene.CreateMaterial(MaterialOptions.Basic(Vector4.One) with { Shader = shader, CustomMap = atlas, CullMode = CullMode.None });
        Node quad = scene.AddMesh(scene.CreatePlaneGeometry(4f, 4f), material);
        Node camera = scene.AddCamera(Camera.Perspective(1f), new Vector3(0f, 0f, 1.5f));
        camera.LookAt(Vector3.Zero);

        for (int i = 0; i < 12; i++)
        {
            Vector2 p = new((i * 6.7f) - 30f, (i * 11.3f) + 4f);
            float value = expected(p);
            material.Update(options => options with { Custom0 = new Vector4(p, value, 0f) });
            renderer.Render(scene, camera);
            byte[] pixels = renderer.ReadPixels();
            int centre = (((renderer.Height / 2) * renderer.Width) + (renderer.Width / 2)) * 4;
            float srgb = pixels[centre] / 255f;
            float linear = srgb <= 0.04045f ? srgb / 12.92f : MathF.Pow((srgb + 0.055f) / 1.055f, 2.4f);
            float difference = (linear - 0.5f) / 10f;
            Assert.True(MathF.Abs(difference) < 0.004f, $"at {p} the shader is {difference * 1000f:F1} mm away from C#");
        }

        quad.Remove();
    }

    [Fact]
    public void TheShaderSeesTheSameSeaAsTheCpu()
    {
        using Renderer? renderer = TryCreateRenderer();
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new();
        OceanWaves waves = Sea();
        waves.Advance(37.7f);
        WaterAtlas atlas = new(scene);
        atlas.Upload(waves, 0f);
        AssertShaderAgrees(renderer, scene, atlas.Texture, EffectShaders.WaterCommon, "tn_trains(p, 0.0).x", p => waves.HeightAt(p.X, p.Y));
    }

    [Fact]
    public void TheShaderSeesTheSameRiverAsTheCpu()
    {
        using Renderer? renderer = TryCreateRenderer();
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new();
        WaterAtlas atlas = new(scene);
        atlas.Upload(null, 91.25f);
        AssertShaderAgrees(
            renderer, scene, atlas.Texture, EffectShaders.WaterCommon + EffectShaders.FlowWaves,
            "tn_river(p.x, p.y, tn_atlas(19, 0).x).x", p => FlowSurface.Ripple(p.X, p.Y, 91.25f).X);
    }

    [Fact]
    public void AWakeSpreadsFadesAndStaysPutWhenTheWindowMoves()
    {
        WaterInteraction water = new(64, 0.5f);
        water.Follow(0f, 0f);
        water.Push(2f, 1f, 1f, 2f);
        water.AddFoam(2f, 1f, 1.5f, 1f);
        Assert.True(water.FoamAt(2f, 1f) > 0.8f);

        // The window scrolls under it; the foam must not come along.
        water.Follow(5f, 4f);
        Assert.True(water.FoamAt(2f, 1f) > 0.8f, "the foam moved with the window");

        for (int i = 0; i < 30; i++)
        {
            water.Update(1f / 30f);
        }

        Assert.NotEqual(0f, water.HeightAt(4.5f, 1f));
        for (int i = 0; i < 900; i++)
        {
            water.Update(1f / 30f);
        }

        Assert.True(MathF.Abs(water.HeightAt(2f, 1f)) < 0.01f, "the wake never calmed down");
        Assert.True(water.FoamAt(2f, 1f) < 0.01f, "the foam never faded");
    }

    [Fact]
    public void FoamRidesTheCurrent()
    {
        WaterInteraction water = new(64, 0.5f) { Drift = new Vector2(2f, 0f), FoamLife = 1000f };
        water.Follow(0f, 0f);
        water.AddFoam(-4f, 0f, 1.5f, 1f);
        for (int i = 0; i < 60; i++)
        {
            water.Update(1f / 30f);
        }

        // Two seconds at two metres a second.
        Assert.True(water.FoamAt(0f, 0f) > 0.4f, $"expected the foam downstream, found {water.FoamAt(0f, 0f)}");
        Assert.True(water.FoamAt(-4f, 0f) < 0.1f);
    }

    [Fact]
    public void AWaveThatHasNotBrokenIsAHillAndABarrelHasARoof()
    {
        BreakingWave wave = new() { Height = 3f, NominalHeight = 3f, PhaseLength = 18f };
        float shoulder = wave.BreakX + (18f * 2f);
        float barrel = wave.BreakX - (18f * 0.45f);

        // On the shoulder nothing overhangs: z only ever increases.
        for (float i = 1f; i < 15f; i += 0.25f)
        {
            Assert.True(wave.PointAt(shoulder, i).Z >= wave.PointAt(shoulder, i - 0.25f).Z - 0.02f, $"overhang at {i}");
        }

        // In the barrel the lip is in front of the wall, with air between.
        Vector3 wall = wave.PointAt(barrel, 12f);
        Vector3 roof = wave.PointAt(barrel, BreakingWave.CeilingIndex);
        Vector3 lip = wave.PointAt(barrel, BreakingWave.LipIndex);
        Assert.True(lip.Z - wall.Z > 2.2f, $"the barrel is only {lip.Z - wall.Z:F2} m deep");
        Assert.True(roof.Y > 2.2f, $"the roof is only {roof.Y:F2} m up");
        Assert.True(lip.Y < roof.Y);
    }

    [Fact]
    public void TheNormalsPointOutOfTheWater()
    {
        BreakingWave wave = new() { Height = 3f, NominalHeight = 3f };
        Assert.True(wave.Evaluate(40f, 2f).Normal.Y > 0.7f, "the back faces up");
        Assert.True(wave.Evaluate(8f, 12f).Normal.Z > 0.3f, "the face looks where the wave is going");
        float barrel = wave.BreakX - (wave.PhaseLength * 0.45f);
        Assert.True(wave.Evaluate(barrel, BreakingWave.CeilingIndex).Normal.Y < 0f, "the roof looks down into the barrel");
    }

    [Fact]
    public void FallingOntoAWaveLandsOnItsTop()
    {
        BreakingWave wave = new() { Height = 3f, NominalHeight = 3f };
        float barrel = wave.BreakX - (wave.PhaseLength * 0.45f);
        float index = wave.IndexUnder(barrel, wave.CrestZ + 1.5f);
        Assert.True(index < BreakingWave.LipIndex, $"landed under the lip, at {index}");
        Assert.True(wave.PointAt(barrel, index).Y > 2f);
    }

    [Fact]
    public void TheWaveMeetsTheSeaAtItsEdges()
    {
        OceanWaves sea = Sea();
        BreakingWave wave = new() { Height = 3f, NominalHeight = 3f, Sea = sea, CrestZ = 11f };
        foreach (float index in new[] { 0f, BreakingWave.ProfilePoints - 1f })
        {
            Vector3 point = wave.PointAt(12f, index);
            Assert.Equal(sea.HeightAt(point.X, point.Z), point.Y, 3);
        }
    }

    [Fact]
    public void ARiverAnswersForTheWaterItDraws()
    {
        using Scene scene = new();
        RiverSection[] sections = new RiverSection[40];
        for (int i = 0; i < sections.Length; i++)
        {
            sections[i] = new RiverSection(new Vector3(0f, -i * 0.05f, i * 2f), Vector2.UnitY, 8f);
        }

        FlowSurface river = new(scene, sections, 2f, (row, across) => new FlowCell(0.2f, 3f - (MathF.Abs(across) * 2f), row / 40f, 1.5f));
        river.Update(1f / 60f, new Vector3(0f, 0f, 20f));
        Assert.Equal(78f, river.Length, 3);
        Assert.True(river.Sample(20f, 0f).Speed > river.Sample(20f, 7.5f).Speed, "the middle runs faster than the bank");
        Assert.True(river.Sample(70f, 0f).Waves > river.Sample(10f, 0f).Waves);
        Assert.Equal(river.Sample(33f, 2f).Waves * FlowSurface.Ripple(2f, 33f, river.Clock).X, river.WaveHeight(33f, 2f), 4);
    }

    [Fact]
    public void ABakedSkyIsBrightestAtTheSun()
    {
        SkyRecipe recipe = SkyRecipe.Tropical with { Coverage = 0f };
        const int width = 256;
        byte[] pixels = SkyBaker.Paint(recipe, width);
        Assert.Equal(width * width / 2 * 4, pixels.Length);

        Vector3 sun = recipe.SunDirection;
        int x = (int)(((MathF.Atan2(sun.Z, sun.X) / MathF.Tau) + 0.5f) * width);
        int y = (int)(MathF.Acos(sun.Y) / MathF.PI * width / 2);
        int at = ((y * width) + x) * 4;
        int opposite = ((y * width) + ((x + (width / 2)) % width)) * 4;
        Assert.True(pixels[at] > pixels[opposite] + 40, $"sun {pixels[at]}, away from it {pixels[opposite]}");
        // And the day sky is blue where the sun is not.
        Assert.True(pixels[opposite + 2] > pixels[opposite]);
    }

    [Fact]
    public void ASceneWithAllOfItRenders()
    {
        using Renderer? renderer = TryCreateRenderer(96);
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new();
        SkyBaker.Apply(scene, SkyRecipe.Tropical, 128);
        OceanSurface sea = new(scene, Sea(), 300f, 48);
        BreakingWaveSurface wave = new(scene, sea, new BreakingWave(), 48, 24);
        Node camera = scene.AddCamera(Camera.Perspective(1f, 0.1f, 900f), new Vector3(20f, 4f, 16f));
        camera.LookAt(new Vector3(0f, 1f, 0f));
        for (int i = 0; i < 3; i++)
        {
            wave.Update();
            sea.Update(1f / 30f, camera.Position, Vector3.Zero);
            renderer.Render(scene, camera);
        }

        byte[] pixels = renderer.ReadPixels();
        Assert.Contains(pixels.Where((_, i) => i % 4 != 3), value => value is > 60 and < 250);
        Assert.True(renderer.Stats.DrawCalls >= 2);
    }

    /// <summary>
    /// The flat water in front of the wave belongs to the wave's mesh, and must look like the sea around it: with
    /// a swell running through and right beside the barrel, where the wave has its darkest shades.
    /// </summary>
    [Theory]
    [InlineData(3f)]
    [InlineData(11f)]
    [InlineData(24f)]
    public void TheSeamBetweenWaveAndSeaCannotBeSeen(float time)
    {
        using Renderer? renderer = TryCreateRenderer(96);
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new();
        SkyBaker.Apply(scene, SkyRecipe.Tropical, 128);
        OceanWaves waves = OceanWaves.FromWind(new Vector2(0.12f, 1f), 1.3f, 60f, new Vector2(0.7f, 0.6f), 6f, 3);
        waves.Advance(time);
        // Ripples and foam move with the clock, and the two pictures are taken at different times.
        OceanSurface sea = new(scene, waves, 300f, 96) { BottomDepth = 8f, Style = OpenWaterStyle.TropicalSea with { Ripples = 0f, Foam = 0f } };
        BreakingWaveSurface wave = new(scene, sea, new BreakingWave { BreakX = 9f, PhaseLength = 18f }, 96, 40);
        float seam = wave.Wave.CrestZ + wave.Wave.FrontExtent;
        Node camera = scene.AddCamera(Camera.Perspective(0.5f, 0.1f, 900f), new Vector3(2f, 3.2f, seam + 11f));
        camera.LookAt(new Vector3(0f, 0.2f, seam));

        double[] Rows(bool visible)
        {
            wave.SetVisible(visible);
            wave.Update();
            sea.Update(0f, camera.Position, new Vector3(500f, 0f, 500f));
            renderer.Render(scene, camera);
            byte[] pixels = renderer.ReadPixels();
            // Bands of eight rows: broad enough to be blind to ripples, narrow enough to see an edge.
            return [.. Enumerable.Range(0, 12).Select(band => Enumerable.Range(band * 8 * 96, 8 * 96)
                .Average(i => (pixels[i * 4] + pixels[(i * 4) + 1] + pixels[(i * 4) + 2]) / 3.0))];
        }

        double[] open = Rows(false), closed = Rows(true);
        // The first four bands hold the wave itself.
        for (int band = 4; band < open.Length; band++)
        {
            Assert.True(Math.Abs(open[band] - closed[band]) < 4.0, $"band {band}: {open[band]:0} without the wave, {closed[band]:0} with it");
        }
    }

    /// <summary>The detail texture must repeat without an edge, or the sea shows a grid.</summary>
    [Fact]
    public void WaterDetailRepeatsWithoutAnEdge()
    {
        const int size = 128;
        byte[] pixels = WaterDetail.Build(size);
        Assert.Equal(size * size * 4, pixels.Length);
        for (int channel = 0; channel < 4; channel++)
        {
            double inside = 0, across = 0;
            for (int y = 0; y < size; y++)
            {
                int At(int x) => pixels[(((y * size) + x) * 4) + channel];
                inside += Math.Abs(At(size / 2) - At((size / 2) - 1));
                across += Math.Abs(At(0) - At(size - 1));
            }

            Assert.True(across < (inside * 2.2) + (size * 2), $"channel {channel}: {across / size:0.0} across the edge, {inside / size:0.0} inside");
        }

        // A slope map that leans to one side would tilt the whole sea.
        double lean = Enumerable.Range(0, size * size).Average(i => pixels[i * 4] - 127.5);
        Assert.InRange(lean, -3.0, 3.0);
    }

    [Fact]
    public void WaterDetailIsTheSameEveryTime() => Assert.Equal(WaterDetail.Build(64), WaterDetail.Build(64));

    /// <summary>The pipelined read hands out the frame before; only the first call returns what was just drawn.</summary>
    [Fact]
    public void PipelinedPixelsAreOneFrameBehind()
    {
        using Renderer? renderer = TryCreateRenderer(32);
        if (renderer is null)
        {
            return;
        }

        using Scene scene = new();
        Node camera = scene.AddCamera(Camera.Perspective(1f, 0.1f, 10f));
        byte[] direct = new byte[32 * 32 * 4], late = new byte[32 * 32 * 4];
        scene.Environment = scene.Environment with { Background = new Vector4(1f, 0f, 0f, 1f) };
        renderer.Render(scene, camera);
        renderer.ReadPixels().CopyTo(direct, 0);
        renderer.ReadPixelsPipelined(late);
        scene.Environment = scene.Environment with { Background = new Vector4(0f, 0f, 1f, 1f) };
        renderer.Render(scene, camera);
        renderer.ReadPixelsPipelined(late);
        Assert.Equal(direct, late);
        renderer.Render(scene, camera);
        renderer.ReadPixelsPipelined(late);
        Assert.Equal(renderer.ReadPixels(), late);
    }

    [Fact]
    public void NodesKnowWhetherTheyAreVisible()
    {
        using Scene scene = new();
        Node node = scene.CreateNode();
        Assert.True(node.Visible);
        node.Visible = false;
        Assert.False(node.Visible);
    }
}

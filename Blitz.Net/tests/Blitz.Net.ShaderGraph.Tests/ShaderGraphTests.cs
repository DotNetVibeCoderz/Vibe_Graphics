using System.Numerics;
using Blitz.Net.Gpu;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Xunit.Abstractions;

namespace Blitz.Net.ShaderGraph.Tests;

public class CompileTests(ITestOutputHelper output)
{
    /// <summary>A graph that exercises <paramref name="def"/>: required inputs fed, its outputs routed to the output node.</summary>
    internal static ShaderGraph Harness(NodeDefinition def)
    {
        var g = new ShaderGraph("node_" + def.Kind.Replace('.', '_'));
        var n = g.Add(def.Kind, def.Kind.StartsWith("param.") ? [("Name", "p")] : []);
        foreach (var p in def.Inputs.Where(p => p.Required))
        {
            var src = p.Type switch
            {
                PortType.Texture => g.Add("input.texture"),
                PortType.Bool => g.Add("logic.compare"),
                _ => g.Add("noise.value"),
            };
            g.Connect(src, src.Definition!.Outputs[0].Name, n, p.Name);
        }
        var o = g.Add("output");
        if (def.Kind == "output") { g.Remove(o.Id); return g; }
        string[] targets = ["Emission", "Color", "Alpha"];
        int t = 0;
        foreach (var port in def.Outputs)
        {
            if (port.Type == PortType.Texture)
            {
                var s = g.Add("texture.sample");
                g.Connect(n, port.Name, s, "Texture");
                g.Connect(s, "RGB", o, targets[t++ % 3]);
            }
            else if (port.Type == PortType.Sampler)
            {
                var s = g.Add("texture.sample");
                g.Connect(g.Add("input.texture"), "Texture", s, "Texture");
                g.Connect(n, port.Name, s, "Sampler");
                g.Connect(s, "RGB", o, targets[t++ % 3]);
            }
            else if (t < 3) g.Connect(n, port.Name, o, targets[t++]);
        }
        return g;
    }

    public static IEnumerable<object[]> AllKinds() => NodeLibrary.All.Select(d => new object[] { d.Kind });

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void EveryNodeCompilesAndPassesNaga(string kind)
    {
        var g = Harness(NodeLibrary.Get(kind));
        var c = g.Compile();
        output.WriteLine(c.Source);
        Assert.True(c.Success, string.Join("\n", c.Diagnostics));
        Assert.NotNull(c.Descriptor);
        if (!GpuRuntime.IsAvailable) { output.WriteLine("SKIPPED naga: " + GpuRuntime.UnavailableReason); return; }
        string? err = c.Descriptor!.Validate();
        output.WriteLine(err ?? "naga: ok");
        Assert.Null(err);
        Assert.Empty(c.ValidateWgsl());
    }

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void EveryNodeEvaluatesOnTheCpu(string kind)
    {
        var ev = ShaderGraphEvaluator.Create(Harness(NodeLibrary.Get(kind)));
        Assert.True(ev.IsValid, string.Join("\n", ev.Diagnostics));
        ev.BaseTexture = TestArt.Sprite();
        var t = new Texture2D(16, 16);
        ev.Render(t, t.Bounds, 0.7f);
    }

    [Fact]
    public void SampleGraphsCompileAndValidate()
    {
        foreach (var (name, create) in SampleGraphs.All)
        {
            var c = create().Compile();
            Assert.True(c.Success, name + ": " + string.Join("\n", c.Diagnostics));
            output.WriteLine($"---- {name}\n{c.Source}");
            if (GpuRuntime.IsAvailable) Assert.True(c.Descriptor!.Validate() == null, name + ": " + c.Descriptor.Validate());
        }
    }

    [Fact]
    public void EmptyGraphIsThePlainSprite()
    {
        var g = new ShaderGraph("plain");
        g.Add("output");
        var c = g.Compile();
        Assert.Contains("let base = sg_unpremul(input.texel * input.color);", c.Source);
        Assert.Contains("return vec4<f32>(base.rgb * base.a + vec3<f32>(0.0, 0.0, 0.0), base.a);", c.Source);
        var ev = ShaderGraphEvaluator.Create(g);
        var sprite = TestArt.Sprite();
        ev.BaseTexture = sprite;
        var t = new Texture2D(sprite.Width, sprite.Height);
        ev.Render(t, t.Bounds, 0);
        for (int i = 0; i < t.Pixels.Length; i++)
        {
            uint a = t.Pixels[i], b = sprite.Pixels[i];
            for (int s = 0; s < 32; s += 8) Assert.InRange((int)((a >> s) & 0xFF) - (int)((b >> s) & 0xFF), -1, 1);
        }
    }

    [Fact]
    public void IdenticalExpressionsAreEmittedOnce()
    {
        var g = new ShaderGraph("cse");
        var uv = g.Add("input.uv");
        var a = g.Add("noise.value");
        var b = g.Add("noise.value");
        g.Connect(uv, "UV", a, "UV");
        g.Connect(uv, "UV", b, "UV");
        var add = g.Add("math.add");
        g.Connect(a, "Out", add, "A");
        g.Connect(b, "Out", add, "B");
        var o = g.Add("output");
        g.Connect(add, "Out", o, "Alpha");
        var c = g.Compile();
        output.WriteLine(c.Source);
        Assert.Equal(1, Count(c.Source, "sg_value_noise(input.uv * 8.0f)"));
        Assert.Equal(1, Count(c.Source, "fn sg_value_noise"));
        Assert.Contains($"(noise_{a.Id} + noise_{a.Id})", c.Source);
        Assert.Contains($"// [{a.Id}] Value Noise", c.Source);
    }

    [Fact]
    public void LinesMapBackToNodes()
    {
        var g = SampleGraphs.Dissolve();
        var c = g.Compile();
        var dissolve = g.Nodes.First(n => n.Kind == "effect.dissolve");
        var lines = c.Source.Split('\n');
        var mapped = c.LineToNode.Where(kv => kv.Value == dissolve.Id).Select(kv => lines[kv.Key - 1]).ToList();
        Assert.Contains(mapped, l => l.Contains("let dissolve_"));
    }

    [Fact]
    public void NagaErrorsMapToTheNode()
    {
        if (!GpuRuntime.IsAvailable) { output.WriteLine("SKIPPED: " + GpuRuntime.UnavailableReason); return; }
        NodeLibrary.Register(new NodeDefinition
        {
            Kind = "test.broken", Title = "Broken", Category = "Test",
            Outputs = [new PortDef("Out", PortType.Float)],
            Emit = _ => ["undefined_function_xyz(1.0)"],
            Eval = f => f.Out(0, 0f),
        });
        var g = new ShaderGraph("broken");
        var bad = g.Add("test.broken");
        var o = g.Add("output");
        g.Connect(bad, "Out", o, "Alpha");
        var c = g.Compile();
        Assert.True(c.Success);
        var errors = c.ValidateWgsl();
        output.WriteLine(string.Join("\n", errors));
        var e = Assert.Single(errors);
        Assert.Equal(bad.Id, e.NodeId);
    }

    private static int Count(string s, string sub)
    {
        int n = 0;
        for (int i = s.IndexOf(sub, StringComparison.Ordinal); i >= 0; i = s.IndexOf(sub, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }
}

public class ValidationTests
{
    private static Diagnostic Error(ShaderGraph g) => g.Validate().First(d => d.Severity == DiagnosticSeverity.Error);

    [Fact]
    public void MissingOutput()
    {
        var g = new ShaderGraph();
        g.Add("input.uv");
        Assert.Contains("no Material Output", Error(g).Message);
    }

    [Fact]
    public void TwoOutputs()
    {
        var g = new ShaderGraph();
        g.Add("output");
        var second = g.Add("output");
        Assert.Equal(second.Id, Error(g).NodeId);
    }

    [Fact]
    public void CycleIsReportedOnItsNodes()
    {
        var g = new ShaderGraph();
        var a = g.Add("math.add");
        var b = g.Add("math.multiply");
        g.Connect(a, "Out", b, "A");
        g.Connect(b, "Out", a, "A");
        var o = g.Add("output");
        g.Connect(b, "Out", o, "Alpha");
        var errors = g.Validate().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.Contains(errors, e => e.NodeId == a.Id && e.Message.Contains("cycle"));
        Assert.Contains(errors, e => e.NodeId == b.Id && e.Message.Contains("cycle"));
        Assert.False(g.Compile().Success);
    }

    [Fact]
    public void UnconnectedRequiredInput()
    {
        var g = new ShaderGraph();
        var d = g.Add("effect.dissolve");
        var o = g.Add("output");
        g.Connect(d, "Alpha", o, "Alpha");
        var e = Error(g);
        Assert.Equal(d.Id, e.NodeId);
        Assert.Equal("Noise", e.Port);
    }

    [Fact]
    public void UnreachableRequiredInputIsOnlyAWarning()
    {
        var g = new ShaderGraph();
        g.Add("effect.dissolve");
        g.Add("output");
        Assert.DoesNotContain(g.Validate(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(g.Validate(), d => d.Severity == DiagnosticSeverity.Warning);
    }

    [Fact]
    public void TextureIntoNumberIsATypeError()
    {
        var g = new ShaderGraph();
        var t = g.Add("input.texture");
        var add = g.Add("math.add");
        g.Connect(t, "Texture", add, "A");
        var o = g.Add("output");
        g.Connect(add, "Out", o, "Alpha");
        var e = Error(g);
        Assert.Equal(add.Id, e.NodeId);
        Assert.Contains("needs a number", e.Message);
    }

    [Fact]
    public void NumberIntoTextureIsATypeError()
    {
        var g = new ShaderGraph();
        var n = g.Add("const.float");
        var s = g.Add("texture.sample");
        g.Connect(n, "Out", s, "Texture");
        var o = g.Add("output");
        g.Connect(s, "RGB", o, "Color");
        Assert.Contains("Cannot connect", Error(g).Message);
    }

    [Fact]
    public void BadPortAndUnknownKind()
    {
        var g = new ShaderGraph();
        var x = g.Add("nope.kind");
        var o = g.Add("output");
        Assert.Contains(g.Validate(), d => d.NodeId == x.Id && d.Message.Contains("Unknown node kind"));
        var uv = g.Add("input.uv");
        g.Connect(uv, "Nope", o, "Color");
        Assert.Contains(g.Validate(), d => d.Message.Contains("no output 'Nope'"));
    }

    [Fact]
    public void ParameterNamesAreChecked()
    {
        var g = new ShaderGraph();
        var p = g.Add("param.float", ("Name", "bad name"));
        var o = g.Add("output");
        g.Connect(p, "Value", o, "Alpha");
        Assert.Equal(p.Id, Error(g).NodeId);

        var h = new ShaderGraph();
        h.Add("param.float", ("Name", "x"));
        var c = h.Add("param.color", ("Name", "x"));
        h.Add("output");
        Assert.Equal(c.Id, Error(h).NodeId);
    }

    [Fact]
    public void DynamicTypesResolveToTheWidest()
    {
        var g = new ShaderGraph();
        var uv = g.Add("input.uv");
        var add = g.Add("math.add");
        g.Connect(uv, "UV", add, "A");
        g.SetInput(add, "B", 0.25f);
        var o = g.Add("output");
        g.Connect(add, "Out", o, "Color");
        var c = g.Compile();
        Assert.Contains("(input.uv + vec2<f32>(0.25f))", c.Source);
        Assert.Contains("vec3<f32>(add_", c.Source); // vec2 → vec3 pads with 0
    }

    [Fact]
    public void ConversionRulesMatchOnCpuAndWgsl()
    {
        var v = new Vector4(0.25f, 0.5f, 0.75f, 0.9f);
        Assert.Equal(new Vector4(0.25f, 0.5f, 0.75f, 0), PortTypes.Convert(v, PortType.Vec4, PortType.Vec3));
        Assert.Equal(new Vector4(0.25f, 0.5f, 0, 1), PortTypes.Convert(v, PortType.Vec2, PortType.Vec4));
        Assert.Equal(new Vector4(0.25f, 0.25f, 0.25f, 0), PortTypes.Convert(v, PortType.Float, PortType.Vec3));
        Assert.Equal("vec4<f32>(x, 0.0, 1.0)", PortTypes.Convert("x", PortType.Vec2, PortType.Vec4));
        Assert.Equal("(c > 0.5)", PortTypes.Convert("c", PortType.Float, PortType.Bool));
        Assert.Equal("select(0.0, 1.0, b)", PortTypes.Convert("b", PortType.Bool, PortType.Float));
        Assert.False(PortTypes.CanConvert(PortType.Texture, PortType.Float));
    }
}

public class JsonTests
{
    [Fact]
    public void RoundTripPreservesEverything()
    {
        foreach (var (name, create) in SampleGraphs.All)
        {
            var g = create();
            string json = g.ToJson();
            var back = ShaderGraph.FromJson(json);
            Assert.Equal(json, back.ToJson());
            Assert.Equal(g.Compile().Source, back.Compile().Source);
            Assert.Equal(g.Nodes.Count, back.Nodes.Count);
            Assert.Equal(g.Links.Count, back.Links.Count);
            Assert.Equal(g.NextId, back.NextId);
        }
    }

    [Fact]
    public void FormatIsReadable()
    {
        var g = new ShaderGraph("tiny");
        var n = g.Add("noise.value", new Vector2(10, 20));
        g.SetInput(n, "Scale", 3);
        var o = g.Add("output");
        g.Connect(n, "Out", o, "Alpha");
        string json = g.ToJson();
        Assert.Contains("\"kind\": \"noise.value\"", json);
        Assert.Contains("\"fromPort\": \"Out\"", json);
        Assert.Contains("\"Scale\"", json);
    }

    [Fact]
    public void NewerVersionIsRejected() =>
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ShaderGraph.FromJson("{\"version\": 99, \"nodes\": [], \"links\": []}"));

    [Fact]
    public void UnknownKindsSurviveLoading()
    {
        var g = ShaderGraph.FromJson("{\"version\":1,\"name\":\"x\",\"nodes\":[{\"id\":4,\"kind\":\"future.node\",\"x\":0,\"y\":0}],\"links\":[]}");
        Assert.Equal("future.node", g.Nodes[0].Kind);
        Assert.Equal(5, g.NextId);
        Assert.Contains(g.Validate(), d => d.NodeId == 4);
    }
}

internal static class TestArt
{
    /// <summary>A 40x40 sprite: a soft-edged colored blob with transparent padding (for the outline).</summary>
    public static Texture2D Sprite(int size = 40)
    {
        var t = new Texture2D(size, size);
        float c = size / 2f;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            float dx = x + 0.5f - c, dy = y + 0.5f - c;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            float a = Math.Clamp((size * 0.38f - d) / 3f, 0, 1);
            if ((x / 6 + y / 6) % 2 == 0) a *= 0.85f;
            t.SetPixel(x, y, new Color((int)(80 + 160 * x / size), (int)(220 - 140 * y / size), 160, (int)(a * 255)));
        }
        t.MarkDirty();
        return t;
    }
}

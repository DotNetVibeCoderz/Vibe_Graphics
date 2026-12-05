namespace Blitz.Net.VisualScripting.Tests;

public class ValidationTests
{
    private static VsCompilation Compile(VsBuilder b) => VsRuntime.Compile(b.Document);

    private static VsDiagnostic Single(VsCompilation c, string code) => Assert.Single(c.Diagnostics, d => d.Code == code);

    [Theory]
    [InlineData("flow.bvs.json")]
    [InlineData("coroutine.bvs.json")]
    [InlineData("functions.bvs.json")]
    public void SampleGraphsAreValid(string file)
    {
        var c = VsRuntime.Compile(Harness.LoadGraph(file));
        Assert.False(c.HasErrors, c.ErrorText());
    }

    [Fact]
    public void TypeMismatchMapsToNodeAndPin()
    {
        var b = new VsBuilder("t");
        var upd = b.Node("event.update", 0, 0);
        var self = b.Node("scene.self", 0, 100);
        var br = b.Node("flow.branch", 200, 0);
        b.Exec(upd, br).Link(self, "self", br, "cond");
        var d = Single(Compile(b), "BVS004");
        Assert.Equal(br, d.NodeId);
        Assert.Equal("cond", d.Pin);
        Assert.Equal(VsSeverity.Error, d.Severity);
    }

    [Fact]
    public void ImplicitConversionsAreRecordedAsHints()
    {
        var b = new VsBuilder("t");
        var upd = b.Node("event.update", 0, 0);
        var ri = b.Node("math.random_int", 0, 100);
        var vl = b.Node("vec.from_angle", 200, 100);
        var pos = b.Node("scene.set_position", 200, 0);
        var p = b.Node("debug.print", 400, 0);
        b.Chain(upd, pos, p).Link(ri, "result", vl, "angle").Link(vl, "result", pos, "position").Link(vl, "result", p, "value");
        var c = Compile(b);
        Assert.False(c.HasErrors, c.ErrorText());
        Assert.Contains(c.Conversions, x => x.From == VsType.Int && x.To == VsType.Float && x.Kind == VsConversion.Implicit);
        Assert.Contains(c.Conversions, x => x.From == VsType.Vector2 && x.To == VsType.Any);
        Assert.Equal("int → float", VsConversions.Hint(VsType.Int, VsType.Float));
        Assert.Equal(VsConversion.None, VsConversions.Classify(VsType.Float, VsType.Int));
        Assert.Equal(VsConversion.Dynamic, VsConversions.Classify(VsType.Any, VsType.Vector2));
    }

    [Fact]
    public void UnknownTypeAndMissingRequiredPinAreErrors()
    {
        var b = new VsBuilder("t");
        var r = b.Node("event.ready", 0, 0);
        var each = b.Node("flow.foreach", 200, 0);
        var bogus = b.Node("does.not.exist", 0, 200);
        b.Exec(r, each);
        var c = Compile(b);
        Assert.Equal(bogus, Single(c, "BVS001").NodeId);
        var req = Single(c, "BVS006");
        Assert.Equal(each, req.NodeId);
        Assert.Equal("list", req.Pin);
    }

    [Fact]
    public void DataCyclesAreDetected()
    {
        var b = new VsBuilder("t");
        var u = b.Node("event.update", 0, 0);
        var a = b.Node("math.add", 0, 100);
        var m = b.Node("math.mul", 200, 100);
        var p = b.Node("debug.print", 200, 0);
        b.Exec(u, p).Link(a, "result", m, "a").Link(m, "result", a, "a").Link(m, "result", p, "value");
        var c = Compile(b);
        Assert.Contains(c.Diagnostics, d => d.Code == "BVS008" && (d.NodeId == a || d.NodeId == m));
    }

    [Fact]
    public void ExecOutputWithTwoLinksAndDataInputWithTwoLinksAreErrors()
    {
        var b = new VsBuilder("t");
        var u = b.Node("event.update", 0, 0);
        var p1 = b.Node("debug.print", 200, 0);
        var p2 = b.Node("debug.print", 200, 100);
        var t1 = b.Node("time.total", 0, 200);
        var t2 = b.Node("time.total", 0, 300);
        b.Exec(u, p1).Exec(u, p2).Link(t1, "seconds", p1, "value").Link(t2, "seconds", p1, "value");
        var c = Compile(b);
        Assert.Equal(2, c.Diagnostics.Count(d => d.Code == "BVS005"));
    }

    [Fact]
    public void ExecToDataLinkIsRejected()
    {
        var b = new VsBuilder("t");
        var u = b.Node("event.update", 0, 0);
        var p = b.Node("debug.print", 200, 0);
        b.Link(u, "then", p, "value");
        Assert.Contains(Compile(b).Diagnostics, d => d.Code == "BVS004" && d.NodeId == p);
    }

    [Fact]
    public void LatentNodesAreNotAllowedInFunctionsAndEntryIsRequired()
    {
        var b = new VsBuilder("t");
        b.BeginFunction("F", [], []);
        var d = b.Node("flow.delay", 0, 0);
        b.EndFunction();
        var c = Compile(b);
        Assert.Contains(c.Diagnostics, x => x.Code == "BVS009" && x.NodeId == d && x.Function == "F");
        Assert.Contains(c.Diagnostics, x => x.Code == "BVS012" && x.Function == "F");
    }

    [Fact]
    public void UnknownVariableAndFunctionAndInvalidLiteral()
    {
        var b = new VsBuilder("t");
        b.Var("speed", "float", "abc");
        var u = b.Node("event.update", 0, 0);
        var g = b.Node("var.get", 0, 100, "name", "nope");
        var call = b.Node("function.call", 200, 0, "function", "Missing");
        var br = b.Node("flow.branch", 400, 0);
        b.Chain(u, call, br).Lit(br, "cond", "maybe");
        var c = Compile(b);
        Assert.Contains(c.Diagnostics, x => x.Code == "BVS010" && x.NodeId == g);
        Assert.Contains(c.Diagnostics, x => x.Code == "BVS010" && x.NodeId == call);
        Assert.Contains(c.Diagnostics, x => x.Code == "BVS007" && x.NodeId == br && x.Pin == "cond");
        Assert.Contains(c.Diagnostics, x => x.Code == "BVS011");
    }

    [Fact]
    public void UnreachableNodeIsAWarning()
    {
        var b = new VsBuilder("t");
        var p = b.Node("debug.print", 0, 0);
        var c = Compile(b);
        Assert.False(c.HasErrors);
        Assert.Equal(VsSeverity.Warning, Single(c, "BVS100").Severity);
        Assert.Equal(p, c.Diagnostics[0].NodeId);
    }

    [Fact]
    public void RunningAGraphWithErrorsThrowsWithDiagnostics()
    {
        var b = new VsBuilder("t");
        b.Node("nope", 0, 0);
        var ex = Assert.Throws<VsCompileException>(() => VsRuntime.GetProgram(b.Document));
        Assert.Contains("BVS001", ex.Message);
    }

    [Fact]
    public void PhysicsEventsNeedTheAdapter()
    {
        var b = new VsBuilder("t");
        var e = b.Node("event.body_entered", 0, 0);
        var p = b.Node("debug.print", 200, 0);
        b.Exec(e, p).Link(e, "other", p, "value");
        Physics.VsPhysics.Register();
        var c = Compile(b);
        Assert.False(c.HasErrors, c.ErrorText());
        Assert.Equal("body_entered", c.Main.Instrs[0].Signature!.EventKey);
    }

    [Fact]
    public void DocumentRoundTripsThroughJson()
    {
        var doc = Harness.LoadGraph("functions.bvs.json");
        var json = VsRuntime.Serialize(doc);
        var again = VsRuntime.Parse(json);
        Assert.Equal(json, VsRuntime.Serialize(again));
        Assert.Equal(2, again.Functions.Count);
        Assert.Equal("#FF8000", again.Variables[1].Value);
    }

    [Fact]
    public void LenientJsonAcceptsNumbersForLiterals()
    {
        var doc = VsRuntime.Parse("""{ "name": "n", "variables": [ { "name": "a", "type": "int", "value": 3 } ], "graph": { "nodes": [ { "id": "s", "type": "flow.sequence", "props": { "count": 3 } } ] } }""");
        Assert.Equal("3", doc.Variables[0].Value);
        Assert.Equal("3", doc.Graph.Nodes[0].Props!["count"]);
    }
}

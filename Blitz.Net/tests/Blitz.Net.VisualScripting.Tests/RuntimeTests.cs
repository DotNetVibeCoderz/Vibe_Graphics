using System.Numerics;
using Blitz.Net.Scene;
using Blitz.Net.VisualScripting.Tests.VisualScripts;

namespace Blitz.Net.VisualScripting.Tests;

public class CoroutineTests
{
    [Fact]
    public void DelayAndWaitFramesResumeOnLaterFrames()
    {
        var node = new VisualScriptNode(Harness.LoadGraph("coroutine.bvs.json")) { Trace = [] };
        var (tree, _) = Harness.Host(node);
        var at = new Dictionary<string, int>();
        for (int f = 0; f < 40; f++)
        {
            Harness.Step(tree, f);
            foreach (var l in node.Trace) at.TryAdd(l, f);
            node.Trace.Clear();
        }
        Assert.Equal(0, at["start"]);
        Assert.InRange(at["after delay"], 14, 15);          // 0.25 s at 60 fps
        Assert.Equal(at["after delay"] + 3, at["after frames"]);
        Assert.InRange(at["oneshot"], 17, 18);
        Assert.InRange(at["1"], 5, 6);                      // timer 0.1 s, count printed and echoed via signal
        node.TryGetVariable("ticks", out var ticks);
        Assert.InRange(ticks.AsInt, 35, 38);                // one delayed increment per frame
        Assert.InRange(node.PendingCoroutines, 1, 4);
    }

    [Fact]
    public void SignalsEchoTimerCounts()
    {
        var prints = Harness.RunPrints(Harness.LoadGraph("coroutine.bvs.json"), 20);
        int i = prints.IndexOf("1");
        Assert.Equal("1", prints[i + 1]); // pt prints count, then emit → On Signal prints the arg
    }
}

public class DebuggerTests
{
    [Fact]
    public void BreakpointPausesStepOverAndContinue()
    {
        var node = new VisualScriptNode(Harness.LoadGraph("flow.bvs.json")) { Trace = [] };
        var (tree, _) = Harness.Host(node);
        Harness.Step(tree, -1); // ready + first update (count = 1)
        var dbg = node.EnableDebugging();
        int hits = 0;
        dbg.Paused += _ => hits++;
        Assert.True(dbg.SetBreakpoint("p_fizz"));
        Assert.False(dbg.SetBreakpoint("cat")); // pure nodes cannot break
        node.Trace.Clear();

        Harness.Step(tree, 0); // count 2: no fizz
        Assert.False(dbg.IsPaused);
        Harness.Step(tree, 1); // count 3: fizz → pause before printing
        Assert.True(dbg.IsPaused);
        Assert.Equal(1, hits);
        Assert.Equal("p_fizz", dbg.PausedNodeId);
        Assert.DoesNotContain("fizz 3", node.Trace);
        Assert.Contains(dbg.CapturePins("eq0"), p => !p.IsInput && p.Value == "true");

        // While paused, frames do nothing.
        Harness.Step(tree, 2);
        Assert.True(dbg.IsPaused);
        node.TryGetVariable("count", out var c);
        Assert.Equal(3, c.AsInt);

        dbg.StepOver();
        Harness.Step(tree, 3); // runs p_fizz, then pauses at the next node (the sequence, resumed)
        Assert.Contains("fizz 3", node.Trace);
        Assert.True(dbg.IsPaused);
        Assert.Equal("seq", dbg.PausedNodeId);
        Assert.Contains(dbg.CapturePins("p_fizz"), p => p.IsInput && p.Value == "fizz 3");
        Assert.Contains(dbg.CapturePins("cat"), p => !p.IsInput && p.Value == "fizz 3");

        dbg.Continue();
        Harness.Step(tree, 4);
        Assert.False(dbg.IsPaused);
        Assert.Contains("A", node.Trace);
        Assert.True(dbg.CountOf("p_fizz") >= 1);
        var doc = node.Document!;
        int link = doc.Graph.Links.FindIndex(l => l.From == "e_upd");
        Assert.True(dbg.LinkCounts[link] >= 3);
        int dataLink = doc.Graph.Links.FindIndex(l => l.From == "g_cnt");
        Assert.Equal(0, dbg.LinkCounts[dataLink]);
    }

    [Fact]
    public void BreakNextPausesAtTheFirstNode()
    {
        var node = new VisualScriptNode(Harness.LoadGraph("functions.bvs.json"));
        var (tree, _) = Harness.Host(node);
        Harness.Step(tree, 0);
        var dbg = node.EnableDebugging();
        dbg.BreakNext();
        Harness.Step(tree, 1);
        Assert.Equal("u", dbg.PausedNodeId);
        node.DisableDebugging();
        Harness.Step(tree, 2);
        Assert.Null(node.Debugger);
    }
}

public class EquivalenceTests
{
    [Theory]
    [InlineData("flow.bvs.json")]
    [InlineData("coroutine.bvs.json")]
    [InlineData("functions.bvs.json")]
    public void CompiledAndInterpretedTracesAreIdentical(string file)
    {
        VisualScriptBase compiled = file switch
        {
            "flow.bvs.json" => new FlowGraph(),
            "coroutine.bvs.json" => new CoroutineGraph(),
            _ => new FunctionsGraph(),
        };
        var interpreted = Harness.Record(new VisualScriptNode(Harness.LoadGraph(file)), 150);
        var generated = Harness.Record(compiled, 150);
        Assert.True(interpreted.Count > 150);
        for (int i = 0; i < Math.Min(interpreted.Count, generated.Count); i++) Assert.Equal(interpreted[i], generated[i]);
        Assert.Equal(interpreted.Count, generated.Count);
    }

    [Fact]
    public void CompiledScriptsRegisterWithNodeRegistryAndExposeVariables()
    {
        var g = (FlowGraph)NodeRegistry.Create("FlowGraph");
        Assert.Equal(0, g.VarCount);
        var (tree, _) = Harness.Host(g);
        Harness.Step(tree, 0);
        Assert.Equal(1, g.VarCount);
        Assert.Equal(5, g.VarI);
        Assert.True(g.TrySetVariable("count", VsValue.FromInt(10)));
        Assert.Equal(10, g.VarCount);
    }
}

public class AllocationTests
{
    private static long Measure(SceneTree tree)
    {
        int f = 0;
        for (; f < 300; f++) Harness.Step(tree, f);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (; f < 900; f++) Harness.Step(tree, f);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void Node2DTransformWritesAllocateBaseline()
    {
        var n = new Node2D("n");
        var root = new Node2D("r");
        root.AddChild(n);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) { n.Position = new Vector2(i, 1); n.Rotation = i; }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void SteadyStateInterpreterAllocatesNothing()
    {
        var b = new VsBuilder("alloc");
        b.Var("acc", "float", "0").Var("hits", "int", "0");
        var u = b.Node("event.update", 0, 0);
        var seq = b.Node("flow.sequence", 150, 0, "count", "3");
        var loop = b.Node("flow.for", 300, 0);
        var gAcc = b.Node("var.get", 300, 200, "name", "acc");
        var mul = b.Node("math.mul", 450, 200);
        var add = b.Node("math.add", 600, 200);
        var setAcc = b.Node("var.set", 450, 0, "name", "acc");
        var gt = b.Node("math.compare", 300, 300, "op", "gt", "type", "float");
        b.Lit(gt, "b", "100");
        var br = b.Node("flow.branch", 300, 100);
        var reset = b.Node("var.set", 450, 100, "name", "acc");
        var delay = b.Node("flow.delay", 300, 400);
        b.Lit(delay, "seconds", "0.05");
        var time = b.Node("time.total", 300, 500);
        var sin = b.Node("math.unary", 450, 500, "fn", "sin");
        var lerp = b.Node("vec.lerp", 600, 500);
        b.Lit(lerp, "b", "100,40");
        var setPos = b.Node("scene.set_position", 450, 400);
        var find = b.Node("scene.find_in_group", 600, 600);
        var tpos = b.Node("scene.get_position", 750, 600);
        var look = b.Node("scene.look_at", 600, 400);
        var ff = b.Node("flow.flip_flop", 750, 400);
        var gate = b.Node("flow.gate", 900, 400);
        var gh = b.Node("var.get", 900, 600, "name", "hits");
        var inc = b.Node("math.add", 1050, 600, "type", "int");
        b.Lit(inc, "b", "1");
        var setHits = b.Node("var.set", 1050, 400, "name", "hits");
        b.Exec(u, seq).Exec(seq, loop, "then_0").Exec(loop, setAcc, "body").Exec(seq, br, "then_1").Exec(br, reset, "true")
            .Exec(seq, delay, "then_2").Chain(delay, setPos, look, ff).Exec(ff, gate, "a", "enter").Exec(gate, setHits, "exit")
            .Link(loop, "index", mul, "a").Link(u, "delta", mul, "b").Link(gAcc, "value", add, "a").Link(mul, "result", add, "b").Link(add, "result", setAcc, "value")
            .Link(gAcc, "value", gt, "a").Link(gt, "result", br, "cond")
            .Link(time, "seconds", sin, "x").Link(sin, "result", lerp, "t").Link(lerp, "result", setPos, "position")
            .Link(find, "node", tpos, "target").Link(tpos, "position", look, "point")
            .Link(gh, "value", inc, "a").Link(inc, "result", setHits, "value");

        var node = new VisualScriptNode(b.Document);
        var player = new Node2D("Player") { Position = new Vector2(50, 50) };
        player.AddToGroup("player");
        var root = new Node2D("Root");
        root.AddChild(player);
        root.AddChild(node);
        var tree = new SceneTree(root);
        Assert.False(VsRuntime.Compile(b.Document).HasErrors);
        long allocated = Measure(tree);
        // The same tree without the script: SceneTree itself allocates a little per frame (core, outside this module).
        var baseRoot = new Node2D("Root");
        var basePlayer = new Node2D("Player");
        basePlayer.AddToGroup("player");
        baseRoot.AddChild(basePlayer);
        baseRoot.AddChild(new Node2D("NoScript"));
        long baseline = Measure(new SceneTree(baseRoot));
        Assert.Equal(baseline, allocated);
        node.TryGetVariable("hits", out var hits);
        Assert.True(hits.AsInt > 100);
        Assert.NotEqual(0f, node.Rotation);
    }
}

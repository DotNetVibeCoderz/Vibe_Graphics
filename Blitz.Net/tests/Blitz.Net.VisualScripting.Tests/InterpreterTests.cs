using System.Numerics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.VisualScripting.Tests;

public class InterpreterTests
{
    [Fact]
    public void FlowNodesRunInBlueprintOrder()
    {
        var prints = Harness.RunPrints(Harness.LoadGraph("flow.bvs.json"), 6);
        Assert.Equal(["ada", "bob", "cyd", "5", "0.5", "once", "2", "fizz 3", "5", "A", "5", "5.5", "fizz 6", "7"], prints);
    }

    [Fact]
    public void FunctionsRecurseAndReturnSeveralOutputs()
    {
        var prints = Harness.RunPrints(Harness.LoadGraph("functions.bvs.json"), 1);
        Assert.Equal(["0", "1", "1", "2", "3", "5", "8", "13"], prints.Take(8));
        Assert.Equal("(8.7758, 4.7943)", prints[8]);
        Assert.Equal("v=(8.7758, 4.7943)", prints[9]);
    }

    [Fact]
    public void MathAndLogicNodes()
    {
        string Eval(string type, string[] props, params (string Pin, string Lit)[] inputs)
        {
            var b = new VsBuilder("m");
            var r = b.Node("event.ready", 0, 0);
            var n = b.Node(type, 0, 100, props);
            var p = b.Node("debug.print", 200, 0);
            foreach (var (pin, lit) in inputs) b.Lit(n, pin, lit);
            var sig = BuiltinNodes.Build(b.Graph.FindNode(n)!, new VsSignatureContext(b.Document, null))!;
            b.Exec(r, p).Link(n, sig.Select(VsPinDir.Out, false)[0].Name, p, "value");
            return Assert.Single(Harness.RunPrints(b.Document, 1));
        }

        Assert.Equal("7", Eval("math.add", ["type", "int"], ("a", "3"), ("b", "4")));
        Assert.Equal("(4, 6)", Eval("math.add", ["type", "vector2"], ("a", "1,2"), ("b", "3,4")));
        Assert.Equal("-1", Eval("math.sub", [], ("a", "1"), ("b", "2")));
        Assert.Equal("0", Eval("math.div", ["type", "int"], ("a", "1"), ("b", "0")));
        Assert.Equal("2", Eval("math.mod", ["type", "int"], ("a", "-1"), ("b", "3")));
        Assert.Equal("true", Eval("math.compare", ["op", "ge", "type", "float"], ("a", "2"), ("b", "2")));
        Assert.Equal("true", Eval("math.compare", ["op", "eq", "type", "string"], ("a", "x"), ("b", "x")));
        Assert.Equal("1", Eval("math.clamp", [], ("value", "5")));
        Assert.Equal("2.5", Eval("math.lerp", [], ("a", "0"), ("b", "10"), ("t", "0.25")));
        Assert.Equal("3", Eval("math.unary", ["fn", "sqrt"], ("x", "9")));
        Assert.Equal("-3", Eval("math.to_int", [], ("x", "-3.7")));
        Assert.Equal("false", Eval("logic.xor", [], ("a", "true"), ("b", "true")));
        Assert.Equal("5", Eval("vec.length", [], ("v", "3,4")));
        Assert.Equal("5", Eval("vec.distance", [], ("a", "0,0"), ("b", "3,4")));
        Assert.Equal("(0, 1)", Eval("vec.normalize", [], ("v", "0,9")));
        Assert.Equal("ab", Eval("string.concat", [], ("a", "a"), ("b", "b")));
        Assert.Equal("#808080FF", Eval("color.lerp", [], ("a", "#FFFFFF"), ("b", "#000000"), ("t", "0.5")));
        Assert.Equal("y", Eval("logic.select", ["type", "string"], ("cond", "false"), ("a", "x"), ("b", "y")));
    }

    [Fact]
    public void RandomNodesAreSeededAndDeterministic()
    {
        var b = new VsBuilder("r", seed: 99);
        var u = b.Node("event.update", 0, 0);
        var rnd = b.Node("math.random_int", 0, 100);
        var p = b.Node("debug.print", 200, 0);
        b.Exec(u, p).Link(rnd, "result", p, "value");
        var a = Harness.RunPrints(b.Document, 20);
        var c = Harness.RunPrints(b.Document, 20);
        Assert.Equal(a, c);
        Assert.True(a.Distinct().Count() > 5);
        var other = Harness.RunPrints(b.Document, 20, n => n.Seed = 5);
        Assert.NotEqual(a, other);
    }

    [Fact]
    public void SceneNodesMoveFindSpawnFreeAndSignal()
    {
        var bullet = new Node2D("Bullet");
        VsRuntime.RegisterScene("test-bullet", PackedScene.Pack(bullet));

        var b = new VsBuilder("scene");
        var r = b.Node("event.ready", 0, 0);
        var setPos = b.Node("scene.set_position", 200, 0);
        b.Lit(setPos, "position", "10,20");
        var find = b.Node("scene.find_in_group", 0, 200);
        b.Lit(find, "group", "enemy");
        var look = b.Node("scene.look_at", 400, 0);
        var getPos = b.Node("scene.get_position", 200, 200, "space", "global");
        var spawn = b.Node("scene.spawn", 600, 0);
        b.Lit(spawn, "scene", "test-bullet").Lit(spawn, "position", "5,5");
        var hide = b.Node("scene.set_visible", 800, 0);
        b.Lit(hide, "visible", "false");
        var emit = b.Node("scene.emit_signal", 1000, 0);
        b.Lit(emit, "name", "hit").Lit(emit, "arg", "boom");
        var free = b.Node("scene.queue_free", 1200, 0);
        b.Chain(r, setPos, look, spawn, hide, emit, free)
            .Link(find, "node", getPos, "target").Link(getPos, "position", look, "point")
            .Link(find, "node", emit, "target").Link(find, "node", free, "target");

        // the enemy has a script listening to "hit"
        var eb = new VsBuilder("enemy");
        var sig = eb.Node("event.signal", 0, 0, "name", "hit");
        var p = eb.Node("debug.print", 200, 0);
        eb.Exec(sig, p).Link(sig, "arg", p, "value");

        var script = new VisualScriptNode(b.Document);
        var enemy = new Node2D("Enemy") { Position = new Vector2(110, 20) };
        enemy.AddToGroup("enemy");
        var enemyScript = new VisualScriptNode(eb.Document) { Trace = [] };
        enemy.AddChild(enemyScript);
        var root = new Node2D("Root");
        root.AddChild(enemy);
        root.AddChild(script);
        var tree = new SceneTree(root);
        Harness.Step(tree, 0);

        Assert.Equal(new Vector2(10, 20), script.Position);
        Assert.Equal(0f, script.Rotation, 3);
        Assert.False(script.Visible);
        Assert.Contains(root.Children, c => c.Name == "Bullet" && ((Node2D)c).Position == new Vector2(5, 5));
        Assert.Equal(["boom"], enemyScript.Trace);
        Assert.DoesNotContain(enemy, root.Children); // queue_free flushed at the end of the frame
    }

    [Fact]
    public void FindNodeAndSelfPathControlTheParent()
    {
        var b = new VsBuilder("p");
        var u = b.Node("event.update", 0, 0);
        var mv = b.Node("scene.move", 200, 0);
        b.Lit(mv, "offset", "1,0");
        var find = b.Node("scene.find_node", 0, 100);
        b.Lit(find, "path", "../Sibling");
        var mv2 = b.Node("scene.set_scale", 400, 0);
        b.Lit(mv2, "scale", "2,2");
        b.Chain(u, mv, mv2).Link(find, "node", mv2, "target");
        var parent = new Node2D("Player");
        var sib = new Node2D("Sibling");
        var script = new VisualScriptNode(b.Document) { SelfPath = ".." };
        parent.AddChild(script);
        var root = new Node2D("Root");
        root.AddChild(parent);
        root.AddChild(sib);
        var tree = new SceneTree(root);
        for (int f = 0; f < 3; f++) Harness.Step(tree, f);
        Assert.Equal(new Vector2(3, 0), parent.Position);
        Assert.Equal(Vector2.Zero, script.Position);
        Assert.Equal(new Vector2(2, 2), sib.Scale);
    }

    [Fact]
    public void InputEventsAndInputNodes()
    {
        var b = new VsBuilder("in");
        var e = b.Node("event.input", 0, 0, "action", "fire", "mode", "pressed");
        var p = b.Node("debug.print", 200, 0);
        var ax = b.Node("input.axis", 0, 100, "negative", "left", "positive", "right");
        b.Exec(e, p).Link(ax, "value", p, "value");
        var input = new InputState();
        input.Map.Bind("fire", Keys.Space);
        input.Map.Bind("right", Keys.D);
        var node = new VisualScriptNode(b.Document) { InputOverride = input, Trace = [] };
        var (tree, _) = Harness.Host(node);
        input.BeginFrame();
        Harness.Step(tree, 0);
        input.SetKey(Keys.Space, true);
        input.SetKey(Keys.D, true);
        input.BeginFrame();
        Harness.Step(tree, 1);
        input.BeginFrame();
        Harness.Step(tree, 2); // held, not pressed again
        Assert.Equal(["1"], node.Trace);
    }

    [Fact]
    public void VariablesGetAndSetFromCode()
    {
        var doc = Harness.LoadGraph("flow.bvs.json");
        var node = new VisualScriptNode(doc);
        var (tree, _) = Harness.Host(node);
        Harness.Step(tree, 0);
        Assert.True(node.TryGetVariable("count", out var c));
        Assert.Equal(1, c.AsInt);
        Assert.True(node.TrySetVariable("count", VsValue.FromInt(41)));
        Harness.Step(tree, 1);
        node.TryGetVariable("count", out c);
        Assert.Equal(42, c.AsInt);
        Assert.Equal(["count", "total", "i", "names"], node.VariableNames);
    }

    [Fact]
    public void CustomNodesRegisterWithDescriptorsAndDelegates()
    {
        int healed = 0;
        VsNodeRegistry.Register(new VsNodeDefinition(
            new VsNodeInfo("test.double", "Double", "Test", "x*2", VsNodeKind.Pure),
            s => s.In("x", VsType.Float).Out("result", VsType.Float),
            static (ref VsContext c) => { c.OutF(0, c.F(0) * 2); return -1; }));
        var heal = new VsNodeDefinition(
            new VsNodeInfo("test.heal", "Heal", "Test", "heal", VsNodeKind.Impure),
            (_, _) => new VsNodeSignature("test.heal", "Heal", "Test", VsNodeKind.Impure).ExecIn().In("amount", VsType.Int, "1").ExecOut(),
            _ => (ref VsContext c) => { healed += c.I(0); return 0; });
        VsNodeRegistry.Register(heal);

        var b = new VsBuilder("custom");
        var r = b.Node("event.ready", 0, 0);
        var d = b.Node("test.double", 0, 100);
        b.Lit(d, "x", "21");
        var h = b.Node("test.heal", 200, 0);
        b.Lit(h, "amount", "5");
        var p = b.Node("debug.print", 400, 0);
        b.Chain(r, h, p).Link(d, "result", p, "value");
        Assert.Equal(["42"], Harness.RunPrints(b.Document, 1));
        Assert.Equal(5, healed);
        Assert.Contains(VsNodeRegistry.All, i => i.TypeId == "test.double");
    }

    [Fact]
    public void WhileLoopGuardStopsRunawayLoops()
    {
        var b = new VsBuilder("w");
        var r = b.Node("event.ready", 0, 0);
        var w = b.Node("flow.while", 200, 0, "max", "100");
        b.Lit(w, "cond", "true");
        var count = b.Node("var.set", 400, 0, "name", "n");
        var g = b.Node("var.get", 400, 100, "name", "n");
        var add = b.Node("math.add", 600, 100, "type", "int");
        b.Lit(add, "b", "1");
        var p = b.Node("debug.print", 600, 0);
        b.Var("n", "int", "0");
        b.Exec(r, w).Exec(w, count, "body").Exec(w, p, "completed").Link(g, "value", add, "a").Link(add, "result", count, "value").Link(g, "value", p, "value");
        Assert.Equal(["100"], Harness.RunPrints(b.Document, 1));
    }

    [Fact]
    public void ScriptNodeSavesAndLoadsWithScenes()
    {
        var doc = Harness.LoadGraph("flow.bvs.json");
        VsRuntime.RegisterGraph("graphs/flow", doc);
        var root = new Node2D("Root");
        root.AddChild(new VisualScriptNode { GraphPath = "graphs/flow", Name = "ByPath" });
        root.AddChild(new VisualScriptNode(Harness.LoadGraph("coroutine.bvs.json"), "Embedded") { SelfPath = ".." });
        var json = PackedScene.Serialize(root);
        var copy = new PackedScene(json).Instantiate();
        var byPath = (VisualScriptNode)copy.Children[0];
        var embedded = (VisualScriptNode)copy.Children[1];
        Assert.Same(doc, byPath.Document);
        Assert.Equal("Coroutine", embedded.Document!.Name);
        Assert.Equal("..", embedded.SelfPath);
        var tree = new SceneTree(copy);
        Harness.Step(tree, 0);
        Assert.True(byPath.IsStarted);
    }

    [Fact]
    public void PlaySoundGoesThroughTheAudioAbstraction()
    {
        var audio = new FakeAudio();
        var b = new VsBuilder("snd");
        var r = b.Node("event.ready", 0, 0);
        var s = b.Node("scene.play_sound", 200, 0);
        b.Lit(s, "sound", "laser").Lit(s, "volume", "0.5");
        b.Exec(r, s);
        Harness.RunPrints(b.Document, 1, n => n.Audio = audio);
        Assert.Equal([("laser", 0.5f)], audio.Played);
    }

    [Fact]
    public void ListNodesAddCountAndGet()
    {
        var b = new VsBuilder("list");
        b.Var("items", "list<int>", "1;2");
        var r = b.Node("event.ready", 0, 0);
        var g = b.Node("var.get", 0, 100, "name", "items");
        var add = b.Node("list.add", 200, 0);
        b.Lit(add, "item", "9");
        var cnt = b.Node("list.count", 200, 100);
        var get = b.Node("list.get", 200, 200);
        b.Lit(get, "index", "2");
        var p1 = b.Node("debug.print", 400, 0);
        var p2 = b.Node("debug.print", 600, 0);
        b.Chain(r, add, p1, p2).Link(g, "value", add, "list").Link(g, "value", cnt, "list").Link(g, "value", get, "list")
            .Link(cnt, "count", p1, "value").Link(get, "item", p2, "value");
        Assert.Equal(["3", "9"], Harness.RunPrints(b.Document, 1));
    }

    private sealed class FakeAudio : IVsAudio
    {
        public List<(string, float)> Played { get; } = [];
        public void Play(string sound, float volume) => Played.Add((sound, volume));
    }
}

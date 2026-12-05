using Blitz.Net.Modding;
using Blitz.Net.Scene;
using Blitz.Net.VisualScripting;

namespace Blitz.Net.Modding.Tests;

public class SandboxTests
{
    internal static MemoryModSource ScriptMod(string id, string[] permissions, params VsDocument[] docs)
    {
        var perms = string.Join(",", permissions.Select(p => "\"" + p + "\""));
        var scripts = string.Join(",", docs.Select((_, i) => $"\"scripts/s{i}.bvs.json\""));
        var src = TestUtil.Mod(id, extra: $$""" "permissions": [{{perms}}], "entryPoints": { "scripts": [{{scripts}}] } """);
        for (int i = 0; i < docs.Length; i++) src.Add($"scripts/s{i}.bvs.json", VsRuntime.Serialize(docs[i]));
        return src;
    }

    internal static (ModManager Manager, SceneTree Tree) Run(params MemoryModSource[] mods)
    {
        var tree = new SceneTree(new Node2D("World"));
        var m = new ModManager();
        foreach (var s in mods) m.AddSource(s);
        m.Attach(tree, null);
        m.Discover();
        m.Apply();
        return (m, tree);
    }

    internal static void Step(SceneTree tree, ModManager m, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            tree.Update(new GameTime(1 / 60f, i / 60.0, i));
            m.Update(1 / 60f);
        }
    }

    private static VsDocument Printer(string text)
    {
        var b = new VsBuilder("Printer");
        var r = b.Node("event.ready", 0, 0);
        var p = b.Node("debug.print", 200, 0);
        b.Lit(p, "value", text).Exec(r, p);
        return b.Document;
    }

    [Fact]
    public void Granted_Script_Runs_In_Its_Sandbox()
    {
        var b = new VsBuilder("Mover");
        var u = b.Node("event.update", 0, 0);
        var mv = b.Node("scene.move", 200, 0);
        b.Lit(mv, "offset", "1,0").Exec(u, mv);
        var (m, tree) = Run(ScriptMod("mover", [], b.Document));
        var mod = m.Get("mover")!;
        Assert.Equal(ModState.Active, mod.State);
        Assert.NotNull(mod.Sandbox);
        Assert.Same(tree.Root, mod.Sandbox!.Parent);
        Step(tree, m, 10);
        var script = Assert.Single(mod.Sandbox.Scripts);
        Assert.Equal(10, script.Position.X, 3);
        Assert.True(mod.Sandbox.TotalInstructions >= 20);
    }

    [Fact]
    public void Nodes_Outside_The_Granted_Set_Are_Denied()
    {
        var b = new VsBuilder("Snoop");
        var r = b.Node("event.ready", 0, 0);
        var find = b.Node("scene.find_in_group", 0, 100);
        var hide = b.Node("scene.set_visible", 200, 0);
        b.Lit(hide, "visible", "false").Exec(r, hide).Link(find, "node", hide, "target");
        var snd = b.Node("scene.play_sound", 400, 0);
        b.Exec(hide, snd);

        var (m, _) = Run(ScriptMod("snoop", [], b.Document));
        var mod = m.Get("snoop")!;
        Assert.Equal(ModState.Failed, mod.State);
        Assert.Null(mod.Sandbox);
        Assert.Contains(mod.Diagnostics, d => d.Code == ModCodes.PermissionDenied && d.Message.Contains("scene.find_in_group") && d.Message.Contains("scene.query"));
        Assert.Contains(mod.Diagnostics, d => d.Code == ModCodes.PermissionDenied && d.Message.Contains("scene.play_sound") && d.Message.Contains("audio"));
    }

    [Fact]
    public void Requesting_A_Permission_The_Game_Does_Not_Grant_Fails_The_Mod()
    {
        var b = new VsBuilder("Q");
        var r = b.Node("event.ready", 0, 0);
        var find = b.Node("scene.find_in_group", 0, 100);
        var hide = b.Node("scene.set_visible", 200, 0);
        b.Exec(r, hide).Link(find, "node", hide, "target");
        var src = ScriptMod("asks", [ModPermissions.SceneQuery, ModPermissions.Audio], b.Document);

        var (m, _) = Run(src);
        Assert.Contains(m.Get("asks")!.Diagnostics, d => d.Code == ModCodes.PermissionNotGrantable && d.Message.Contains("scene.query"));
        Assert.Equal(ModState.Failed, m.Get("asks")!.State);

        // a game that grants it lets the same mod run
        var tree = new SceneTree();
        var m2 = new ModManager();
        m2.Policy.GrantablePermissions.Add(ModPermissions.SceneQuery);
        m2.AddSource(src).Attach(tree, null);
        m2.Discover(); m2.Apply();
        Assert.Equal(ModState.Active, m2.Get("asks")!.State);
    }

    [Fact]
    public void Node_Paths_Cannot_Leave_The_Mod()
    {
        var b = new VsBuilder("Escape");
        var r = b.Node("event.ready", 0, 0);
        var hide = b.Node("scene.set_visible", 200, 0);
        b.Lit(hide, "target", "../../Player").Lit(hide, "visible", "false").Exec(r, hide);
        b.Var("victim", "node", "/World/Player");
        var (m, _) = Run(ScriptMod("escape", [], b.Document));
        var diags = m.Get("escape")!.Diagnostics;
        Assert.Contains(diags, d => d.Code == ModCodes.PermissionDenied && d.Message.Contains("../../Player"));
        Assert.Contains(diags, d => d.Code == ModCodes.PermissionDenied && d.Message.Contains("victim"));
        Assert.True(ModScriptValidator.IsContained("$parent"));
        Assert.True(ModScriptValidator.IsContained("Child/Grandchild"));
        Assert.False(ModScriptValidator.IsContained("Child/../../X"));
    }

    [Fact]
    public void Unexposed_Custom_Nodes_Are_Denied_But_Mod_Api_Nodes_Work()
    {
        VsNodeRegistry.Register(new VsNodeDefinition(new VsNodeInfo("io.delete_saves", "Delete Saves", "IO", "game-internal", VsNodeKind.Impure),
            s => s.ExecIn().ExecOut(), static (ref VsContext c) => 0));
        int gold = 0;
        ModPermissions.Define("economy", "Change the player's gold.");
        ModApi.Register(new VsNodeDefinition(new VsNodeInfo("game.test_give_gold", "Give Gold", "Game", "test", VsNodeKind.Impure),
            s => s.ExecIn().In("amount", VsType.Int, "1").ExecOut(),
            (ref VsContext c) => { Assert.NotNull(ModSandbox.Of(c)); gold += c.I(0); return 0; }), permission: "economy");
        try
        {
            var bad = new VsBuilder("Bad");
            var r = bad.Node("event.ready", 0, 0);
            bad.Exec(r, bad.Node("io.delete_saves", 200, 0));

            var good = new VsBuilder("Good");
            var r2 = good.Node("event.ready", 0, 0);
            var give = good.Node("game.test_give_gold", 200, 0);
            good.Lit(give, "amount", "5").Exec(r2, give);

            var tree = new SceneTree();
            var m = new ModManager();
            m.Policy.GrantablePermissions.Add("economy");
            m.AddSource(ScriptMod("bad", [], bad.Document)).AddSource(ScriptMod("good", ["economy"], good.Document)).AddSource(ScriptMod("no-perm", [], good.Document));
            m.Attach(tree, null); m.Discover(); m.Apply();
            Step(tree, m, 1);

            Assert.Contains(m.Get("bad")!.Diagnostics, d => d.Code == ModCodes.PermissionDenied && d.Message.Contains("not available to mods"));
            Assert.Contains(m.Get("no-perm")!.Diagnostics, d => d.Code == ModCodes.PermissionDenied && d.Message.Contains("economy"));
            Assert.Equal(ModState.Active, m.Get("good")!.State);
            Assert.Equal(5, gold);
            Assert.Throws<ArgumentException>(() => ModApi.Register(new VsNodeDefinition(new VsNodeInfo("other.x", "X", "X", "", VsNodeKind.Pure), s => s.Out("v", VsType.Int), static (ref VsContext c) => -1)));
        }
        finally
        {
            VsNodeRegistry.Unregister("io.delete_saves");
            ModApi.Unregister("game.test_give_gold");
        }
    }

    [Fact]
    public void Infinite_Loop_Disables_The_Mod_And_The_Game_Keeps_Running()
    {
        var b = new VsBuilder("Hang");
        var u = b.Node("event.update", 0, 0);
        var w = b.Node("flow.while", 200, 0, "max", "2000000000");
        b.Lit(w, "cond", "true").Exec(u, w);
        var (m, tree) = Run(ScriptMod("hang", [], b.Document), ScriptMod("fine", [], Printer("ok")));
        ModDiagnostic? fault = null;
        m.ModFaulted += (_, d) => fault = d;
        var sandbox = m.Get("hang")!.Sandbox!;
        Step(tree, m, 3);

        Assert.NotNull(fault);
        Assert.Equal(ModCodes.BudgetExceeded, fault!.Code);
        Assert.Equal(ModState.Faulted, m.Get("hang")!.State);
        Assert.Null(sandbox.Parent);                         // freed
        Assert.True(sandbox.TotalInstructions <= m.Policy.MaxInstructionsPerEvent + 1);
        Assert.Equal(ModState.Active, m.Get("fine")!.State);
    }

    [Fact]
    public void Per_Frame_Budget_Spans_All_Scripts_Of_A_Mod()
    {
        // Each event stays under the per-event limit, but 20 timers per frame exceed the frame limit.
        var b = new VsBuilder("Busy");
        var u = b.Node("event.update", 0, 0);
        var loop = b.Node("flow.for", 200, 0);
        b.Lit(loop, "last", "900").Exec(u, loop);
        var docs = Enumerable.Range(0, 30).Select(_ => b.Document).ToArray();
        var (m, tree) = Run(ScriptMod("busy", [], docs));
        Step(tree, m, 2);
        var mod = m.Get("busy")!;
        Assert.Equal(ModState.Faulted, mod.State);
        Assert.Contains(mod.Diagnostics, d => d.Code == ModCodes.BudgetExceeded && d.Message.Contains("one frame"));
    }

    [Fact]
    public void Spawn_Cap_Disables_The_Mod()
    {
        var bullet = new Node2D("Bullet");
        VsRuntime.RegisterScene("test-bullet", PackedScene.Pack(bullet));
        var b = new VsBuilder("Spammer");
        var u = b.Node("event.update", 0, 0);
        var loop = b.Node("flow.for", 200, 0);
        b.Lit(loop, "last", "9");
        var spawn = b.Node("scene.spawn", 400, 0);
        b.Lit(spawn, "scene", "test-bullet").Exec(u, loop).Exec(loop, spawn, "body");
        var (m, tree) = Run(ScriptMod("spam", [ModPermissions.Spawn], b.Document));
        int before = tree.Root.Children.Count;
        Step(tree, m, 60);
        var mod = m.Get("spam")!;
        Assert.Equal(ModState.Faulted, mod.State);
        Assert.Contains(mod.Diagnostics, d => d.Code == ModCodes.BudgetExceeded && d.Message.Contains("nodes"));
        Assert.Equal(before - 1, tree.Root.Children.Count); // the sandbox and everything it spawned are gone
    }

    [Fact]
    public void Variable_Memory_Cap_Disables_The_Mod()
    {
        var b = new VsBuilder("Hoarder");
        b.Var("bag", "list<string>");
        var u = b.Node("event.update", 0, 0);
        var loop = b.Node("flow.for", 200, 0);
        b.Lit(loop, "last", "199");
        var bag = b.Node("var.get", 200, 100, "name", "bag");
        var add = b.Node("list.add", 400, 0);
        b.Lit(add, "item", new string('x', 64)).Exec(u, loop).Exec(loop, add, "body").Link(bag, "value", add, "list");
        var (m, tree) = Run(ScriptMod("hoard", [], b.Document));
        m.Policy.MaxVariableBytes = 64 * 1024;
        Step(tree, m, 30);
        Assert.Equal(ModState.Faulted, m.Get("hoard")!.State);
        Assert.Contains(m.Get("hoard")!.Diagnostics, d => d.Code == ModCodes.BudgetExceeded && d.Message.Contains("KB"));
    }

    [Fact]
    public void Exceptions_In_Nodes_Fault_The_Mod_Instead_Of_Crashing()
    {
        ModApi.Register(new VsNodeDefinition(new VsNodeInfo("game.test_throw", "Throw", "Game", "test", VsNodeKind.Impure),
            s => s.ExecIn().ExecOut(), static (ref VsContext c) => throw new InvalidOperationException("boom")));
        try
        {
            var b = new VsBuilder("Thrower");
            var t = b.Node("event.timer", 0, 0, "interval", "0.05");
            b.Exec(t, b.Node("game.test_throw", 200, 0));
            var (m, tree) = Run(ScriptMod("thrower", [], b.Document));
            Step(tree, m, 10);
            var mod = m.Get("thrower")!;
            Assert.Equal(ModState.Faulted, mod.State);
            var d = Assert.Single(mod.Diagnostics, d => d.Code == ModCodes.ScriptFault);
            Assert.Contains("boom", d.Message);
        }
        finally { ModApi.Unregister("game.test_throw"); }
    }

    [Fact]
    public void Recursive_Functions_Are_Budgeted_Too()
    {
        // Fib(25) recursion: ~250k function instructions in one event.
        var b = new VsBuilder("Fib");
        var r = b.Node("event.ready", 0, 0);
        var call = b.Node("function.call", 200, 0, "function", "Fib");
        b.Lit(call, "n", "25").Exec(r, call);
        b.BeginFunction("Fib", ["n:int"], ["r:int"]);
        var en = b.Node("function.entry", 0, 0);
        var lt = b.Node("math.compare", 0, 100, "op", "lt", "type", "int");
        b.Lit(lt, "b", "2");
        var br = b.Node("flow.branch", 200, 0);
        var ret1 = b.Node("function.return", 400, 0);
        var s1 = b.Node("math.sub", 200, 200, "type", "int"); b.Lit(s1, "b", "1");
        var s2 = b.Node("math.sub", 200, 300, "type", "int"); b.Lit(s2, "b", "2");
        var c1 = b.Node("function.call", 400, 100, "function", "Fib");
        var c2 = b.Node("function.call", 600, 100, "function", "Fib");
        var add = b.Node("math.add", 800, 200, "type", "int");
        var ret2 = b.Node("function.return", 800, 100);
        b.Exec(en, br).Exec(br, ret1, "true").Exec(br, c1, "false").Exec(c1, c2).Exec(c2, ret2)
            .Link(en, "n", lt, "a").Link(lt, "result", br, "cond").Link(en, "n", ret1, "r")
            .Link(en, "n", s1, "a").Link(en, "n", s2, "a").Link(s1, "result", c1, "n").Link(s2, "result", c2, "n")
            .Link(c1, "r", add, "a").Link(c2, "r", add, "b").Link(add, "result", ret2, "r");
        b.EndFunction();
        Assert.False(VsRuntime.Compile(b.Document).HasErrors, VsRuntime.Compile(b.Document).ErrorText());

        var (m, tree) = Run(ScriptMod("fib", [], b.Document));
        Step(tree, m, 1);
        Assert.Equal(ModState.Faulted, m.Get("fib")!.State);
        Assert.Contains(m.Get("fib")!.Diagnostics, d => d.Code == ModCodes.BudgetExceeded);
    }

    [Fact]
    public void Scenes_With_Script_Nodes_Are_Rejected()
    {
        var src = TestUtil.Mod("smuggler", files: ("content/prefabs/enemy.scene.json", """{ "type": "VisualScriptNode", "name": "E", "props": {} }"""));
        var (m, _) = Run(src);
        Assert.Contains(m.Get("smuggler")!.Diagnostics, d => d.Code == ModCodes.PermissionDenied && d.Message.Contains("VisualScriptNode"));
    }

    [Fact]
    public void Game_Scripts_Are_Locked_Against_Mods()
    {
        var src = TestUtil.Mod("override-script", files: ("content/scripts/door.bvs.json", "{}"));
        var (m, _) = Run(src);
        Assert.Equal(ModState.Active, m.Get("override-script")!.State);
        Assert.False(m.FileSystem.Exists("scripts/door.bvs.json"));
        Assert.Contains(m.Get("override-script")!.Diagnostics, d => d.Code == ModCodes.LockedFile);
    }
}

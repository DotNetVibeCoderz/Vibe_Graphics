using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Scene;
using Blitz.Net.VisualScripting;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// A small game whose logic lives entirely in visual script graphs, all interpreted: a turret that tracks the player
/// and fires, switch plates that open a door for a few seconds, and a door on a timer. The panel on the right draws the
/// selected graph read-only, lighting up nodes and links as the interpreter runs them (debugger counters).
/// </summary>
public sealed class VisualScriptingDemo : DemoGame
{
    private const float PanelX = 330;
    private static readonly Color Ink = Color.FromHex("#16132E"), Panel = Color.FromHex("#221E44"), PanelHi = Color.FromHex("#2C2757"),
        Line = Color.FromHex("#3A3468"), Amber = Color.FromHex("#FFC400"), Cyan = Color.FromHex("#5EE6D0"), Text = Color.FromHex("#ECEAF7"),
        Muted = Color.FromHex("#9C97C4"), Coral = Color.FromHex("#FF6B81"), Green = Color.FromHex("#7BD88F"), Violet = Color.FromHex("#B58CFF");

    private readonly List<(string Title, VisualScriptNode Script)> _views = [];
    private readonly Dictionary<VisualScriptNode, GraphView> _graphViews = [];
    private VisualScriptNode _player = null!, _turret = null!;
    private VisualScriptNode _doorA = null!, _doorB = null!;
    private int _active;
    private readonly AudioLog _audio = new();

    public VisualScriptingDemo() : base("Visual Scripting") { }

    // ------------------------------------------------------------------ graphs (built in code; the same data a .bvs.json file holds)

    /// <summary>WASD/arrows move the player; with no input it follows a Lissajous path (a function). "hit" signals flash it.</summary>
    private static VsDocument PlayerGraph()
    {
        var b = new VsBuilder("Player");
        b.Var("speed", "float", "120").Var("hits", "int", "0");
        var u = b.Node("event.update", 0, 0);
        var ax = b.Node("input.axis", 0, 90, "negative", "left", "positive", "right");
        var ay = b.Node("input.axis", 0, 180, "negative", "up", "positive", "down");
        var mk = b.Node("vec.make", 190, 135);
        var len = b.Node("vec.length", 380, 135);
        var moving = b.Node("math.compare", 570, 135, "op", "gt");
        var br = b.Node("flow.branch", 190, 0);
        var speed = b.Node("var.get", 190, 270, "name", "speed");
        var step = b.Node("math.mul", 380, 270);
        var scale = b.Node("math.scale", 570, 270);
        var move = b.Node("scene.move", 380, 0);
        var time = b.Node("time.total", 570, 360);
        var path = b.Node("function.call", 570, 0, "function", "AutoPath");
        var pos = b.Node("scene.get_position", 760, 270);
        var lerp = b.Node("vec.lerp", 760, 135);
        b.Lit(lerp, "t", "0.06");
        var place = b.Node("scene.set_position", 760, 0);
        b.Exec(u, br).Exec(br, move, "true").Exec(br, path, "false").Exec(path, place)
            .Link(ax, "value", mk, "x").Link(ay, "value", mk, "y").Link(mk, "result", len, "v").Link(len, "result", moving, "a").Link(moving, "result", br, "cond")
            .Link(speed, "value", step, "a").Link(u, "delta", step, "b").Link(mk, "result", scale, "v").Link(step, "result", scale, "s").Link(scale, "result", move, "offset")
            .Link(time, "seconds", path, "t").Link(pos, "position", lerp, "a").Link(path, "p", lerp, "b").Link(lerp, "result", place, "position");

        var sig = b.Node("event.signal", 0, 470, "name", "hit");
        var gh = b.Node("var.get", 190, 560, "name", "hits");
        var inc = b.Node("math.add", 380, 560, "type", "int");
        b.Lit(inc, "b", "1");
        var setHits = b.Node("var.set", 190, 470, "name", "hits");
        var big = b.Node("scene.set_scale", 380, 470);
        b.Lit(big, "scale", "1.7,1.7");
        var wait = b.Node("flow.delay", 570, 470);
        b.Lit(wait, "seconds", "0.12");
        var small = b.Node("scene.set_scale", 760, 470);
        b.Chain(sig, setHits, big, wait, small).Link(gh, "value", inc, "a").Link(inc, "result", setHits, "value");
        b.Group("Steer or auto-pilot", "#5EE6D0", u, br, move, path, place);
        b.Group("Hit flash (coroutine)", "#FF6B81", sig, setHits, big, wait, small);

        // AutoPath(t) = (165 + 120 cos 0.8t, 190 + 95 sin 1.3t)
        b.BeginFunction("AutoPath", ["t:float"], ["p:vector2"]);
        var en = b.Node("function.entry", 0, 0);
        var m1 = b.Node("math.mul", 190, 90); b.Lit(m1, "b", "0.8");
        var c1 = b.Node("math.unary", 380, 90, "fn", "cos");
        var x = b.Node("math.mul", 570, 90); b.Lit(x, "b", "120");
        var xo = b.Node("math.add", 760, 90); b.Lit(xo, "b", "165");
        var m2 = b.Node("math.mul", 190, 180); b.Lit(m2, "b", "1.3");
        var s2 = b.Node("math.unary", 380, 180, "fn", "sin");
        var y = b.Node("math.mul", 570, 180); b.Lit(y, "b", "95");
        var yo = b.Node("math.add", 760, 180); b.Lit(yo, "b", "190");
        var v = b.Node("vec.make", 950, 135);
        var ret = b.Node("function.return", 950, 0);
        b.Exec(en, ret).Link(en, "t", m1, "a").Link(m1, "result", c1, "x").Link(c1, "result", x, "a").Link(x, "result", xo, "a").Link(xo, "result", v, "x")
            .Link(en, "t", m2, "a").Link(m2, "result", s2, "x").Link(s2, "result", y, "a").Link(y, "result", yo, "a").Link(yo, "result", v, "y").Link(v, "result", ret, "p");
        b.EndFunction();
        return b.Document;
    }

    /// <summary>Tracks the player every frame; on a timer, fires a bullet prefab when the player is in range.</summary>
    private static VsDocument TurretGraph()
    {
        var b = new VsBuilder("Turret");
        b.Var("shots", "int", "0").Var("range", "float", "200");
        var u = b.Node("event.update", 0, 0);
        var look = b.Node("scene.look_at", 190, 0);
        var find = b.Node("scene.find_in_group", 0, 100);
        b.Lit(find, "group", "player");
        var ppos = b.Node("scene.get_position", 190, 100, "space", "global");
        var timer = b.Node("event.timer", 0, 220, "interval", "0.55");
        var me = b.Node("scene.get_position", 380, 330, "space", "global");
        var dist = b.Node("vec.distance", 570, 330);
        var range = b.Node("var.get", 380, 420, "name", "range");
        var inRange = b.Node("math.compare", 570, 420, "op", "lt");
        var br = b.Node("flow.branch", 190, 220);
        var rot = b.Node("scene.get_rotation", 190, 330);
        var spawn = b.Node("scene.spawn", 380, 220);
        b.Lit(spawn, "scene", "vs-bullet");
        var snd = b.Node("scene.play_sound", 570, 220);
        b.Lit(snd, "sound", "shoot");
        var gs = b.Node("var.get", 760, 330, "name", "shots");
        var inc = b.Node("math.add", 760, 420, "type", "int");
        b.Lit(inc, "b", "1");
        var set = b.Node("var.set", 760, 220, "name", "shots");
        b.Exec(u, look).Exec(timer, br).Exec(br, spawn, "true").Chain(spawn, snd, set)
            .Link(find, "node", ppos, "target").Link(ppos, "position", look, "point")
            .Link(me, "position", dist, "a").Link(ppos, "position", dist, "b").Link(dist, "result", inRange, "a").Link(range, "value", inRange, "b").Link(inRange, "result", br, "cond")
            .Link(me, "position", spawn, "position").Link(rot, "rotation", spawn, "rotation")
            .Link(gs, "value", inc, "a").Link(inc, "result", set, "value");
        b.Comment("Aim every frame, fire on a 0.55 s timer when in range", -10, -50, 640, 36, "#FFC400");
        b.Group("Fire control", "#FFC400", timer, br, spawn, snd, set);
        return b.Document;
    }

    /// <summary>Flies forward; frees itself after 1.6 s or on hitting the player (signals "hit" to the player's script).</summary>
    private static VsDocument BulletGraph()
    {
        var b = new VsBuilder("Bullet");
        var u = b.Node("event.update", 0, 0);
        var rot = b.Node("scene.get_rotation", 0, 100);
        var spd = b.Node("math.mul", 200, 200);
        b.Lit(spd, "a", "260");
        var dir = b.Node("vec.from_angle", 200, 100);
        var move = b.Node("scene.move", 200, 0);
        var find = b.Node("scene.find_in_group", 400, 200);
        b.Lit(find, "group", "player");
        var pp = b.Node("scene.get_position", 600, 200, "space", "global");
        var me = b.Node("scene.get_position", 600, 300, "space", "global");
        var d = b.Node("vec.distance", 800, 250);
        var hit = b.Node("math.compare", 800, 150, "op", "lt");
        b.Lit(hit, "b", "11");
        var br = b.Node("flow.branch", 400, 0);
        var emit = b.Node("scene.emit_signal", 600, 0);
        b.Lit(emit, "name", "hit");
        var free = b.Node("scene.queue_free", 800, 0);
        var life = b.Node("event.timer", 0, 400, "interval", "1.6", "repeat", "false");
        var free2 = b.Node("scene.queue_free", 200, 400);
        b.Chain(u, move, br).Exec(br, emit, "true").Exec(emit, free).Exec(life, free2)
            .Link(rot, "rotation", dir, "angle").Link(u, "delta", spd, "b").Link(spd, "result", dir, "length").Link(dir, "result", move, "offset")
            .Link(find, "node", pp, "target").Link(pp, "position", d, "a").Link(me, "position", d, "b").Link(d, "result", hit, "a").Link(hit, "result", br, "cond")
            .Link(find, "node", emit, "target");
        return b.Document;
    }

    /// <summary>A pressure plate: when the player stands on it, signals "open" to its door once (until stepped off).</summary>
    private static VsDocument SwitchGraph()
    {
        var b = new VsBuilder("Switch");
        b.Var("door", "string", "../DoorA");
        var u = b.Node("event.update", 0, 0);
        var find = b.Node("scene.find_in_group", 0, 120);
        b.Lit(find, "group", "player");
        var pp = b.Node("scene.get_position", 200, 120, "space", "global");
        var me = b.Node("scene.get_position", 200, 220, "space", "global");
        var d = b.Node("vec.distance", 400, 170);
        var on = b.Node("math.compare", 600, 170, "op", "lt");
        b.Lit(on, "b", "20");
        var br = b.Node("flow.branch", 200, 0);
        var once = b.Node("flow.do_once", 400, 0);
        var door = b.Node("var.get", 600, 270, "name", "door");
        var target = b.Node("scene.find_node", 800, 270);
        var emit = b.Node("scene.emit_signal", 600, 0);
        b.Lit(emit, "name", "open");
        var snd = b.Node("scene.play_sound", 800, 0);
        b.Lit(snd, "sound", "click");
        var press = b.Node("scene.set_scale", 400, 360);
        b.Lit(press, "scale", "0.8,0.8");
        var release = b.Node("scene.set_scale", 600, 360);
        b.Exec(u, br).Exec(br, once, "true").Chain(once, emit, snd).Exec(br, release, "false").Exec(release, once, "then", "reset")
            .Link(find, "node", pp, "target").Link(pp, "position", d, "a").Link(me, "position", d, "b").Link(d, "result", on, "a").Link(on, "result", br, "cond")
            .Link(door, "value", target, "path").Link(target, "node", emit, "target");
        b.Exec(snd, press);
        return b.Document;
    }

    /// <summary>A sliding door: opens on "open" for a few seconds (or on a timer), easing towards its target each frame.</summary>
    private static VsDocument DoorGraph(bool timed)
    {
        var b = new VsBuilder(timed ? "TimerDoor" : "Door");
        b.Var("isOpen", "bool", "false").Var("home", "vector2").Var("offset", "vector2", "0,-74").Var("hold", "float", "2.5");
        var ready = b.Node("event.ready", 0, 0);
        var here = b.Node("scene.get_position", 0, 100);
        var setHome = b.Node("var.set", 200, 0, "name", "home");
        b.Exec(ready, setHome).Link(here, "position", setHome, "value");

        string trigger;
        if (timed)
        {
            trigger = b.Node("event.timer", 0, 220, "interval", "2");
            var ff = b.Node("flow.flip_flop", 200, 220);
            var open = b.Node("var.set", 400, 200, "name", "isOpen");
            b.Lit(open, "value", "true");
            var close = b.Node("var.set", 400, 300, "name", "isOpen");
            b.Lit(close, "value", "false");
            b.Exec(trigger, ff).Exec(ff, open, "a").Exec(ff, close, "b");
        }
        else
        {
            trigger = b.Node("event.signal", 0, 220, "name", "open");
            var open = b.Node("var.set", 200, 220, "name", "isOpen");
            b.Lit(open, "value", "true");
            var hold = b.Node("var.get", 200, 320, "name", "hold");
            var wait = b.Node("flow.delay", 400, 220);
            var close = b.Node("var.set", 600, 220, "name", "isOpen");
            b.Lit(close, "value", "false");
            b.Chain(trigger, open, wait, close).Link(hold, "value", wait, "seconds");
        }

        var u = b.Node("event.update", 0, 420);
        var cur = b.Node("scene.get_position", 0, 520);
        var gHome = b.Node("var.get", 200, 620, "name", "home");
        var gOff = b.Node("var.get", 200, 700, "name", "offset");
        var openPos = b.Node("math.add", 400, 660, "type", "vector2");
        var gOpen = b.Node("var.get", 400, 520, "name", "isOpen");
        var pick = b.Node("logic.select", 600, 560, "type", "vector2");
        var ease = b.Node("vec.lerp", 800, 520);
        b.Lit(ease, "t", "0.12");
        var place = b.Node("scene.set_position", 200, 420);
        b.Exec(u, place)
            .Link(gHome, "value", openPos, "a").Link(gOff, "value", openPos, "b")
            .Link(gOpen, "value", pick, "cond").Link(openPos, "result", pick, "a").Link(gHome, "value", pick, "b")
            .Link(cur, "position", ease, "a").Link(pick, "result", ease, "b").Link(ease, "result", place, "position");
        return b.Document;
    }

    // ------------------------------------------------------------------ scene

    protected override void Initialize()
    {
        Camera.Position = new Vector2(Width / 2f, Height / 2f);
        VsRuntime.EnsureRegistered();
        VsRuntime.Audio = _audio;

        var bulletDoc = BulletGraph();
        VsRuntime.RegisterGraph("vs/bullet", bulletDoc);
        var bullet = new VisualScriptNode { GraphPath = "vs/bullet", Name = "Bullet" };
        bullet.AddChild(new ColorRect("Shell") { Size = new Vector2(8, 4), Position = new Vector2(-4, -2), Color = Amber });
        VsRuntime.RegisterScene("vs-bullet", PackedScene.Pack(bullet));

        var arena = new Node2D("Arena");
        Scene = new SceneTree(arena);
        Scene.DrawWorld += DrawArena;

        // switches (drawn as plates) and doors
        var plate = AddScript(arena, "SwitchA", SwitchGraph(), new Vector2(171, 249));
        plate.AddChild(new ColorRect("Plate") { Size = new Vector2(22, 22), Position = new Vector2(-11, -11), Color = Violet });
        _doorA = AddScript(arena, "DoorA", DoorGraph(false), new Vector2(298, 52));
        _doorA.AddChild(new ColorRect("Slab") { Size = new Vector2(14, 74), Color = Coral });
        _doorB = AddScript(arena, "DoorB", DoorGraph(true), new Vector2(298, 214));
        _doorB.AddChild(new ColorRect("Slab") { Size = new Vector2(14, 74), Color = Green });

        _turret = AddScript(arena, "Turret", TurretGraph(), new Vector2(165, 160));
        _turret.AddChild(new ColorRect("Base") { Size = new Vector2(24, 24), Position = new Vector2(-12, -12), Color = PanelHi });
        _turret.AddChild(new ColorRect("Barrel") { Size = new Vector2(20, 6), Position = new Vector2(2, -3), Color = Amber });

        _player = AddScript(arena, "Player", PlayerGraph(), new Vector2(165, 250));
        _player.AddToGroup("player");
        _player.AddChild(new ColorRect("Body") { Size = new Vector2(14, 14), Position = new Vector2(-7, -7), Color = Cyan });
        _player.InputOverride = Input;

        _views.Add(("TURRET", _turret));
        _views.Add(("SWITCH", plate));
        _views.Add(("DOOR", _doorA));
        _views.Add(("PLAYER", _player));
        foreach (var (_, s) in _views) _graphViews[s] = new GraphView(s);
    }

    private static VisualScriptNode AddScript(Node parent, string name, VsDocument doc, Vector2 pos)
    {
        var n = new VisualScriptNode(doc, name) { Position = pos };
        parent.AddChild(n);
        return n;
    }

    protected override void Update(in GameTime time)
    {
        if (Input.IsPressed(Keys.Tab)) _active = (_active + 1) % _views.Count;
        for (int k = 0; k < _views.Count; k++) if (Input.IsPressed((Keys)((int)Keys.D1 + k))) _active = k;
        var view = _graphViews[_views[_active].Script];
        if (_views[_active].Script.IsStarted) view.Sample(time.Delta);

        _turret.TryGetVariable("shots", out var shots);
        _player.TryGetVariable("hits", out var hits);
        _doorA.TryGetVariable("isOpen", out var a);
        _doorB.TryGetVariable("isOpen", out var b);
        HudLines.Clear();
        HudLines.Add($"shots {shots.AsInt}  hits {hits.AsInt}  sfx {_audio.Count}");
        HudLines.Add($"door A {(a.AsBool ? "OPEN" : "shut")}  door B {(b.AsBool ? "OPEN" : "shut")}");
        HudLines.Add("Tab/1-4: graph  WASD: move");
    }

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(Ink);
        Scene!.Draw(this, time);
        Batch.Begin(Framebuffer);
        var (title, script) = _views[_active];
        _graphViews[script].Draw(Batch, new Rect(PanelX, 0, Width - PanelX, Height), title);
        Batch.End();
        DrawHud();
    }

    private void DrawArena(SpriteBatch batch)
    {
        for (int x = 0; x < (int)PanelX; x += 24) batch.FillRect(new Rect(x, 0, 1, Height), new Color(255, 255, 255, 10));
        for (int y = 0; y < Height; y += 24) batch.FillRect(new Rect(0, y, PanelX, 1), new Color(255, 255, 255, 10));
        batch.DrawCircle(_turret.Position, 200, new Color(255, 196, 0, 34), 1);
        batch.FillRect(new Rect(292, 0, 26, Height), new Color(34, 30, 68, 200));
        batch.DrawString(BitmapFont.Default, "A", new Vector2(301, 132), Coral, 0.6f);
        batch.DrawString(BitmapFont.Default, "B", new Vector2(301, 294), Green, 0.6f);
    }

    /// <summary>Counts Play Sound calls (the gallery is silent; a game would route these to its mixer).</summary>
    private sealed class AudioLog : IVsAudio
    {
        public int Count;
        public void Play(string sound, float volume) => Count++;
    }

    // ------------------------------------------------------------------ read-only graph view

    /// <summary>Draws one script's event graph with SpriteBatch; nodes and exec links glow when the interpreter runs them.</summary>
    private sealed class GraphView
    {
        private readonly VisualScriptNode _script;
        private readonly VsDocument _doc;
        private readonly VsProgramIR _ir;
        private readonly float[] _glow;        // per node (document order)
        private readonly float[] _linkGlow;    // per link
        private long[] _lastNodes = [], _lastLinks = [];
        private readonly Dictionary<string, int> _index = [];
        private readonly int[][] _pureDepsOfPc;

        public GraphView(VisualScriptNode script)
        {
            _script = script;
            _doc = script.Document!;
            _ir = script.Program!.Main.Ir;
            for (int i = 0; i < _doc.Graph.Nodes.Count; i++) _index[_doc.Graph.Nodes[i].Id] = i;
            _glow = new float[_doc.Graph.Nodes.Count];
            _linkGlow = new float[_doc.Graph.Links.Count];
            _pureDepsOfPc = _ir.Instrs.Select(op => op.Deps.Select(d => _ir.Pures[d].NodeId).Where(_index.ContainsKey).Select(id => _index[id]).Distinct().ToArray()).ToArray();
        }

        public void Sample(float dt)
        {
            var dbg = _script.EnableDebugging();
            if (_lastNodes.Length != dbg.NodeCounts.Length) { _lastNodes = (long[])dbg.NodeCounts.Clone(); _lastLinks = (long[])dbg.LinkCounts.Clone(); }
            float fade = MathF.Exp(-dt * 5f);
            for (int i = 0; i < _glow.Length; i++) _glow[i] *= fade;
            for (int i = 0; i < _linkGlow.Length; i++) _linkGlow[i] *= fade;
            for (int pc = 0; pc < dbg.NodeCounts.Length; pc++)
            {
                if (dbg.NodeCounts[pc] == _lastNodes[pc]) continue;
                _lastNodes[pc] = dbg.NodeCounts[pc];
                if (_index.TryGetValue(_ir.Instrs[pc].NodeId, out int n)) _glow[n] = 1;
                foreach (var p in _pureDepsOfPc[pc]) _glow[p] = MathF.Max(_glow[p], 0.6f);
            }
            for (int l = 0; l < dbg.LinkCounts.Length; l++)
            {
                if (dbg.LinkCounts[l] == _lastLinks[l]) continue;
                _lastLinks[l] = dbg.LinkCounts[l];
                _linkGlow[l] = 1;
            }
        }

        private static Color CategoryColor(string type) => type.Split('.')[0] switch
        {
            "event" => Amber,
            "flow" => Text,
            "scene" or "debug" => Green,
            "var" => Violet,
            "function" => Coral,
            _ => Cyan,
        };

        public void Draw(SpriteBatch batch, Rect area, string title)
        {
            var font = BitmapFont.Default;
            batch.FillRect(area, Panel);
            batch.FillRect(new Rect(area.X, 0, 1, area.Height), Line);
            batch.FillRect(new Rect(area.X, 0, area.Width, 22), PanelHi);
            batch.FillRect(new Rect(area.X, 22, area.Width, 1), Line);
            batch.DrawString(font, "VISUAL GRAPH", new Vector2(area.X + 8, 5), Muted, 0.62f);
            batch.DrawString(font, title, new Vector2(area.X + 92, 5), Amber, 0.62f);
            string live = "LIVE";
            batch.FillRect(new Rect(area.Right - 38, 5, 30, 12), Amber);
            batch.DrawString(font, live, new Vector2(area.Right - 34, 7), Ink, 0.5f);

            var nodes = _doc.Graph.Nodes;
            float minX = nodes.Min(n => n.X), minY = nodes.Min(n => n.Y), maxX = nodes.Max(n => n.X), maxY = nodes.Max(n => n.Y);
            const float boxW = 54, boxH = 16;
            var inner = new Rect(area.X + 8, 32, area.Width - 16 - boxW, area.Height - 58 - boxH);
            float sx = maxX > minX ? inner.Width / (maxX - minX) : 1, sy = maxY > minY ? inner.Height / (maxY - minY) : 1;
            Vector2 P(VsNodeDef n) => new(inner.X + (n.X - minX) * sx, inner.Y + (n.Y - minY) * sy);

            // groups
            foreach (var g in _doc.Graph.Groups)
            {
                var members = g.Nodes.Where(_index.ContainsKey).Select(id => P(nodes[_index[id]])).ToList();
                if (members.Count == 0) continue;
                var min = members.Aggregate(Vector2.Min) - new Vector2(4, 12);
                var max = members.Aggregate(Vector2.Max) + new Vector2(boxW + 4, boxH + 4);
                var c = g.Color != null ? Color.FromHex(g.Color) : Muted;
                batch.FillRect(Rect.FromMinMax(min, max), new Color(c.R, c.G, c.B, (byte)22));
                batch.DrawString(font, g.Title, min + new Vector2(3, 1), new Color(c.R, c.G, c.B, (byte)200), 0.45f);
            }

            // links
            for (int i = 0; i < _doc.Graph.Links.Count; i++)
            {
                var l = _doc.Graph.Links[i];
                if (!_index.TryGetValue(l.From, out int a) || !_index.TryGetValue(l.To, out int b)) continue;
                var pa = P(nodes[a]) + new Vector2(boxW, boxH / 2);
                var pb = P(nodes[b]) + new Vector2(0, boxH / 2);
                bool exec = _linkGlow[i] > 0 || IsExec(l);
                float g = _linkGlow[i];
                var col = exec ? Mix(new Color(236, 234, 247, 90), Amber, g) : new Color(94, 230, 208, 55);
                DrawCurve(batch, pa, pb, col, exec ? 1 + g * 1.5f : 1);
                if (g > 0.05f)
                {
                    float t = 1 - g; // a dot travelling along the link as the glow fades
                    batch.FillCircle(Bezier(pa, pb, t), 2.2f, Amber);
                }
            }

            // nodes
            for (int i = 0; i < nodes.Count; i++)
            {
                var n = nodes[i];
                var p = P(n);
                var r = new Rect(p.X, p.Y, boxW, boxH);
                float g = _glow[i];
                if (g > 0.02f) batch.FillRect(r.Inflate(2 + g * 2), new Color(255, 196, 0, (int)(90 * g)));
                batch.FillRect(r, Mix(Ink, PanelHi, 0.6f));
                batch.FillRect(new Rect(r.X, r.Y, boxW, 3), CategoryColor(n.Type));
                batch.DrawRect(r, g > 0.3f ? Amber : Line, 1);
                string label = Short(n);
                batch.DrawString(font, label, new Vector2(r.X + 3, r.Y + 5), g > 0.3f ? Text : Muted, 0.45f);
            }

            // footer: counters
            var dbg = _script.Debugger;
            long total = dbg?.NodeCounts.Sum() ?? 0;
            batch.FillRect(new Rect(area.X, area.Bottom - 20, area.Width, 20), PanelHi);
            batch.DrawString(font, $"{_doc.Graph.Nodes.Count} nodes  {total} runs  co {_script.PendingCoroutines}", new Vector2(area.X + 8, area.Bottom - 15), Cyan, 0.5f);
        }

        private bool IsExec(VsLinkDef l)
        {
            if (!_ir.PcOf.TryGetValue(l.From, out int pc)) return false;
            var sig = _ir.Instrs[pc].Signature!;
            return sig.Find(l.FromPin, VsPinDir.Out)?.IsExec == true;
        }

        private static string Short(VsNodeDef n)
        {
            string s = n.Type switch
            {
                "var.get" => "get " + n.Prop("name"),
                "var.set" => "set " + n.Prop("name"),
                "function.call" => n.Prop("function") ?? "call",
                "math.compare" => "cmp " + BuiltinNodes.OpSymbol(n.Prop("op")),
                _ => BuiltinNodes.Info(n.Type)?.Title ?? n.Type,
            };
            return s.Length > 13 ? s[..13] : s;
        }

        private static Color Mix(Color a, Color b, float t)
        {
            t = Math.Clamp(t, 0, 1);
            return new Color((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t), (int)(a.A + (b.A - a.A) * t));
        }

        private static Vector2 Bezier(Vector2 a, Vector2 b, float t)
        {
            float dx = MathF.Max(12, MathF.Abs(b.X - a.X) * 0.5f);
            Vector2 c1 = a + new Vector2(dx, 0), c2 = b - new Vector2(dx, 0);
            float u = 1 - t;
            return u * u * u * a + 3 * u * u * t * c1 + 3 * u * t * t * c2 + t * t * t * b;
        }

        private static void DrawCurve(SpriteBatch batch, Vector2 a, Vector2 b, Color c, float w)
        {
            var prev = a;
            for (int i = 1; i <= 12; i++)
            {
                var p = Bezier(a, b, i / 12f);
                batch.DrawLine(prev, p, c, w);
                prev = p;
            }
        }
    }
}

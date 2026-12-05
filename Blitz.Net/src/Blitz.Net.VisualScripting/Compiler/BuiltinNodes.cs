// Shared source (runtime + generator): netstandard2.0-safe. The single source of truth for built-in pin layouts,
// so the interpreter and the C# generator always agree on pin order.
using System;
using System.Collections.Generic;

namespace Blitz.Net.VisualScripting
{
    /// <summary>Signatures and menu metadata of the built-in nodes.</summary>
    public static class BuiltinNodes
    {
        private static List<VsNodeInfo>? _catalog;

        /// <summary>Every built-in node type, in menu order.</summary>
        public static IReadOnlyList<VsNodeInfo> Catalog => _catalog ?? (_catalog = BuildCatalog());

        /// <summary>Finds menu metadata for a type id.</summary>
        public static VsNodeInfo? Info(string typeId)
        {
            foreach (var i in Catalog) if (i.TypeId == typeId) return i;
            return null;
        }

        private static Dictionary<string, string> P(params string[] kv)
        {
            var d = new Dictionary<string, string>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[kv[i]] = kv[i + 1];
            return d;
        }

        private static List<VsNodeInfo> BuildCatalog()
        {
            const VsNodeKind E = VsNodeKind.Event, I = VsNodeKind.Impure, U = VsNodeKind.Pure, L = VsNodeKind.Latent;
            return new List<VsNodeInfo>
            {
                new VsNodeInfo("event.ready", "On Ready", "Events", "Fires once when the script node is ready.", E),
                new VsNodeInfo("event.update", "On Update", "Events", "Fires every frame with the frame delta.", E),
                new VsNodeInfo("event.fixed_update", "On Fixed Update", "Events", "Fires every fixed step.", E),
                new VsNodeInfo("event.input", "On Input", "Events", "Fires when an input action is pressed, released or held.", E) { DefaultProps = P("action", "jump", "mode", "pressed") },
                new VsNodeInfo("event.timer", "On Timer", "Events", "Fires every interval seconds (or once).", E) { DefaultProps = P("interval", "1", "repeat", "true") },
                new VsNodeInfo("event.signal", "On Signal", "Events", "Fires when a custom signal with this name is emitted to the script.", E) { DefaultProps = P("name", "activate") },
                new VsNodeInfo("event.body_entered", "On Body Entered", "Events", "Fires when a physics body enters the parent CollisionObject2D/Area2D (physics adapter).", E, "physics"),
                new VsNodeInfo("event.body_exited", "On Body Exited", "Events", "Fires when a physics body leaves the parent CollisionObject2D/Area2D (physics adapter).", E, "physics"),

                new VsNodeInfo("function.entry", "Function Entry", "Functions", "Start of a function; outputs its inputs.", VsNodeKind.FunctionEntry),
                new VsNodeInfo("function.return", "Return", "Functions", "Ends the function and sets its outputs.", VsNodeKind.FunctionReturn),
                new VsNodeInfo("function.call", "Call Function", "Functions", "Runs a function of this script and returns its outputs.", I) { DefaultProps = P("function", "") },

                new VsNodeInfo("flow.branch", "Branch", "Flow", "Runs True or False.", I),
                new VsNodeInfo("flow.sequence", "Sequence", "Flow", "Runs each output in order.", I) { DefaultProps = P("count", "2") },
                new VsNodeInfo("flow.for", "For Loop", "Flow", "Runs Body for each index from First to Last (inclusive).", I),
                new VsNodeInfo("flow.while", "While Loop", "Flow", "Runs Body while Condition is true (guarded by Max iterations).", I) { DefaultProps = P("max", "10000") },
                new VsNodeInfo("flow.foreach", "For Each", "Flow", "Runs Body for each item of a list.", I),
                new VsNodeInfo("flow.gate", "Gate", "Flow", "Passes Enter through to Exit while open.", I) { DefaultProps = P("startOpen", "true") },
                new VsNodeInfo("flow.do_once", "Do Once", "Flow", "Passes through once until Reset.", I),
                new VsNodeInfo("flow.flip_flop", "Flip Flop", "Flow", "Alternates between A and B.", I),
                new VsNodeInfo("flow.delay", "Delay", "Flow", "Waits a number of seconds, then continues (coroutine).", L),
                new VsNodeInfo("flow.wait_frames", "Wait Frames", "Flow", "Waits a number of frames, then continues (coroutine).", L),
                new VsNodeInfo("flow.switch_int", "Switch on Int", "Flow", "Runs the output whose case equals the value.", I) { DefaultProps = P("cases", "0,1,2") },
                new VsNodeInfo("flow.switch_string", "Switch on String", "Flow", "Runs the output whose case equals the value.", I) { DefaultProps = P("cases", "a,b") },

                new VsNodeInfo("math.add", "Add", "Math", "A + B (float, int or vector2).", U) { DefaultProps = P("type", "float") },
                new VsNodeInfo("math.sub", "Subtract", "Math", "A - B (float, int or vector2).", U) { DefaultProps = P("type", "float") },
                new VsNodeInfo("math.mul", "Multiply", "Math", "A * B (float, int or vector2).", U) { DefaultProps = P("type", "float") },
                new VsNodeInfo("math.div", "Divide", "Math", "A / B (division by zero gives 0).", U) { DefaultProps = P("type", "float") },
                new VsNodeInfo("math.mod", "Modulo", "Math", "A mod B (float or int).", U) { DefaultProps = P("type", "float") },
                new VsNodeInfo("math.scale", "Scale Vector", "Math", "Vector * scalar.", U),
                new VsNodeInfo("math.compare", "Compare", "Math", "Compares A and B (lt, le, gt, ge, eq, ne).", U) { DefaultProps = P("op", "lt", "type", "float") },
                new VsNodeInfo("math.min", "Min", "Math", "Smaller of A and B.", U),
                new VsNodeInfo("math.max", "Max", "Math", "Larger of A and B.", U),
                new VsNodeInfo("math.clamp", "Clamp", "Math", "Clamps Value to [Min, Max].", U),
                new VsNodeInfo("math.lerp", "Lerp", "Math", "A + (B - A) * T.", U),
                new VsNodeInfo("math.unary", "Math Function", "Math", "abs, sin, cos, sqrt, floor, ceil, round, sign, negate.", U) { DefaultProps = P("fn", "abs") },
                new VsNodeInfo("math.atan2", "Atan2", "Math", "Angle of (X, Y) in radians.", U),
                new VsNodeInfo("math.to_int", "To Int", "Math", "Truncates a float.", U),
                new VsNodeInfo("math.random_float", "Random Float", "Math", "Seeded random float in [Min, Max).", U),
                new VsNodeInfo("math.random_int", "Random Int", "Math", "Seeded random int in [Min, Max).", U),

                new VsNodeInfo("logic.and", "And", "Logic", "A and B.", U),
                new VsNodeInfo("logic.or", "Or", "Logic", "A or B.", U),
                new VsNodeInfo("logic.xor", "Xor", "Logic", "A xor B.", U),
                new VsNodeInfo("logic.not", "Not", "Logic", "Not A.", U),
                new VsNodeInfo("logic.select", "Select", "Logic", "Condition ? A : B.", U) { DefaultProps = P("type", "float") },

                new VsNodeInfo("vec.make", "Make Vector2", "Vector", "Builds a vector from X and Y.", U),
                new VsNodeInfo("vec.break", "Break Vector2", "Vector", "Splits a vector into X and Y.", U),
                new VsNodeInfo("vec.length", "Length", "Vector", "Vector length.", U),
                new VsNodeInfo("vec.normalize", "Normalize", "Vector", "Unit vector (zero stays zero).", U),
                new VsNodeInfo("vec.distance", "Distance", "Vector", "Distance between two points.", U),
                new VsNodeInfo("vec.dot", "Dot", "Vector", "Dot product.", U),
                new VsNodeInfo("vec.lerp", "Lerp Vector", "Vector", "Interpolates two vectors.", U),
                new VsNodeInfo("vec.angle", "Angle", "Vector", "Angle of a vector in radians.", U),
                new VsNodeInfo("vec.from_angle", "From Angle", "Vector", "Vector from an angle and a length.", U),

                new VsNodeInfo("string.concat", "Concat", "String", "Joins two strings.", U),
                new VsNodeInfo("color.make", "Make Color", "Color", "Color from R, G, B, A in 0..1.", U),
                new VsNodeInfo("color.lerp", "Lerp Color", "Color", "Interpolates two colors.", U),

                new VsNodeInfo("list.get", "Get Item", "List", "Item at an index (default when out of range).", U),
                new VsNodeInfo("list.count", "Count", "List", "Number of items.", U),
                new VsNodeInfo("list.add", "Add Item", "List", "Appends an item.", I),
                new VsNodeInfo("list.clear", "Clear List", "List", "Removes every item.", I),

                new VsNodeInfo("time.total", "Script Time", "Input & Time", "Seconds since the script became ready.", U),
                new VsNodeInfo("input.axis", "Input Axis", "Input & Time", "-1..1 from two actions.", U) { DefaultProps = P("negative", "left", "positive", "right") },
                new VsNodeInfo("input.down", "Is Action Down", "Input & Time", "True while an action is held.", U) { DefaultProps = P("action", "jump") },
                new VsNodeInfo("input.mouse", "Mouse Position", "Input & Time", "Mouse position in framebuffer pixels.", U),

                new VsNodeInfo("scene.self", "Self", "Scene", "The node this script controls.", U),
                new VsNodeInfo("scene.get_position", "Get Position", "Scene", "Position of a Node2D (local or global).", U) { DefaultProps = P("space", "local") },
                new VsNodeInfo("scene.set_position", "Set Position", "Scene", "Sets the position of a Node2D.", I) { DefaultProps = P("space", "local") },
                new VsNodeInfo("scene.get_rotation", "Get Rotation", "Scene", "Rotation in radians.", U),
                new VsNodeInfo("scene.set_rotation", "Set Rotation", "Scene", "Sets the rotation in radians.", I),
                new VsNodeInfo("scene.get_scale", "Get Scale", "Scene", "Scale of a Node2D.", U),
                new VsNodeInfo("scene.set_scale", "Set Scale", "Scene", "Sets the scale of a Node2D.", I),
                new VsNodeInfo("scene.get_visible", "Get Visible", "Scene", "Visibility of a Node2D.", U),
                new VsNodeInfo("scene.set_visible", "Set Visible", "Scene", "Shows or hides a Node2D.", I),
                new VsNodeInfo("scene.move", "Move By", "Scene", "Adds an offset to the position.", I),
                new VsNodeInfo("scene.look_at", "Look At", "Scene", "Rotates a Node2D towards a global point.", I),
                new VsNodeInfo("scene.find_node", "Find Node", "Scene", "Node by path relative to self (cached).", U),
                new VsNodeInfo("scene.find_in_group", "Find In Group", "Scene", "First node of a group (cached).", U),
                new VsNodeInfo("scene.is_valid", "Is Valid", "Scene", "True for a live node inside the tree.", U),
                new VsNodeInfo("scene.spawn", "Spawn Scene", "Scene", "Instantiates a PackedScene (prefab) under a parent.", I),
                new VsNodeInfo("scene.queue_free", "Queue Free", "Scene", "Removes a node at the end of the frame.", I),
                new VsNodeInfo("scene.play_animation", "Play Animation", "Scene", "Plays a clip on an AnimationPlayer or AnimatedSprite2D.", I),
                new VsNodeInfo("scene.play_sound", "Play Sound", "Scene", "Plays a sound through VsRuntime.Audio (wired by the game).", I),
                new VsNodeInfo("scene.emit_signal", "Emit Signal", "Scene", "Raises On Signal in the scripts on a node.", I),
                new VsNodeInfo("scene.broadcast", "Broadcast Signal", "Scene", "Raises On Signal in the scripts of every node in a group.", I),
                new VsNodeInfo("debug.print", "Print", "Scene", "Logs a value (and records it in the script trace).", I),

                new VsNodeInfo("var.get", "Get Variable", "Variables", "Reads a graph variable.", U) { DefaultProps = P("name", "") },
                new VsNodeInfo("var.set", "Set Variable", "Variables", "Writes a graph variable.", I) { DefaultProps = P("name", "") },
            };
        }

        private static VsType TypeProp(VsNodeDef n, string fallback, params VsKind[] allowed)
        {
            var t = VsType.Parse(n.Prop("type", fallback));
            foreach (var k in allowed) if (t.Kind == k && !t.IsList) return t;
            return VsType.Parse(fallback);
        }

        /// <summary>Case values of a switch node.</summary>
        public static string[] Cases(VsNodeDef n, string fallback)
        {
            var raw = n.Prop("cases", fallback) ?? "";
            var parts = raw.Split(',');
            var list = new List<string>();
            foreach (var p in parts) { var t = p.Trim(); if (t.Length > 0) list.Add(t); }
            return list.ToArray();
        }

        /// <summary>Output count of a sequence node (1..16).</summary>
        public static int SequenceCount(VsNodeDef n)
        {
            int c;
            if (!int.TryParse(n.Prop("count", "2"), out c)) c = 2;
            return c < 1 ? 1 : c > 16 ? 16 : c;
        }

        /// <summary>Builds the signature of a built-in node, or null for unknown types.</summary>
        public static VsNodeSignature? Build(VsNodeDef n, VsSignatureContext ctx)
        {
            var info = Info(n.Type);
            if (info == null) return null;
            var s = new VsNodeSignature(info.TypeId, info.Title, info.Category, info.Kind);
            VsType node = VsType.Node, f = VsType.Float, i = VsType.Int, b = VsType.Bool, v = VsType.Vector2, str = VsType.String, any = VsType.Any;
            switch (n.Type)
            {
                case "event.ready": s.EventKind = VsEventKind.Ready; s.ExecOut(); break;
                case "event.update": s.EventKind = VsEventKind.Update; s.ExecOut().Out("delta", f); break;
                case "event.fixed_update": s.EventKind = VsEventKind.FixedUpdate; s.ExecOut().Out("delta", f); break;
                case "event.input":
                    s.EventKind = VsEventKind.Update; s.ExecOut();
                    s.Title = "On Input: " + n.Prop("action", "jump") + " " + n.Prop("mode", "pressed");
                    break;
                case "event.timer": s.EventKind = VsEventKind.Update; s.StateSize = 2; s.ExecOut().Out("count", i); s.Title = "On Timer (" + n.Prop("interval", "1") + "s)"; break;
                case "event.signal":
                    s.EventKind = VsEventKind.External; s.EventKey = "signal:" + n.Prop("name", "activate");
                    s.Title = "On Signal: " + n.Prop("name", "activate");
                    s.ExecOut().Out("arg", any);
                    break;
                case "event.body_entered": s.EventKind = VsEventKind.External; s.EventKey = "body_entered"; s.ExecOut().Out("other", node); break;
                case "event.body_exited": s.EventKind = VsEventKind.External; s.EventKey = "body_exited"; s.ExecOut().Out("other", node); break;

                case "function.entry":
                    s.ExecOut();
                    if (ctx.Function != null)
                    {
                        s.Title = ctx.Function.Name;
                        foreach (var p in ctx.Function.Inputs) s.Out(p.Name, VsType.Parse(p.Type));
                    }
                    break;
                case "function.return":
                    s.ExecIn();
                    if (ctx.Function != null) foreach (var p in ctx.Function.Outputs) s.In(p.Name, VsType.Parse(p.Type));
                    break;
                case "function.call":
                {
                    var fn = ctx.Document.FindFunction(n.Prop("function"));
                    s.ExecIn().ExecOut();
                    if (fn != null)
                    {
                        s.Title = "Call " + fn.Name;
                        foreach (var p in fn.Inputs) s.In(p.Name, VsType.Parse(p.Type));
                        foreach (var p in fn.Outputs) s.Out(p.Name, VsType.Parse(p.Type));
                    }
                    break;
                }

                case "flow.branch": s.ExecIn().In("cond", b, "false", label: "condition").ExecOut("true").ExecOut("false"); break;
                case "flow.sequence":
                {
                    s.StateSize = 1; s.ExecIn();
                    int c = SequenceCount(n);
                    for (int k = 0; k < c; k++) s.ExecOut("then_" + k, "then " + k);
                    break;
                }
                case "flow.for": s.StateSize = 1; s.ExecIn().In("first", i, "0").In("last", i, "9").ExecOut("body").Out("index", i).ExecOut("completed"); break;
                case "flow.while": s.StateSize = 1; s.ExecIn().In("cond", b, "false", label: "condition").ExecOut("body").ExecOut("completed"); break;
                case "flow.foreach": s.StateSize = 1; s.ExecIn().In("list", VsType.ListAny, null, required: true).ExecOut("body").Out("item", any).Out("index", i).ExecOut("completed"); break;
                case "flow.gate": s.StateSize = 1; s.ExecIn("enter").ExecIn("open").ExecIn("close").ExecIn("toggle").ExecOut("exit"); break;
                case "flow.do_once": s.StateSize = 1; s.ExecIn().ExecIn("reset").ExecOut(); break;
                case "flow.flip_flop": s.StateSize = 1; s.ExecIn().ExecOut("a", "A").ExecOut("b", "B").Out("isA", b, "is A"); break;
                case "flow.delay": s.ExecIn().In("seconds", f, "1").ExecOut(); break;
                case "flow.wait_frames": s.ExecIn().In("frames", i, "1").ExecOut(); break;
                case "flow.switch_int":
                {
                    s.ExecIn().In("value", i, "0");
                    var cases = Cases(n, "0,1,2");
                    for (int k = 0; k < cases.Length; k++) s.ExecOut("case_" + k, cases[k]);
                    s.ExecOut("default");
                    break;
                }
                case "flow.switch_string":
                {
                    s.ExecIn().In("value", str, "");
                    var cases = Cases(n, "a,b");
                    for (int k = 0; k < cases.Length; k++) s.ExecOut("case_" + k, cases[k]);
                    s.ExecOut("default");
                    break;
                }

                case "math.add": case "math.sub": case "math.mul": case "math.div":
                {
                    var t = TypeProp(n, "float", VsKind.Float, VsKind.Int, VsKind.Vector2);
                    s.In("a", t).In("b", t, t.Kind == VsKind.Vector2 ? "0,0" : n.Type == "math.mul" || n.Type == "math.div" ? "1" : "0").Out("result", t);
                    break;
                }
                case "math.mod": { var t = TypeProp(n, "float", VsKind.Float, VsKind.Int); s.In("a", t).In("b", t, "1").Out("result", t); break; }
                case "math.scale": s.In("v", v).In("s", f, "1").Out("result", v); break;
                case "math.compare":
                {
                    var t = TypeProp(n, "float", VsKind.Float, VsKind.Int, VsKind.String, VsKind.Bool);
                    s.Title = "Compare " + OpSymbol(n.Prop("op", "lt"));
                    s.In("a", t).In("b", t).Out("result", b);
                    break;
                }
                case "math.min": case "math.max": s.In("a", f).In("b", f).Out("result", f); break;
                case "math.clamp": s.In("value", f).In("min", f, "0").In("max", f, "1").Out("result", f); break;
                case "math.lerp": s.In("a", f).In("b", f, "1").In("t", f, "0.5").Out("result", f); break;
                case "math.unary": s.Title = n.Prop("fn", "abs") ?? "abs"; s.In("x", f).Out("result", f); break;
                case "math.atan2": s.In("y", f).In("x", f, "1").Out("result", f); break;
                case "math.to_int": s.In("x", f).Out("result", i); break;
                case "math.random_float": s.In("min", f, "0").In("max", f, "1").Out("result", f); break;
                case "math.random_int": s.In("min", i, "0").In("max", i, "10").Out("result", i); break;

                case "logic.and": case "logic.or": case "logic.xor": s.In("a", b).In("b", b).Out("result", b); break;
                case "logic.not": s.In("a", b).Out("result", b); break;
                case "logic.select":
                {
                    var t = TypeProp(n, "float", VsKind.Float, VsKind.Int, VsKind.Bool, VsKind.String, VsKind.Vector2, VsKind.Color, VsKind.Node);
                    s.In("cond", b, "false", label: "condition").In("a", t).In("b", t).Out("result", t);
                    break;
                }

                case "vec.make": s.In("x", f).In("y", f).Out("result", v); break;
                case "vec.break": s.In("v", v).Out("x", f).Out("y", f); break;
                case "vec.length": s.In("v", v).Out("result", f); break;
                case "vec.normalize": s.In("v", v).Out("result", v); break;
                case "vec.distance": s.In("a", v).In("b", v).Out("result", f); break;
                case "vec.dot": s.In("a", v).In("b", v).Out("result", f); break;
                case "vec.lerp": s.In("a", v).In("b", v).In("t", f, "0.5").Out("result", v); break;
                case "vec.angle": s.In("v", v).Out("result", f); break;
                case "vec.from_angle": s.In("angle", f).In("length", f, "1").Out("result", v); break;

                case "string.concat": s.In("a", str).In("b", str).Out("result", str); break;
                case "color.make": s.In("r", f, "1").In("g", f, "1").In("b", f, "1").In("a", f, "1").Out("result", VsType.Color); break;
                case "color.lerp": s.In("a", VsType.Color, "#FFFFFF").In("b", VsType.Color, "#000000").In("t", f, "0.5").Out("result", VsType.Color); break;

                case "list.get": s.In("list", VsType.ListAny, null, required: true).In("index", i, "0").Out("item", any); break;
                case "list.count": s.In("list", VsType.ListAny, null, required: true).Out("count", i); break;
                case "list.add": s.ExecIn().In("list", VsType.ListAny, null, required: true).In("item", any).ExecOut(); break;
                case "list.clear": s.ExecIn().In("list", VsType.ListAny, null, required: true).ExecOut(); break;

                case "time.total": s.Out("seconds", f); break;
                case "input.axis": s.Title = "Axis " + n.Prop("negative", "left") + "/" + n.Prop("positive", "right"); s.Out("value", f); break;
                case "input.down": s.Title = "Is Down: " + n.Prop("action", "jump"); s.Out("down", b); break;
                case "input.mouse": s.Out("position", v); break;

                case "scene.self": s.Out("self", node); break;
                case "scene.get_position": s.In("target", node, VsLiteral.Self).Out("position", v); if (n.Prop("space") == "global") s.Title = "Get Global Position"; break;
                case "scene.set_position": s.ExecIn().In("target", node, VsLiteral.Self).In("position", v).ExecOut(); if (n.Prop("space") == "global") s.Title = "Set Global Position"; break;
                case "scene.get_rotation": s.In("target", node, VsLiteral.Self).Out("rotation", f); break;
                case "scene.set_rotation": s.ExecIn().In("target", node, VsLiteral.Self).In("rotation", f).ExecOut(); break;
                case "scene.get_scale": s.In("target", node, VsLiteral.Self).Out("scale", v); break;
                case "scene.set_scale": s.ExecIn().In("target", node, VsLiteral.Self).In("scale", v, "1,1").ExecOut(); break;
                case "scene.get_visible": s.In("target", node, VsLiteral.Self).Out("visible", b); break;
                case "scene.set_visible": s.ExecIn().In("target", node, VsLiteral.Self).In("visible", b, "true").ExecOut(); break;
                case "scene.move": s.ExecIn().In("target", node, VsLiteral.Self).In("offset", v).ExecOut(); break;
                case "scene.look_at": s.ExecIn().In("target", node, VsLiteral.Self).In("point", v).ExecOut(); break;
                case "scene.find_node": s.StateSize = 2; s.In("path", str, "..").Out("node", node); break;
                case "scene.find_in_group": s.StateSize = 1; s.In("group", str, "player").Out("node", node); break;
                case "scene.is_valid": s.In("node", node).Out("valid", b); break;
                case "scene.spawn": s.ExecIn().In("scene", str, null, required: true).In("parent", node, VsLiteral.Parent).In("position", v).In("rotation", f).ExecOut().Out("node", node); break;
                case "scene.queue_free": s.ExecIn().In("target", node, VsLiteral.Self).ExecOut(); break;
                case "scene.play_animation": s.ExecIn().In("target", node, VsLiteral.Self).In("name", str, "idle").ExecOut(); break;
                case "scene.play_sound": s.ExecIn().In("sound", str, "click").In("volume", f, "1").ExecOut(); break;
                case "scene.emit_signal": s.ExecIn().In("target", node, VsLiteral.Self).In("name", str, "activate").In("arg", any).ExecOut(); break;
                case "scene.broadcast": s.ExecIn().In("group", str, "").In("name", str, "activate").In("arg", any).ExecOut(); break;
                case "debug.print": s.ExecIn().In("value", any, "Hello").ExecOut(); break;

                case "var.get":
                {
                    var vd = ctx.Document.FindVariable(n.Prop("name"));
                    s.Title = vd != null ? "Get " + vd.Name : "Get (unknown)";
                    s.Out("value", vd != null ? VsType.Parse(vd.Type) : VsType.Any);
                    break;
                }
                case "var.set":
                {
                    var vd = ctx.Document.FindVariable(n.Prop("name"));
                    s.Title = vd != null ? "Set " + vd.Name : "Set (unknown)";
                    var t = vd != null ? VsType.Parse(vd.Type) : VsType.Any;
                    s.ExecIn().In("value", t).ExecOut().Out("value", t);
                    break;
                }
                default: return null;
            }
            return s;
        }

        /// <summary>Display symbol of a compare operator.</summary>
        public static string OpSymbol(string? op)
        {
            switch (op)
            {
                case "le": return "<=";
                case "gt": return ">";
                case "ge": return ">=";
                case "eq": return "==";
                case "ne": return "!=";
                default: return "<";
            }
        }

        /// <summary>Compare operator code: 0 lt, 1 le, 2 gt, 3 ge, 4 eq, 5 ne.</summary>
        public static int OpCode(string? op)
        {
            switch (op)
            {
                case "le": return 1;
                case "gt": return 2;
                case "ge": return 3;
                case "eq": return 4;
                case "ne": return 5;
                default: return 0;
            }
        }

        /// <summary>Unary math function code: 0 abs, 1 sin, 2 cos, 3 sqrt, 4 floor, 5 ceil, 6 round, 7 sign, 8 negate.</summary>
        public static int UnaryCode(string? fn)
        {
            switch (fn)
            {
                case "sin": return 1;
                case "cos": return 2;
                case "sqrt": return 3;
                case "floor": return 4;
                case "ceil": return 5;
                case "round": return 6;
                case "sign": return 7;
                case "negate": case "neg": return 8;
                default: return 0;
            }
        }
    }

    /// <summary>Signature provider for the built-in nodes only (what the source generator understands).</summary>
    public sealed class BuiltinSignatureProvider : IVsSignatureProvider
    {
        /// <summary>Shared instance.</summary>
        public static readonly BuiltinSignatureProvider Instance = new BuiltinSignatureProvider();
        /// <inheritdoc/>
        public VsNodeSignature? GetSignature(VsNodeDef node, VsSignatureContext context) => BuiltinNodes.Build(node, context);
    }
}

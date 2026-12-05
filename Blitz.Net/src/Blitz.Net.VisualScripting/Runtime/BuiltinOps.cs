using System.Globalization;
using System.Numerics;
using Blitz.Net.Diagnostics;

namespace Blitz.Net.VisualScripting;

/// <summary>Interpreter implementations of the built-in nodes. Semantics live in <see cref="VsOps"/> so generated code matches.</summary>
public static class BuiltinOps
{
    internal static void RegisterBuiltins()
    {
        foreach (var info in BuiltinNodes.Catalog)
            if (info.Extension == null) VsNodeRegistry.Register(CreateBuiltin(info.TypeId));
    }

    /// <summary>The definition of a built-in node type (also used by adapters to register extension nodes such as physics events).</summary>
    public static INodeDefinition CreateBuiltin(string typeId)
    {
        var info = BuiltinNodes.Info(typeId) ?? throw new ArgumentException($"'{typeId}' is not a built-in node.", nameof(typeId));
        return new VsNodeDefinition(info, BuiltinNodes.Build, Bind);
    }

    private static int Ty(VsBoundOp op, string fallback)
    {
        var t = VsType.Parse(op.Ir.Prop("type", fallback));
        return t.Kind switch { VsKind.Int => 1, VsKind.Vector2 => 2, VsKind.String => 3, VsKind.Bool => 4, _ => 0 };
    }

    private static float PFloat(VsBoundOp op, string key, string fallback) =>
        float.TryParse(op.Ir.Prop(key, fallback), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0;

    /// <summary>Binds a conversion op.</summary>
    internal static VsExecFn BindConvert(VsBoundOp op)
    {
        var from = op.Ir.ConvFrom; var to = op.Ir.ConvTo;
        if (to.IsList || (to.Kind == VsKind.Any && !to.IsList)) return to.IsList && !from.IsList
            ? static (ref VsContext c) => { c.Out(0, VsValue.FromList(c.In(0).AsList)); return -1; }
            : static (ref VsContext c) => { c.Out(0, c.In(0)); return -1; };
        return to.Kind switch
        {
            VsKind.String => static (ref VsContext c) => { c.OutS(0, VsOps.Format(c.In(0))); return -1; },
            VsKind.Float => static (ref VsContext c) => { c.OutF(0, c.In(0).AsFloat); return -1; },
            VsKind.Int => static (ref VsContext c) => { c.OutI(0, c.In(0).AsInt); return -1; },
            VsKind.Bool => static (ref VsContext c) => { c.OutB(0, c.In(0).AsBool); return -1; },
            VsKind.Vector2 => static (ref VsContext c) => { c.OutV(0, c.In(0).AsVector2); return -1; },
            VsKind.Color => static (ref VsContext c) => { c.OutC(0, c.In(0).AsColor); return -1; },
            VsKind.Node => static (ref VsContext c) => { c.OutN(0, c.In(0).AsNode); return -1; },
            VsKind.Entity => static (ref VsContext c) => { c.Out(0, VsValue.FromEntity(c.In(0).AsEntity)); return -1; },
            _ => static (ref VsContext c) => { c.Out(0, c.In(0)); return -1; },
        };
    }

    private static VsExecFn Bind(VsBoundOp op)
    {
        switch (op.Ir.TypeId)
        {
            // ---------------------------------------------------------- events
            case "event.ready": return static (ref VsContext c) => 0;
            case "event.update":
            case "event.fixed_update": return static (ref VsContext c) => { c.OutF(0, c.Delta); return 0; };
            case "event.input":
                op.Text = op.Ir.Prop("action", "jump");
                op.Mode = op.Ir.Prop("mode", "pressed") switch { "released" => 1, "down" => 2, _ => 0 };
                return static (ref VsContext c) =>
                {
                    var input = c.Input;
                    if (input == null) return -1;
                    var a = c.Bound.Text!;
                    bool fire = c.Bound.Mode switch { 1 => input.IsActionReleased(a), 2 => input.IsActionDown(a), _ => input.IsActionPressed(a) };
                    return fire ? 0 : -1;
                };
            case "event.timer":
                op.Param = PFloat(op, "interval", "1");
                op.Mode = op.Ir.Prop("repeat", "true") == "false" ? 0 : 1;
                return static (ref VsContext c) =>
                {
                    ref var acc = ref c.State(0);
                    ref var count = ref c.State(1);
                    if (c.Bound.Mode == 0 && count.AsInt > 0) return -1;
                    float a = acc.AsFloat + c.Delta;
                    float interval = c.Bound.Param;
                    if (a < interval) { acc = VsValue.FromFloat(a); return -1; }
                    acc = VsValue.FromFloat(interval > 0 ? a - interval : 0);
                    count = VsValue.FromInt(count.AsInt + 1);
                    c.OutI(0, count.AsInt);
                    return 0;
                };
            case "event.signal": return static (ref VsContext c) => { c.Out(0, c.EventArg); return 0; };
            case "event.body_entered":
            case "event.body_exited": return static (ref VsContext c) => { c.OutN(0, c.EventArg.AsNode); return 0; };

            // ---------------------------------------------------------- functions
            case "function.entry": return static (ref VsContext c) => 0;
            case "function.return": return static (ref VsContext c) => { if (c.Call != null) c.Call.Returned = true; return -1; };
            case "function.call":
                op.Mode = op.Ir.FunctionIndex;
                return static (ref VsContext c) => { c.Script0.CallFunction(c.Bound.Mode, ref c); return 0; };

            // ---------------------------------------------------------- flow
            case "flow.branch": return static (ref VsContext c) => c.B(0) ? 0 : 1;
            case "flow.sequence":
                op.Mode = BuiltinNodes.SequenceCount(op.Ir.Node!);
                return static (ref VsContext c) =>
                {
                    ref var st = ref c.State(0);
                    int i = c.IsResume ? st.AsInt + 1 : 0;
                    if (i >= c.Bound.Mode) return -1;
                    st = VsValue.FromInt(i);
                    c.ReturnHere();
                    return i;
                };
            case "flow.for":
                return static (ref VsContext c) =>
                {
                    ref var st = ref c.State(0);
                    int i = c.IsResume ? st.AsInt + 1 : c.I(0);
                    st = VsValue.FromInt(i);
                    if (i > c.I(1)) return 1;
                    c.OutI(0, i);
                    c.ReturnHere();
                    return 0;
                };
            case "flow.while":
                op.Mode = (int)PFloat(op, "max", "10000");
                return static (ref VsContext c) =>
                {
                    ref var st = ref c.State(0);
                    int n = c.IsResume ? st.AsInt : 0;
                    if (!c.B(0)) return 1;
                    if (++n > c.Bound.Mode)
                    {
                        Log.Error($"While loop '{c.Bound.Ir.NodeId}' exceeded {c.Bound.Mode} iterations; stopped.", "vscript");
                        return 1;
                    }
                    st = VsValue.FromInt(n);
                    c.ReturnHere();
                    return 0;
                };
            case "flow.foreach":
                return static (ref VsContext c) =>
                {
                    ref var st = ref c.State(0);
                    int i = c.IsResume ? st.AsInt + 1 : 0;
                    st = VsValue.FromInt(i);
                    var list = c.L(0);
                    if (list == null || i >= list.Count) return 1;
                    c.Out(0, list.Items[i]);
                    c.OutI(1, i);
                    c.ReturnHere();
                    return 0;
                };
            case "flow.gate":
                op.Mode = op.Ir.Prop("startOpen", "true") == "false" ? 0 : 1;
                return static (ref VsContext c) =>
                {
                    ref var st = ref c.State(0);
                    if (st.Kind == VsKind.None) st = VsValue.FromBool(c.Bound.Mode == 1);
                    switch (c.EntryPin)
                    {
                        case 0: return st.AsBool ? 0 : -1;
                        case 1: st = VsValue.FromBool(true); return -1;
                        case 2: st = VsValue.FromBool(false); return -1;
                        default: st = VsValue.FromBool(!st.AsBool); return -1;
                    }
                };
            case "flow.do_once":
                return static (ref VsContext c) =>
                {
                    ref var st = ref c.State(0);
                    if (c.EntryPin == 1) { st = VsValue.FromBool(false); return -1; }
                    if (st.AsBool) return -1;
                    st = VsValue.FromBool(true);
                    return 0;
                };
            case "flow.flip_flop":
                return static (ref VsContext c) =>
                {
                    ref var st = ref c.State(0);
                    bool b = st.AsBool;
                    st = VsValue.FromBool(!b);
                    c.OutB(0, !b);
                    return b ? 1 : 0;
                };
            case "flow.delay": return static (ref VsContext c) => { if (c.IsResume) return 0; c.WaitSeconds(c.F(0)); return -1; };
            case "flow.wait_frames": return static (ref VsContext c) => { if (c.IsResume) return 0; c.WaitFrames(c.I(0)); return -1; };
            case "flow.switch_int":
            {
                var cases = BuiltinNodes.Cases(op.Ir.Node!, "0,1,2");
                op.Data = cases.Select(s => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0).ToArray();
                return static (ref VsContext c) =>
                {
                    var cs = (int[])c.Bound.Data!;
                    int v = c.I(0);
                    for (int k = 0; k < cs.Length; k++) if (cs[k] == v) return k;
                    return cs.Length;
                };
            }
            case "flow.switch_string":
                op.Data = BuiltinNodes.Cases(op.Ir.Node!, "a,b");
                return static (ref VsContext c) =>
                {
                    var cs = (string[])c.Bound.Data!;
                    var v = c.S(0);
                    for (int k = 0; k < cs.Length; k++) if (string.Equals(cs[k], v, StringComparison.Ordinal)) return k;
                    return cs.Length;
                };

            // ---------------------------------------------------------- math
            case "math.add":
                return Ty(op, "float") switch
                {
                    1 => static (ref VsContext c) => { c.OutI(0, c.I(0) + c.I(1)); return -1; },
                    2 => static (ref VsContext c) => { c.OutV(0, c.V(0) + c.V(1)); return -1; },
                    _ => static (ref VsContext c) => { c.OutF(0, c.F(0) + c.F(1)); return -1; },
                };
            case "math.sub":
                return Ty(op, "float") switch
                {
                    1 => static (ref VsContext c) => { c.OutI(0, c.I(0) - c.I(1)); return -1; },
                    2 => static (ref VsContext c) => { c.OutV(0, c.V(0) - c.V(1)); return -1; },
                    _ => static (ref VsContext c) => { c.OutF(0, c.F(0) - c.F(1)); return -1; },
                };
            case "math.mul":
                return Ty(op, "float") switch
                {
                    1 => static (ref VsContext c) => { c.OutI(0, c.I(0) * c.I(1)); return -1; },
                    2 => static (ref VsContext c) => { c.OutV(0, c.V(0) * c.V(1)); return -1; },
                    _ => static (ref VsContext c) => { c.OutF(0, c.F(0) * c.F(1)); return -1; },
                };
            case "math.div":
                return Ty(op, "float") switch
                {
                    1 => static (ref VsContext c) => { c.OutI(0, VsOps.Div(c.I(0), c.I(1))); return -1; },
                    2 => static (ref VsContext c) => { c.OutV(0, VsOps.Div(c.V(0), c.V(1))); return -1; },
                    _ => static (ref VsContext c) => { c.OutF(0, VsOps.Div(c.F(0), c.F(1))); return -1; },
                };
            case "math.mod":
                return Ty(op, "float") == 1
                    ? static (ref VsContext c) => { c.OutI(0, VsOps.Mod(c.I(0), c.I(1))); return -1; }
                    : static (ref VsContext c) => { c.OutF(0, VsOps.Mod(c.F(0), c.F(1))); return -1; };
            case "math.scale": return static (ref VsContext c) => { c.OutV(0, c.V(0) * c.F(1)); return -1; };
            case "math.compare":
                op.Mode = BuiltinNodes.OpCode(op.Ir.Prop("op", "lt"));
                return Ty(op, "float") switch
                {
                    1 => static (ref VsContext c) => { c.OutB(0, VsOps.Compare(c.Bound.Mode, c.I(0), c.I(1))); return -1; },
                    3 => static (ref VsContext c) => { c.OutB(0, VsOps.Compare(c.Bound.Mode, c.S(0), c.S(1))); return -1; },
                    4 => static (ref VsContext c) => { c.OutB(0, VsOps.Compare(c.Bound.Mode, c.B(0), c.B(1))); return -1; },
                    _ => static (ref VsContext c) => { c.OutB(0, VsOps.Compare(c.Bound.Mode, c.F(0), c.F(1))); return -1; },
                };
            case "math.min": return static (ref VsContext c) => { c.OutF(0, MathF.Min(c.F(0), c.F(1))); return -1; };
            case "math.max": return static (ref VsContext c) => { c.OutF(0, MathF.Max(c.F(0), c.F(1))); return -1; };
            case "math.clamp": return static (ref VsContext c) => { c.OutF(0, VsOps.Clamp(c.F(0), c.F(1), c.F(2))); return -1; };
            case "math.lerp": return static (ref VsContext c) => { c.OutF(0, VsOps.Lerp(c.F(0), c.F(1), c.F(2))); return -1; };
            case "math.unary":
                op.Mode = BuiltinNodes.UnaryCode(op.Ir.Prop("fn", "abs"));
                return static (ref VsContext c) => { c.OutF(0, VsOps.Unary(c.Bound.Mode, c.F(0))); return -1; };
            case "math.atan2": return static (ref VsContext c) => { c.OutF(0, MathF.Atan2(c.F(0), c.F(1))); return -1; };
            case "math.to_int": return static (ref VsContext c) => { c.OutI(0, (int)c.F(0)); return -1; };
            case "math.random_float": return static (ref VsContext c) => { c.OutF(0, VsOps.RandomFloat(ref c.Random, c.F(0), c.F(1))); return -1; };
            case "math.random_int": return static (ref VsContext c) => { c.OutI(0, VsOps.RandomInt(ref c.Random, c.I(0), c.I(1))); return -1; };

            case "logic.and": return static (ref VsContext c) => { c.OutB(0, c.B(0) && c.B(1)); return -1; };
            case "logic.or": return static (ref VsContext c) => { c.OutB(0, c.B(0) || c.B(1)); return -1; };
            case "logic.xor": return static (ref VsContext c) => { c.OutB(0, c.B(0) ^ c.B(1)); return -1; };
            case "logic.not": return static (ref VsContext c) => { c.OutB(0, !c.B(0)); return -1; };
            case "logic.select": return static (ref VsContext c) => { c.Out(0, c.B(0) ? c.In(1) : c.In(2)); return -1; };

            case "vec.make": return static (ref VsContext c) => { c.OutV(0, new Vector2(c.F(0), c.F(1))); return -1; };
            case "vec.break": return static (ref VsContext c) => { var v = c.V(0); c.OutF(0, v.X); c.OutF(1, v.Y); return -1; };
            case "vec.length": return static (ref VsContext c) => { c.OutF(0, c.V(0).Length()); return -1; };
            case "vec.normalize": return static (ref VsContext c) => { c.OutV(0, VsOps.Normalize(c.V(0))); return -1; };
            case "vec.distance": return static (ref VsContext c) => { c.OutF(0, Vector2.Distance(c.V(0), c.V(1))); return -1; };
            case "vec.dot": return static (ref VsContext c) => { c.OutF(0, Vector2.Dot(c.V(0), c.V(1))); return -1; };
            case "vec.lerp": return static (ref VsContext c) => { c.OutV(0, VsOps.Lerp(c.V(0), c.V(1), c.F(2))); return -1; };
            case "vec.angle": return static (ref VsContext c) => { c.OutF(0, VsOps.Angle(c.V(0))); return -1; };
            case "vec.from_angle": return static (ref VsContext c) => { c.OutV(0, VsOps.FromAngle(c.F(0), c.F(1))); return -1; };

            case "string.concat": return static (ref VsContext c) => { c.OutS(0, string.Concat(c.S(0), c.S(1))); return -1; };
            case "color.make": return static (ref VsContext c) => { c.OutC(0, VsOps.MakeColor(c.F(0), c.F(1), c.F(2), c.F(3))); return -1; };
            case "color.lerp": return static (ref VsContext c) => { c.OutC(0, VsOps.LerpColor(c.C(0), c.C(1), c.F(2))); return -1; };

            case "list.get": return static (ref VsContext c) => { c.Out(0, c.L(0)?.Get(c.I(1)) ?? VsValue.Empty); return -1; };
            case "list.count": return static (ref VsContext c) => { c.OutI(0, c.L(0)?.Count ?? 0); return -1; };
            case "list.add": return static (ref VsContext c) => { c.L(0)?.Add(c.In(1)); return 0; };
            case "list.clear": return static (ref VsContext c) => { c.L(0)?.Items.Clear(); return 0; };

            case "time.total": return static (ref VsContext c) => { c.OutF(0, (float)c.Script.ScriptTime); return -1; };
            case "input.axis":
                op.Text = op.Ir.Prop("negative", "left");
                op.Data = op.Ir.Prop("positive", "right");
                return static (ref VsContext c) => { c.OutF(0, c.Input?.Axis(c.Bound.Text!, (string)c.Bound.Data!) ?? 0); return -1; };
            case "input.down":
                op.Text = op.Ir.Prop("action", "jump");
                return static (ref VsContext c) => { c.OutB(0, c.Input?.IsActionDown(c.Bound.Text!) ?? false); return -1; };
            case "input.mouse": return static (ref VsContext c) => { c.OutV(0, c.Input?.MousePosition ?? default); return -1; };

            // ---------------------------------------------------------- scene
            case "scene.self": return static (ref VsContext c) => { c.OutN(0, c.Self); return -1; };
            case "scene.get_position":
                op.Mode = op.Ir.Prop("space") == "global" ? 1 : 0;
                return static (ref VsContext c) => { c.OutV(0, VsOps.GetPosition(c.N(0), c.Bound.Mode == 1)); return -1; };
            case "scene.set_position":
                op.Mode = op.Ir.Prop("space") == "global" ? 1 : 0;
                return static (ref VsContext c) => { VsOps.SetPosition(c.N(0), c.V(1), c.Bound.Mode == 1); return 0; };
            case "scene.get_rotation": return static (ref VsContext c) => { c.OutF(0, VsOps.GetRotation(c.N(0))); return -1; };
            case "scene.set_rotation": return static (ref VsContext c) => { VsOps.SetRotation(c.N(0), c.F(1)); return 0; };
            case "scene.get_scale": return static (ref VsContext c) => { c.OutV(0, VsOps.GetScale(c.N(0))); return -1; };
            case "scene.set_scale": return static (ref VsContext c) => { VsOps.SetScale(c.N(0), c.V(1)); return 0; };
            case "scene.get_visible": return static (ref VsContext c) => { c.OutB(0, VsOps.GetVisible(c.N(0))); return -1; };
            case "scene.set_visible": return static (ref VsContext c) => { VsOps.SetVisible(c.N(0), c.B(1)); return 0; };
            case "scene.move": return static (ref VsContext c) => { VsOps.Move(c.N(0), c.V(1)); return 0; };
            case "scene.look_at": return static (ref VsContext c) => { VsOps.LookAt(c.N(0), c.V(1)); return 0; };
            case "scene.find_node": return static (ref VsContext c) => { c.OutN(0, VsOps.FindNode(ref c.State(0), ref c.State(1), c.Self, c.S(0))); return -1; };
            case "scene.find_in_group": return static (ref VsContext c) => { c.OutN(0, VsOps.FindInGroup(ref c.State(0), c.Self, c.S(0))); return -1; };
            case "scene.is_valid": return static (ref VsContext c) => { c.OutB(0, VsOps.IsValid(c.N(0))); return -1; };
            case "scene.spawn": return static (ref VsContext c) => { c.OutN(0, VsOps.Spawn(c.Script, c.S(0), c.N(1), c.V(2), c.F(3))); return 0; };
            case "scene.queue_free": return static (ref VsContext c) => { VsOps.QueueFree(c.N(0)); return 0; };
            case "scene.play_animation": return static (ref VsContext c) => { VsOps.PlayAnimation(c.N(0), c.S(1)); return 0; };
            case "scene.play_sound": return static (ref VsContext c) => { VsOps.PlaySound(c.Script, c.S(0), c.F(1)); return 0; };
            case "scene.emit_signal": return static (ref VsContext c) => { VsOps.EmitSignal(c.N(0), c.S(1), c.In(2)); return 0; };
            case "scene.broadcast": return static (ref VsContext c) => { VsOps.Broadcast(c.Script, c.S(0), c.S(1), c.In(2)); return 0; };
            case "debug.print": return static (ref VsContext c) => { VsOps.Print(c.Script, c.In(0).AsString); return 0; };

            case "var.get":
                op.Mode = op.Ir.VariableIndex;
                return static (ref VsContext c) => { c.Out(0, c.Variables[c.Bound.Mode]); return -1; };
            case "var.set":
                op.Mode = op.Ir.VariableIndex;
                return static (ref VsContext c) => { var v = c.In(0); c.Variables[c.Bound.Mode] = v; c.Out(0, v); return 0; };
        }
        throw new InvalidOperationException($"No interpreter implementation for '{op.Ir.TypeId}'.");
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Blitz.Net.VisualScripting.Generator
{
    /// <summary>
    /// Prints a <see cref="VsCompilation"/> as a C# class deriving from CompiledVisualScript. Mirrors the interpreter in
    /// Blitz.Net.VisualScripting/Runtime/BuiltinOps.cs node for node; the equivalence tests keep the two in step.
    /// </summary>
    internal sealed class CSharpEmitter
    {
        private const string NS = "global::Blitz.Net.VisualScripting.";
        private const string V2 = "global::System.Numerics.Vector2";
        private const string Col = "global::Blitz.Net.Mathematics.Color";
        private const string NodeT = "global::Blitz.Net.Scene.Node";
        private const string Ent = "global::Blitz.Net.Ecs.Entity";
        private const string Ops = NS + "VsOps";

        private readonly VsCompilation _c;
        private readonly StringBuilder _sb = new StringBuilder();
        private readonly List<string> _instanceInits = new List<string>();
        private readonly List<string> _fields = new List<string>();
        private VsProgramIR _p = null!;
        private string _slotPrefix = "", _statePrefix = "";
        private int _fnIndex = -1;

        public CSharpEmitter(VsCompilation c) { _c = c; }

        public static string TypeName(VsType t)
        {
            if (t.IsList) return NS + "VsList?";
            switch (t.Kind)
            {
                case VsKind.Bool: return "bool";
                case VsKind.Int: return "int";
                case VsKind.Float: return "float";
                case VsKind.String: return "string";
                case VsKind.Vector2: return V2;
                case VsKind.Color: return Col;
                case VsKind.Node: return NodeT + "?";
                case VsKind.Entity: return Ent;
                default: return NS + "VsValue";
            }
        }

        /// <summary>Initial value matching VsValue.DefaultOf, or null when C#'s default already matches.</summary>
        private static string? NonZeroDefault(VsType t)
        {
            if (t.IsList) return null;
            switch (t.Kind)
            {
                case VsKind.String: return "\"\"";
                case VsKind.Color: return Col + ".White";
                case VsKind.Entity: return Ent + ".Null";
                default: return null;
            }
        }

        public static string Str(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char ch in s)
            {
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < 32) sb.Append("\\u").Append(((int)ch).ToString("X4")); else sb.Append(ch);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        private static string F(float f)
        {
            if (float.IsNaN(f)) return "float.NaN";
            if (float.IsPositiveInfinity(f)) return "float.PositiveInfinity";
            if (float.IsNegativeInfinity(f)) return "float.NegativeInfinity";
            return f.ToString("R", CultureInfo.InvariantCulture) + "f";
        }

        private string Literal(VsType t, string? lit, int slotIndex)
        {
            lit = lit ?? "";
            if (t.IsList)
            {
                string field = "s_list" + (_fnIndex + 1) + "_" + slotIndex;
                _fields.Add("    private static readonly " + NS + "VsList s" + field.Substring(1) + " = " + NS + "VsList.Parse(" + Str(lit) + ", " + NS + "VsKind." + t.Kind + ");");
                return "s" + field.Substring(1);
            }
            switch (t.Kind)
            {
                case VsKind.Bool: { bool b; VsLiteral.TryParseBool(lit, out b); return b ? "true" : "false"; }
                case VsKind.Int: { int i; VsLiteral.TryParseInt(lit, out i); return i.ToString(CultureInfo.InvariantCulture); }
                case VsKind.Float: { float f; VsLiteral.TryParseFloat(lit, out f); return F(f); }
                case VsKind.Vector2: { float x, y; VsLiteral.TryParseVector2(lit, out x, out y); return "new " + V2 + "(" + F(x) + ", " + F(y) + ")"; }
                case VsKind.Color: { uint c; VsLiteral.TryParseColor(lit, out c); return "new " + Col + "(0x" + c.ToString("X8") + "u)"; }
                case VsKind.String: return Str(lit);
                case VsKind.Entity: return Ent + ".Null";
                case VsKind.Any: return lit.Length == 0 ? "default(" + NS + "VsValue)" : NS + "VsValue.FromString(" + Str(lit) + ")";
                case VsKind.Node:
                    if (lit.Length == 0) return "(" + NodeT + "?)null";
                    if (lit == VsLiteral.Self) return "Self";
                    if (lit == VsLiteral.Parent) return "Self.Parent";
                    string fld = "_np" + (_fnIndex + 1) + "_" + slotIndex;
                    _fields.Add("    private " + NodeT + "? " + fld + ";");
                    _instanceInits.Add(fld + " = ResolveNode(" + Str(lit) + ");");
                    return fld;
                default: return "default";
            }
        }

        private string Slot(int s)
        {
            var slot = _p.Slots[s];
            return slot.IsConst ? Literal(slot.Type, slot.Literal, s) : _slotPrefix + "s" + s;
        }

        private string St(VsOp op, int k) => _statePrefix + "st" + (op.StateBase + k);

        // ------------------------------------------------------------------ class

        public string Emit(string ns, string className)
        {
            var body = new StringBuilder();
            var doc = _c.Document;

            // main program
            _p = _c.Main; _fnIndex = -1; _slotPrefix = "_"; _statePrefix = "_";
            var mainFields = new StringBuilder();
            foreach (var s in _p.Slots)
                if (!s.IsConst) mainFields.Append("    private ").Append(TypeName(s.Type)).Append(" _s").Append(s.Index).Append(NonZeroDefault(s.Type) is string d0 ? " = " + d0 : "").Append(";\n");
            foreach (var decl in StateDecls(_p)) mainFields.Append("    private ").Append(decl.Item1).Append(" _").Append(decl.Item2).Append(decl.Item3 != null ? " = " + decl.Item3 : "").Append(";\n");
            var exec = new StringBuilder();
            exec.Append("    protected override int ExecuteOp(int pc, ref " + NS + "VsControl ctl)\n    {\n        switch (pc)\n        {\n");
            foreach (var op in _p.Instrs) EmitCase(exec, op);
            exec.Append("        }\n        return -1;\n    }\n");

            // functions
            var fns = new StringBuilder();
            for (int fi = 0; fi < _c.Functions.Count; fi++) EmitFunction(fns, fi);

            var sb = _sb;
            sb.Append("// <auto-generated/> by Blitz.Net.VisualScripting.Generator from ").Append(doc.Name).Append("\n#nullable enable\n#pragma warning disable CS0162, CS0164, CS0168, CS0219, CS1591, CS8600, CS8601, CS8602, CS8604\n\n");
            sb.Append("namespace ").Append(ns).Append("\n{\n");
            sb.Append("/// <summary>Compiled visual script '").Append(Xml(doc.Name)).Append("' (generated from its .bvs.json).</summary>\n");
            sb.Append("public sealed partial class ").Append(className).Append(" : ").Append(NS).Append("CompiledVisualScript\n{\n");
            sb.Append("    /// <summary>Creates the script node.</summary>\n    public ").Append(className).Append("() : base(").Append(Str(doc.Name)).Append(") { }\n\n");
            sb.Append("    [global::System.Runtime.CompilerServices.ModuleInitializer]\n    internal static void __Register() => global::Blitz.Net.Scene.NodeRegistry.Register(")
              .Append(Str(className)).Append(", static () => new ").Append(className).Append("());\n\n");
            EmitTable(sb, _c.Main, "s_table");
            sb.Append("    protected override ").Append(NS).Append("VsProgramTable? Table => s_table;\n\n");
            foreach (var f in _fields.Distinct()) sb.Append(f).Append('\n');
            sb.Append(mainFields);
            EmitVariables(sb);
            sb.Append(exec);
            sb.Append(fns);
            sb.Append("}\n}\n");
            return sb.ToString();
        }

        private static string Xml(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

        private void EmitTable(StringBuilder sb, VsProgramIR p, string name)
        {
            var ids = new List<string>(); var start = new List<int>(); var outs = new List<int>(); var links = new List<int>(); var events = new List<string>();
            foreach (var op in p.Instrs)
            {
                ids.Add(Str(op.NodeId));
                start.Add(outs.Count);
                outs.AddRange(op.ExecTargets);
                links.AddRange(op.ExecLinks);
                if (op.Signature!.Kind == VsNodeKind.Event)
                    events.Add("new " + NS + "VsEventEntry(" + NS + "VsEventKind." + op.Signature.EventKind + ", " + (op.Signature.EventKey != null ? Str(op.Signature.EventKey) : "null") + ", " + op.Index + ")");
            }
            start.Add(outs.Count);
            sb.Append("    private static readonly ").Append(NS).Append("VsProgramTable ").Append(name).Append(" = new ").Append(NS).Append("VsProgramTable(\n")
              .Append("        new string[] { ").Append(string.Join(", ", ids)).Append(" },\n")
              .Append("        new int[] { ").Append(string.Join(", ", start)).Append(" },\n")
              .Append("        new int[] { ").Append(string.Join(", ", outs)).Append(" },\n")
              .Append("        new int[] { ").Append(string.Join(", ", links)).Append(" },\n")
              .Append("        new ").Append(NS).Append("VsEventEntry[] { ").Append(string.Join(", ", events)).Append(" },\n")
              .Append("        ").Append(p.Graph.Links.Count).Append(");\n\n");
        }

        private static string Ident(string name)
        {
            var sb = new StringBuilder();
            bool up = true;
            foreach (char ch in name)
            {
                if (char.IsLetterOrDigit(ch)) { sb.Append(up ? char.ToUpperInvariant(ch) : ch); up = false; }
                else up = true;
            }
            if (sb.Length == 0 || char.IsDigit(sb[0])) sb.Insert(0, '_');
            return sb.ToString();
        }

        private void EmitVariables(StringBuilder sb)
        {
            var vars = _c.Document.Variables;
            var init = new StringBuilder();
            init.Append("    protected override void InitializeScript()\n    {\n        SetSeed(Seed ?? ").Append(_c.Document.Seed).Append(");\n");
            for (int i = 0; i < vars.Count; i++)
            {
                var t = _c.VariableTypes[i];
                sb.Append("    private ").Append(TypeName(t)).Append(" _v").Append(i).Append(NonZeroDefault(t) is string d ? " = " + d : "").Append(";\n");
                sb.Append("    /// <summary>Graph variable '").Append(Xml(vars[i].Name)).Append("'.</summary>\n");
                sb.Append("    public ").Append(TypeName(t)).Append(" Var").Append(Ident(vars[i].Name)).Append(" { get => _v").Append(i).Append("; set => _v").Append(i).Append(" = value; }\n");
                string lit = vars[i].Value ?? "";
                string expr;
                if (t.IsList) expr = NS + "VsList.Parse(" + Str(lit) + ", " + NS + "VsKind." + t.Kind + ")";
                else if (t.Kind == VsKind.Node) expr = "ResolveNode(" + Str(lit) + ")";
                else if (vars[i].Value == null) expr = NonZeroDefault(t) ?? "default";
                else expr = Literal(t, lit, -1 - i);
                init.Append("        _v").Append(i).Append(" = ").Append(expr).Append(";\n");
            }
            foreach (var s in _instanceInits.Distinct()) init.Append("        ").Append(s).Append('\n');
            init.Append("    }\n\n");
            sb.Append('\n').Append(init);

            sb.Append("    private static readonly string[] s_varNames = { ").Append(string.Join(", ", vars.Select(v => Str(v.Name)))).Append(" };\n");
            sb.Append("    public override global::System.Collections.Generic.IReadOnlyList<string> VariableNames => s_varNames;\n\n");
            sb.Append("    public override bool TryGetVariable(string name, out ").Append(NS).Append("VsValue value)\n    {\n        switch (name)\n        {\n");
            for (int i = 0; i < vars.Count; i++)
                sb.Append("            case ").Append(Str(vars[i].Name)).Append(": value = ").Append(ToAny(_c.VariableTypes[i], "_v" + i)).Append("; return true;\n");
            sb.Append("        }\n        value = default;\n        return false;\n    }\n\n");
            sb.Append("    public override bool TrySetVariable(string name, ").Append(NS).Append("VsValue value)\n    {\n        switch (name)\n        {\n");
            for (int i = 0; i < vars.Count; i++)
                sb.Append("            case ").Append(Str(vars[i].Name)).Append(": _v").Append(i).Append(" = ").Append(FromAny(_c.VariableTypes[i], "value")).Append("; return true;\n");
            sb.Append("        }\n        return false;\n    }\n\n");
        }

        private static string ToAny(VsType t, string e)
        {
            if (t.IsList) return NS + "VsValue.FromList(" + e + ")";
            switch (t.Kind)
            {
                case VsKind.Bool: return NS + "VsValue.FromBool(" + e + ")";
                case VsKind.Int: return NS + "VsValue.FromInt(" + e + ")";
                case VsKind.Float: return NS + "VsValue.FromFloat(" + e + ")";
                case VsKind.String: return NS + "VsValue.FromString(" + e + ")";
                case VsKind.Vector2: return NS + "VsValue.FromVector2(" + e + ")";
                case VsKind.Color: return NS + "VsValue.FromColor(" + e + ")";
                case VsKind.Node: return NS + "VsValue.FromNode(" + e + ")";
                case VsKind.Entity: return NS + "VsValue.FromEntity(" + e + ")";
                default: return e;
            }
        }

        private static string FromAny(VsType t, string e)
        {
            if (t.IsList) return "(" + e + ").AsList";
            switch (t.Kind)
            {
                case VsKind.Bool: return "(" + e + ").AsBool";
                case VsKind.Int: return "(" + e + ").AsInt";
                case VsKind.Float: return "(" + e + ").AsFloat";
                case VsKind.String: return "(" + e + ").AsString";
                case VsKind.Vector2: return "(" + e + ").AsVector2";
                case VsKind.Color: return "(" + e + ").AsColor";
                case VsKind.Node: return "(" + e + ").AsNode";
                case VsKind.Entity: return "(" + e + ").AsEntity";
                default: return e;
            }
        }

        /// <summary>State field declarations: (type, name, initializer).</summary>
        private IEnumerable<Tuple<string, string, string?>> StateDecls(VsProgramIR p)
        {
            foreach (var op in p.Instrs.Concat(p.Pures))
            {
                if (op.StateSize == 0) continue;
                string a = "st" + op.StateBase, b = "st" + (op.StateBase + 1);
                switch (op.TypeId)
                {
                    case "event.timer": yield return Tuple.Create("float", a, (string?)null); yield return Tuple.Create("int", b, (string?)null); break;
                    case "flow.gate": yield return Tuple.Create("bool", a, (string?)(op.Prop("startOpen", "true") == "false" ? "false" : "true")); break;
                    case "flow.do_once": case "flow.flip_flop": yield return Tuple.Create("bool", a, (string?)null); break;
                    case "scene.find_node": yield return Tuple.Create(NS + "VsValue", a, (string?)null); yield return Tuple.Create(NS + "VsValue", b, (string?)null); break;
                    case "scene.find_in_group": yield return Tuple.Create(NS + "VsValue", a, (string?)null); break;
                    default: for (int k = 0; k < op.StateSize; k++) yield return Tuple.Create("int", "st" + (op.StateBase + k), (string?)null); break;
                }
            }
        }

        // ------------------------------------------------------------------ functions

        private void EmitFunction(StringBuilder sb, int fi)
        {
            _p = _c.Functions[fi]; _fnIndex = fi; _slotPrefix = "f."; _statePrefix = "f.";
            string frame = "Fn" + fi + "Frame";
            sb.Append("\n    // ---- function ").Append(_p.FunctionName).Append("\n");
            sb.Append("    private struct ").Append(frame).Append("\n    {\n");
            var init = new StringBuilder();
            foreach (var s in _p.Slots)
            {
                if (s.IsConst) continue;
                sb.Append("        public ").Append(TypeName(s.Type)).Append(" s").Append(s.Index).Append(";\n");
                if (NonZeroDefault(s.Type) is string d) init.Append("            s").Append(s.Index).Append(" = ").Append(d).Append(";\n");
            }
            foreach (var decl in StateDecls(_p))
            {
                sb.Append("        public ").Append(decl.Item1).Append(' ').Append(decl.Item2).Append(";\n");
                if (decl.Item3 != null) init.Append("            ").Append(decl.Item2).Append(" = ").Append(decl.Item3).Append(";\n");
            }
            var fn = _c.Document.Functions[fi];
            for (int k = 0; k < fn.Outputs.Count; k++) sb.Append("        public ").Append(TypeName(VsType.Parse(fn.Outputs[k].Type))).Append(" r").Append(k).Append(";\n");
            sb.Append("        public bool Returned;\n");
            sb.Append("        public void Init()\n        {\n").Append(init).Append("        }\n    }\n\n");
            EmitTable(sb, _p, "s_fn" + fi);

            sb.Append("    private void RunFn").Append(fi).Append("(ref ").Append(frame).Append(" f, float delta, ").Append(NS).Append("VsValue arg)\n    {\n")
              .Append("        var t = s_fn").Append(fi).Append(";\n")
              .Append("        global::System.Span<int> rs = stackalloc int[64];\n")
              .Append("        int sp = 0, pc = ").Append(_p.EntryPc).Append(", entry = 0;\n        bool resume = false;\n")
              .Append("        while (true)\n        {\n")
              .Append("            var ctl = new ").Append(NS).Append("VsControl { EntryPin = entry, IsResume = resume, Delta = delta, EventArg = arg };\n")
              .Append("            int pin = ExecFn").Append(fi).Append("(pc, ref ctl, ref f);\n")
              .Append("            if (f.Returned) break;\n")
              .Append("            if (ctl.ReturnRequested) { if (sp >= rs.Length) break; rs[sp++] = pc; }\n")
              .Append("            int target = -1;\n")
              .Append("            if (pin >= 0 && t.ExecOutStart[pc] + pin < t.ExecOutStart[pc + 1]) target = t.ExecOut[t.ExecOutStart[pc] + pin];\n")
              .Append("            if (target >= 0) { pc = target >> 8; entry = target & 0xFF; resume = false; continue; }\n")
              .Append("            if (sp > 0) { pc = rs[--sp]; entry = 0; resume = true; continue; }\n")
              .Append("            break;\n        }\n    }\n\n");

            sb.Append("    private int ExecFn").Append(fi).Append("(int pc, ref ").Append(NS).Append("VsControl ctl, ref ").Append(frame).Append(" f)\n    {\n        switch (pc)\n        {\n");
            foreach (var op in _p.Instrs) EmitCase(sb, op);
            sb.Append("        }\n        return -1;\n    }\n");
        }

        // ------------------------------------------------------------------ instructions

        private void EmitCase(StringBuilder sb, VsOp op)
        {
            sb.Append("            case ").Append(op.Index).Append(": // ").Append(op.NodeId).Append(' ').Append(op.TypeId).Append("\n            {\n");
            foreach (int d in op.Deps) foreach (var line in Pure(_p.Pures[d])) sb.Append("                ").Append(line).Append('\n');
            foreach (var line in Body(op)) sb.Append("                ").Append(line).Append('\n');
            sb.Append("            }\n");
        }

        private string I(VsOp op, int k) => Slot(op.In[k]);
        private string O(VsOp op, int k) => _slotPrefix + "s" + op.Out[k];

        private IEnumerable<string> Pure(VsOp op)
        {
            string ty = op.Prop("type", "float") ?? "float";
            switch (op.TypeId)
            {
                case VsOp.ConvertType: yield return O(op, 0) + " = " + Convert(op.ConvFrom, op.ConvTo, I(op, 0)) + ";"; yield break;
                case "math.add": yield return O(op, 0) + " = " + I(op, 0) + " + " + I(op, 1) + ";"; yield break;
                case "math.sub": yield return O(op, 0) + " = " + I(op, 0) + " - " + I(op, 1) + ";"; yield break;
                case "math.mul": yield return O(op, 0) + " = " + I(op, 0) + " * " + I(op, 1) + ";"; yield break;
                case "math.div": yield return O(op, 0) + " = " + Ops + ".Div(" + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "math.mod": yield return O(op, 0) + " = " + Ops + ".Mod(" + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "math.scale": yield return O(op, 0) + " = " + I(op, 0) + " * " + I(op, 1) + ";"; yield break;
                case "math.compare": yield return O(op, 0) + " = " + Ops + ".Compare(" + BuiltinNodes.OpCode(op.Prop("op", "lt")) + ", " + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "math.min": yield return O(op, 0) + " = global::System.MathF.Min(" + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "math.max": yield return O(op, 0) + " = global::System.MathF.Max(" + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "math.clamp": yield return O(op, 0) + " = " + Ops + ".Clamp(" + I(op, 0) + ", " + I(op, 1) + ", " + I(op, 2) + ");"; yield break;
                case "math.lerp": yield return O(op, 0) + " = " + Ops + ".Lerp(" + I(op, 0) + ", " + I(op, 1) + ", " + I(op, 2) + ");"; yield break;
                case "math.unary": yield return O(op, 0) + " = " + Ops + ".Unary(" + BuiltinNodes.UnaryCode(op.Prop("fn", "abs")) + ", " + I(op, 0) + ");"; yield break;
                case "math.atan2": yield return O(op, 0) + " = global::System.MathF.Atan2(" + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "math.to_int": yield return O(op, 0) + " = (int)" + I(op, 0) + ";"; yield break;
                case "math.random_float": yield return O(op, 0) + " = " + Ops + ".RandomFloat(ref Random, " + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "math.random_int": yield return O(op, 0) + " = " + Ops + ".RandomInt(ref Random, " + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "logic.and": yield return O(op, 0) + " = " + I(op, 0) + " && " + I(op, 1) + ";"; yield break;
                case "logic.or": yield return O(op, 0) + " = " + I(op, 0) + " || " + I(op, 1) + ";"; yield break;
                case "logic.xor": yield return O(op, 0) + " = " + I(op, 0) + " ^ " + I(op, 1) + ";"; yield break;
                case "logic.not": yield return O(op, 0) + " = !" + I(op, 0) + ";"; yield break;
                case "logic.select": yield return O(op, 0) + " = " + I(op, 0) + " ? " + I(op, 1) + " : " + I(op, 2) + ";"; yield break;
                case "vec.make": yield return O(op, 0) + " = new " + V2 + "(" + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "vec.break": yield return O(op, 0) + " = " + I(op, 0) + ".X;"; yield return O(op, 1) + " = " + I(op, 0) + ".Y;"; yield break;
                case "vec.length": yield return O(op, 0) + " = " + I(op, 0) + ".Length();"; yield break;
                case "vec.normalize": yield return O(op, 0) + " = " + Ops + ".Normalize(" + I(op, 0) + ");"; yield break;
                case "vec.distance": yield return O(op, 0) + " = " + V2 + ".Distance(" + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "vec.dot": yield return O(op, 0) + " = " + V2 + ".Dot(" + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "vec.lerp": yield return O(op, 0) + " = " + Ops + ".Lerp(" + I(op, 0) + ", " + I(op, 1) + ", " + I(op, 2) + ");"; yield break;
                case "vec.angle": yield return O(op, 0) + " = " + Ops + ".Angle(" + I(op, 0) + ");"; yield break;
                case "vec.from_angle": yield return O(op, 0) + " = " + Ops + ".FromAngle(" + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "string.concat": yield return O(op, 0) + " = string.Concat(" + I(op, 0) + ", " + I(op, 1) + ");"; yield break;
                case "color.make": yield return O(op, 0) + " = " + Ops + ".MakeColor(" + I(op, 0) + ", " + I(op, 1) + ", " + I(op, 2) + ", " + I(op, 3) + ");"; yield break;
                case "color.lerp": yield return O(op, 0) + " = " + Ops + ".LerpColor(" + I(op, 0) + ", " + I(op, 1) + ", " + I(op, 2) + ");"; yield break;
                case "list.get": yield return O(op, 0) + " = " + I(op, 0) + "?.Get(" + I(op, 1) + ") ?? default(" + NS + "VsValue);"; yield break;
                case "list.count": yield return O(op, 0) + " = " + I(op, 0) + "?.Count ?? 0;"; yield break;
                case "time.total": yield return O(op, 0) + " = (float)ScriptTime;"; yield break;
                case "input.axis": yield return O(op, 0) + " = Input?.Axis(" + Str(op.Prop("negative", "left")!) + ", " + Str(op.Prop("positive", "right")!) + ") ?? 0f;"; yield break;
                case "input.down": yield return O(op, 0) + " = Input?.IsActionDown(" + Str(op.Prop("action", "jump")!) + ") ?? false;"; yield break;
                case "input.mouse": yield return O(op, 0) + " = Input?.MousePosition ?? default(" + V2 + ");"; yield break;
                case "scene.self": yield return O(op, 0) + " = Self;"; yield break;
                case "scene.get_position": yield return O(op, 0) + " = " + Ops + ".GetPosition(" + I(op, 0) + ", " + (op.Prop("space") == "global" ? "true" : "false") + ");"; yield break;
                case "scene.get_rotation": yield return O(op, 0) + " = " + Ops + ".GetRotation(" + I(op, 0) + ");"; yield break;
                case "scene.get_scale": yield return O(op, 0) + " = " + Ops + ".GetScale(" + I(op, 0) + ");"; yield break;
                case "scene.get_visible": yield return O(op, 0) + " = " + Ops + ".GetVisible(" + I(op, 0) + ");"; yield break;
                case "scene.find_node": yield return O(op, 0) + " = " + Ops + ".FindNode(ref " + St(op, 0) + ", ref " + St(op, 1) + ", Self, " + I(op, 0) + ");"; yield break;
                case "scene.find_in_group": yield return O(op, 0) + " = " + Ops + ".FindInGroup(ref " + St(op, 0) + ", Self, " + I(op, 0) + ");"; yield break;
                case "scene.is_valid": yield return O(op, 0) + " = " + Ops + ".IsValid(" + I(op, 0) + ");"; yield break;
                case "var.get": yield return O(op, 0) + " = _v" + op.VariableIndex + ";"; yield break;
            }
            throw new NotSupportedException("No generator template for pure node '" + op.TypeId + "' (" + ty + ").");
        }

        private static string Convert(VsType from, VsType to, string e)
        {
            if (to.IsList) return from.IsList ? e : "(" + e + ").AsList";
            if (to.Kind == VsKind.Any) return ToAny(from, e);
            if (to.Kind == VsKind.String)
            {
                if (from.Kind == VsKind.Any && !from.IsList) return "(" + e + ").AsString";
                return Ops + ".ToStr(" + e + ")";
            }
            if (from.Kind == VsKind.Int && to.Kind == VsKind.Float) return "(float)" + e;
            return FromAny(to, e);
        }

        private IEnumerable<string> Body(VsOp op)
        {
            switch (op.TypeId)
            {
                case "event.ready": case "function.entry": yield return "return 0;"; yield break;
                case "event.update": case "event.fixed_update": yield return O(op, 0) + " = ctl.Delta;"; yield return "return 0;"; yield break;
                case "event.input":
                {
                    string a = Str(op.Prop("action", "jump")!);
                    string m = op.Prop("mode", "pressed") == "released" ? "IsActionReleased" : op.Prop("mode", "pressed") == "down" ? "IsActionDown" : "IsActionPressed";
                    yield return "var __in = Input;";
                    yield return "if (__in == null) return -1;";
                    yield return "return __in." + m + "(" + a + ") ? 0 : -1;";
                    yield break;
                }
                case "event.timer":
                {
                    float interval; VsLiteral.TryParseFloat(op.Prop("interval", "1")!, out interval);
                    bool repeat = op.Prop("repeat", "true") != "false";
                    string acc = St(op, 0), cnt = St(op, 1), iv = F(interval);
                    if (!repeat) yield return "if (" + cnt + " > 0) return -1;";
                    yield return "float __a = " + acc + " + ctl.Delta;";
                    yield return "if (__a < " + iv + ") { " + acc + " = __a; return -1; }";
                    yield return acc + " = " + iv + " > 0 ? __a - " + iv + " : 0;";
                    yield return cnt + " = " + cnt + " + 1;";
                    yield return O(op, 0) + " = " + cnt + ";";
                    yield return "return 0;";
                    yield break;
                }
                case "event.signal": yield return O(op, 0) + " = ctl.EventArg;"; yield return "return 0;"; yield break;
                case "event.body_entered": case "event.body_exited": yield return O(op, 0) + " = ctl.EventArg.AsNode;"; yield return "return 0;"; yield break;
                case "function.return":
                    for (int k = 0; k < op.In.Length; k++) yield return "f.r" + k + " = " + I(op, k) + ";";
                    yield return "f.Returned = true;";
                    yield return "return -1;";
                    yield break;
                case "function.call":
                {
                    int fi = op.FunctionIndex;
                    var callee = _c.Functions[fi];
                    var entry = callee.Instrs[callee.EntryPc];
                    yield return "var __f = new Fn" + fi + "Frame();";
                    yield return "__f.Init();";
                    for (int k = 0; k < entry.Out.Length && k < op.In.Length; k++) yield return "__f.s" + entry.Out[k] + " = " + I(op, k) + ";";
                    yield return "if (EnterFunction())";
                    yield return "{";
                    yield return "    try { RunFn" + fi + "(ref __f, ctl.Delta, ctl.EventArg); } finally { ExitFunction(); }";
                    var outs = new List<string>();
                    for (int k = 0; k < op.Out.Length; k++) outs.Add(O(op, k) + " = __f.r" + k + ";");
                    if (outs.Count > 0) yield return "    if (__f.Returned) { " + string.Join(" ", outs) + " }";
                    yield return "}";
                    yield return "return 0;";
                    yield break;
                }
                case "flow.branch": yield return "return " + I(op, 0) + " ? 0 : 1;"; yield break;
                case "flow.sequence":
                    yield return "int __i = ctl.IsResume ? " + St(op, 0) + " + 1 : 0;";
                    yield return "if (__i >= " + BuiltinNodes.SequenceCount(op.Node!) + ") return -1;";
                    yield return St(op, 0) + " = __i;";
                    yield return "ctl.ReturnHere();";
                    yield return "return __i;";
                    yield break;
                case "flow.for":
                    yield return "int __i = ctl.IsResume ? " + St(op, 0) + " + 1 : " + I(op, 0) + ";";
                    yield return St(op, 0) + " = __i;";
                    yield return "if (__i > " + I(op, 1) + ") return 1;";
                    yield return O(op, 0) + " = __i;";
                    yield return "ctl.ReturnHere();";
                    yield return "return 0;";
                    yield break;
                case "flow.while":
                {
                    float max; VsLiteral.TryParseFloat(op.Prop("max", "10000")!, out max);
                    yield return "int __n = ctl.IsResume ? " + St(op, 0) + " : 0;";
                    yield return "if (!" + I(op, 0) + ") return 1;";
                    yield return "if (++__n > " + (int)max + ") { global::Blitz.Net.Diagnostics.Log.Error(" + Str("While loop '" + op.NodeId + "' exceeded " + (int)max + " iterations; stopped.") + ", \"vscript\"); return 1; }";
                    yield return St(op, 0) + " = __n;";
                    yield return "ctl.ReturnHere();";
                    yield return "return 0;";
                    yield break;
                }
                case "flow.foreach":
                    yield return "int __i = ctl.IsResume ? " + St(op, 0) + " + 1 : 0;";
                    yield return St(op, 0) + " = __i;";
                    yield return "var __l = " + I(op, 0) + ";";
                    yield return "if (__l == null || __i >= __l.Count) return 1;";
                    yield return O(op, 0) + " = __l.Items[__i];";
                    yield return O(op, 1) + " = __i;";
                    yield return "ctl.ReturnHere();";
                    yield return "return 0;";
                    yield break;
                case "flow.gate":
                {
                    string s = St(op, 0);
                    yield return "switch (ctl.EntryPin) { case 0: return " + s + " ? 0 : -1; case 1: " + s + " = true; return -1; case 2: " + s + " = false; return -1; default: " + s + " = !" + s + "; return -1; }";
                    yield break;
                }
                case "flow.do_once":
                {
                    string s = St(op, 0);
                    yield return "if (ctl.EntryPin == 1) { " + s + " = false; return -1; }";
                    yield return "if (" + s + ") return -1;";
                    yield return s + " = true;";
                    yield return "return 0;";
                    yield break;
                }
                case "flow.flip_flop":
                {
                    string s = St(op, 0);
                    yield return "bool __b = " + s + ";";
                    yield return s + " = !__b;";
                    yield return O(op, 0) + " = !__b;";
                    yield return "return __b ? 1 : 0;";
                    yield break;
                }
                case "flow.delay": yield return "if (ctl.IsResume) return 0;"; yield return "ctl.WaitSeconds(" + I(op, 0) + ");"; yield return "return -1;"; yield break;
                case "flow.wait_frames": yield return "if (ctl.IsResume) return 0;"; yield return "ctl.WaitFrames(" + I(op, 0) + ");"; yield return "return -1;"; yield break;
                case "flow.switch_int":
                {
                    var cases = BuiltinNodes.Cases(op.Node!, "0,1,2");
                    yield return "int __v = " + I(op, 0) + ";";
                    for (int k = 0; k < cases.Length; k++)
                    {
                        int v; if (!int.TryParse(cases[k], NumberStyles.Integer, CultureInfo.InvariantCulture, out v)) v = 0;
                        yield return "if (__v == " + v + ") return " + k + ";";
                    }
                    yield return "return " + cases.Length + ";";
                    yield break;
                }
                case "flow.switch_string":
                {
                    var cases = BuiltinNodes.Cases(op.Node!, "a,b");
                    yield return "string __v = " + I(op, 0) + ";";
                    for (int k = 0; k < cases.Length; k++) yield return "if (string.Equals(" + Str(cases[k]) + ", __v, global::System.StringComparison.Ordinal)) return " + k + ";";
                    yield return "return " + cases.Length + ";";
                    yield break;
                }
                case "list.add": yield return I(op, 0) + "?.Add(" + I(op, 1) + ");"; yield return "return 0;"; yield break;
                case "list.clear": yield return I(op, 0) + "?.Items.Clear();"; yield return "return 0;"; yield break;
                case "scene.set_position": yield return Ops + ".SetPosition(" + I(op, 0) + ", " + I(op, 1) + ", " + (op.Prop("space") == "global" ? "true" : "false") + ");"; yield return "return 0;"; yield break;
                case "scene.set_rotation": yield return Ops + ".SetRotation(" + I(op, 0) + ", " + I(op, 1) + ");"; yield return "return 0;"; yield break;
                case "scene.set_scale": yield return Ops + ".SetScale(" + I(op, 0) + ", " + I(op, 1) + ");"; yield return "return 0;"; yield break;
                case "scene.set_visible": yield return Ops + ".SetVisible(" + I(op, 0) + ", " + I(op, 1) + ");"; yield return "return 0;"; yield break;
                case "scene.move": yield return Ops + ".Move(" + I(op, 0) + ", " + I(op, 1) + ");"; yield return "return 0;"; yield break;
                case "scene.look_at": yield return Ops + ".LookAt(" + I(op, 0) + ", " + I(op, 1) + ");"; yield return "return 0;"; yield break;
                case "scene.spawn": yield return O(op, 0) + " = " + Ops + ".Spawn(this, " + I(op, 0) + ", " + I(op, 1) + ", " + I(op, 2) + ", " + I(op, 3) + ");"; yield return "return 0;"; yield break;
                case "scene.queue_free": yield return Ops + ".QueueFree(" + I(op, 0) + ");"; yield return "return 0;"; yield break;
                case "scene.play_animation": yield return Ops + ".PlayAnimation(" + I(op, 0) + ", " + I(op, 1) + ");"; yield return "return 0;"; yield break;
                case "scene.play_sound": yield return Ops + ".PlaySound(this, " + I(op, 0) + ", " + I(op, 1) + ");"; yield return "return 0;"; yield break;
                case "scene.emit_signal": yield return Ops + ".EmitSignal(" + I(op, 0) + ", " + I(op, 1) + ", " + I(op, 2) + ");"; yield return "return 0;"; yield break;
                case "scene.broadcast": yield return Ops + ".Broadcast(this, " + I(op, 0) + ", " + I(op, 1) + ", " + I(op, 2) + ");"; yield return "return 0;"; yield break;
                case "debug.print": yield return Ops + ".Print(this, (" + I(op, 0) + ").AsString);"; yield return "return 0;"; yield break;
                case "var.set":
                    yield return "var __v = " + I(op, 0) + ";";
                    yield return "_v" + op.VariableIndex + " = __v;";
                    yield return O(op, 0) + " = __v;";
                    yield return "return 0;";
                    yield break;
            }
            throw new NotSupportedException("No generator template for node '" + op.TypeId + "'.");
        }
    }
}

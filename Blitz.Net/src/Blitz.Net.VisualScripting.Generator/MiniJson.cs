using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Blitz.Net.VisualScripting.Generator
{
    /// <summary>A small JSON reader (the generator cannot depend on System.Text.Json) that maps a .bvs.json file to <see cref="VsDocument"/>.</summary>
    internal static class MiniJson
    {
        public static object? Parse(string text)
        {
            int i = 0;
            var v = Value(text, ref i);
            Ws(text, ref i);
            if (i < text.Length) throw new FormatException("Unexpected text after JSON value at " + i + ".");
            return v;
        }

        private static void Ws(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '﻿') { i++; continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal); i = e < 0 ? s.Length : e + 2; continue; }
                break;
            }
        }

        private static object? Value(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("Unexpected end of JSON.");
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object?>();
                i++;
                while (true)
                {
                    Ws(s, ref i);
                    if (s[i] == '}') { i++; return d; }
                    var key = Str(s, ref i);
                    Ws(s, ref i);
                    if (s[i] != ':') throw new FormatException("Expected ':' at " + i + ".");
                    i++;
                    d[key] = Value(s, ref i);
                    Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == '}') { i++; return d; }
                    throw new FormatException("Expected ',' or '}' at " + i + ".");
                }
            }
            if (c == '[')
            {
                var l = new List<object?>();
                i++;
                while (true)
                {
                    Ws(s, ref i);
                    if (s[i] == ']') { i++; return l; }
                    l.Add(Value(s, ref i));
                    Ws(s, ref i);
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == ']') { i++; return l; }
                    throw new FormatException("Expected ',' or ']' at " + i + ".");
                }
            }
            if (c == '"') return Str(s, ref i);
            if (Lit(s, ref i, "true")) return true;
            if (Lit(s, ref i, "false")) return false;
            if (Lit(s, ref i, "null")) return null;
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (start == i) throw new FormatException("Unexpected character '" + c + "' at " + i + ".");
            return new JsonNumber(s.Substring(start, i - start));
        }

        private static bool Lit(string s, ref int i, string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) return false;
            i += word.Length;
            return true;
        }

        private static string Str(string s, ref int i)
        {
            if (s[i] != '"') throw new FormatException("Expected a string at " + i + ".");
            i++;
            var sb = new StringBuilder();
            while (true)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u': sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); i += 4; break;
                    default: sb.Append(e); break;
                }
            }
        }

        internal sealed class JsonNumber
        {
            public JsonNumber(string raw) { Raw = raw; }
            public string Raw { get; }
            public override string ToString() => Raw;
        }

        // ------------------------------------------------------------------ mapping

        public static VsDocument ToDocument(object? root)
        {
            var o = root as Dictionary<string, object?> ?? throw new FormatException("The root must be an object.");
            var d = new VsDocument
            {
                Name = S(o, "name") ?? "Script",
                ClassName = S(o, "className"),
                Namespace = S(o, "namespace"),
                Seed = (int)N(o, "seed", 1),
            };
            foreach (var v in Arr(o, "variables"))
                d.Variables.Add(new VsVariableDef { Name = S(v, "name") ?? "", Type = S(v, "type") ?? "float", Value = S(v, "value") });
            if (Obj(o, "graph") is Dictionary<string, object?> g) d.Graph = Graph(g);
            foreach (var f in Arr(o, "functions"))
            {
                var fn = new VsFunctionDef { Name = S(f, "name") ?? "", Description = S(f, "description") };
                foreach (var p in Arr(f, "inputs")) fn.Inputs.Add(new VsParamDef { Name = S(p, "name") ?? "", Type = S(p, "type") ?? "float" });
                foreach (var p in Arr(f, "outputs")) fn.Outputs.Add(new VsParamDef { Name = S(p, "name") ?? "", Type = S(p, "type") ?? "float" });
                if (Obj(f, "graph") is Dictionary<string, object?> fg) fn.Graph = Graph(fg);
                d.Functions.Add(fn);
            }
            return d;
        }

        private static VsGraphDef Graph(Dictionary<string, object?> g)
        {
            var r = new VsGraphDef();
            foreach (var n in Arr(g, "nodes"))
                r.Nodes.Add(new VsNodeDef { Id = S(n, "id") ?? "", Type = S(n, "type") ?? "", X = (float)N(n, "x", 0), Y = (float)N(n, "y", 0), Props = Map(n, "props"), Inputs = Map(n, "inputs") });
            foreach (var l in Arr(g, "links"))
                r.Links.Add(new VsLinkDef { From = S(l, "from") ?? "", FromPin = S(l, "fromPin") ?? "", To = S(l, "to") ?? "", ToPin = S(l, "toPin") ?? "" });
            return r;
        }

        private static object? Obj(Dictionary<string, object?> o, string k) { object? v; return o.TryGetValue(k, out v) ? v : null; }

        private static string? S(Dictionary<string, object?> o, string k)
        {
            var v = Obj(o, k);
            if (v == null) return null;
            if (v is bool b) return b ? "true" : "false";
            return v.ToString();
        }

        private static double N(Dictionary<string, object?> o, string k, double fallback)
        {
            var v = Obj(o, k);
            double d;
            return v != null && double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : fallback;
        }

        private static IEnumerable<Dictionary<string, object?>> Arr(Dictionary<string, object?> o, string k)
        {
            if (Obj(o, k) is List<object?> l)
                foreach (var x in l) if (x is Dictionary<string, object?> d) yield return d;
        }

        private static Dictionary<string, string>? Map(Dictionary<string, object?> o, string k)
        {
            if (!(Obj(o, k) is Dictionary<string, object?> d)) return null;
            var r = new Dictionary<string, string>();
            foreach (var kv in d) r[kv.Key] = kv.Value is bool b ? (b ? "true" : "false") : kv.Value?.ToString() ?? "";
            return r;
        }
    }
}

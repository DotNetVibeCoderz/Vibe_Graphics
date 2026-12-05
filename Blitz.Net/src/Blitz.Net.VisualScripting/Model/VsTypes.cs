// Shared source (runtime + generator): netstandard2.0-safe.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Blitz.Net.VisualScripting
{
    /// <summary>Value kinds a pin or variable can carry. <see cref="Exec"/> marks flow pins.</summary>
    public enum VsKind : byte
    {
        /// <summary>No type (invalid).</summary>
        None,
        /// <summary>Execution flow.</summary>
        Exec,
        /// <summary>Boolean.</summary>
        Bool,
        /// <summary>32-bit integer.</summary>
        Int,
        /// <summary>32-bit float.</summary>
        Float,
        /// <summary>String.</summary>
        String,
        /// <summary>System.Numerics.Vector2.</summary>
        Vector2,
        /// <summary>Blitz.Net Color (RGBA8).</summary>
        Color,
        /// <summary>Scene node reference.</summary>
        Node,
        /// <summary>ECS entity handle.</summary>
        Entity,
        /// <summary>Any value (dynamically typed).</summary>
        Any,
    }

    /// <summary>A pin or variable type: a <see cref="VsKind"/>, optionally a list of it.</summary>
    public readonly struct VsType : IEquatable<VsType>
    {
        /// <summary>Element kind.</summary>
        public readonly VsKind Kind;
        /// <summary>True for list&lt;Kind&gt;.</summary>
        public readonly bool IsList;

        /// <summary>Creates a type.</summary>
        public VsType(VsKind kind, bool isList = false) { Kind = kind; IsList = isList; }

        /// <summary>Flow type.</summary>
        public static readonly VsType Exec = new VsType(VsKind.Exec);
        /// <summary>bool.</summary>
        public static readonly VsType Bool = new VsType(VsKind.Bool);
        /// <summary>int.</summary>
        public static readonly VsType Int = new VsType(VsKind.Int);
        /// <summary>float.</summary>
        public static readonly VsType Float = new VsType(VsKind.Float);
        /// <summary>string.</summary>
        public static readonly VsType String = new VsType(VsKind.String);
        /// <summary>vector2.</summary>
        public static readonly VsType Vector2 = new VsType(VsKind.Vector2);
        /// <summary>color.</summary>
        public static readonly VsType Color = new VsType(VsKind.Color);
        /// <summary>node.</summary>
        public static readonly VsType Node = new VsType(VsKind.Node);
        /// <summary>entity.</summary>
        public static readonly VsType Entity = new VsType(VsKind.Entity);
        /// <summary>any.</summary>
        public static readonly VsType Any = new VsType(VsKind.Any);
        /// <summary>list&lt;any&gt;.</summary>
        public static readonly VsType ListAny = new VsType(VsKind.Any, true);

        /// <summary>True for exec pins.</summary>
        public bool IsExec => Kind == VsKind.Exec && !IsList;
        /// <summary>True when valid.</summary>
        public bool IsValid => Kind != VsKind.None;

        /// <summary>Element type of a list.</summary>
        public VsType Element => new VsType(Kind);

        /// <summary>Lowercase name used in files: <c>float</c>, <c>list&lt;vector2&gt;</c>.</summary>
        public override string ToString() => IsList ? "list<" + KindName(Kind) + ">" : KindName(Kind);

        /// <summary>Lowercase kind name.</summary>
        public static string KindName(VsKind k)
        {
            switch (k)
            {
                case VsKind.Exec: return "exec";
                case VsKind.Bool: return "bool";
                case VsKind.Int: return "int";
                case VsKind.Float: return "float";
                case VsKind.String: return "string";
                case VsKind.Vector2: return "vector2";
                case VsKind.Color: return "color";
                case VsKind.Node: return "node";
                case VsKind.Entity: return "entity";
                case VsKind.Any: return "any";
                default: return "none";
            }
        }

        /// <summary>Parses a type name (case-insensitive); returns false for unknown names.</summary>
        public static bool TryParse(string? text, out VsType type)
        {
            type = default(VsType);
            if (text == null) return false;
            string s = text.Trim().ToLowerInvariant();
            bool list = false;
            if (s.StartsWith("list<", StringComparison.Ordinal) && s.EndsWith(">", StringComparison.Ordinal))
            {
                list = true;
                s = s.Substring(5, s.Length - 6).Trim();
            }
            VsKind k;
            switch (s)
            {
                case "exec": k = VsKind.Exec; break;
                case "bool": case "boolean": k = VsKind.Bool; break;
                case "int": case "integer": k = VsKind.Int; break;
                case "float": case "number": k = VsKind.Float; break;
                case "string": k = VsKind.String; break;
                case "vector2": case "vec2": k = VsKind.Vector2; break;
                case "color": k = VsKind.Color; break;
                case "node": k = VsKind.Node; break;
                case "entity": k = VsKind.Entity; break;
                case "any": k = VsKind.Any; break;
                default: return false;
            }
            if (list && k == VsKind.Exec) return false;
            type = new VsType(k, list);
            return true;
        }

        /// <summary>Parses a type name; unknown names give an invalid type.</summary>
        public static VsType Parse(string? text) { VsType t; return TryParse(text, out t) ? t : default(VsType); }

        /// <inheritdoc/>
        public bool Equals(VsType other) => Kind == other.Kind && IsList == other.IsList;
        /// <inheritdoc/>
        public override bool Equals(object? obj) => obj is VsType t && Equals(t);
        /// <inheritdoc/>
        public override int GetHashCode() => (int)Kind * 2 + (IsList ? 1 : 0);
        /// <summary>Equality.</summary>
        public static bool operator ==(VsType a, VsType b) => a.Equals(b);
        /// <summary>Inequality.</summary>
        public static bool operator !=(VsType a, VsType b) => !a.Equals(b);
    }

    /// <summary>How a value of one type reaches a pin of another.</summary>
    public enum VsConversion : byte
    {
        /// <summary>Not allowed: a validation error.</summary>
        None,
        /// <summary>Same type.</summary>
        Identity,
        /// <summary>Implicit, lossless or formatting conversion (int → float, anything → string, anything → any).</summary>
        Implicit,
        /// <summary>Implicit but checked at run time (any → T, list&lt;any&gt; → list&lt;T&gt;); a mismatch yields the default value.</summary>
        Dynamic,
    }

    /// <summary>The implicit conversion rules shared by the validator, the interpreter and the generator.</summary>
    public static class VsConversions
    {
        /// <summary>Classifies a link from <paramref name="from"/> to <paramref name="to"/>.</summary>
        public static VsConversion Classify(VsType from, VsType to)
        {
            if (from.IsExec || to.IsExec) return from.IsExec && to.IsExec ? VsConversion.Identity : VsConversion.None;
            if (from == to) return VsConversion.Identity;
            if (from.IsList || to.IsList)
            {
                if (from.IsList && to.IsList)
                {
                    // Lists are reference objects: list<T> is usable as list<any>; list<any> as list<T> is checked per item.
                    if (to.Kind == VsKind.Any) return VsConversion.Identity;
                    if (from.Kind == VsKind.Any) return VsConversion.Dynamic;
                    return VsConversion.None;
                }
                if (to.Kind == VsKind.Any && !to.IsList) return VsConversion.Implicit;      // list → any
                if (to.Kind == VsKind.String && !to.IsList) return VsConversion.Implicit;   // list → string (formatting)
                if (from.Kind == VsKind.Any && !from.IsList && to.IsList) return VsConversion.Dynamic; // any → list
                return VsConversion.None;
            }
            if (to.Kind == VsKind.Any) return VsConversion.Implicit;
            if (from.Kind == VsKind.Any) return VsConversion.Dynamic;
            if (from.Kind == VsKind.Int && to.Kind == VsKind.Float) return VsConversion.Implicit;
            if (to.Kind == VsKind.String) return VsConversion.Implicit;
            return VsConversion.None;
        }

        /// <summary>Human-readable hint for the editor, for example "int → float".</summary>
        public static string Hint(VsType from, VsType to) => from + " → " + to;
    }

    /// <summary>
    /// Invariant literal syntax shared by files, the interpreter and the generator:
    /// bool <c>true</c>/<c>false</c>; int <c>42</c>; float <c>1.5</c>; vector2 <c>3,4</c>; color <c>#RRGGBB</c> or
    /// <c>#RRGGBBAA</c>; string as-is; node: a path relative to the script's self node; lists: items separated by <c>;</c>.
    /// </summary>
    public static class VsLiteral
    {
        /// <summary>Parses a bool literal.</summary>
        public static bool TryParseBool(string s, out bool v)
        {
            string t = s.Trim();
            if (string.Equals(t, "true", StringComparison.OrdinalIgnoreCase) || t == "1") { v = true; return true; }
            if (string.Equals(t, "false", StringComparison.OrdinalIgnoreCase) || t == "0" || t.Length == 0) { v = false; return true; }
            v = false;
            return false;
        }

        /// <summary>Parses an int literal.</summary>
        public static bool TryParseInt(string s, out int v) =>
            int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) || (s.Trim().Length == 0 && (v = 0) == 0);

        /// <summary>Parses a float literal.</summary>
        public static bool TryParseFloat(string s, out float v) =>
            float.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || (s.Trim().Length == 0 && (v = 0) == 0);

        /// <summary>Parses <c>x,y</c> (brackets and parentheses are ignored).</summary>
        public static bool TryParseVector2(string s, out float x, out float y)
        {
            x = 0; y = 0;
            string t = s.Trim().Trim('(', ')', '[', ']');
            if (t.Length == 0) return true;
            var parts = t.Split(',');
            if (parts.Length != 2) return false;
            return TryParseFloat(parts[0], out x) && TryParseFloat(parts[1], out y);
        }

        /// <summary>Parses <c>#RGB</c>, <c>#RRGGBB</c> or <c>#RRGGBBAA</c> into the engine's packed layout (R | G&lt;&lt;8 | B&lt;&lt;16 | A&lt;&lt;24).</summary>
        public static bool TryParseColor(string s, out uint packed)
        {
            packed = 0xFFFFFFFFu;
            string t = s.Trim().TrimStart('#');
            if (t.Length == 0) return true;
            uint r, g, b, a = 255;
            if (t.Length == 3)
            {
                if (!Hex(t.Substring(0, 1), out r) || !Hex(t.Substring(1, 1), out g) || !Hex(t.Substring(2, 1), out b)) return false;
                r *= 17; g *= 17; b *= 17;
            }
            else if (t.Length == 6 || t.Length == 8)
            {
                if (!Hex(t.Substring(0, 2), out r) || !Hex(t.Substring(2, 2), out g) || !Hex(t.Substring(4, 2), out b)) return false;
                if (t.Length == 8 && !Hex(t.Substring(6, 2), out a)) return false;
            }
            else return false;
            packed = r | g << 8 | b << 16 | a << 24;
            return true;
        }

        private static bool Hex(string s, out uint v) => uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);

        /// <summary>Splits a list literal into item literals.</summary>
        public static List<string> SplitList(string? s)
        {
            var list = new List<string>();
            if (s == null) return list;
            string t = s.Trim();
            if (t.Length == 0) return list;
            foreach (var part in t.Split(';')) list.Add(part.Trim());
            return list;
        }

        /// <summary>Checks that <paramref name="literal"/> is valid for <paramref name="type"/>.</summary>
        public static bool IsValid(string literal, VsType type)
        {
            if (type.IsList)
            {
                foreach (var item in SplitList(literal)) if (!IsValid(item, type.Element)) return false;
                return true;
            }
            bool b; int i; float f, y; uint c;
            switch (type.Kind)
            {
                case VsKind.Bool: return TryParseBool(literal, out b);
                case VsKind.Int: return TryParseInt(literal, out i);
                case VsKind.Float: return TryParseFloat(literal, out f);
                case VsKind.Vector2: return TryParseVector2(literal, out f, out y);
                case VsKind.Color: return TryParseColor(literal, out c);
                case VsKind.Entity: return literal.Trim().Length == 0 || literal.Trim() == "null";
                case VsKind.String: case VsKind.Node: case VsKind.Any: return true;
                default: return false;
            }
        }

        /// <summary>Special literal: the script's self node.</summary>
        public const string Self = "$self";
        /// <summary>Special literal: the parent of the script's self node.</summary>
        public const string Parent = "$parent";
    }
}

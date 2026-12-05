using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Blitz.Net.Ecs;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.VisualScripting;

/// <summary>
/// A dynamically typed value without boxing: numbers, vectors, colors and entities live in two inline fields, and
/// strings, nodes and lists in one reference field. The interpreter's frames are arrays of these.
/// </summary>
public readonly struct VsValue : IEquatable<VsValue>
{
    private readonly object? _ref;
    private readonly long _bits;
    private readonly float _y;

    /// <summary>The kind of value held (<see cref="VsKind.None"/> for the empty value).</summary>
    public readonly VsKind Kind;
    /// <summary>True when the value is a list.</summary>
    public bool IsList => _ref is VsList;

    private VsValue(VsKind kind, long bits, float y, object? r) { Kind = kind; _bits = bits; _y = y; _ref = r; }

    /// <summary>Empty value.</summary>
    public static readonly VsValue Empty = default;

    /// <summary>bool.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static VsValue FromBool(bool v) => new(VsKind.Bool, v ? 1 : 0, 0, null);
    /// <summary>int.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static VsValue FromInt(int v) => new(VsKind.Int, v, 0, null);
    /// <summary>float.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static VsValue FromFloat(float v) => new(VsKind.Float, 0, v, null);
    /// <summary>Vector2.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static VsValue FromVector2(Vector2 v) => new(VsKind.Vector2, BitConverter.SingleToInt32Bits(v.X), v.Y, null);
    /// <summary>Color.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static VsValue FromColor(Color c) => new(VsKind.Color, c.Packed, 0, null);
    /// <summary>Entity.</summary>
    public static VsValue FromEntity(Entity e) => new(VsKind.Entity, (long)(uint)e.Id | (long)e.Version << 32, 0, null);
    /// <summary>string (null becomes "").</summary>
    public static VsValue FromString(string? s) => new(VsKind.String, 0, 0, s ?? "");
    /// <summary>Node (may be null).</summary>
    public static VsValue FromNode(Node? n) => new(VsKind.Node, 0, 0, n);
    /// <summary>List.</summary>
    public static VsValue FromList(VsList? l) => new(VsKind.Any, 0, 0, l);

    /// <summary>As bool (numbers: non-zero; references: non-null).</summary>
    public bool AsBool => Kind switch
    {
        VsKind.Bool or VsKind.Int => _bits != 0,
        VsKind.Float => _y != 0,
        VsKind.String => _ref is string { Length: > 0 } s && !string.Equals(s, "false", StringComparison.OrdinalIgnoreCase),
        VsKind.Node => _ref is Node,
        _ => _ref != null,
    };

    /// <summary>As int (floats truncate).</summary>
    public int AsInt => Kind switch
    {
        VsKind.Int or VsKind.Bool => (int)_bits,
        VsKind.Float => (int)_y,
        VsKind.String => int.TryParse((string)_ref!, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : 0,
        _ => 0,
    };

    /// <summary>As float.</summary>
    public float AsFloat => Kind switch
    {
        VsKind.Float => _y,
        VsKind.Int or VsKind.Bool => _bits,
        VsKind.String => float.TryParse((string)_ref!, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0,
        _ => 0,
    };

    /// <summary>As Vector2.</summary>
    public Vector2 AsVector2 => Kind == VsKind.Vector2 ? new Vector2(BitConverter.Int32BitsToSingle((int)_bits), _y) : default;
    /// <summary>As Color (white for non-colors).</summary>
    public Color AsColor => Kind == VsKind.Color ? new Color((uint)_bits) : Color.White;
    /// <summary>As Entity.</summary>
    public Entity AsEntity => Kind == VsKind.Entity ? new Entity((int)(uint)_bits, (int)(_bits >> 32)) : Entity.Null;
    /// <summary>As node (null for non-nodes).</summary>
    public Node? AsNode => _ref as Node;
    /// <summary>As list (null for non-lists).</summary>
    public VsList? AsList => _ref as VsList;
    /// <summary>As string (formats non-strings; allocates for them).</summary>
    public string AsString => _ref is string s ? s : VsOps.Format(this);

    /// <summary>The raw reference field (string, node or list).</summary>
    public object? Reference => _ref;

    /// <inheritdoc/>
    public bool Equals(VsValue o) => Kind == o.Kind && _bits == o._bits && _y.Equals(o._y) && Equals(_ref, o._ref);
    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is VsValue v && Equals(v);
    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Kind, _bits, _y, _ref);
    /// <inheritdoc/>
    public override string ToString() => VsOps.Format(this);

    /// <summary>The default value of a type.</summary>
    public static VsValue DefaultOf(VsType t)
    {
        if (t.IsList) return FromList(new VsList(t.Kind));
        return t.Kind switch
        {
            VsKind.Bool => FromBool(false),
            VsKind.Int => FromInt(0),
            VsKind.Float => FromFloat(0),
            VsKind.String => FromString(""),
            VsKind.Vector2 => FromVector2(default),
            VsKind.Color => FromColor(Color.White),
            VsKind.Node => FromNode(null),
            VsKind.Entity => FromEntity(Entity.Null),
            _ => Empty,
        };
    }

    /// <summary>Parses an invariant literal of type <paramref name="t"/>. Node literals give a null node (paths are resolved by the script).</summary>
    public static VsValue Parse(string? literal, VsType t)
    {
        if (t.IsList) return FromList(VsList.Parse(literal, t.Kind));
        if (literal == null) return DefaultOf(t);
        switch (t.Kind)
        {
            case VsKind.Bool: VsLiteral.TryParseBool(literal, out var b); return FromBool(b);
            case VsKind.Int: VsLiteral.TryParseInt(literal, out var i); return FromInt(i);
            case VsKind.Float: VsLiteral.TryParseFloat(literal, out var f); return FromFloat(f);
            case VsKind.Vector2: VsLiteral.TryParseVector2(literal, out var x, out var y); return FromVector2(new Vector2(x, y));
            case VsKind.Color: VsLiteral.TryParseColor(literal, out var c); return FromColor(new Color(c));
            case VsKind.String: return FromString(literal);
            case VsKind.Any: return literal.Length == 0 ? Empty : FromString(literal);
            default: return DefaultOf(t);
        }
    }
}

/// <summary>A mutable list value. Typed by element kind; items are <see cref="VsValue"/>s.</summary>
public sealed class VsList
{
    /// <summary>Creates an empty list.</summary>
    public VsList(VsKind elementKind = VsKind.Any, int capacity = 4) { ElementKind = elementKind; Items = new List<VsValue>(capacity); }

    /// <summary>Element kind.</summary>
    public VsKind ElementKind { get; }
    /// <summary>The items.</summary>
    public List<VsValue> Items { get; }
    /// <summary>Count.</summary>
    public int Count => Items.Count;

    /// <summary>Item at <paramref name="index"/>, or the empty value when out of range.</summary>
    public VsValue Get(int index) => (uint)index < (uint)Items.Count ? Items[index] : VsValue.Empty;

    /// <summary>Appends.</summary>
    public void Add(VsValue v) => Items.Add(v);

    /// <summary>Parses a <c>;</c>-separated list literal.</summary>
    public static VsList Parse(string? literal, VsKind kind)
    {
        var list = new VsList(kind);
        foreach (var item in VsLiteral.SplitList(literal)) list.Add(VsValue.Parse(item, new VsType(kind)));
        return list;
    }

    /// <inheritdoc/>
    public override string ToString() => "[" + string.Join(", ", Items.Select(VsOps.Format)) + "]";
}

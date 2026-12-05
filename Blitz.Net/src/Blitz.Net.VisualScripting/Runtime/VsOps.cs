using System.Globalization;
using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Diagnostics;
using Blitz.Net.Ecs;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.VisualScripting;

/// <summary>
/// The semantics of the built-in nodes, shared by the interpreter and by source-generated scripts so both produce
/// identical results. Public because generated code calls it; not meant as a general-purpose API.
/// </summary>
public static class VsOps
{
    // ------------------------------------------------------------------ formatting / conversion

    /// <summary>Formats any value (invariant culture).</summary>
    public static string Format(VsValue v)
    {
        if (v.Reference is VsList l) return l.ToString();
        return v.Kind switch
        {
            VsKind.Bool => ToStr(v.AsBool),
            VsKind.Int => ToStr(v.AsInt),
            VsKind.Float => ToStr(v.AsFloat),
            VsKind.Vector2 => ToStr(v.AsVector2),
            VsKind.Color => ToStr(v.AsColor),
            VsKind.Entity => ToStr(v.AsEntity),
            VsKind.Node => ToStr(v.AsNode),
            VsKind.String => (string)v.Reference!,
            _ => "",
        };
    }

    /// <summary>bool → string.</summary>
    public static string ToStr(bool b) => b ? "true" : "false";
    /// <summary>int → string.</summary>
    public static string ToStr(int i) => i.ToString(CultureInfo.InvariantCulture);
    /// <summary>float → string (up to 4 decimals).</summary>
    public static string ToStr(float f) => f.ToString("0.####", CultureInfo.InvariantCulture);
    /// <summary>Vector2 → string.</summary>
    public static string ToStr(Vector2 v) => "(" + ToStr(v.X) + ", " + ToStr(v.Y) + ")";
    /// <summary>Color → string.</summary>
    public static string ToStr(Color c) => c.ToString();
    /// <summary>Entity → string.</summary>
    public static string ToStr(Entity e) => e.ToString();
    /// <summary>Node → its name, or "null".</summary>
    public static string ToStr(Node? n) => n?.Name ?? "null";
    /// <summary>List → string.</summary>
    public static string ToStr(VsList? l) => l?.ToString() ?? "";
    /// <summary>string → string.</summary>
    public static string ToStr(string? s) => s ?? "";
    /// <summary>any → string.</summary>
    public static string ToStr(VsValue v) => Format(v);

    // ------------------------------------------------------------------ math

    /// <summary>Float division; 0 when dividing by 0.</summary>
    public static float Div(float a, float b) => b == 0 ? 0 : a / b;
    /// <summary>Int division; 0 when dividing by 0.</summary>
    public static int Div(int a, int b) => b == 0 ? 0 : a / b;
    /// <summary>Component-wise vector division; 0 where the divisor is 0.</summary>
    public static Vector2 Div(Vector2 a, Vector2 b) => new(Div(a.X, b.X), Div(a.Y, b.Y));
    /// <summary>Float modulo (result has the divisor's sign); 0 for b = 0.</summary>
    public static float Mod(float a, float b) { if (b == 0) return 0; float r = a % b; return r != 0 && (r < 0) != (b < 0) ? r + b : r; }
    /// <summary>Int modulo (result has the divisor's sign); 0 for b = 0.</summary>
    public static int Mod(int a, int b) { if (b == 0) return 0; int r = a % b; return r != 0 && (r < 0) != (b < 0) ? r + b : r; }

    /// <summary>Compare by operator code (see <see cref="BuiltinNodes.OpCode"/>).</summary>
    public static bool Compare(int op, float a, float b) => op switch { 0 => a < b, 1 => a <= b, 2 => a > b, 3 => a >= b, 4 => a == b, _ => a != b };
    /// <summary>Compare ints.</summary>
    public static bool Compare(int op, int a, int b) => op switch { 0 => a < b, 1 => a <= b, 2 => a > b, 3 => a >= b, 4 => a == b, _ => a != b };
    /// <summary>Compare strings (ordinal).</summary>
    public static bool Compare(int op, string? a, string? b)
    {
        int c = string.CompareOrdinal(a, b);
        return op switch { 0 => c < 0, 1 => c <= 0, 2 => c > 0, 3 => c >= 0, 4 => c == 0, _ => c != 0 };
    }
    /// <summary>Compare bools (false &lt; true).</summary>
    public static bool Compare(int op, bool a, bool b) => Compare(op, a ? 1 : 0, b ? 1 : 0);

    /// <summary>Unary function by code (see <see cref="BuiltinNodes.UnaryCode"/>).</summary>
    public static float Unary(int fn, float x) => fn switch
    {
        1 => MathF.Sin(x),
        2 => MathF.Cos(x),
        3 => x <= 0 ? 0 : MathF.Sqrt(x),
        4 => MathF.Floor(x),
        5 => MathF.Ceiling(x),
        6 => MathF.Round(x),
        7 => MathF.Sign(x),
        8 => -x,
        _ => MathF.Abs(x),
    };

    /// <summary>Clamp that tolerates min &gt; max (returns min).</summary>
    public static float Clamp(float v, float min, float max) => v < min ? min : v > max ? max : v;
    /// <summary>Linear interpolation.</summary>
    public static float Lerp(float a, float b, float t) => a + (b - a) * t;
    /// <summary>Linear interpolation of vectors.</summary>
    public static Vector2 Lerp(Vector2 a, Vector2 b, float t) => a + (b - a) * t;
    /// <summary>Unit vector, or zero.</summary>
    public static Vector2 Normalize(Vector2 v) { float l = v.Length(); return l > 1e-6f ? v / l : Vector2.Zero; }
    /// <summary>Angle in radians.</summary>
    public static float Angle(Vector2 v) => MathF.Atan2(v.Y, v.X);
    /// <summary>Vector from angle and length.</summary>
    public static Vector2 FromAngle(float a, float len) => new(MathF.Cos(a) * len, MathF.Sin(a) * len);
    /// <summary>Color from 0..1 components (clamped).</summary>
    public static Color MakeColor(float r, float g, float b, float a) => new(Clamp(r, 0, 1), Clamp(g, 0, 1), Clamp(b, 0, 1), Clamp(a, 0, 1));
    /// <summary>Color interpolation (per channel).</summary>
    public static Color LerpColor(Color a, Color b, float t)
    {
        t = Clamp(t, 0, 1);
        return new Color((int)MathF.Round(Lerp(a.R, b.R, t)), (int)MathF.Round(Lerp(a.G, b.G, t)), (int)MathF.Round(Lerp(a.B, b.B, t)), (int)MathF.Round(Lerp(a.A, b.A, t)));
    }
    /// <summary>Random float in [min, max).</summary>
    public static float RandomFloat(ref FastRandom r, float min, float max) => r.NextFloat(min, max);
    /// <summary>Random int in [min, max).</summary>
    public static int RandomInt(ref FastRandom r, int min, int max) => r.Next(min, max);

    // ------------------------------------------------------------------ scene

    /// <summary>Position of a Node2D (zero for other nodes).</summary>
    public static Vector2 GetPosition(Node? n, bool global) => n is Node2D d ? (global ? d.GlobalPosition : d.Position) : default;
    /// <summary>Sets the position of a Node2D.</summary>
    public static void SetPosition(Node? n, Vector2 p, bool global) { if (n is Node2D d) { if (global) d.GlobalPosition = p; else d.Position = p; } }
    /// <summary>Rotation of a Node2D.</summary>
    public static float GetRotation(Node? n) => n is Node2D d ? d.Rotation : 0;
    /// <summary>Sets the rotation of a Node2D.</summary>
    public static void SetRotation(Node? n, float r) { if (n is Node2D d) d.Rotation = r; }
    /// <summary>Scale of a Node2D.</summary>
    public static Vector2 GetScale(Node? n) => n is Node2D d ? d.Scale : Vector2.One;
    /// <summary>Sets the scale of a Node2D.</summary>
    public static void SetScale(Node? n, Vector2 s) { if (n is Node2D d) d.Scale = s; }
    /// <summary>Visibility of a Node2D or CanvasLayer.</summary>
    public static bool GetVisible(Node? n) => n switch { Node2D d => d.Visible, CanvasLayer c => c.Visible, _ => false };
    /// <summary>Sets visibility.</summary>
    public static void SetVisible(Node? n, bool v) { if (n is Node2D d) d.Visible = v; else if (n is CanvasLayer c) c.Visible = v; }
    /// <summary>Adds an offset to the position.</summary>
    public static void Move(Node? n, Vector2 offset) { if (n is Node2D d) d.Position += offset; }
    /// <summary>Rotates towards a global point.</summary>
    public static void LookAt(Node? n, Vector2 point) { if (n is Node2D d) d.LookAt(point); }
    /// <summary>True for a live node inside a tree.</summary>
    public static bool IsValid(Node? n) => n != null && n.IsInsideTree && !n.IsQueuedForDeletion;
    /// <summary>Queues a node for deletion.</summary>
    public static void QueueFree(Node? n) => n?.QueueFree();

    /// <summary>Plays a clip on an AnimationPlayer or AnimatedSprite2D (the node itself or its first such child).</summary>
    public static void PlayAnimation(Node? n, string? name)
    {
        if (n == null || string.IsNullOrEmpty(name)) return;
        if (n is AnimationPlayer ap) { ap.Play(name); return; }
        if (n is AnimatedSprite2D sp) { sp.Play(name); return; }
        var children = n.Children;
        for (int i = 0; i < children.Count; i++)
        {
            if (children[i] is AnimationPlayer cap) { cap.Play(name); return; }
            if (children[i] is AnimatedSprite2D csp) { csp.Play(name); return; }
        }
    }

    /// <summary>Finds a node by path relative to <paramref name="self"/>, reusing <paramref name="cache"/> while it stays valid.</summary>
    public static Node? FindNode(ref VsValue cache, ref VsValue cachedPath, Node self, string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (cache.AsNode is { } c && IsValid(c) && ReferenceEquals(cachedPath.Reference, path)) return c;
        var found = self.GetNodeOrNull(path);
        cache = VsValue.FromNode(found);
        cachedPath = VsValue.FromString(path);
        return found;
    }

    /// <summary>First node of a group, reusing <paramref name="cache"/> while it stays in the group.</summary>
    public static Node? FindInGroup(ref VsValue cache, Node self, string? group)
    {
        if (string.IsNullOrEmpty(group)) return null;
        if (cache.AsNode is { } c && IsValid(c) && c.IsInGroup(group) && c.Tree == self.Tree) return c;
        var tree = self.Tree;
        if (tree == null) return null;
        var nodes = tree.GetNodesInGroup(group);
        var found = nodes.Count > 0 ? nodes[0] : null;
        cache = VsValue.FromNode(found);
        return found;
    }

    /// <summary>Instantiates a scene by name (see <see cref="VsRuntime.RegisterScene"/>) or asset path.</summary>
    public static Node? Spawn(VisualScriptBase script, string? scene, Node? parent, Vector2 position, float rotation)
    {
        if (string.IsNullOrEmpty(scene)) return null;
        var assets = script.Tree?.Game?.Assets;
        PackedScene? packed = VsRuntime.ResolveScene(scene, assets);
        if (packed == null)
        {
            Log.Warn($"Spawn: scene '{scene}' not found.", "vscript");
            return null;
        }
        var node = packed.Instantiate(assets);
        if (node is Node2D d) { d.Position = position; d.Rotation = rotation; }
        var p = parent ?? script.Self.Parent ?? script.Tree?.Root;
        p?.AddChild(node);
        return node;
    }

    /// <summary>Plays a sound through the script's audio abstraction.</summary>
    public static void PlaySound(VisualScriptBase script, string? sound, float volume)
    {
        if (string.IsNullOrEmpty(sound)) return;
        (script.Audio ?? VsRuntime.Audio)?.Play(sound, volume);
        script.RecordSound(sound);
    }

    /// <summary>Delivers a signal to the scripts on <paramref name="target"/> (the node itself and its direct script children).</summary>
    public static void EmitSignal(Node? target, string? name, VsValue arg)
    {
        if (target == null || string.IsNullOrEmpty(name)) return;
        if (target is VisualScriptBase s) s.EmitSignal(name, arg);
        var children = target.Children;
        for (int i = 0; i < children.Count; i++)
            if (children[i] is VisualScriptBase cs) cs.EmitSignal(name, arg);
    }

    /// <summary>Delivers a signal to every node of a group.</summary>
    public static void Broadcast(VisualScriptBase script, string? group, string? name, VsValue arg)
    {
        if (string.IsNullOrEmpty(group) || script.Tree is not { } tree) return;
        foreach (var n in tree.GetNodesInGroup(group)) EmitSignal(n, name, arg);
    }

    /// <summary>Prints a value: script trace, <see cref="VisualScriptBase.Printed"/> and the engine log.</summary>
    public static void Print(VisualScriptBase script, string text) => script.Print(text);
}

using System.Numerics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Animation;

/// <summary>One key: a value at a time, with the easing used to reach the next key.</summary>
public readonly record struct Keyframe<T>(float Time, T Value, Ease Ease = Ease.Linear);

/// <summary>Base for tracks so a clip can hold tracks of different value types.</summary>
public abstract class AnimationTrack
{
    public abstract float Length { get; }
    public abstract void Evaluate(float time);

    /// <summary>
    /// Resolves the track's target against <paramref name="root"/> (data-driven tracks such as
    /// <see cref="PropertyTrack"/>). Closure tracks are already bound and ignore this.
    /// </summary>
    public virtual void Bind(Node root) { }
}

/// <summary>
/// A keyframed property: interpolates between keys and writes the value through a setter.
/// The setter keeps tracks reflection-free (AOT safe): <c>new KeyframeTrack&lt;float&gt;(v =&gt; node.Rotation = v, MathB.Lerp)</c>.
/// </summary>
public sealed class KeyframeTrack<T>(Action<T> setter, Func<T, T, float, T> lerp) : AnimationTrack
{
    private readonly List<Keyframe<T>> _keys = [];

    public IReadOnlyList<Keyframe<T>> Keys => _keys;

    public KeyframeTrack<T> Key(float time, T value, Ease ease = Ease.Linear)
    {
        _keys.Add(new Keyframe<T>(time, value, ease));
        _keys.Sort((a, b) => a.Time.CompareTo(b.Time));
        return this;
    }

    public override float Length => _keys.Count == 0 ? 0 : _keys[^1].Time;

    public T Sample(float time)
    {
        if (_keys.Count == 0) throw new InvalidOperationException("Track has no keys.");
        if (time <= _keys[0].Time) return _keys[0].Value;
        if (time >= _keys[^1].Time) return _keys[^1].Value;
        int hi = 1;
        while (_keys[hi].Time < time) hi++;
        var a = _keys[hi - 1]; var b = _keys[hi];
        float t = (time - a.Time) / MathF.Max(1e-6f, b.Time - a.Time);
        return lerp(a.Value, b.Value, Easing.Evaluate(a.Ease, t));
    }

    public override void Evaluate(float time) { if (_keys.Count > 0) setter(Sample(time)); }
}

/// <summary>Track factories for common types.</summary>
public static class Tracks
{
    public static KeyframeTrack<float> Float(Action<float> setter) => new(setter, MathB.Lerp);
    public static KeyframeTrack<Vector2> Vector(Action<Vector2> setter) => new(setter, Vector2.Lerp);
    public static KeyframeTrack<Color> Color(Action<Color> setter) => new(setter, Mathematics.Color.Lerp);
    /// <summary>Rotation that interpolates along the shortest arc.</summary>
    public static KeyframeTrack<float> Angle(Action<float> setter) => new(setter, MathB.LerpAngle);

    public static KeyframeTrack<Vector2> Position(Node2D n) => Vector(v => n.Position = v);
    public static KeyframeTrack<float> Rotation(Node2D n) => Float(v => n.Rotation = v);
    public static KeyframeTrack<Vector2> Scale(Node2D n) => Vector(v => n.Scale = v);
    public static KeyframeTrack<Color> Modulate(Node2D n) => Color(v => n.Modulate = v);
}

/// <summary>A named set of tracks played together (a cut-scene, a door opening, a UI transition).</summary>
public sealed class AnimationClip(string name)
{
    public string Name { get; } = name;
    public List<AnimationTrack> Tracks { get; } = [];
    public LoopMode Loop { get; set; } = LoopMode.Once;
    /// <summary>Explicit length; defaults to the longest track.</summary>
    public float? LengthOverride { get; set; }
    /// <summary>Method-call keys: (time, callback).</summary>
    public List<(float Time, Action Callback)> Calls { get; } = [];

    public float Length => LengthOverride ?? (Tracks.Count == 0 ? 0 : Tracks.Max(t => t.Length));

    public T Add<T>(T track) where T : AnimationTrack { Tracks.Add(track); return track; }
    public AnimationClip CallAt(float time, Action callback) { Calls.Add((time, callback)); return this; }

    public void Evaluate(float time) { foreach (var t in Tracks) t.Evaluate(time); }

    /// <summary>Binds data-driven tracks to nodes under <paramref name="root"/>; cheap when already bound to it.</summary>
    public void Bind(Node root) { foreach (var t in Tracks) t.Bind(root); }
}

/// <summary>
/// Plays <see cref="AnimationClip"/>s in the scene tree (Godot's AnimationPlayer). <see cref="PropertyTrack"/>s
/// address nodes relative to <see cref="RootNode"/> (the player's parent), and only those tracks are saved with the
/// scene (<c>"clips"</c>); closure-based tracks exist in code only.
/// </summary>
public class AnimationPlayer : Node
{
    private readonly Dictionary<string, AnimationClip> _clips = new(StringComparer.Ordinal);
    private float _time;
    private int _dir = 1;

    public AnimationPlayer() : base(nameof(AnimationPlayer)) { }

    public AnimationClip? Current { get; private set; }
    public float Time => _time;
    public float Speed { get; set; } = 1f;
    public bool Playing { get; private set; }
    public event Action<string>? Finished;

    /// <summary>Clip played automatically when the node becomes ready (saved with the scene).</summary>
    public string? Autoplay { get; set; }

    /// <summary>The node that <see cref="PropertyTrack.NodePath"/>s are relative to: the parent, or the player itself at the root.</summary>
    public Node RootNode => Parent ?? this;

    /// <summary>All clips, in the order they were added.</summary>
    public IReadOnlyCollection<AnimationClip> Clips => _clips.Values;

    public AnimationClip? GetClip(string name) => _clips.GetValueOrDefault(name);

    public AnimationClip Add(AnimationClip clip) { _clips[clip.Name] = clip; return clip; }

    /// <summary>Removes a clip; stops playback if it was the current one.</summary>
    public bool Remove(string name)
    {
        if (!_clips.Remove(name, out var clip)) return false;
        if (Current == clip) { Current = null; Playing = false; }
        return true;
    }

    public void Play(string name)
    {
        Current = _clips[name]; _time = 0; _dir = 1; Playing = true;
        Current.Bind(RootNode);
        Current.Evaluate(0);
    }

    /// <summary>Makes <paramref name="name"/> current without playing (editors scrub it with <see cref="Seek"/>).</summary>
    public void SetCurrent(string? name)
    {
        Current = name != null ? _clips.GetValueOrDefault(name) : null;
        Playing = false;
        _dir = 1;
    }

    public void Stop() => Playing = false;
    public void Seek(float time) { _time = time; if (Current != null) { Current.Bind(RootNode); Current.Evaluate(time); } }

    protected override void OnReady()
    {
        if (Autoplay != null && _clips.ContainsKey(Autoplay)) Play(Autoplay);
    }

    protected override void OnUpdate(in GameTime gt) => Advance(gt.Delta);

    public override void Save(NodeWriter w)
    {
        base.Save(w);
        if (Autoplay != null) w.Write("autoplay", Autoplay);
        if (Speed != 1f) w.Write("speed", Speed);
        w.WriteJson("clips", WriteClips);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        string? autoplay = r.ReadString("autoplay", Autoplay);
        Autoplay = string.IsNullOrEmpty(autoplay) ? null : autoplay;
        Speed = r.ReadFloat("speed", Speed);
        if (r.TryReadJson("clips", out var clips)) ReadClips(clips);
    }

    /// <summary>Writes the serializable part of every clip (its <see cref="PropertyTrack"/>s) as a JSON array.</summary>
    public void WriteClips(System.Text.Json.Utf8JsonWriter w)
    {
        w.WriteStartArray();
        foreach (var c in _clips.Values) ClipSerializer.Write(w, c);
        w.WriteEndArray();
    }

    /// <summary>Replaces all clips from a JSON array written by <see cref="WriteClips"/>. The current clip is kept by name.</summary>
    public void ReadClips(System.Text.Json.JsonElement array)
    {
        string? current = Current?.Name;
        _clips.Clear();
        if (array.ValueKind == System.Text.Json.JsonValueKind.Array)
            foreach (var e in array.EnumerateArray())
            {
                var clip = ClipSerializer.Read(e);
                _clips[clip.Name] = clip;
            }
        Current = current != null ? _clips.GetValueOrDefault(current) : null;
        if (Current == null) Playing = false;
    }

    public void Advance(float dt)
    {
        if (!Playing || Current == null) return;
        Current.Bind(RootNode);
        float prev = _time, len = Current.Length;
        _time += dt * Speed * _dir;
        foreach (var (t, cb) in Current.Calls)
            if (t > MathF.Min(prev, _time) && t <= MathF.Max(prev, _time)) cb();
        if (_time >= len || _time < 0)
        {
            switch (Current.Loop)
            {
                case LoopMode.Loop: _time = len > 0 ? _time % len : 0; break;
                case LoopMode.PingPong: _dir = -_dir; _time = Math.Clamp(_time, 0, len); break;
                default:
                    _time = Math.Clamp(_time, 0, len); Current.Evaluate(_time); Playing = false;
                    Finished?.Invoke(Current.Name);
                    return;
            }
        }
        Current.Evaluate(_time);
    }
}

/// <summary>Value type of a <see cref="PropertyTrack"/>; decides interpolation and how many components a key stores.</summary>
public enum TrackValueKind : byte
{
    /// <summary>One float, linear.</summary>
    Float,
    /// <summary>One float in radians, interpolated along the shortest arc.</summary>
    Angle,
    /// <summary>Two floats.</summary>
    Vector2,
    /// <summary>RGBA in 0..1.</summary>
    Color,
    /// <summary>0 or 1; holds each key's value until the next (step).</summary>
    Bool,
}

/// <summary>A key of a <see cref="PropertyTrack"/>. Values are packed in a <see cref="Vector4"/> whatever the kind.</summary>
public readonly record struct PropertyKey(float Time, Vector4 Value, Ease Ease = Ease.Linear);

/// <summary>Reads and writes one animatable property of a node, packed in a <see cref="Vector4"/>.</summary>
public sealed class PropertyBinding(TrackValueKind kind, Func<Vector4> get, Action<Vector4> set)
{
    public TrackValueKind Kind { get; } = kind;
    public Vector4 Get() => get();
    public void Set(Vector4 value) => set(value);
}

/// <summary>
/// Maps property names to getters and setters without reflection (Native AOT safe). Built in:
/// <list type="bullet">
/// <item><see cref="Node2D"/>: <c>position</c>, <c>position:x</c>, <c>position:y</c>, <c>rotation</c>, <c>scale</c>,
/// <c>scale:x</c>, <c>scale:y</c>, <c>modulate</c>, <c>modulate:a</c>, <c>visible</c>, <c>z</c>.</item>
/// <item><see cref="Sprite2D"/>: <c>offset</c>, <c>flipH</c>, <c>flipV</c>. <see cref="ColorRect"/>: <c>color</c>, <c>size</c>.
/// <see cref="Label"/>: <c>color</c>, <c>fontScale</c>. <see cref="LightNode2D"/>: <c>color</c>, <c>intensity</c>, <c>radius</c>.</item>
/// <item><see cref="Skeleton2D"/>: <c>bone:NAME:rotation</c>, <c>bone:NAME:position</c>, <c>bone:NAME:scale</c>.</item>
/// </list>
/// Add your own with <see cref="Register"/>.
/// </summary>
public static class PropertyBindings
{
    private static readonly List<Func<Node, string, PropertyBinding?>> Resolvers = [];
    private static readonly List<Func<Node, IEnumerable<string>>> Listers = [];

    /// <summary>
    /// Adds a resolver (tried before the built-ins, newest first) and optionally a lister of the property names it
    /// supports for a node (shown by editors when adding a track).
    /// </summary>
    public static void Register(Func<Node, string, PropertyBinding?> resolver, Func<Node, IEnumerable<string>>? lister = null)
    {
        lock (Resolvers)
        {
            Resolvers.Insert(0, resolver);
            if (lister != null) Listers.Add(lister);
        }
    }

    /// <summary>The binding for <paramref name="property"/> on <paramref name="node"/>, or null when it is not animatable.</summary>
    public static PropertyBinding? Resolve(Node node, string property)
    {
        lock (Resolvers)
            foreach (var r in Resolvers)
                if (r(node, property) is { } b) return b;
        return BuiltIn(node, property);
    }

    /// <summary>Animatable property names of a node (built-ins plus registered listers).</summary>
    public static IReadOnlyList<string> PropertiesOf(Node node)
    {
        var list = new List<string>();
        if (node is Node2D) list.AddRange(["position", "position:x", "position:y", "rotation", "scale", "scale:x", "scale:y", "modulate", "modulate:a", "visible", "z"]);
        switch (node)
        {
            case Sprite2D: list.AddRange(["offset", "flipH", "flipV"]); break;
            case ColorRect: list.AddRange(["color", "size"]); break;
            case Label: list.AddRange(["color", "fontScale"]); break;
            case LightNode2D: list.AddRange(["color", "intensity", "radius"]); break;
            case Skeleton2D sk:
                foreach (var b in sk.Bones) list.AddRange([$"bone:{b.Name}:rotation", $"bone:{b.Name}:position", $"bone:{b.Name}:scale"]);
                break;
        }
        lock (Resolvers)
            foreach (var l in Listers) list.AddRange(l(node));
        return list;
    }

    private static Vector4 V(float x) => new(x, 0, 0, 0);
    private static Vector4 V(Vector2 v) => new(v.X, v.Y, 0, 0);
    private static Vector4 V(Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
    private static Color C(Vector4 v) => new(Math.Clamp(v.X, 0, 1), Math.Clamp(v.Y, 0, 1), Math.Clamp(v.Z, 0, 1), Math.Clamp(v.W, 0, 1));
    private static Vector2 V2(Vector4 v) => new(v.X, v.Y);

    private static PropertyBinding? BuiltIn(Node node, string p)
    {
        if (node is Skeleton2D sk && p.StartsWith("bone:", StringComparison.Ordinal))
        {
            int colon = p.LastIndexOf(':');
            if (colon <= 5) return null;
            string bone = p[5..colon], field = p[(colon + 1)..];
            var b = sk.Bones.FirstOrDefault(x => x.Name == bone);
            if (b == null) return null;
            return field switch
            {
                "rotation" => new(TrackValueKind.Angle, () => V(b.Rotation), v => b.Rotation = v.X),
                "position" => new(TrackValueKind.Vector2, () => V(b.Position), v => b.Position = V2(v)),
                "scale" => new(TrackValueKind.Vector2, () => V(b.Scale), v => b.Scale = V2(v)),
                _ => null,
            };
        }
        switch (node, p)
        {
            case (Sprite2D s, "offset"): return new(TrackValueKind.Vector2, () => V(s.Offset), v => s.Offset = V2(v));
            case (Sprite2D s, "flipH"): return new(TrackValueKind.Bool, () => V(s.FlipH ? 1 : 0), v => s.FlipH = v.X >= 0.5f);
            case (Sprite2D s, "flipV"): return new(TrackValueKind.Bool, () => V(s.FlipV ? 1 : 0), v => s.FlipV = v.X >= 0.5f);
            case (ColorRect r, "color"): return new(TrackValueKind.Color, () => V(r.Color), v => r.Color = C(v));
            case (ColorRect r, "size"): return new(TrackValueKind.Vector2, () => V(r.Size), v => r.Size = V2(v));
            case (Label l, "color"): return new(TrackValueKind.Color, () => V(l.Color), v => l.Color = C(v));
            case (Label l, "fontScale"): return new(TrackValueKind.Float, () => V(l.FontScale), v => l.FontScale = v.X);
            case (LightNode2D l, "color"): return new(TrackValueKind.Color, () => V(l.Light.Color), v => l.Light.Color = C(v));
            case (LightNode2D l, "intensity"): return new(TrackValueKind.Float, () => V(l.Light.Intensity), v => l.Light.Intensity = v.X);
            case (LightNode2D { Light: Graphics.Lighting.PointLight2D } l, "radius"):
                return new(TrackValueKind.Float, () => V(((Graphics.Lighting.PointLight2D)l.Light).Radius), v => ((Graphics.Lighting.PointLight2D)l.Light).Radius = v.X);
        }
        if (node is not Node2D n) return null;
        return p switch
        {
            "position" => new(TrackValueKind.Vector2, () => V(n.Position), v => n.Position = V2(v)),
            "position:x" => new(TrackValueKind.Float, () => V(n.Position.X), v => n.Position = new Vector2(v.X, n.Position.Y)),
            "position:y" => new(TrackValueKind.Float, () => V(n.Position.Y), v => n.Position = new Vector2(n.Position.X, v.X)),
            "rotation" => new(TrackValueKind.Angle, () => V(n.Rotation), v => n.Rotation = v.X),
            "scale" => new(TrackValueKind.Vector2, () => V(n.Scale), v => n.Scale = V2(v)),
            "scale:x" => new(TrackValueKind.Float, () => V(n.Scale.X), v => n.Scale = new Vector2(v.X, n.Scale.Y)),
            "scale:y" => new(TrackValueKind.Float, () => V(n.Scale.Y), v => n.Scale = new Vector2(n.Scale.X, v.X)),
            "modulate" => new(TrackValueKind.Color, () => V(n.Modulate), v => n.Modulate = C(v)),
            "modulate:a" => new(TrackValueKind.Float, () => V(n.Modulate.A / 255f), v => n.Modulate = n.Modulate.WithAlpha(Math.Clamp(v.X, 0, 1))),
            "visible" => new(TrackValueKind.Bool, () => V(n.Visible ? 1 : 0), v => n.Visible = v.X >= 0.5f),
            "z" => new(TrackValueKind.Float, () => V(n.ZIndex), v => n.ZIndex = (int)MathF.Round(v.X)),
            _ => null,
        };
    }
}

/// <summary>
/// A data-driven, serializable track: a node path (relative to the player's <see cref="AnimationPlayer.RootNode"/>,
/// "" or "." for the root itself), a property name understood by <see cref="PropertyBindings"/>, and keys. The setter
/// is resolved by <see cref="Bind"/>, so clips survive save/load and node re-creation (undo), unlike closure tracks.
/// </summary>
public sealed class PropertyTrack(string nodePath, string property, TrackValueKind kind) : AnimationTrack
{
    private Node? _root;
    private PropertyBinding? _binding;

    public string NodePath { get; } = nodePath;
    public string Property { get; } = property;
    public TrackValueKind Kind { get; } = kind;

    /// <summary>Keys sorted by time. After editing the list directly, call <see cref="SortKeys"/>.</summary>
    public List<PropertyKey> Keys { get; } = [];

    /// <summary>The resolved binding, or null when unbound or the target is missing.</summary>
    public PropertyBinding? Binding => _binding;

    /// <summary>Number of meaningful components per key for a kind (1, 2 or 4).</summary>
    public static int Components(TrackValueKind kind) => kind switch { TrackValueKind.Vector2 => 2, TrackValueKind.Color => 4, _ => 1 };

    /// <summary>Adds a key, replacing one at (nearly) the same time.</summary>
    public PropertyTrack Key(float time, Vector4 value, Ease ease = Ease.Linear)
    {
        int i = Keys.FindIndex(k => MathF.Abs(k.Time - time) < 1e-4f);
        if (i >= 0) Keys[i] = new PropertyKey(time, value, ease);
        else Keys.Add(new PropertyKey(time, value, ease));
        SortKeys();
        return this;
    }

    public PropertyTrack Key(float time, float value, Ease ease = Ease.Linear) => Key(time, new Vector4(value, 0, 0, 0), ease);
    public PropertyTrack Key(float time, Vector2 value, Ease ease = Ease.Linear) => Key(time, new Vector4(value.X, value.Y, 0, 0), ease);

    public void SortKeys() => Keys.Sort((a, b) => a.Time.CompareTo(b.Time));

    public override float Length => Keys.Count == 0 ? 0 : Keys[^1].Time;

    /// <summary>The interpolated value at <paramref name="time"/> (clamped to the first and last keys).</summary>
    public Vector4 Sample(float time)
    {
        if (Keys.Count == 0) return default;
        if (time <= Keys[0].Time) return Keys[0].Value;
        if (time >= Keys[^1].Time) return Keys[^1].Value;
        int hi = 1;
        while (Keys[hi].Time < time) hi++;
        var a = Keys[hi - 1]; var b = Keys[hi];
        float t = Easing.Evaluate(a.Ease, (time - a.Time) / MathF.Max(1e-6f, b.Time - a.Time));
        return Kind switch
        {
            TrackValueKind.Bool => t >= 1 ? b.Value : a.Value,
            TrackValueKind.Angle => new Vector4(MathB.LerpAngle(a.Value.X, b.Value.X, t), 0, 0, 0),
            _ => Vector4.Lerp(a.Value, b.Value, t),
        };
    }

    /// <summary>Resolves the target under <paramref name="root"/>. Does nothing when already bound to that root.</summary>
    public override void Bind(Node root)
    {
        if (ReferenceEquals(root, _root)) return;
        _root = root;
        var target = NodePath is "" or "." ? root : root.GetNodeOrNull(NodePath);
        _binding = target != null ? PropertyBindings.Resolve(target, Property) : null;
    }

    /// <summary>Forgets the binding (call after renaming or re-creating nodes); the next <see cref="Bind"/> resolves again.</summary>
    public void Unbind() { _root = null; _binding = null; }

    public override void Evaluate(float time)
    {
        if (_binding != null && Keys.Count > 0) _binding.Set(Sample(time));
    }
}

/// <summary>JSON form of an <see cref="AnimationClip"/>'s <see cref="PropertyTrack"/>s (AOT safe, no reflection).</summary>
/// <remarks>
/// <c>{"name","loop","length"?,"tracks":[{"path","prop","kind","keys":[[time, ease, v0, v1…]]}]}</c>. A key holds 1, 2
/// or 4 values depending on the kind; <c>ease</c> is the <see cref="Ease"/> number.
/// </remarks>
public static class ClipSerializer
{
    public static void Write(System.Text.Json.Utf8JsonWriter w, AnimationClip clip)
    {
        w.WriteStartObject();
        w.WriteString("name", clip.Name);
        w.WriteString("loop", clip.Loop.ToString());
        if (clip.LengthOverride is { } len) w.WriteNumber("length", len);
        w.WriteStartArray("tracks");
        foreach (var t in clip.Tracks)
        {
            if (t is not PropertyTrack p) continue;
            w.WriteStartObject();
            w.WriteString("path", p.NodePath);
            w.WriteString("prop", p.Property);
            w.WriteString("kind", p.Kind.ToString());
            w.WriteStartArray("keys");
            int n = PropertyTrack.Components(p.Kind);
            foreach (var k in p.Keys)
            {
                w.WriteStartArray();
                w.WriteNumberValue(k.Time);
                w.WriteNumberValue((int)k.Ease);
                w.WriteNumberValue(k.Value.X);
                if (n > 1) w.WriteNumberValue(k.Value.Y);
                if (n > 2) { w.WriteNumberValue(k.Value.Z); w.WriteNumberValue(k.Value.W); }
                w.WriteEndArray();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    public static AnimationClip Read(System.Text.Json.JsonElement e)
    {
        var clip = new AnimationClip(e.TryGetProperty("name", out var n) ? n.GetString() ?? "clip" : "clip");
        if (e.TryGetProperty("loop", out var l) && Enum.TryParse<LoopMode>(l.GetString(), out var loop)) clip.Loop = loop;
        if (e.TryGetProperty("length", out var len)) clip.LengthOverride = len.GetSingle();
        if (!e.TryGetProperty("tracks", out var tracks) || tracks.ValueKind != System.Text.Json.JsonValueKind.Array) return clip;
        foreach (var t in tracks.EnumerateArray())
        {
            var kind = t.TryGetProperty("kind", out var k) && Enum.TryParse<TrackValueKind>(k.GetString(), out var kk) ? kk : TrackValueKind.Float;
            var track = new PropertyTrack(t.TryGetProperty("path", out var p) ? p.GetString() ?? "" : "", t.TryGetProperty("prop", out var pr) ? pr.GetString() ?? "" : "", kind);
            if (t.TryGetProperty("keys", out var keys))
                foreach (var key in keys.EnumerateArray())
                {
                    int c = key.GetArrayLength();
                    float V(int i) => i < c ? key[i].GetSingle() : 0;
                    track.Keys.Add(new PropertyKey(V(0), new Vector4(V(2), V(3), V(4), V(5)), (Ease)(int)V(1)));
                }
            track.SortKeys();
            clip.Tracks.Add(track);
        }
        return clip;
    }
}

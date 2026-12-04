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
}

/// <summary>Plays <see cref="AnimationClip"/>s in the scene tree (Godot's AnimationPlayer).</summary>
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

    public AnimationClip Add(AnimationClip clip) { _clips[clip.Name] = clip; return clip; }

    public void Play(string name)
    {
        Current = _clips[name]; _time = 0; _dir = 1; Playing = true;
        Current.Evaluate(0);
    }

    public void Stop() => Playing = false;
    public void Seek(float time) { _time = time; Current?.Evaluate(time); }

    protected override void OnUpdate(in GameTime gt) => Advance(gt.Delta);

    public void Advance(float dt)
    {
        if (!Playing || Current == null) return;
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

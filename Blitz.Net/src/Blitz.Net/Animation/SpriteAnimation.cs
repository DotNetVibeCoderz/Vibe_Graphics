using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Animation;

public enum LoopMode : byte { Loop, Once, PingPong }

/// <summary>A flip-book animation: frames with durations, and optional named events on frames.</summary>
public sealed class SpriteAnimation
{
    public SpriteAnimation(string name, TextureRegion[] frames, float fps = 10f, LoopMode loop = LoopMode.Loop)
    {
        if (frames.Length == 0) throw new ArgumentException("An animation needs at least one frame.");
        Name = name; Frames = frames; Loop = loop;
        Durations = Enumerable.Repeat(1f / fps, frames.Length).ToArray();
    }

    public string Name { get; }
    public TextureRegion[] Frames { get; }
    /// <summary>Seconds per frame.</summary>
    public float[] Durations { get; }
    public LoopMode Loop { get; set; }
    /// <summary>Frame index → event name, raised by <see cref="SpriteAnimator.FrameEvent"/> when the frame starts (footsteps, hit frames).</summary>
    public Dictionary<int, string> Events { get; } = [];

    public float Length => Durations.Sum();

    public SpriteAnimation WithEvent(int frame, string evt) { Events[frame] = evt; return this; }
    public SpriteAnimation WithFrameDuration(int frame, float seconds) { Durations[frame] = seconds; return this; }
}

/// <summary>Plays <see cref="SpriteAnimation"/>s; tracks frame, time and completion. Pure logic, no drawing.</summary>
public sealed class SpriteAnimator
{
    private readonly Dictionary<string, SpriteAnimation> _library = new(StringComparer.Ordinal);
    private float _frameTime;
    private int _direction = 1;

    public SpriteAnimation? Current { get; private set; }
    public int FrameIndex { get; private set; }
    public float Speed { get; set; } = 1f;
    public bool Playing { get; private set; }
    public bool IsFinished { get; private set; }
    public IReadOnlyDictionary<string, SpriteAnimation> Library => _library;

    /// <summary>Raised with the event name when a frame carrying an event starts.</summary>
    public event Action<string>? FrameEvent;
    /// <summary>Raised when a non-looping animation ends (or a loop wraps), with the animation name.</summary>
    public event Action<string>? AnimationFinished;

    public SpriteAnimator Add(SpriteAnimation animation) { _library[animation.Name] = animation; return this; }

    /// <summary>Removes an animation; stops playback if it was current.</summary>
    public bool Remove(string name)
    {
        if (!_library.Remove(name, out var a)) return false;
        if (Current == a) { Current = null; Playing = false; FrameIndex = 0; }
        return true;
    }

    /// <summary>Removes every animation and stops.</summary>
    public void Clear()
    {
        _library.Clear();
        Current = null; Playing = false; FrameIndex = 0; _frameTime = 0;
    }

    /// <summary>Shows frame <paramref name="index"/> of the current animation (editors and scrubbing); does not raise events.</summary>
    public void SetFrame(int index)
    {
        if (Current == null) return;
        FrameIndex = Math.Clamp(index, 0, Current.Frames.Length - 1);
        _frameTime = 0;
    }

    public TextureRegion CurrentFrame => Current!.Frames[FrameIndex];

    /// <summary>Normalised progress through the current animation (0..1).</summary>
    public float NormalizedTime
    {
        get
        {
            if (Current == null) return 0;
            float t = 0;
            for (int i = 0; i < FrameIndex; i++) t += Current.Durations[i];
            return Math.Clamp((t + _frameTime) / Current.Length, 0, 1);
        }
        set
        {
            if (Current == null) return;
            float target = Math.Clamp(value, 0, 1) * Current.Length;
            int i = 0;
            while (i < Current.Frames.Length - 1 && target >= Current.Durations[i]) { target -= Current.Durations[i]; i++; }
            FrameIndex = i; _frameTime = target;
        }
    }

    /// <summary>Starts an animation. Re-playing the current one does nothing unless <paramref name="restart"/>.</summary>
    public void Play(string name, bool restart = false)
    {
        if (!restart && Current?.Name == name && Playing) return;
        Current = _library.TryGetValue(name, out var a) ? a : throw new KeyNotFoundException($"Animation '{name}' not found.");
        FrameIndex = 0; _frameTime = 0; _direction = 1; Playing = true; IsFinished = false;
        RaiseEvent();
    }

    public void Stop() => Playing = false;

    public void Update(float dt)
    {
        if (!Playing || Current == null) return;
        _frameTime += dt * Speed;
        int guard = 0;
        while (_frameTime >= Current.Durations[FrameIndex] && guard++ < 1000)
        {
            _frameTime -= Current.Durations[FrameIndex];
            int next = FrameIndex + _direction;
            if (next >= Current.Frames.Length || next < 0)
            {
                switch (Current.Loop)
                {
                    case LoopMode.Loop: next = 0; AnimationFinished?.Invoke(Current.Name); break;
                    case LoopMode.PingPong:
                        _direction = -_direction;
                        next = Math.Clamp(FrameIndex + _direction, 0, Current.Frames.Length - 1);
                        break;
                    default:
                        Playing = false; IsFinished = true; _frameTime = 0;
                        AnimationFinished?.Invoke(Current.Name);
                        return;
                }
            }
            FrameIndex = next;
            RaiseEvent();
        }
    }

    private void RaiseEvent()
    {
        if (Current != null && Current.Events.TryGetValue(FrameIndex, out var e)) FrameEvent?.Invoke(e);
    }
}

/// <summary>A sprite node playing animations from a <see cref="SpriteAnimator"/>, optionally driven by an <see cref="AnimationStateMachine"/>.</summary>
public class AnimatedSprite2D : Node2D
{
    public AnimatedSprite2D(string? name = null) : base(name) { }

    public SpriteAnimator Animator { get; } = new();
    /// <summary>When set, evaluated every update and chooses the animation.</summary>
    public AnimationStateMachine? StateMachine { get; set; }
    public bool Centered { get; set; } = true;
    public Vector2 Offset { get; set; }
    public bool FlipH { get; set; }
    public bool FlipV { get; set; }

    public void Play(string name, bool restart = false) => Animator.Play(name, restart);

    protected override void OnUpdate(in GameTime time)
    {
        StateMachine?.Update(time.Delta, Animator);
        Animator.Update(time.Delta);
    }

    public override void Draw(SpriteBatch batch)
    {
        if (Animator.Current == null) return;
        var r = Animator.CurrentFrame;
        Vector2 origin = (Centered ? r.Center : Vector2.Zero) - Offset;
        var local = Matrix3x2.CreateTranslation(-origin);
        if (FlipH || FlipV)
            local = Matrix3x2.CreateScale(FlipH ? -1 : 1, FlipV ? -1 : 1) * Matrix3x2.CreateTranslation(FlipH ? r.Width : 0, FlipV ? r.Height : 0) * local;
        batch.DrawTransformed(r, local * GlobalTransform, EffectiveModulate);
    }

    public override Rect? GetBounds() =>
        Animator.Current == null ? null : Rect.FromCenter(GlobalPosition, Animator.CurrentFrame.Size * 2f * MathF.Max(MathF.Abs(Scale.X), MathF.Abs(Scale.Y)));

    // ------------------------------------------------------------------ serialization

    /// <summary>Asset path of the sprite sheet that saved frames are cut from.</summary>
    public string? TexturePath { get; set; }
    /// <summary>Grid cell size editors use to pick frames from the sheet (saved; not used at runtime).</summary>
    public Vector2 FrameSize { get; set; } = new(16, 16);
    /// <summary>Animation played when the node is ready (when there is no state machine), and shown by editors.</summary>
    public string? Autoplay { get; set; }

    protected override void OnReady()
    {
        if (StateMachine == null && Autoplay != null && Animator.Library.ContainsKey(Autoplay)) Animator.Play(Autoplay, restart: true);
    }

    /// <summary>
    /// Saves the sheet path, the animations (<c>"animations"</c>: name, loop, frame rectangles in the sheet, per-frame
    /// durations or a single <c>fps</c>, and frame events) and the state machine (<c>"stateMachine"</c>). Frames must come
    /// from <see cref="TexturePath"/>'s texture.
    /// </summary>
    public override void Save(NodeWriter w)
    {
        base.Save(w);
        if (TexturePath != null) w.Write("texture", TexturePath);
        if (FrameSize != new Vector2(16, 16)) w.Write("frameSize", FrameSize);
        if (Autoplay != null) w.Write("autoplay", Autoplay);
        if (!Centered) w.Write("centered", false);
        if (Offset != Vector2.Zero) w.Write("offset", Offset);
        if (FlipH) w.Write("flipH", true);
        if (FlipV) w.Write("flipV", true);
        w.WriteJson("animations", WriteAnimations);
        if (StateMachine != null) w.WriteJson("stateMachine", StateMachine.Write);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        TexturePath = r.ReadString("texture", TexturePath);
        if (TexturePath == "") TexturePath = null;
        FrameSize = r.ReadVector2("frameSize", FrameSize);
        string? autoplay = r.ReadString("autoplay", Autoplay);
        Autoplay = string.IsNullOrEmpty(autoplay) ? null : autoplay;
        Centered = r.ReadBool("centered", Centered);
        Offset = r.ReadVector2("offset", Offset);
        FlipH = r.ReadBool("flipH", FlipH);
        FlipV = r.ReadBool("flipV", FlipV);
        if (r.TryReadJson("animations", out var anims))
        {
            Texture2D? sheet = TexturePath != null && r.Assets != null && r.Assets.Exists(TexturePath) ? r.Assets.Load<Texture2D>(TexturePath) : null;
            ReadAnimations(anims, sheet);
        }
        if (r.TryReadJson("stateMachine", out var sm)) StateMachine = sm.ValueKind == System.Text.Json.JsonValueKind.Object ? AnimationStateMachine.Read(sm) : null;
    }

    private void WriteAnimations(System.Text.Json.Utf8JsonWriter w)
    {
        w.WriteStartArray();
        foreach (var a in Animator.Library.Values)
        {
            w.WriteStartObject();
            w.WriteString("name", a.Name);
            w.WriteString("loop", a.Loop.ToString());
            w.WriteStartArray("frames");
            foreach (var f in a.Frames)
            {
                w.WriteStartArray();
                w.WriteNumberValue(f.Source.X); w.WriteNumberValue(f.Source.Y); w.WriteNumberValue(f.Source.Width); w.WriteNumberValue(f.Source.Height);
                w.WriteEndArray();
            }
            w.WriteEndArray();
            bool uniform = a.Durations.All(d => d == a.Durations[0]);
            if (uniform) w.WriteNumber("fps", MathF.Round(1f / a.Durations[0], 4));
            else
            {
                w.WriteStartArray("durations");
                foreach (var d in a.Durations) w.WriteNumberValue(d);
                w.WriteEndArray();
            }
            if (a.Events.Count > 0)
            {
                w.WriteStartObject("events");
                foreach (var (frame, evt) in a.Events.OrderBy(kv => kv.Key)) w.WriteString(frame.ToString(System.Globalization.CultureInfo.InvariantCulture), evt);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private void ReadAnimations(System.Text.Json.JsonElement e, Texture2D? sheet)
    {
        string? current = Animator.Current?.Name;
        int frame = Animator.FrameIndex;
        Animator.Clear();
        if (e.ValueKind != System.Text.Json.JsonValueKind.Array) return;
        Texture2D? placeholder = null;
        foreach (var a in e.EnumerateArray())
        {
            if (!a.TryGetProperty("frames", out var frames) || frames.GetArrayLength() == 0) continue;
            var rects = frames.EnumerateArray().Select(f => new RectI(f[0].GetInt32(), f[1].GetInt32(), f[2].GetInt32(), f[3].GetInt32())).ToArray();
            var tex = sheet;
            if (tex == null)
            {
                // No texture available (missing asset or no asset manager): keep the rectangles on a blank sheet so they round-trip.
                int w = rects.Max(r => r.Right), h = rects.Max(r => r.Bottom);
                if (placeholder == null || placeholder.Width < w || placeholder.Height < h)
                    placeholder = new Texture2D(Math.Max(1, Math.Max(w, placeholder?.Width ?? 0)), Math.Max(1, Math.Max(h, placeholder?.Height ?? 0)));
                tex = placeholder;
            }
            var regions = rects.Select(r => new TextureRegion(tex, r)).ToArray();
            float fps = a.TryGetProperty("fps", out var f2) ? f2.GetSingle() : 10f;
            var loop = a.TryGetProperty("loop", out var l) && Enum.TryParse<LoopMode>(l.GetString(), out var lm) ? lm : LoopMode.Loop;
            var anim = new SpriteAnimation(a.TryGetProperty("name", out var n) ? n.GetString() ?? "anim" : "anim", regions, fps > 0 ? fps : 10f, loop);
            if (a.TryGetProperty("durations", out var durs))
            {
                int i = 0;
                foreach (var d in durs.EnumerateArray()) { if (i < anim.Durations.Length) anim.Durations[i] = d.GetSingle(); i++; }
            }
            if (a.TryGetProperty("events", out var evts))
                foreach (var ev in evts.EnumerateObject())
                    if (int.TryParse(ev.Name, out int fi)) anim.Events[fi] = ev.Value.GetString() ?? "";
            Animator.Add(anim);
        }
        // Keep something on screen: the previous animation (and frame), else autoplay, else the first one.
        string? show = current != null && Animator.Library.ContainsKey(current) ? current
            : Autoplay != null && Animator.Library.ContainsKey(Autoplay) ? Autoplay : Animator.Library.Keys.FirstOrDefault();
        if (show != null)
        {
            Animator.Play(show, restart: true);
            if (show == current) Animator.SetFrame(frame);
        }
    }
}

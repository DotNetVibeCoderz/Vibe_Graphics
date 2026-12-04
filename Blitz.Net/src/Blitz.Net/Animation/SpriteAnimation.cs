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
}

using System.Numerics;

namespace Blitz.Net.Audio;

/// <summary>Parameters for <see cref="AudioMixer.Play(AudioClip, in PlayOptions)"/>.</summary>
public struct PlayOptions
{
    /// <summary>Linear volume (default 1).</summary>
    public float Volume;
    /// <summary>-1 (left) .. +1 (right). Ignored for spatial voices.</summary>
    public float Pan;
    /// <summary>Playback rate multiplier: 2 = one octave up and half the duration.</summary>
    public float Pitch;
    /// <summary>Loop forever until stopped.</summary>
    public bool Loop;
    /// <summary>Fade-in time in seconds.</summary>
    public float FadeIn;
    /// <summary>Target bus; null = the mixer's SFX bus.</summary>
    public AudioBus? Bus;
    /// <summary>Higher priority voices steal lower ones when the voice limit is reached.</summary>
    public int Priority;
    /// <summary>Start position in seconds.</summary>
    public float StartTime;

    /// <summary>Volume 1, centre pan, pitch 1, SFX bus.</summary>
    public static PlayOptions Default => new() { Volume = 1f, Pitch = 1f };

    public PlayOptions(float volume = 1f, float pan = 0f, float pitch = 1f, bool loop = false)
    {
        Volume = volume; Pan = pan; Pitch = pitch; Loop = loop;
    }
}

/// <summary>
/// Lightweight handle to a playing voice. It stays safe to use after the voice ends or is stolen: operations on a stale
/// handle are ignored, because each voice gets a unique, never reused 64-bit id.
/// </summary>
public readonly struct VoiceHandle : IEquatable<VoiceHandle>
{
    private readonly AudioMixer? _mixer;

    internal VoiceHandle(AudioMixer mixer, long id) { _mixer = mixer; Id = id; }

    /// <summary>Unique voice id (0 = invalid handle).</summary>
    public long Id { get; }

    /// <summary>True when the handle was returned by a successful Play call.</summary>
    public bool IsValid => _mixer is not null && Id != 0;

    /// <summary>True while the voice is queued or audible.</summary>
    public bool IsPlaying => _mixer?.IsPlaying(Id) ?? false;

    /// <summary>Stops the voice, optionally fading out over <paramref name="fadeOutSeconds"/>.</summary>
    public void Stop(float fadeOutSeconds = 0f) => _mixer?.Enqueue(VoiceCommandType.Stop, Id, fadeOutSeconds);
    /// <summary>Sets linear volume.</summary>
    public void SetVolume(float volume) => _mixer?.Enqueue(VoiceCommandType.Volume, Id, volume);
    /// <summary>Sets pan (-1..1).</summary>
    public void SetPan(float pan) => _mixer?.Enqueue(VoiceCommandType.Pan, Id, pan);
    /// <summary>Sets pitch / playback rate.</summary>
    public void SetPitch(float pitch) => _mixer?.Enqueue(VoiceCommandType.Pitch, Id, pitch);
    /// <summary>Pauses or resumes.</summary>
    public void SetPaused(bool paused) => _mixer?.Enqueue(VoiceCommandType.Pause, Id, paused ? 1f : 0f);
    /// <summary>Fades volume to <paramref name="volume"/> over <paramref name="seconds"/>.</summary>
    public void FadeTo(float volume, float seconds) => _mixer?.Enqueue(VoiceCommandType.FadeTo, Id, volume, seconds);
    /// <summary>Moves a spatial voice (call every frame for moving emitters).</summary>
    public void SetPosition(Vector2 position) => _mixer?.Enqueue(VoiceCommandType.Position, Id, position.X, position.Y);
    /// <summary>Turns looping on or off (turning it off lets the voice finish naturally).</summary>
    public void SetLoop(bool loop) => _mixer?.Enqueue(VoiceCommandType.Loop, Id, loop ? 1f : 0f);

    public bool Equals(VoiceHandle other) => Id == other.Id && ReferenceEquals(_mixer, other._mixer);
    public override bool Equals(object? obj) => obj is VoiceHandle h && Equals(h);
    public override int GetHashCode() => Id.GetHashCode();
    public static bool operator ==(VoiceHandle a, VoiceHandle b) => a.Equals(b);
    public static bool operator !=(VoiceHandle a, VoiceHandle b) => !a.Equals(b);
    public override string ToString() => $"Voice#{Id}";
}

internal enum VoiceCommandType : byte
{
    Play, Stop, Volume, Pan, Pitch, Pause, FadeTo, Position, Loop, StopAll,
}

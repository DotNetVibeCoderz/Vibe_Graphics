namespace Blitz.Net.Audio;

/// <summary>
/// A voice whose samples are produced on demand instead of read from an <see cref="AudioClip"/>: streamed music,
/// procedural generators, network voice. Play one with <see cref="AudioMixer.PlaySource(IAudioVoiceSource, in PlayOptions)"/>.
/// </summary>
/// <remarks>
/// <see cref="Read"/> is called on the audio thread once per mixer block (at most <see cref="AudioMixer.MaxBlockFrames"/>
/// frames), so it must be fast, allocation free and must not block for long. Samples are delivered at the mixer's
/// sample rate: a source is responsible for its own resampling. <see cref="PlayOptions.Pitch"/> and
/// <see cref="PlayOptions.Loop"/> do not apply to sources (looping is the source's own business).
/// </remarks>
public interface IAudioVoiceSource
{
    /// <summary>1 (mono) or 2 (interleaved stereo). Must not change while playing.</summary>
    int Channels { get; }

    /// <summary>
    /// Writes up to <paramref name="frames"/> frames (interleaved when stereo) into <paramref name="destination"/>,
    /// which holds at least <c>frames * Channels</c> floats. Returns the number of frames written; returning fewer
    /// than requested means the source has ended and the voice stops after mixing them.
    /// </summary>
    int Read(Span<float> destination, int frames);
}

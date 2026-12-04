using Blitz.Net.Audio;

namespace Blitz.Net.Samples.Shared;

/// <summary>
/// A demo that makes sound. Hosts connect <see cref="Mixer"/> to the speakers: the desktop gallery through
/// OpenAL, the web gallery through <c>BlitzCanvas.AudioRender</c> (Web Audio). Headless runs leave it silent.
/// </summary>
public interface IAudioDemo
{
    AudioMixer Mixer { get; }
}

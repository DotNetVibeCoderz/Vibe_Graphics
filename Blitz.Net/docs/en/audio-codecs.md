# Audio codecs and streaming (OGG Vorbis, MP3, WAV)

`Blitz.Net.Audio.Codecs` adds compressed audio to the `Blitz.Net.Audio` mixer:
- **Fully decoded clips** for sound effects, resampled to the mixer rate.
- **`StreamingClip`** for music. It decodes a little at a time into a ring buffer, so a five-minute track uses about one second of PCM instead of 50 MB.

Decoding uses two MIT-licensed, fully managed libraries:
- [NVorbis](https://github.com/NVorbis/NVorbis) 0.10.5 (the latest stable release; 1.0 is still a prerelease)
- [NLayer](https://github.com/naudio/NLayer) 3.0.1

## Quick start

```csharp
using Blitz.Net.Assets;
using Blitz.Net.Audio;
using Blitz.Net.Audio.Codecs;

var mixer = new AudioMixer(48000);

// Short sounds: decode once, play many times.
AudioClip jump = AudioDecoder.Load("sfx/jump.ogg", mixer.SampleRate);
mixer.Play(jump);

// Music: stream it.
var music = StreamingClip.Open("music/theme.ogg", mixer.SampleRate, loop: true);
mixer.PlayMusic(music, crossfadeSeconds: 1f);

// Through the asset manager (format is sniffed, so .ogg, .mp3 and .wav all work).
var assets = new AssetManager().AddDirectory("Content").RegisterAudioCodecs(mixer.SampleRate);
var coin  = assets.Load<AudioClip>("sfx/coin.mp3");
var theme = assets.Load<EncodedAudio>("music/theme.ogg").CreateStream(mixer.SampleRate);
mixer.PlayMusic(theme);
// Dispose a StreamingClip when you are done with it (it owns a decoder and possibly a thread).
```

## Key concepts

- **Format detection:** `AudioDecoder.Detect(bytes)` recognises `OggS`, `RIFF…WAVE`, `ID3` and MPEG Layer III frame sync, so file extensions do not matter.
- **Decoders:** `IAudioStreamDecoder` yields interleaved floats at the file's own rate and channel count.
  - `AudioDecoder.Decode` drains one into an `AudioClip`: mono stays mono, and two or more channels become stereo (front left and right are kept). It then resamples linearly to the target rate.
- **`StreamingClip`** implements `IAudioVoiceSource`, the mixer's voice-source extension.
  - **Producer:** a background thread decodes and resamples 2048-frame chunks into a lock-free single-producer/single-consumer ring, then sleeps until the mixer consumes data.
  - **Gapless looping:** at end of file the decoder rewinds and the resampler keeps interpolating across the seam.
  - **Underruns:** if the producer ever falls behind, the mixer gets silence and `Underruns` counts it. The voice stays alive.
  - **Browser:** single-threaded WebAssembly has no threads, so `Read` tops the buffer up itself. Call `Pump()` from `Update` to move that work off the audio callback.
- **`EncodedAudio`** keeps a file compressed in memory, and can create any number of independent streams or a decoded clip.
- **Mixer extension:**
  - `AudioMixer.PlaySource(IAudioVoiceSource, PlayOptions)` and `AudioMixer.PlayMusic(IAudioVoiceSource, …)` play any pull source.
  - Volume, pan, fades, buses, priority, stop and spatial position work as for clips. Pitch and the `Loop` flag are ignored, because looping is the source's job.
  - Sources must deliver samples at the mixer rate.

## API overview

| Type / member | Purpose |
|---|---|
| `AudioDecoder.Load(path \| stream \| bytes, targetRate)` | Fully decode OGG/MP3/WAV to an `AudioClip` |
| `AudioDecoder.OpenDecoder(stream, format?, leaveOpen?)` | Pull decoder (`IAudioStreamDecoder`) |
| `AudioDecoder.Detect` / `FromExtension` | Format sniffing |
| `StreamingClip(decoder, mixerRate, loop, bufferSeconds, backgroundThread?)`, `StreamingClip.Open(...)` | Ring-buffered stream |
| `StreamingClip.Loop`, `Position`, `Duration`, `BufferedSeconds`, `Underruns`, `IsEnded`, `Pump()`, `Dispose()` | Control and diagnostics |
| `EncodedAudio.CreateStream(...)` / `Decode(...)` | In-memory compressed asset |
| `AssetManager.RegisterAudioCodecs(mixerRate)` | Loaders for `AudioClip` and `EncodedAudio` |
| `IAudioVoiceSource` + `AudioMixer.PlaySource` (in `Blitz.Net.Audio`) | Voice-source extension for any generated or streamed audio |

## Performance notes

- **Mixer:** `AudioMixer.Render` with a playing `StreamingClip` performs no allocations. A test checks this with a threaded stream.
- **`StreamingClip.Read`:** copies from the ring and signals the producer. It never blocks.
- **Decoding:** happens on the producer side. NVorbis and NLayer allocate a little internally there, never on the audio thread when threaded.
- **Buffer size:** the default ring is 1 second. Raise `bufferSeconds` if the game has long hitches, and lower it to save memory.
- **Resampling:** linear. That is fine for games. For mastering-grade conversion, resample offline.

## AOT and trimming

- **Packages:** NVorbis and NLayer are pure managed code with no reflection. A trimmed, self-contained publish of a test app produced **no trim warnings** and decoded both formats correctly.
- **Project flag:** the project itself is marked `IsAotCompatible`.

## Limitations

- **Formats:** only Vorbis is supported inside Ogg (Opus and FLAC are not), and only MPEG Layer III among MPEG audio. WAV comes through the core `WavCodec`.
- **Channels:** files with more than two channels keep their first two.
- **Seeking:** `StreamingClip` has no public seek. Create a new stream to restart, and dispose the old one.
- **Pitch:** streaming voices ignore pitch.
- **Fixtures:** the test fixtures were generated with ffmpeg from sine tones. See `tests/Blitz.Net.Audio.Codecs.Tests/Fixtures/README.md`.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

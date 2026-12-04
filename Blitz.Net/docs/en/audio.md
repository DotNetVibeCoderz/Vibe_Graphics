# Audio (`Blitz.Net.Audio`, `Blitz.Net.Audio.OpenAL`)

## What it is

`Blitz.Net.Audio` is a software audio engine written in plain managed C#. It needs nothing from the operating
system, so the same code runs on desktop, mobile, servers and WebAssembly. It contains:

- **`AudioMixer`**: a pull-based mixer with voices, buses, effects, spatial audio and meters.
- **`AudioClip`** and **`WavCodec`**: float PCM clips, read from PCM 8/16/24/32-bit and float WAV and written as PCM16 WAV.
- **Effects**: RBJ biquad filters, a 3-band `Equalizer`, a Freeverb-style `Reverb`, `Delay`/echo, a `Compressor`
  and a brick-wall `Limiter`.
- **Procedural sound**: `SfxSynth`, an sfxr-style generator for coin, jump, laser, explosion, hit, powerup and blip
  sounds from a seed, plus a small `StepSequencer` and `ToneGenerator` for chiptune background music. Together they
  give you sound with zero asset files.
- **Analysis**: peak/RMS meters on every bus, an `AudioScope` ring buffer of recent output, and an
  `Fft`/`SpectrumAnalyzer` for visualisers.

`Blitz.Net.Audio.OpenAL` is the desktop output backend. It streams the mixer to OpenAL Soft (through Silk.NET) on a
dedicated thread. If no device is available it falls back to a silent output.

## Quick start

```csharp
using Blitz.Net.Audio;
using Blitz.Net.Audio.OpenAL;

var mixer = new AudioMixer();                                   // 48 kHz stereo, limiter on master
using var output = OpenALAudioOutput.CreateOrFallback(mixer);   // never throws: falls back to NullAudioOutput

// Sounds without asset files
var coin = SfxSynth.Generate(SfxPreset.Coin, seed: 7);
var boom = SfxSynth.Generate(SfxPreset.Explosion, seed: 3);

// Background music from a step sequencer
var seq = new StepSequencer(bpm: 132);
seq.AddTrack(Waveform.Square, 0.20f).SetPattern("C5 . E5 . G5 . E5 . F5 . A5 . G5 _ . .");
seq.AddTrack(Waveform.Triangle, 0.35f).SetPattern("C3 _ _ _ C3 _ _ _ F3 _ _ _ G3 _ _ _");
seq.AddTrack(Waveform.Noise, 0.12f).SetPattern("x . . . X . . . x . x . X . . .");
mixer.PlayMusic(seq.Render(mixer.SampleRate), crossfadeSeconds: 0.5f);

// One-shots, controllable through a handle
VoiceHandle h = mixer.Play(coin, volume: 0.8f, pan: -0.3f, pitch: 1.2f);
h.SetPitch(1.5f);

// Spatial sound: the listener follows the camera, emitters follow entities
mixer.Listener.Position = camera.Position;
var engine = mixer.PlaySpatial(boom, enemy.Position, volume: 1f, loop: false);
engine.SetPosition(enemy.Position);  // call every frame for moving emitters

// Bus mixing and effects
mixer.Music.Volume = 0.6f;
mixer.Sfx.AddEffect(new Reverb(roomSize: 0.7f, wet: 0.25f));
mixer.Ui.Muted = true;

// Load WAV files at the mixer rate
var shot = WavCodec.Load("shot.wav", targetSampleRate: mixer.SampleRate);
```

### WebAssembly / custom hosts

Every host does the same thing: call `Render` from its audio callback.

```csharp
// e.g. called from a JS AudioWorklet through interop, 128 frames at a time
void OnAudioCallback(Span<float> interleavedStereo) => mixer.Render(interleavedStereo);
```

For tests and servers, `NullAudioOutput.Advance(seconds)` consumes audio manually, or you can call
`mixer.RenderOffline(seconds)` to get a clip (for example to write a WAV with `WavCodec.Save`).

## Key concepts

- **Pull model.** The mixer never owns a thread. The output backend asks for samples. This is why one mixer works
  with OpenAL, WebAudio and offline rendering.
- **Thread safety.** Game-thread calls such as `Play`, `VoiceHandle.*`, `StopAll` and `PlayMusic` add small structs
  to a command queue. The lock on that queue is held only for one struct copy or one pointer swap. `Render` applies
  the commands at the start of each block, so voice state is only ever touched by the audio thread. Bus volume and
  mute are atomic fields. Effect chains are copy-on-write arrays. Effect parameters mark a dirty flag, and the
  coefficients are recomputed at the start of the next block.
- **Voices** play a clip with volume, pan, pitch (linear-interpolation resampling), looping, fade-in, fade-out and
  `FadeTo`. A `VoiceHandle` is a struct with a unique 64-bit id. A stale handle is harmless: its calls are ignored.
  When the voice limit (`maxVoices`, default 64) is reached, a new sound steals the voice with the lowest
  `Priority`, then the oldest one. If every playing voice has a higher priority, the new sound is dropped.
- **Buses.** There is a Master bus plus Music, SFX and UI by default, and you can add more with `CreateBus("Ambience")`.
  The routing is a flat voice → bus → master graph. Each bus applies its effects, then its volume and mute, then its
  meter. Master applies its volume, then its effects, so the default `Limiter` sees the final signal and the output
  never clips.
- **Spatial audio.** `PlaySpatial` uses the 2D world positions of the listener and the emitter.
  `SpatialSettings` selects the attenuation model (`Inverse`, `Linear`, `Exponential`, `None`), `MinDistance`,
  `MaxDistance`, `Rolloff` and `PanStrength`. Panning is constant power, using the sine of the horizontal angle. When
  a voice is fully attenuated, the mixer keeps its playhead moving but skips mixing it (a virtual voice).
- **Clicks.** Gains ramp linearly across each block, fades are per sample, and `SfxSynth` and the sequencer add
  short declick ramps.

## API overview

| Type | Purpose |
|---|---|
| `AudioMixer` | `Render(Span<float>)`, `Play`, `PlaySpatial`, `PlayMusic`/`StopMusic`, `StopAll`, `CreateBus`/`GetBus`, `Master`/`Music`/`Sfx`/`Ui`, `Listener`, `Scope`, `Paused`, `RenderOffline`, `Prepare(clip)` |
| `VoiceHandle` | `Stop(fade)`, `SetVolume`, `SetPan`, `SetPitch`, `SetPaused`, `SetLoop`, `FadeTo`, `SetPosition`, `IsPlaying` |
| `PlayOptions` | Volume, Pan, Pitch, Loop, FadeIn, Bus, Priority, StartTime |
| `AudioBus` | `Volume`/`VolumeDb`, `Muted`, `AddEffect`/`RemoveEffect`/`GetEffect<T>`, `Meter` |
| `AudioMeter` | `PeakLeft/Right`, `RmsLeft/Right`, `Peak`, `Rms` |
| `AudioClip` | Float PCM (mono/stereo), `Resample`, `ToMono`, `Normalize`, `Duration` |
| `WavCodec` | `Load`/`Read` (PCM 8/16/24/32, float 32/64, extensible), `Save`/`Write` (PCM16) |
| `BiquadFilter`, `BiquadCoefficients` | Low/high/band pass, notch, all pass, peaking, shelves; `Magnitude(freq)` response |
| `Equalizer` | Low shelf + peaking mid + high shelf |
| `Reverb` | Freeverb: RoomSize, Damping, Wet, Dry, Width |
| `Delay` | Time, Feedback, Mix, Tone, PingPong |
| `Compressor` / `Limiter` | Dynamics; the limiter guarantees \|out\| ≤ Ceiling |
| `AudioListener`, `SpatialSettings`, `SpatialMath` | Spatial audio |
| `SfxSynth`, `SfxParams`, `SfxPreset` | Procedural SFX (`Generate(preset, seed)`, `Roll`, `Render`) |
| `StepSequencer`, `SequencerTrack`, `ToneGenerator` | Chiptune music and tones; note names such as `C4`, `F#3`, `Bb2` |
| `AudioScope`, `SpectrumAnalyzer`, `Fft` | Visualisers (`CopyLatest`, `Analyze`, `GetBands`) |
| `IAudioOutput`, `NullAudioOutput`, `OpenALAudioOutput` | Host backends |

## Performance notes

- `Render` does not allocate. A test measures `GC.GetAllocatedBytesForCurrentThread` across 200 renders with
  reverb, EQ, delay, compressor, music, spatial and pitched voices, and requires 0 bytes. Voices, bus buffers and
  command arrays are preallocated.
- Audio is processed in blocks of up to 512 frames. Each voice costs one linear interpolation and two
  multiply-adds per frame.
- Load clips at the mixer rate (`WavCodec.Load(path, mixer.SampleRate)` or `mixer.Prepare(clip)`). Clips at other
  rates still play at the correct speed.
- The OpenAL backend defaults to 4 × 512-frame buffers, about 43 ms of latency at 48 kHz. Use `bufferFrames` and
  `bufferCount` to trade latency for robustness. `Underruns` counts how many times the queue ran dry.
- `Compressor` computes in dB for every sample, so it costs more than the other effects. Use one per bus, not one per voice.

## Limitations

- There is no streaming decoder for long music files: clips are fully decoded in memory, and only WAV is supported.
  OGG and MP3 are not.
- Bus routing is flat: you cannot route a bus into another bus, and there are no sends.
- Spatial audio is 2D: there is no Doppler, occlusion or HRTF.
- Pitch uses linear interpolation, which can alias with large upward pitch shifts. `AudioClip.Resample` is also
  linear.
- The mixer outputs stereo only (no surround).
- `OpenALAudioOutput` converts to 16-bit PCM. It handles a missing device at start, but it does not switch devices
  when one is hot-plugged.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

# Audio (`Blitz.Net.Audio`, `Blitz.Net.Audio.OpenAL`)

## Apa ini

`Blitz.Net.Audio` adalah mesin audio software yang ditulis sepenuhnya dalam C# managed. Modul ini tidak bergantung
pada sistem operasi, jadi kode yang sama berjalan di desktop, mobile, server, dan WebAssembly. Isinya:

- **`AudioMixer`**: mixer bermodel *pull* dengan voice, bus, efek, audio spasial, dan meter.
- **`AudioClip`** dan **`WavCodec`**: klip PCM float. Bisa membaca WAV PCM 8/16/24/32-bit dan float, serta menulis WAV PCM16.
- **Efek**: filter biquad RBJ, `Equalizer` 3-band, `Reverb` ala Freeverb, `Delay`/echo, `Compressor`, dan
  `Limiter` brick-wall.
- **Suara prosedural**: `SfxSynth`, generator ala sfxr untuk suara koin, lompat, laser, ledakan, pukulan, powerup,
  dan blip dari sebuah *seed*. Ada juga `StepSequencer` dan `ToneGenerator` untuk musik latar chiptune. Dengan
  keduanya, game bisa bersuara tanpa satu pun file aset.
- **Analisis**: meter peak/RMS di setiap bus, ring buffer `AudioScope` berisi output terakhir, serta
  `Fft`/`SpectrumAnalyzer` untuk visualisasi.

`Blitz.Net.Audio.OpenAL` adalah backend output untuk desktop. Backend ini mengalirkan audio dari mixer ke OpenAL
Soft (lewat Silk.NET) di thread khusus. Kalau perangkat audio tidak ada, backend otomatis beralih ke output senyap.

## Mulai cepat

```csharp
using Blitz.Net.Audio;
using Blitz.Net.Audio.OpenAL;

var mixer = new AudioMixer();                                   // 48 kHz stereo, limiter di master
using var output = OpenALAudioOutput.CreateOrFallback(mixer);   // tidak pernah melempar: fallback ke NullAudioOutput

// Suara tanpa file aset
var koin = SfxSynth.Generate(SfxPreset.Coin, seed: 7);
var ledakan = SfxSynth.Generate(SfxPreset.Explosion, seed: 3);

// Musik latar dari step sequencer
var seq = new StepSequencer(bpm: 132);
seq.AddTrack(Waveform.Square, 0.20f).SetPattern("C5 . E5 . G5 . E5 . F5 . A5 . G5 _ . .");
seq.AddTrack(Waveform.Triangle, 0.35f).SetPattern("C3 _ _ _ C3 _ _ _ F3 _ _ _ G3 _ _ _");
seq.AddTrack(Waveform.Noise, 0.12f).SetPattern("x . . . X . . . x . x . X . . .");
mixer.PlayMusic(seq.Render(mixer.SampleRate), crossfadeSeconds: 0.5f);

// Suara sekali main, bisa dikontrol lewat handle
VoiceHandle h = mixer.Play(koin, volume: 0.8f, pan: -0.3f, pitch: 1.2f);
h.SetPitch(1.5f);

// Suara spasial: listener mengikuti kamera, emitter mengikuti entitas
mixer.Listener.Position = camera.Position;
var mesin = mixer.PlaySpatial(ledakan, musuh.Position);
mesin.SetPosition(musuh.Position);  // panggil tiap frame untuk sumber suara yang bergerak

// Mixing bus dan efek
mixer.Music.Volume = 0.6f;
mixer.Sfx.AddEffect(new Reverb(roomSize: 0.7f, wet: 0.25f));
mixer.Ui.Muted = true;

// Muat WAV langsung di sample rate mixer
var tembakan = WavCodec.Load("shot.wav", targetSampleRate: mixer.SampleRate);
```

### WebAssembly / host lain

Semua host bekerja dengan cara yang sama: panggil `Render` dari callback audionya.

```csharp
// misalnya dipanggil dari AudioWorklet JS lewat interop, 128 frame sekali panggil
void OnAudioCallback(Span<float> interleavedStereo) => mixer.Render(interleavedStereo);
```

Untuk tes dan server, pakai `NullAudioOutput.Advance(detik)` untuk "mengonsumsi" audio secara manual, atau
`mixer.RenderOffline(detik)` untuk mendapatkan klip (misalnya lalu disimpan dengan `WavCodec.Save`).

## Konsep utama

- **Model pull.** Mixer tidak punya thread sendiri. Backend outputlah yang meminta sampel. Karena itu satu mixer
  yang sama bisa dipakai untuk OpenAL, WebAudio, maupun render offline.
- **Keamanan thread.** Panggilan dari thread game (`Play`, `VoiceHandle.*`, `StopAll`, `PlayMusic`) hanya
  menambahkan struct kecil ke antrean perintah. Lock antrean itu cuma dipegang selama satu penyalinan struct atau
  satu pertukaran pointer. `Render` menerapkan semua perintah di awal tiap blok, jadi state voice hanya diubah oleh
  thread audio. Volume dan mute bus berupa field atomik. Rantai efek berupa array *copy-on-write*. Mengubah
  parameter efek hanya memberi tanda *dirty*, lalu koefisiennya dihitung ulang di awal blok berikutnya.
- **Voice** memutar klip dengan volume, pan, pitch (resampling interpolasi linear), loop, fade-in, fade-out, dan
  `FadeTo`. `VoiceHandle` adalah struct dengan id 64-bit yang unik. Handle yang sudah basi aman dipakai: semua
  panggilannya diabaikan. Kalau batas voice (`maxVoices`, default 64) tercapai, suara baru mencuri voice dengan
  `Priority` terendah, lalu yang paling lama. Kalau semua voice yang sedang main prioritasnya lebih tinggi, suara
  baru dibuang.
- **Bus.** Secara default ada Master, ditambah Music, SFX, dan UI. Bus lain bisa ditambah dengan
  `CreateBus("Ambience")`. Rutenya datar: voice → bus → master. Setiap bus menerapkan efeknya, lalu volume dan mute,
  lalu meternya. Master menerapkan volume dulu, baru efeknya. Dengan begitu `Limiter` bawaan melihat sinyal akhir,
  dan output tidak pernah *clipping*.
- **Audio spasial.** `PlaySpatial` memakai posisi 2D dunia dari listener dan emitter. `SpatialSettings` mengatur
  model atenuasi (`Inverse`, `Linear`, `Exponential`, `None`), `MinDistance`, `MaxDistance`, `Rolloff`, dan
  `PanStrength`. Panning-nya *constant power* berdasarkan sinus sudut horizontal. Voice yang teratenuasi sepenuhnya
  tetap berjalan posisinya tetapi tidak di-mix (*virtual voice*).
- **Anti klik.** Gain di-ramp linear di setiap blok, fade dihitung per sampel, dan `SfxSynth` serta sequencer
  memberi ramp pendek di awal dan akhir nada.

## Ringkasan API

| Tipe | Kegunaan |
|---|---|
| `AudioMixer` | `Render(Span<float>)`, `Play`, `PlaySpatial`, `PlayMusic`/`StopMusic`, `StopAll`, `CreateBus`/`GetBus`, `Master`/`Music`/`Sfx`/`Ui`, `Listener`, `Scope`, `Paused`, `RenderOffline`, `Prepare(clip)` |
| `VoiceHandle` | `Stop(fade)`, `SetVolume`, `SetPan`, `SetPitch`, `SetPaused`, `SetLoop`, `FadeTo`, `SetPosition`, `IsPlaying` |
| `PlayOptions` | Volume, Pan, Pitch, Loop, FadeIn, Bus, Priority, StartTime |
| `AudioBus` | `Volume`/`VolumeDb`, `Muted`, `AddEffect`/`RemoveEffect`/`GetEffect<T>`, `Meter` |
| `AudioMeter` | `PeakLeft/Right`, `RmsLeft/Right`, `Peak`, `Rms` |
| `AudioClip` | PCM float (mono/stereo), `Resample`, `ToMono`, `Normalize`, `Duration` |
| `WavCodec` | `Load`/`Read` (PCM 8/16/24/32, float 32/64, extensible), `Save`/`Write` (PCM16) |
| `BiquadFilter`, `BiquadCoefficients` | Low/high/band pass, notch, all pass, peaking, shelf; respons `Magnitude(freq)` |
| `Equalizer` | Low shelf + peaking mid + high shelf |
| `Reverb` | Freeverb: RoomSize, Damping, Wet, Dry, Width |
| `Delay` | Time, Feedback, Mix, Tone, PingPong |
| `Compressor` / `Limiter` | Dinamika; limiter menjamin \|out\| ≤ Ceiling |
| `AudioListener`, `SpatialSettings`, `SpatialMath` | Audio spasial |
| `SfxSynth`, `SfxParams`, `SfxPreset` | SFX prosedural (`Generate(preset, seed)`, `Roll`, `Render`) |
| `StepSequencer`, `SequencerTrack`, `ToneGenerator` | Musik chiptune dan nada; nama not seperti `C4`, `F#3`, `Bb2` |
| `AudioScope`, `SpectrumAnalyzer`, `Fft` | Visualisasi (`CopyLatest`, `Analyze`, `GetBands`) |
| `IAudioOutput`, `NullAudioOutput`, `OpenALAudioOutput` | Backend host |

## Catatan performa

- `Render` tidak melakukan alokasi. Ada tes yang mengukur `GC.GetAllocatedBytesForCurrentThread` selama 200 kali
  render dengan reverb, EQ, delay, compressor, musik, voice spasial, dan voice ber-pitch, dan hasilnya harus 0 byte.
  Voice, buffer bus, dan array perintah semuanya dialokasikan di awal.
- Audio diproses dalam blok maksimal 512 frame. Biaya tiap voice per frame hanya satu interpolasi linear dan dua
  operasi multiply-add.
- Muat klip di sample rate mixer (`WavCodec.Load(path, mixer.SampleRate)` atau `mixer.Prepare(clip)`). Klip dengan
  rate lain tetap diputar dengan kecepatan yang benar.
- Backend OpenAL secara default memakai 4 × buffer 512 frame, sekitar 43 ms latensi di 48 kHz. Atur `bufferFrames`
  dan `bufferCount` untuk menyeimbangkan latensi dan ketahanan. `Underruns` menghitung berapa kali antrean kosong.
- `Compressor` menghitung dalam dB untuk setiap sampel, jadi lebih mahal daripada efek lain. Pakai satu per bus,
  bukan satu per voice.

## Keterbatasan

- Belum ada decoder streaming untuk file musik panjang: klip didekode penuh ke memori, dan formatnya baru WAV.
  OGG dan MP3 belum didukung.
- Rute bus masih datar: bus tidak bisa dialirkan ke bus lain, dan belum ada *send*.
- Audio spasial masih 2D: belum ada Doppler, oklusi, atau HRTF.
- Pitch memakai interpolasi linear, jadi bisa muncul aliasing saat pitch dinaikkan jauh. `AudioClip.Resample` juga
  linear.
- Output mixer hanya stereo (belum surround).
- `OpenALAudioOutput` mengonversi ke PCM 16-bit. Backend ini menangani perangkat yang tidak ada saat start, tetapi
  belum bisa pindah perangkat saat ada perangkat yang dicolok atau dicabut.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

# Codec audio dan streaming (OGG Vorbis, MP3, WAV)

`Blitz.Net.Audio.Codecs` menambahkan dukungan audio terkompresi ke mixer `Blitz.Net.Audio`:
- **Clip yang didekode penuh** untuk efek suara, di-resample ke sample rate mixer.
- **`StreamingClip`** untuk musik. Musik didekode sedikit demi sedikit ke ring buffer, jadi lagu lima menit cukup memakai sekitar satu detik PCM, bukan 50 MB.

Decoding memakai dua library managed berlisensi MIT:
- [NVorbis](https://github.com/NVorbis/NVorbis) 0.10.5 (rilis stabil terbaru; versi 1.0 masih prerelease)
- [NLayer](https://github.com/naudio/NLayer) 3.0.1

## Mulai cepat

```csharp
using Blitz.Net.Assets;
using Blitz.Net.Audio;
using Blitz.Net.Audio.Codecs;

var mixer = new AudioMixer(48000);

// Suara pendek: dekode sekali, putar berkali-kali.
AudioClip lompat = AudioDecoder.Load("sfx/jump.ogg", mixer.SampleRate);
mixer.Play(lompat);

// Musik: di-stream.
var musik = StreamingClip.Open("music/theme.ogg", mixer.SampleRate, loop: true);
mixer.PlayMusic(musik, crossfadeSeconds: 1f);

// Lewat asset manager (format dideteksi dari isi file, jadi .ogg, .mp3, dan .wav semuanya bisa).
var assets = new AssetManager().AddDirectory("Content").RegisterAudioCodecs(mixer.SampleRate);
var koin  = assets.Load<AudioClip>("sfx/coin.mp3");
var tema  = assets.Load<EncodedAudio>("music/theme.ogg").CreateStream(mixer.SampleRate);
mixer.PlayMusic(tema);
// Panggil Dispose pada StreamingClip setelah selesai (ia memegang decoder dan mungkin sebuah thread).
```

## Konsep utama

- **Deteksi format:** `AudioDecoder.Detect(bytes)` mengenali `OggS`, `RIFF…WAVE`, `ID3`, dan frame sync MPEG Layer III, jadi ekstensi file tidak berpengaruh.
- **Decoder:** `IAudioStreamDecoder` menghasilkan float interleaved pada sample rate dan jumlah kanal asli file.
  - `AudioDecoder.Decode` menguras decoder menjadi `AudioClip`: mono tetap mono, dan dua kanal atau lebih menjadi stereo (kiri dan kanan depan yang disimpan). Setelah itu clip di-resample secara linear ke rate tujuan.
- **`StreamingClip`** mengimplementasikan `IAudioVoiceSource`, ekstensi voice source pada mixer.
  - **Producer:** thread latar mendekode dan me-resample potongan 2048 frame ke ring buffer lock-free (satu produsen, satu konsumen), lalu tidur sampai mixer memakai datanya.
  - **Loop tanpa jeda:** di akhir file decoder diputar balik ke awal, dan resampler tetap menginterpolasi melewati sambungannya.
  - **Underrun:** bila producer sempat tertinggal, mixer mendapat hening dan `Underruns` mencatatnya. Voice tetap hidup.
  - **Browser:** WebAssembly single-thread tidak punya thread, jadi `Read` mengisi buffer sendiri. Panggil `Pump()` dari `Update` untuk memindahkan pekerjaan itu keluar dari callback audio.
- **`EncodedAudio`** menyimpan file tetap terkompresi di memori. Dari situ bisa dibuat stream independen sebanyak apa pun, atau clip yang sudah didekode.
- **Ekstensi mixer:**
  - `AudioMixer.PlaySource(IAudioVoiceSource, PlayOptions)` dan `AudioMixer.PlayMusic(IAudioVoiceSource, …)` memutar sumber pull apa pun.
  - Volume, pan, fade, bus, prioritas, stop, dan posisi spasial bekerja seperti pada clip. Pitch dan flag `Loop` diabaikan, karena looping menjadi urusan sumbernya.
  - Sumber wajib mengirim sampel pada sample rate mixer.

## Ringkasan API

| Tipe / anggota | Kegunaan |
|---|---|
| `AudioDecoder.Load(path \| stream \| bytes, targetRate)` | Dekode penuh OGG/MP3/WAV menjadi `AudioClip` |
| `AudioDecoder.OpenDecoder(stream, format?, leaveOpen?)` | Decoder pull (`IAudioStreamDecoder`) |
| `AudioDecoder.Detect` / `FromExtension` | Deteksi format |
| `StreamingClip(decoder, mixerRate, loop, bufferSeconds, backgroundThread?)`, `StreamingClip.Open(...)` | Stream dengan ring buffer |
| `StreamingClip.Loop`, `Position`, `Duration`, `BufferedSeconds`, `Underruns`, `IsEnded`, `Pump()`, `Dispose()` | Kontrol dan diagnostik |
| `EncodedAudio.CreateStream(...)` / `Decode(...)` | Aset terkompresi di memori |
| `AssetManager.RegisterAudioCodecs(mixerRate)` | Loader untuk `AudioClip` dan `EncodedAudio` |
| `IAudioVoiceSource` + `AudioMixer.PlaySource` (di `Blitz.Net.Audio`) | Ekstensi voice source untuk audio hasil generate atau streaming |

## Catatan performa

- **Mixer:** `AudioMixer.Render` yang sedang memutar `StreamingClip` tidak mengalokasikan memori. Hal ini diuji dengan stream yang memakai thread.
- **`StreamingClip.Read`:** hanya menyalin dari ring dan memberi sinyal ke producer. Ia tidak pernah memblokir.
- **Decoding:** terjadi di sisi producer. NVorbis dan NLayer mengalokasikan sedikit memori secara internal di sana, tidak pernah di thread audio saat mode thread dipakai.
- **Ukuran buffer:** ring default berukuran 1 detik. Naikkan `bufferSeconds` jika game sering tersendat lama, dan turunkan untuk menghemat memori.
- **Resampling:** linear. Cukup untuk game. Untuk konversi berkualitas mastering, lakukan resample secara offline.

## AOT dan trimming

- **Paket:** NVorbis dan NLayer sepenuhnya kode managed tanpa reflection. Publish self-contained yang di-trim untuk aplikasi uji **tidak menghasilkan peringatan trim** dan mendekode kedua format dengan benar.
- **Flag proyek:** proyek ini sendiri ditandai `IsAotCompatible`.

## Keterbatasan

- **Format:** di dalam Ogg hanya Vorbis yang didukung (Opus dan FLAC tidak), dan dari audio MPEG hanya Layer III. WAV lewat `WavCodec` milik core.
- **Kanal:** file dengan lebih dari dua kanal hanya disimpan dua kanal pertamanya.
- **Seek:** `StreamingClip` belum punya seek publik. Untuk mengulang dari awal, buat stream baru dan dispose stream lama.
- **Pitch:** voice streaming mengabaikan pitch.
- **Fixture:** fixture uji dibuat dengan ffmpeg dari nada sinus. Lihat `tests/Blitz.Net.Audio.Codecs.Tests/Fixtures/README.md`.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

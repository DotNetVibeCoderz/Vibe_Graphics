# Host: desktop, web, dan headless

Sebuah `Game` tidak pernah berbicara langsung dengan jendela, browser, atau sound card. **Host** yang memegang jam, meneruskan input, menampilkan `Framebuffer`, dan, jika Anda ingin suara, menarik sampel dari `AudioMixer`. Class game yang sama berjalan tanpa perubahan di ketiga host.

| Host | Paket | Platform |
|---|---|---|
| Desktop | `Blitz.Net.Avalonia` | Windows, Linux, macOS |
| Web | `Blitz.Net.Blazor` | browser modern apa pun (WebAssembly) |
| Headless | core | test, CI, server, tool screenshot |

## Desktop (Avalonia)

Pakai sebagai jendela mandiri:

```csharp
return BlitzDesktop.Run(() => new MyGame(), args, new DesktopOptions
{
    WindowScale = 2,               // initial window = framebuffer × 2
    ScaleMode = ScaleMode.Integer, // Fit | Integer | Stretch | Resize
    Resizable = true,
    F11Fullscreen = true,
});
```

Atau sematkan ke UI Avalonia Anda sendiri (editor, launcher, tool):

```csharp
var view = new BlitzView { Game = new MyGame(), ScaleMode = ScaleMode.Fit, IsRunning = true };
view.Ticked += game => statusText.Text = $"{game.Stats.Fps:0} FPS";
view.ExitRequested += () => window.Close();
```

Cara kerja host desktop:
- **Frame pacing.** `BlitzView` menggerakkan loop dari `RequestAnimationFrame` milik Avalonia, sehingga mengikuti vsync compositor.
- **Presenting.** Framebuffer disalin ke `WriteableBitmap` dengan satu memcpy, karena layout pikselnya sama.
- **Input.** Tombol, mouse, dan wheel diteruskan dalam koordinat framebuffer.

| `ScaleMode` | Perilaku |
|---|---|
| `Fit` | skala seragam dengan letterbox |
| `Integer` | skala bilangan bulat terbesar (pixel art tetap tajam) |
| `Stretch` | memenuhi area, tidak seragam |
| `Resize` | framebuffer mengikuti ukuran control ÷ `PixelScale` (untuk tool dan UI yang bisa diubah ukurannya) |

**Suara** disalurkan lewat OpenAL:

```csharp
var mixer = new AudioMixer();
using var output = OpenALAudioOutput.CreateOrFallback(mixer);   // silent fallback when there is no device
```

## Web (Blazor WebAssembly)

```razor
<BlitzCanvas Game="_game" Class="game" Fit="true" AutoFocus="true" Running="@_running"
             AudioRender="span => _mixer.Render(span)" AfterFrame="OnFrame" />

@code {
    private readonly MyGame _game = new();
}
```

| Parameter | Fungsi |
|---|---|
| `Game` | game yang dijalankan (bisa diganti kapan saja) |
| `Fit` | scaling `object-fit: contain` dengan rendering pixelated |
| `Running` | pause dan lanjutkan loop |
| `AudioRender`, `AudioSampleRate` | Web Audio menarik float stereo interleaved dari mixer Anda |
| `AfterFrame` | callback setelah setiap frame (untuk HUD di luar canvas) |
| `OnTick` | event async per frame; menyebabkan render ulang komponen induk, jadi lebih baik pakai `AfterFrame` |

Cara kerjanya:
- **Frame loop.** `blitz.js` menjalankan `requestAnimationFrame` dan memanggil .NET sekali per frame.
- **Presenting.** Framebuffer dikirim lewat `[JSImport]` sebagai `MemoryView` di atas memori WASM dan disalin langsung ke `ImageData`. Tidak ada JSON, base64, atau interop per piksel.
- **Input.** Keyboard, mouse, wheel, sentuhan, dan input teks diteruskan.
- **Audio.** Audio dimulai setelah gestur pengguna pertama, sebagaimana disyaratkan browser.

Catatan untuk browser:
- **Tanpa thread.** `JobScheduler.Enabled` bernilai `false`, sehingga paralelisme engine otomatis kembali ke loop single-thread.
- **Modul native.** Modul Rust tidak dipakai, dan setiap modul kembali ke implementasi managed-nya.
- **Build lebih cepat.** Untuk performa lebih tinggi, pasang `wasm-tools` dan publish dengan `-p:RunAOTCompilation=true`. Galeri memakai `-p:BlitzWasmAot=true`. SIMD aktif secara default di template.

## Headless

```csharp
using var game = new MyGame();
game.RunHeadless(frames: 120, frameSeconds: 1 / 60.0);  // Initialize + 120 ticks, no window
game.SaveScreenshot("frame.png");
Console.WriteLine($"{game.Stats.AverageFrameMs:0.00} ms/frame");
```

Gerakkan input di test dengan `game.Input.SetKey(Keys.Right, true)`, `SetMousePosition`, `SetMouseButton`, lalu panggil `game.Tick(dt)`. Karena rendering bersifat deterministik, screenshot bisa dibandingkan piksel demi piksel di CI. Test engine itu sendiri dan screenshot galeri pada dokumentasi ini dihasilkan dengan cara tersebut.

## Menulis host sendiri

Sebuah host hanya perlu melakukan empat hal:

1. Meneruskan input ke `game.Input` (`SetKey`, `SetMousePosition`, `SetMouseButton`, `AddText`, …). Ini thread-safe.
2. Memanggil `game.Tick(elapsedSeconds)` sekali per frame.
3. Menampilkan `game.Framebuffer.Pixels`: RGBA8888 premultiplied, `Width × Height`, row-major.
4. Menghormati `game.ExitRequested`.

Memanggil `mixer.Render(span)` dari callback audio tidak mengalokasikan memori dan aman dipanggil dari thread lain.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

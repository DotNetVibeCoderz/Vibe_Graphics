# Hosts: desktop, web and headless

A `Game` never talks to a window, a browser or a sound card directly. A **host** owns the clock, forwards input, presents `Framebuffer` and, if you want sound, pulls samples from an `AudioMixer`. The same game class runs unchanged in all three hosts.

| Host | Package | Platforms |
|---|---|---|
| Desktop | `Blitz.Net.Avalonia` | Windows, Linux, macOS |
| Web | `Blitz.Net.Blazor` | any modern browser (WebAssembly) |
| Headless | core | tests, CI, servers, screenshot tools |

## Desktop (Avalonia)

Use it as a standalone window:

```csharp
return BlitzDesktop.Run(() => new MyGame(), args, new DesktopOptions
{
    WindowScale = 2,               // initial window = framebuffer × 2
    ScaleMode = ScaleMode.Integer, // Fit | Integer | Stretch | Resize
    Resizable = true,
    F11Fullscreen = true,
});
```

Or embed it in your own Avalonia UI (an editor, a launcher, a tool):

```csharp
var view = new BlitzView { Game = new MyGame(), ScaleMode = ScaleMode.Fit, IsRunning = true };
view.Ticked += game => statusText.Text = $"{game.Stats.Fps:0} FPS";
view.ExitRequested += () => window.Close();
```

How the desktop host works:
- **Frame pacing.** `BlitzView` drives the loop from Avalonia's `RequestAnimationFrame`, so it follows the compositor's vsync.
- **Presenting.** It copies the framebuffer into a `WriteableBitmap` with one memcpy, because the pixel layouts match.
- **Input.** Keys, mouse and wheel are forwarded in framebuffer coordinates.

| `ScaleMode` | Behaviour |
|---|---|
| `Fit` | uniform scale, letterboxed |
| `Integer` | largest whole-number scale (crisp pixel art) |
| `Stretch` | fill, non-uniform |
| `Resize` | the framebuffer follows the control size ÷ `PixelScale` (for tools and resizable UIs) |

**Sound** goes through OpenAL:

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

| Parameter | Purpose |
|---|---|
| `Game` | the game to run (swap it at any time) |
| `Fit` | `object-fit: contain` scaling with pixelated rendering |
| `Running` | pause and resume the loop |
| `AudioRender`, `AudioSampleRate` | Web Audio pulls interleaved stereo floats from your mixer |
| `AfterFrame` | callback after every frame (for HUDs outside the canvas) |
| `OnTick` | async event per frame; costs a render of the parent, so prefer `AfterFrame` |

How it works:
- **Frame loop.** `blitz.js` runs `requestAnimationFrame` and calls into .NET once per frame.
- **Presenting.** The framebuffer is passed through `[JSImport]` as a `MemoryView` over WASM memory and copied straight into `ImageData`. There is no JSON, base64 or per-pixel interop.
- **Input.** Keyboard, mouse, wheel, touch and text input are forwarded.
- **Audio.** Audio starts after the first user gesture, as browsers require.

Notes for the browser:
- **No threads.** `JobScheduler.Enabled` is `false`, so engine parallelism falls back to single-threaded loops automatically.
- **Native module.** The Rust module is not used, and every module falls back to its managed implementation.
- **Faster builds.** For more speed, install `wasm-tools` and publish with `-p:RunAOTCompilation=true`. The gallery uses `-p:BlitzWasmAot=true`. SIMD is on by default in the templates.

## Headless

```csharp
using var game = new MyGame();
game.RunHeadless(frames: 120, frameSeconds: 1 / 60.0);  // Initialize + 120 ticks, no window
game.SaveScreenshot("frame.png");
Console.WriteLine($"{game.Stats.AverageFrameMs:0.00} ms/frame");
```

Drive input in tests with `game.Input.SetKey(Keys.Right, true)`, `SetMousePosition`, `SetMouseButton`, then call `game.Tick(dt)`. Because rendering is deterministic, screenshots can be compared pixel for pixel in CI. The engine's own tests and the gallery screenshots in these docs were produced this way.

## Writing your own host

A host only has to do four things:

1. Forward input to `game.Input` (`SetKey`, `SetMousePosition`, `SetMouseButton`, `AddText`, …). This is thread-safe.
2. Call `game.Tick(elapsedSeconds)` once per frame.
3. Present `game.Framebuffer.Pixels`: premultiplied RGBA8888, `Width × Height`, row-major.
4. Honour `game.ExitRequested`.

Calling `mixer.Render(span)` from an audio callback is allocation-free and safe to call from another thread.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

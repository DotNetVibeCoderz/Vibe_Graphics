# Mobile: Android and iOS (`Blitz.Net.Mobile`, `Blitz.Net.Android`, `Blitz.Net.iOS`)

## What it is

Blitz.Net games run on phones and tablets through Avalonia's mobile backends, reusing the same `BlitzView` control
as the desktop host. Three packages make up the mobile layer:

- **`Blitz.Net.Mobile`** (plain `net10.0`, AOT compatible, runs everywhere including the browser):
  - touch-first controls drawn with `SpriteBatch`: `VirtualJoystick` (fixed or floating, with dead zone), `TouchButton`
    and `DPad`, all mapped to `InputMap` actions so `Input.IsActionPressed("jump")` keeps working;
  - a `GestureRecognizer` for tap, double tap, long press, swipe, pan and pinch (scale and rotation);
  - `ScreenInfo` (safe-area insets, density, orientation) and `AppLifecycle` (background / foreground, audio pause).
- **`Blitz.Net.Android`** (`net10.0-android`): `BlitzActivity<TApp>` (immersive full screen, screen kept awake, pause
  on background), `MobileGameView`, and `AndroidAudioOutput` (low-latency float `AudioTrack`).
- **`Blitz.Net.iOS`** (`net10.0-ios`): `MobileGameView`, `BlitzIOS.ConfigureForGames()` (keep awake, lifecycle) and
  `AppleAudioOutput` (`AVAudioEngine` + `AVAudioSourceNode`).

The core `InputState` has multi-touch too: `Input.Touches` lists every finger with an id, position, start position,
delta and phase. The first finger also drives the mouse, so mouse-driven games work on touch screens unchanged.
`BlitzView` forwards Avalonia touch pointers with their ids, which covers Windows touch screens as well.

![Touch controls demo](../images/demo-touch.png)

Running on an Android emulator (Pixel 6, API 35), Release build:

![Android gallery picker](../images/mobile-android-gallery.png)
![Touch demo on Android](../images/mobile-android-touch.png)
![Platformer with a touch overlay on Android](../images/mobile-android-platformer.png)

## Quick start

Create a project from the template (Android head, iOS head, desktop test head and a shared game project):

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-mobile -n StarRunner
cd StarRunner
dotnet run --project StarRunner.Desktop                                   # test with the mouse
dotnet build StarRunner.Android -t:Run -f net10.0-android                 # device or emulator
dotnet publish StarRunner.Android -c Release -f net10.0-android -p:AndroidPackageFormat=apk
```

Touch controls inside a game:

```csharp
using Blitz.Net.Mobile;

public sealed class MyGame : Game
{
    private TouchControlsOverlay _touch = null!;

    protected override void Initialize()
    {
        _touch = new TouchControlsOverlay();
        _touch.Add(new VirtualJoystick());                                   // drives MoveVector() and left/right/up/down
        _touch.Add(new TouchButton("JUMP", "jump") { Anchor = ControlAnchor.BottomRight, Offset = new(80, 80) });
    }

    protected override void Update(in GameTime time)
    {
        _touch.Update(this, time.Total);                                     // first thing in Update
        var move = Input.MoveVector();                                       // keyboard, gamepad and joystick
        if (Input.IsActionPressed("jump")) Jump();
        if (_touch.Gestures.TryGet(GestureType.Swipe, out var swipe)) Dash(swipe.Direction);
        Camera.Zoom *= _touch.Gestures.PinchScale;
    }

    protected override void Draw(in GameTime time)
    {
        base.Draw(time);
        _touch.Draw(Batch, Framebuffer);                                     // last thing in Draw
    }
}
```

Hosting on Android (Avalonia single-view app):

```csharp
public sealed class App : Avalonia.Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime single)
            single.MainView = new MobileGameView { Game = new MyGame() };
        base.OnFrameworkInitializationCompleted();
    }
}

[Activity(MainLauncher = true, Theme = "@style/BlitzTheme", ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode)]
public sealed class MainActivity : BlitzActivity<App> { }
```

Sound: `AndroidAudioOutput.CreateOrFallback(mixer)` or `AppleAudioOutput.CreateOrFallback(mixer)`. Both register the
output with `MobilePlatform.Lifecycle`, so it stops in the background and restarts in the foreground.

## Key concepts

- **Touch phases.** Each frame a finger is `Began`, `Moved`, `Stationary`, `Ended` or `Canceled`. A tap shorter than
  one frame still reports `Began` and then `Ended` on the next frame, so it is never lost.
- **Captured fingers.** The overlay offers every new finger to the controls in order. A control that accepts it owns
  it until it lifts. Fingers that no control takes go to the gesture recognizer.
- **Injection.** Controls press the first key binding of their action (or its gamepad / mouse binding) through
  `InputInjector`, and the joystick also sets the left stick. Injected input shows up at the next `BeginFrame`, which
  is one frame of latency. Read `VirtualJoystick.Value` or `TouchButton.IsDown` directly when that frame matters.
- **Dips and safe area.** Sizes and offsets are in device-independent pixels. `MobileGameView` reports
  `ScreenInfo.PixelsPerDip` (framebuffer pixels per dip) and the safe-area insets mapped into framebuffer pixels, so
  a joystick has the same physical size on every phone and never sits under a notch. Layout runs every frame, so
  rotation and resolution changes need no extra code.
- **Mouse as a finger.** With `SimulateTouchWithMouse` (the default) the left mouse button acts as a finger
  (id `-1`) when no real touch exists. That makes touch games playable on the desktop and in the browser.
- **Lifecycle.** `BlitzActivity` (Android) and `BlitzIOS.ConfigureForGames` (iOS) call
  `MobilePlatform.Lifecycle.NotifyEnteredBackground` / `NotifyEnteredForeground`. `MobileGameView` then stops
  ticking (`BlitzView.IsRunning = false`), releases input and resets the overlay. Tracked audio outputs stop.
  `MobileGameView` also listens to Avalonia's `IActivatableLifetime`.
- **Overlay for any game.** `MobileGameView.Overlay` draws and processes a `TouchControlsOverlay` after each tick. The
  mobile gallery uses it to make existing demos, such as the platformer, playable without touching their code.

## API overview

| Type | Purpose |
|---|---|
| `InputState.Touches`, `TouchCount`, `TryGetTouch`, `IsTouchPressed/Released`, `AnyTouchPressed` | Multi-touch queries (core) |
| `InputState.TouchDown/Move/Up/Cancel`, `TouchEmulatesMouse` | Host side of multi-touch (core) |
| `TouchPoint`, `TouchPhase` | One finger in one frame (core) |
| `TouchControlsOverlay` | Owns controls and gestures, routes fingers, injects input, draws |
| `VirtualJoystick`, `JoystickMode`, `JoystickMath` | Analogue stick (fixed / floating, dead zone, digital actions) |
| `TouchButton` | Round button bound to an action and/or a key; `IsDown`, `WasPressed`, `WasReleased` |
| `DPad` | 4- or 8-way pad that drives the direction actions |
| `GestureRecognizer`, `GestureEvent`, `GestureType`, `GestureSettings` | Tap, double tap, long press, swipe, pan, pinch |
| `TouchCollector` | Gathers touches plus the mouse-simulated finger |
| `InputInjector` | Holds actions, keys and the stick in an `InputState` |
| `ScreenInfo`, `SafeAreaInsets`, `ScreenOrientation` | Safe area, density and orientation in framebuffer pixels |
| `AppLifecycle`, `MobilePlatform` | Background / foreground, audio pause, process-wide services |
| `MobileGameView` (Android, iOS) | Full-screen game view: insets, density, lifecycle, optional overlay |
| `BlitzActivity<TApp>` (Android) | Immersive, keep-awake, lifecycle activity base |
| `AndroidAudioOutput` (Android) | Float `AudioTrack`, low-latency mode, direct `ByteBuffer` |
| `BlitzIOS`, `AppleAudioOutput` (iOS) | Keep-awake and lifecycle; `AVAudioEngine` output |

## Samples

- `TouchControlsDemo` (gallery id `touch`, category Mobile) runs in both galleries and the browser. Until you touch,
  a scripted "ghost" plays the demo.
- `samples/Blitz.Net.Mobile.Android` is the mobile gallery: a card picker with ten touch-capable demos (touch,
  platformer, animation, particles, lighting, world, physics, ECS, sprites, audio), each with fitting touch controls.
  Launch a demo directly with `adb shell am start -n com.gravicode.blitznet.gallery/com.gravicode.blitznet.gallery.MainActivity --es demo touch`.
- `samples/Blitz.Net.Mobile.iOS` is the same app for iOS. It shares its UI source with the Android app.

## Performance notes

- Per frame, the touch path does no allocations: snapshotting in `InputState`, the overlay, controls, gestures and
  the injector. A test asserts zero bytes allocated over 200 steady-state frames.
- `AndroidAudioOutput` renders straight into a direct `ByteBuffer`, which means no managed-to-Java copies and no
  per-block garbage. `AppleAudioOutput` renders on the real-time thread into a preallocated scratch buffer.
- Rendering is still the CPU rasterizer. On an emulated x86_64 Pixel 6, the Release build runs the touch demo at about
  55–85 FPS and the platformer at about 40 FPS. The Debug build is around 9 FPS, because it runs without AOT and with
  the debugger hooks, so always judge performance on Release builds. Real arm64 phones are typically faster than the
  emulator.

## Limitations

- **iOS is not run or linked on Windows.** The iOS library and app compile on Windows with `-p:BlitzMobileIos=true`.
  Linking, signing and running need macOS with Xcode, so use the CI job. On machines without the workloads, the mobile
  projects build as empty `net10.0` placeholders, so `Blitz.Net.slnx` keeps building there.
- **The Rust native module is not built for Android or iOS.** `CreateOrFallback` picks the managed physics and
  particles, so everything works, just without the Rust speed-up.
- **Packages and APK size.** `Blitz.Net.Avalonia` references `Avalonia.Desktop`, so its desktop backends are also
  packed into mobile apps. The current APK is about 32 MB for one ABI.
- **Avalonia's back event.** On Android it did not reach `TopLevel.BackRequested` in our tests. The gallery intercepts the BACK key in
  `Activity.DispatchKeyEvent` instead, plus an `OnBackPressedDispatcher` callback for gesture navigation.
- **Gestures.** Pinch uses the first two free fingers. Gestures do not see fingers that controls own.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

# Getting started

This guide takes you from an empty folder to a running game in a few minutes, then shows the four ways to grow it: drawing directly, the scene tree, ECS, and the optional modules.

## 1. Requirements

| Tool | Version | Needed for |
|---|---|---|
| .NET SDK | 10.0 or newer | everything |
| C++ build tools (Windows) or clang (Linux/macOS) | any recent | Native AOT publishing only |
| `wasm-tools` workload | matches the SDK | WebAssembly AOT only (web games run without it) |
| Rust (`cargo`) | 1.80+ | rebuilding the native module only |

Run `blitz doctor` at any time to check your machine.

## 2. Install the templates and the CLI

```bash
dotnet new install Blitz.Net.Templates
dotnet tool install -g Blitz.Net.Cli
```

## 3. Create and run a game

```bash
blitz new desktop SpaceRocks      # same as: dotnet new blitz-desktop -n SpaceRocks
cd SpaceRocks
blitz run                         # same as: dotnet run
```

A window opens with a small starter game: steer a comet with the arrow keys or WASD and collect stars. **F11** toggles fullscreen.

![The blitz-desktop template](../images/template-desktop.png)

Other project kinds:

| Command | What you get |
|---|---|
| `blitz new desktop <Name>` | Avalonia window, Windows/Linux/macOS, Native AOT ready |
| `blitz new web <Name>` | Blazor WebAssembly page; the game runs in the browser |
| `blitz new ecs <Name>` | 20,000 entities driven by parallel ECS systems |
| `blitz new server <Name>` | Headless UDP dedicated server with a fixed tick loop |

## 4. Anatomy of a game

Every game is a subclass of `Game`. A host (the desktop window, the browser canvas or a headless test) owns the clock and calls `Tick`. The game runs fixed-step simulation, then a variable-step update, then renders into `Framebuffer`, which the host presents.

```csharp
using System.Numerics;
using Blitz.Net;
using Blitz.Net.Avalonia;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

BlitzDesktop.Run(() => new Hello());

sealed class Hello : Game
{
    private Vector2 _pos = new(320, 180);

    public Hello() : base(new GameSettings { Title = "Hello", Width = 640, Height = 360 }) { }

    protected override void Update(in GameTime time)
    {
        _pos += Input.MoveVector() * 200 * time.Delta;   // arrows, WASD, gamepad
    }

    protected override void Draw(in GameTime time)
    {
        base.Draw(time);                                 // clears; draws Scene if set
        Batch.Begin(Framebuffer);
        Batch.FillCircle(_pos, 12, Color.Blitz);
        Batch.DrawString("Hello, Blitz.Net!", new Vector2(12, 12), Color.White);
        Batch.End();
    }
}
```

| Override | Called | Use it for |
|---|---|---|
| `Initialize()` | once, before the first frame | loading assets, building the world |
| `FixedUpdate(in GameTime)` | at `GameSettings.FixedUpdateHz` (default 60), maybe several times a frame | physics, netcode, anything that must be deterministic |
| `Update(in GameTime)` | once per frame | input, gameplay, camera |
| `Draw(in GameTime)` | once per frame | rendering |

`GameTime` carries `Delta` (seconds, already scaled by `TimeScale`), `Total`, `Frame` and `Alpha` (the interpolation factor between fixed steps).

## 5. Growing the game

- **Draw directly** with `Batch` as above. This is the fastest way to prototype and is what the CLI's `ai` command generates.
- **Use the scene tree.** Set `Scene = new SceneTree()` and add nodes (`Sprite2D`, `AnimatedSprite2D`, `TileMapNode`, `ParticleSystem2D`, `Label`, your own `Node2D` subclasses). The tree updates, culls, z-sorts and draws them for you. See [Scene tree and ECS](scene-and-ecs.md).
- **Use ECS** for thousands of similar things (bullets, boids, crowds). Every `SceneTree` has a `World` and two schedulers. See [Scene tree and ECS](scene-and-ecs.md).
- **Add modules** when you need them: [physics](physics.md), [audio](audio.md), [networking](networking.md), [AI](ai.md), [procedural generation](procedural.md) and the [Rust native module](native-rust.md).

## 6. Publish

```bash
blitz build --aot -r win-x64      # single native executable (also linux-x64, osx-arm64, ...)
blitz build --web                 # static site in dist/web, host it anywhere
```

## 7. Where next

- [Architecture](architecture.md): how the pieces fit together.
- [Rendering](rendering.md): sprites, cameras, atlases, lighting and post effects.
- [The gallery](gallery.md): live demos with their source code.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

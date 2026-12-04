# Blitz.Net

**Modern 2D Game Engine for .NET, Supercharged by Rust.**

Blitz.Net is a 2D game engine for .NET 10 that pairs the structure of an editor-driven engine (scene tree, nested scenes, prefabs) with the freedom of a code-first framework (you own the loop and the rendering). It is Native AOT compatible, allocation-conscious on hot paths, and offers optional Rust native modules for physics, pathfinding and particles.

## Packages

| Package | What it gives you |
|---|---|
| `Blitz.Net` | Core: game loop, sprite batch, 2D lighting and shadows, post effects, scene tree + ECS, tilemaps, animation, particles, input, assets |
| `Blitz.Net.Avalonia` | Desktop host for Windows, Linux and macOS (`BlitzDesktop.Run`) |
| `Blitz.Net.Blazor` | Browser host for Blazor WebAssembly (`<BlitzCanvas>`) |
| `Blitz.Net.Physics` | 2D rigid bodies, colliders, character controller; managed or Rust (Rapier) backend |
| `Blitz.Net.Native` | Rust native module: physics, A*, SIMD particle kernel |
| `Blitz.Net.Audio` / `Blitz.Net.Audio.OpenAL` | Mixer, buses, effects, spatial audio, SFX synth; OpenAL output |
| `Blitz.Net.Networking` | UDP client/server, reliable channels, rollback netcode, lag compensation |
| `Blitz.Net.AI` | Behavior trees, steering, pathfinding, procedural generation, LLM dialogue and code assistant |
| `Blitz.Net.Templates` | `dotnet new blitz-desktop`, `blitz-web`, `blitz-ecs`, `blitz-server` |
| `Blitz.Net.Cli` | The `blitz` tool: new, run, build --aot, atlas pack, doctor, ai |

## Quick start

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-desktop -n MyGame
cd MyGame && dotnet run
```

```csharp
using Blitz.Net;
using Blitz.Net.Avalonia;
using Blitz.Net.Graphics;

BlitzDesktop.Run(() => new Hello());

sealed class Hello : Game
{
    protected override void Draw(in GameTime time)
    {
        base.Draw(time);
        Batch.Begin(Framebuffer);
        Batch.FillCircle(Input.MousePosition, 12, Color.Blitz);
        Batch.DrawString("Hello, Blitz.Net!", new(12, 12), Color.White);
        Batch.End();
    }
}
```

Documentation (English and Bahasa Indonesia), samples and the Game & Animation Gallery are in the repository.

---

Made by Gravicode Studios, led by Kang Fadhil · *Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil*

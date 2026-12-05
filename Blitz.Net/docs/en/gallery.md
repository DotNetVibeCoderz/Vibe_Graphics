# The Game & Animation Gallery

The gallery is a set of live demos, each shown next to the exact C# source that is running it. It exists in two versions built from the same demo library (`samples/Blitz.Net.Samples`):

| Version | Run it | Technology |
|---|---|---|
| Desktop | `dotnet run --project samples/Blitz.Net.Gallery.Avalonia` | Avalonia 11, `BlitzView`, OpenAL audio |
| Web | `dotnet run --project samples/Blitz.Net.Gallery.Blazor` | Blazor WebAssembly, `<BlitzCanvas>`, Web Audio |

![Desktop gallery](../images/gallery-lighting.png)

## Using it

- **Pick a demo** in the sidebar, or search by name, category or feature ("light", "ECS", "rollback").
- **Play it** in the viewport, which has a LIVE tab. The controls for each demo are listed under the viewport.
- **Read the code** on the right: it is the demo's real source file, embedded at build time and syntax-highlighted. **Copy** puts it on the clipboard.
- **Watch the frame-time strip** under the viewport. It shows FPS, average frame time, draw calls and a sparkline against the 16.7 ms budget line.
- **Switch languages** with **EN / ID**. Titles, descriptions and controls are available in both English and Bahasa Indonesia.
- **Use Pause / Restart** to freeze a demo or start it fresh.

The web gallery accepts deep links: `?demo=lighting&lang=id`.

![Web gallery](../images/gallery-web.png)

## Demos

| Id | Demo | Shows |
|---|---|---|
| `sprites` | Sprite Stress Test | thousands of rotated, tinted sprites; parallel rasterizer |
| `lighting` | 2D Lighting & Shadows | point and spot lights, flicker, tilemap occluders, soft shadows, bloom, vignette |
| `particles` | Particle Systems | presets, SIMD kernel, fireworks bursts, additive glow |
| `world` | Infinite Tilemap World | chunk streaming, baking, animated tiles, live editing |
| `animation` | Animation Showcase | state machine + blend tree, tween easing gallery, cut-out skeleton |
| `ecs` | ECS Boid Swarm | thousands of entities, parallel systems, spatial grid |
| `platformer` | Platformer | `CharacterBody2D`, autotiled level, pickups, crates, sound effects |
| `physics` | Physics Playground | stacking, joints, explosions; switch between the managed and Rust (Rapier) backends live |
| `audio` | Audio Lab | procedural SFX, sequencer music, buses and effects, spectrum, spatial audio |
| `netcode` | Rollback Netcode | two simulated peers over a lossy link, rollbacks, checksums |
| `ai-agents` | AI Agents | behavior-tree guards, A* chases, flow-field swarms |
| `procgen` | Procedural Generation | BSP dungeons, caves, drunkard walks, wave function collapse |
| `npc-dialogue` | AI NPC Dialogue | LLM-driven villagers with personas and emotions, offline fallback |
| `gpu` | GPU Backend (wgpu) | 50k HDR sprites, GPU lighting and bloom, a WGSL material; G toggles CPU/GPU |
| `shadergraph` | Shader Graph Materials | dissolve, hologram, water, lava and toon materials built as node graphs |
| `gi` | Global Illumination | radiance cascades: neon emitters, colour bleeding, soft shadows |
| `importers` | Content Importers | a Tiled level, an Aseprite character, Spine and DragonBones rigs, streamed OGG music |
| `vscript` | Visual Scripting | a turret and doors driven entirely by visual graphs, with live execution flow |
| `modding` | Modding | mod manager overlay, data and scripted mods, a misbehaving mod safely disabled |
| `online` | Online Services | lobbies, quick-match, NAT punch-through vs relay, encrypted packet counters |
| `touch` | Touch Controls & Gestures | virtual joystick, buttons and gestures (the mouse acts as a finger) |
| `rl` | Reinforcement Learning Agents | agents learning live in an arena, reward curves, playtest heatmap |
| `aicontent` | AI Asset Pipeline | generated sprites through background removal, pixelation, palette and slicing |

Every demo also runs headless. The screenshots in these docs are rendered with `--capture`:

```bash
dotnet run --project samples/Blitz.Net.Gallery.Avalonia -- --capture docs/images
```

## Adding your own demo

1. Create `samples/Blitz.Net.Samples/Demos/MyDemo.cs` with a class deriving from `DemoGame` (640×360, with a HUD via `HudLines` and `DrawHud()`).
2. Register it with `DemoCatalog.Register(new DemoInfo(id, category, title, titleId, description, descriptionId, controls, controlsId, "MyDemo.cs", features, () => new MyDemo()))`.
3. If it makes sound, implement `IAudioDemo`, and both galleries will connect its `AudioMixer` to the speakers.
4. Set `RunsInBrowser: false` if it needs native code or real sockets. The web gallery then shows how to run it on the desktop instead.

Both galleries pick it up automatically. The source panel shows the file because every file in `Demos/` is embedded as a resource.

## Design

The gallery's look is built around a "cartridge": the live viewport, with an amber **LIVE** tab and a frame-time strip with a pixel ruler.
- **Colour.** Indigo ink surfaces (`#16132E`, `#221E44`) carry two accents: amber `#FFC400` for live engine output, and cyan `#5EE6D0` for code and data.
- **Type.** Chakra Petch is the display face, Inter is used for body text and JetBrains Mono for code.
- **Accessibility.** The web version is responsive down to phones, shows visible focus rings and respects reduced-motion settings.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

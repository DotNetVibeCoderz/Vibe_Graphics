# Social media posts

Ready-to-post copy for the launch. Pair each post with the suggested image from `../images/`. Links: repo = https://github.com/DotNetVibeCoderz/Vibe_Graphics/tree/main/Blitz.Net · NuGet = https://www.nuget.org/packages/Blitz.Net

Hashtags (pick 3–5): #dotnet #csharp #gamedev #indiedev #rustlang #opensource #pixelart #2dgame

---

## X / Twitter: launch thread

**1/7** (image: `launch-banner-en.jpg`)
Blitz.Net 1.0 is out: a modern 2D game engine for .NET, supercharged by Rust ⚡

Open source (MIT), Native AOT, on NuGet now. Thread on what's inside 🧵

**2/7** (image: `feature-01-editor-en.jpg`)
A real editor, built on the engine itself: docking panels, gizmos, undo/redo, prefabs, play mode, a profiler and a frame debugger that steps through every draw call.

**3/7** (image: `feature-02-gpu-en.jpg`)
CPU or GPU, same game code. Flip one property and frames go through a wgpu backend written in Rust.

50,000 sprites on an integrated Intel GPU: 60.7 ms on the CPU, 9.6 ms on the GPU. Plus radiance-cascades GI.

**4/7** (image: `feature-03-vscript-en.jpg`)
Visual scripting that compiles. Debug graphs with breakpoints, then ship them interpreted or compiled to C# by a source generator for Native AOT.

**5/7** (image: `feature-05-mobile-en.jpg`)
From desktop to phone. Android host with virtual joysticks and gestures, iOS host built on macOS, plus a blitz-mobile template.

**6/7** (image: `feature-06-tilemap-en.jpg`)
Also in 1.0:
- mods with a sandbox
- Tiled/Aseprite/Spine/DragonBones importers
- rollback netcode and NAT punch-through
- LLM NPC dialogue and RL agents
- 23 live demos next to their source

**7/7**
Try it:
`dotnet new install Blitz.Net.Templates`
`dotnet new blitz-desktop -n MyGame`

Docs in English and Bahasa Indonesia 👉 [repo link]
Made by Gravicode Studios, led by Kang Fadhil.

---

## LinkedIn (image: `launch-banner-en.jpg` or the carousel `feature-01…06-en.jpg`)

Today Gravicode Studios is releasing **Blitz.Net 1.0**, an open-source 2D game engine for .NET 10, supercharged by Rust.

We built it so .NET developers don't have to choose between an editor-driven engine and a code-first framework. Your game is plain C#, ships as a Native AOT binary, and gets the structure of a full engine around it:

🎮 A full editor with a scene tree, inspector, gizmos, prefabs, play mode, profiler and frame debugger
⚡ CPU or wgpu GPU rendering with the same code. On an integrated GPU, 50,000 sprites went from 60.7 ms to 9.6 ms
💡 2D lighting with radiance-cascades global illumination and a shader graph
🧩 Visual scripting that compiles to C#, plus sandboxed mods with Steam Workshop and mod.io
📱 Desktop, web (WebAssembly) and Android; iOS host built on macOS
🤖 LLM-powered NPC dialogue, AI asset generation and reinforcement-learning agents

It's MIT-licensed, comes with 23 live demos and documentation in English and Bahasa Indonesia, and is on NuGet now.

👉 [repo link]

#dotnet #csharp #gamedev #opensource #rustlang

---

## Facebook / Instagram (image: `square-en.jpg`, or the carousel)

⚡ Blitz.Net 1.0 is here!

A modern 2D game engine for .NET, supercharged by Rust. It has a full editor, CPU or GPU rendering, 2D global illumination, visual scripting, mods, AI tools and mobile support, and it's open source and free.

Swipe through to see what's inside 👉

Get started: `dotnet new install Blitz.Net.Templates`
Link in bio · Made by Gravicode Studios, led by Kang Fadhil

#gamedev #indiedev #dotnet #csharp #pixelart #opensource

---

## Reddit: r/dotnet, r/csharp, r/gamedev (text post, link the repo)

**Title:** I released Blitz.Net 1.0, an open-source 2D game engine for .NET 10 with an editor and an optional Rust/wgpu backend

**Body:**
Hi all! Blitz.Net is a 2D engine where your game is plain C# (Native AOT friendly). It gives you the pieces you'd otherwise build yourself: a scene tree plus ECS, tilemaps, animation, lighting, physics, audio, networking, and now an editor.

Some details people usually ask about:
- **Rendering:** a deterministic multithreaded CPU rasterizer by default, or a wgpu backend in Rust. On an integrated UHD 620, 50k sprites take 60.7 ms on the CPU and 9.6 ms on the GPU.
- **Rust is optional:** physics (Rapier), pathfinding, particles, GPU and asset processing all have managed fallbacks, so the same game runs in the browser (WASM) too.
- **Visual scripting:** an interpreter with a debugger, plus a source generator that compiles graphs to C# for AOT.
- **What's not there yet:** console ports (NDA SDKs). The iOS host builds on CI but hasn't been profiled on devices. The Steam and mod.io integrations are tested against fakes.

MIT license, 880 tests, 23 demos with their source shown side by side. Feedback very welcome!

[repo link]

---

## Discord / community announcement

> ⚡ **Blitz.Net 1.0 is live!**
> Editor, GPU backend, shader graph, GI, visual scripting, mods, mobile, AI tools. Open source on NuGet.
> 📦 `dotnet new install Blitz.Net.Templates`
> 📚 Docs (EN/ID) and the press kit: [repo link]
> Show us what you build in #showcase!

---

*Made by Gravicode Studios, led by Kang Fadhil.*

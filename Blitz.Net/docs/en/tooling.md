# Tooling: CLI, templates and packages

## The `blitz` CLI

```bash
dotnet tool install -g Blitz.Net.Cli
blitz --help
```

| Command | What it does |
|---|---|
| `blitz new <desktop\|web\|ecs\|server> <Name> [-o dir]` | creates a project from the templates |
| `blitz templates install` | installs `Blitz.Net.Templates` |
| `blitz run [project]` | builds and runs (Debug) |
| `blitz build [project] [--aot] [--web] [-r rid] [-o dir]` | Release publish; `--aot` produces a single native executable, `--web` a static WebAssembly site |
| `blitz atlas pack <dir> -o <atlas.png> [--padding n] [--max size]` | packs every PNG in a folder (recursively) into one atlas + JSON; region names are relative paths |
| `blitz atlas grid <sheet.png> <w> <h> [-o json] [--prefix name]` | slices a uniform sprite sheet into named regions |
| `blitz doctor` | checks the .NET SDK, workloads, templates, Rust and the Native AOT linker |
| `blitz ai "<request>" [-o File.cs] [--provider p] [--model m]` | asks the AI code assistant for engine-aware C# and streams the answer |
| `blitz info` | version, runtime and credits |

### `blitz ai`

The assistant knows the engine's real public API (an embedded cheat sheet), and its answers are asked to be Native AOT safe and allocation-free in per-frame code. Configure a provider with environment variables:

| Variable | Example |
|---|---|
| `BLITZ_LLM_PROVIDER` | `anthropic`, `azure`, `openai`, `deepseek` |
| `BLITZ_LLM_API_KEY` | your key (never commit it) |
| `BLITZ_LLM_MODEL` | `claude-opus-5-5`, `gpt-5-mini`, … |
| `BLITZ_LLM_ENDPOINT` | required for Azure OpenAI |

```bash
blitz ai "a top-down shooter where the player dodges orbiting asteroids" -o Game.cs
```

Without a provider, the command prints a runnable starter template instead of failing.

## Project templates

```bash
dotnet new install Blitz.Net.Templates
```

| Short name | Project |
|---|---|
| `blitz-desktop` | Avalonia window + a starter game (collect stars, particles, camera shake) |
| `blitz-web` | Blazor WebAssembly page running the same starter game |
| `blitz-ecs` | 20,000 entities in an ECS world with parallel systems |
| `blitz-server` | headless UDP dedicated server: fixed tick, snapshot broadcast |

Every template accepts `--BlitzVersion` to pin the engine package version.

![blitz-ecs template](../images/template-ecs.png)

## NuGet packages

| Package | Contents |
|---|---|
| `Blitz.Net` | core engine |
| `Blitz.Net.Avalonia`, `Blitz.Net.Blazor` | hosts |
| `Blitz.Net.Physics`, `Blitz.Net.Native` | physics; Rust native module (ships `runtimes/<rid>/native/blitz_native`) |
| `Blitz.Net.Audio`, `Blitz.Net.Audio.OpenAL` | audio |
| `Blitz.Net.Networking` | networking |
| `Blitz.Net.AI` | AI, navigation, procedural, LLM |
| `Blitz.Net.Templates`, `Blitz.Net.Cli` | tooling |

All packages share the metadata in `Directory.Build.props`: version, MIT license, icon (`assets/icon/icon.png`), readme (`PACKAGE.md`), SourceLink-friendly symbols (`.snupkg`). Build them all with:

```bash
dotnet pack Blitz.Net.slnx -c Release        # → artifacts/packages
```

## Building from source

```bash
dotnet build Blitz.Net.slnx                  # builds everything; also runs cargo for the native module when Rust is installed
dotnet test Blitz.Net.slnx                   # all test projects
dotnet run --project samples/Blitz.Net.Gallery.Avalonia
dotnet run --project samples/Blitz.Net.Gallery.Blazor
```

Pass `-p:SkipNativeBuild=true` to skip the Rust build; the managed fallbacks are used.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

# Tooling: CLI, template, dan paket

## CLI `blitz`

```bash
dotnet tool install -g Blitz.Net.Cli
blitz --help
```

| Perintah | Fungsi |
|---|---|
| `blitz new <desktop\|web\|ecs\|server> <Name> [-o dir]` | membuat proyek dari template |
| `blitz templates install` | memasang `Blitz.Net.Templates` |
| `blitz run [project]` | build dan jalankan (Debug) |
| `blitz build [project] [--aot] [--web] [-r rid] [-o dir]` | publish Release; `--aot` menghasilkan satu executable native, `--web` menghasilkan situs statis WebAssembly |
| `blitz atlas pack <dir> -o <atlas.png> [--padding n] [--max size]` | menggabungkan semua PNG dalam folder (rekursif) menjadi satu atlas + JSON; nama region berupa path relatif |
| `blitz atlas grid <sheet.png> <w> <h> [-o json] [--prefix name]` | memotong sprite sheet seragam menjadi region bernama |
| `blitz doctor` | memeriksa .NET SDK, workload, template, Rust, dan linker Native AOT |
| `blitz ai "<request>" [-o File.cs] [--provider p] [--model m]` | meminta asisten kode AI membuat C# yang memahami engine, lalu men-stream jawabannya |
| `blitz info` | versi, runtime, dan kredit |

### `blitz ai`

Asisten ini mengenal API publik engine yang sebenarnya (cheat sheet yang tertanam), dan jawabannya diminta aman untuk Native AOT serta bebas alokasi pada kode per frame. Atur provider dengan environment variable:

| Variabel | Contoh |
|---|---|
| `BLITZ_LLM_PROVIDER` | `anthropic`, `azure`, `openai`, `deepseek` |
| `BLITZ_LLM_API_KEY` | key Anda (jangan pernah di-commit) |
| `BLITZ_LLM_MODEL` | `claude-opus-5-5`, `gpt-5-mini`, … |
| `BLITZ_LLM_ENDPOINT` | wajib untuk Azure OpenAI |

```bash
blitz ai "a top-down shooter where the player dodges orbiting asteroids" -o Game.cs
```

Tanpa provider, perintah ini mencetak template starter yang bisa langsung dijalankan, bukan gagal.

## Template proyek

```bash
dotnet new install Blitz.Net.Templates
```

| Nama pendek | Proyek |
|---|---|
| `blitz-desktop` | Jendela Avalonia + game starter (kumpulkan bintang, partikel, camera shake) |
| `blitz-web` | Halaman Blazor WebAssembly yang menjalankan game starter yang sama |
| `blitz-ecs` | 20.000 entity dalam world ECS dengan sistem paralel |
| `blitz-server` | dedicated server UDP headless: tick tetap, broadcast snapshot |

Setiap template menerima `--BlitzVersion` untuk mengunci versi paket engine.

![Template blitz-ecs](../images/template-ecs.png)

## Paket NuGet

| Paket | Isi |
|---|---|
| `Blitz.Net` | core engine |
| `Blitz.Net.Avalonia`, `Blitz.Net.Blazor` | host |
| `Blitz.Net.Physics`, `Blitz.Net.Native` | fisika; modul native Rust (menyertakan `runtimes/<rid>/native/blitz_native`) |
| `Blitz.Net.Audio`, `Blitz.Net.Audio.OpenAL` | audio |
| `Blitz.Net.Networking` | jaringan |
| `Blitz.Net.AI` | AI, navigasi, procedural, LLM |
| `Blitz.Net.Templates`, `Blitz.Net.Cli` | tooling |

Semua paket berbagi metadata dari `Directory.Build.props`: versi, lisensi MIT, ikon (`assets/icon/icon.png`), readme (`PACKAGE.md`), dan simbol yang ramah SourceLink (`.snupkg`). Bangun semuanya dengan:

```bash
dotnet pack Blitz.Net.slnx -c Release        # → artifacts/packages
```

## Membangun dari source

```bash
dotnet build Blitz.Net.slnx                  # builds everything; also runs cargo for the native module when Rust is installed
dotnet test Blitz.Net.slnx                   # all test projects
dotnet run --project samples/Blitz.Net.Gallery.Avalonia
dotnet run --project samples/Blitz.Net.Gallery.Blazor
```

Berikan `-p:SkipNativeBuild=true` untuk melewati build Rust; fallback managed akan dipakai.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

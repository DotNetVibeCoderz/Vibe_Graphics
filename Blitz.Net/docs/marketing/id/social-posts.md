# Unggahan media sosial

Copy siap pakai untuk peluncuran. Pasangkan setiap unggahan dengan gambar yang disarankan dari `../images/` (versi `-id`).

Tautan yang dipakai:
- Repo: https://github.com/DotNetVibeCoderz/Vibe_Graphics/tree/main/Blitz.Net
- NuGet: https://www.nuget.org/packages/Blitz.Net

Hashtag (pilih 3–5): #dotnet #csharp #gamedev #indiedev #gamedevindonesia #rustlang #opensource #pixelart

---

## X / Twitter: utas peluncuran

**1/7** (gambar: `launch-banner-id.jpg`)
Blitz.Net 1.0 rilis! Game engine 2D modern untuk .NET, ditenagai Rust ⚡

Open source (MIT), Native AOT, sudah ada di NuGet. Ini isinya 🧵

**2/7** (gambar: `feature-01-editor-id.jpg`)
Editor sungguhan yang dibangun di atas engine-nya sendiri: panel docking, gizmo, undo/redo, prefab, play mode, profiler, dan frame debugger yang menelusuri setiap draw call.

**3/7** (gambar: `feature-02-gpu-id.jpg`)
CPU atau GPU, kode game tetap sama. Ubah satu properti, frame langsung dirender lewat backend wgpu yang ditulis dengan Rust.

50.000 sprite di GPU Intel terintegrasi: 60,7 ms di CPU jadi 9,6 ms di GPU. Plus GI radiance cascades.

**4/7** (gambar: `feature-03-vscript-id.jpg`)
Visual scripting yang bisa dikompilasi. Debug graph dengan breakpoint, lalu kirim sebagai interpreter atau hasil kompilasi ke C# lewat source generator untuk Native AOT.

**5/7** (gambar: `feature-05-mobile-id.jpg`)
Dari desktop ke ponsel. Host Android dengan joystick virtual dan gestur, host iOS yang dibangun di macOS, plus template blitz-mobile.

**6/7** (gambar: `feature-06-tilemap-id.jpg`)
Juga di 1.0:
- mod dengan sandbox
- importer Tiled/Aseprite/Spine/DragonBones
- rollback netcode dan NAT punch-through
- dialog NPC berbasis LLM dan agen RL
- 23 demo langsung beserta kodenya

**7/7**
Coba sekarang:
`dotnet new install Blitz.Net.Templates`
`dotnet new blitz-desktop -n GameSaya`

Dokumentasi dalam Bahasa Indonesia dan Inggris 👉 [tautan repo]
Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

---

## LinkedIn (gambar: `launch-banner-id.jpg` atau carousel `feature-01…06-id.jpg`)

Hari ini Gravicode Studios merilis **Blitz.Net 1.0**, game engine 2D open source untuk .NET 10 yang ditenagai Rust.

Kami membangunnya supaya developer .NET tidak perlu memilih antara engine berbasis editor dan framework yang mengutamakan kode. Game Anda tetap berupa C# biasa yang bisa dirilis sebagai binary Native AOT, dan Blitz.Net menyediakan struktur engine lengkap di sekelilingnya:

🎮 Editor lengkap: scene tree, inspector, gizmo, prefab, play mode, profiler, dan frame debugger
⚡ Rendering CPU atau GPU wgpu dengan kode yang sama. Di GPU terintegrasi, 50.000 sprite turun dari 60,7 ms ke 9,6 ms
💡 Pencahayaan 2D dengan global illumination radiance cascades dan shader graph
🧩 Visual scripting yang dikompilasi ke C#, plus mod yang di-sandbox dengan dukungan Steam Workshop dan mod.io
📱 Desktop, web (WebAssembly), dan Android; host iOS dibangun di macOS
🤖 Dialog NPC berbasis LLM, pembuatan aset dengan AI, dan agen reinforcement learning

Lisensinya MIT, dilengkapi 23 demo langsung dan dokumentasi dalam Bahasa Indonesia dan Inggris, dan sudah tersedia di NuGet.

👉 [tautan repo]

#dotnet #csharp #gamedev #gamedevindonesia #opensource

---

## Facebook / Instagram (gambar: `square-id.jpg`, atau carousel)

⚡ Blitz.Net 1.0 sudah hadir!

Game engine 2D modern untuk .NET, ditenagai Rust. Isinya editor lengkap, rendering CPU atau GPU, global illumination 2D, visual scripting, mod, tool AI, dan dukungan mobile. Semuanya open source dan gratis.

Geser untuk melihat isinya 👉

Mulai: `dotnet new install Blitz.Net.Templates`
Tautan di bio · Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil

#gamedev #gamedevindonesia #indiedev #dotnet #pixelart #opensource

---

## Komunitas Indonesia (grup Facebook/Telegram developer .NET dan gamedev)

**Judul:** Rilis: Blitz.Net 1.0, game engine 2D open source untuk .NET 10 (dengan editor dan backend GPU opsional)

Halo semua! Kami baru merilis Blitz.Net, game engine 2D yang game-nya cukup ditulis dengan C# biasa (ramah Native AOT). Isinya scene tree plus ECS, tilemap, animasi, pencahayaan, fisika, audio, jaringan, dan sekarang editor lengkap.

Beberapa detail yang biasanya ditanyakan:
- **Rendering:** default-nya rasterizer CPU multithread yang deterministik, atau backend wgpu dengan Rust. Di UHD 620, 50 ribu sprite: 60,7 ms di CPU vs 9,6 ms di GPU.
- **Rust bersifat opsional:** fisika (Rapier), pathfinding, partikel, GPU, dan pemrosesan aset semuanya punya fallback managed, jadi game yang sama juga jalan di browser (WASM).
- **Dokumentasi:** lengkap dalam Bahasa Indonesia.
- **Yang belum ada:** port ke konsol (SDK-nya di bawah NDA). Host iOS sudah dibangun di CI tapi belum diprofil di perangkat; integrasi Steam dan mod.io diuji dengan fake.

Lisensi MIT, 880 test, dan 23 demo yang tampil berdampingan dengan kodenya. Masukan sangat ditunggu!

[tautan repo]

---

## Pengumuman Discord / komunitas

> ⚡ **Blitz.Net 1.0 sudah rilis!**
> Editor, backend GPU, shader graph, GI, visual scripting, mod, mobile, dan tool AI. Open source di NuGet.
> 📦 `dotnet new install Blitz.Net.Templates`
> 📚 Dokumentasi (ID/EN) dan press kit: [tautan repo]
> Pamerkan karya kalian di #showcase!

---

*Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*

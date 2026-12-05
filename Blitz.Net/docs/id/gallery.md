# Galeri Game & Animasi

Galeri ini berisi demo langsung, masing-masing ditampilkan bersebelahan dengan kode C# persis yang sedang menjalankannya. Ada dua versi, dan keduanya dibangun dari pustaka demo yang sama (`samples/Blitz.Net.Samples`):

| Versi | Cara menjalankan | Teknologi |
|---|---|---|
| Desktop | `dotnet run --project samples/Blitz.Net.Gallery.Avalonia` | Avalonia 11, `BlitzView`, audio OpenAL |
| Web | `dotnet run --project samples/Blitz.Net.Gallery.Blazor` | Blazor WebAssembly, `<BlitzCanvas>`, Web Audio |

![Galeri desktop](../images/gallery-sprites-id.png)

## Cara memakai

- **Pilih demo** di sidebar, atau cari berdasarkan nama, kategori, atau fitur ("cahaya", "ECS", "rollback").
- **Mainkan** di viewport yang bertanda LIVE. Kontrol tiap demo tercantum di bawah viewport.
- **Baca kodenya** di panel kanan. Isinya adalah file sumber asli demo tersebut, yang di-embed saat build dan diberi pewarnaan sintaks. Tombol **Copy** menyalinnya ke clipboard.
- **Pantau strip frame-time** di bawah viewport. Strip ini menampilkan FPS, rata-rata waktu frame, jumlah draw call, serta sparkline terhadap garis anggaran 16,7 ms.
- **Ganti bahasa** dengan **EN / ID**. Judul, deskripsi, dan kontrol tersedia dalam bahasa Inggris dan Bahasa Indonesia.
- **Jeda / Ulangi** untuk membekukan demo atau memulainya dari awal.

Galeri web mendukung tautan langsung, misalnya `?demo=lighting&lang=id`.

![Galeri web](../images/gallery-web.png)

## Daftar demo

| Id | Demo | Yang diperlihatkan |
|---|---|---|
| `sprites` | Uji Beban Sprite | ribuan sprite berputar dan berwarna; rasterizer paralel |
| `lighting` | Pencahayaan & Bayangan 2D | lampu point dan spot, efek kedip, occluder dari tilemap, bayangan lembut, bloom, vignette |
| `particles` | Sistem Partikel | preset, kernel SIMD, ledakan kembang api, cahaya aditif |
| `world` | Dunia Tilemap Tak Terbatas | streaming chunk, baking, tile animasi, editing langsung |
| `animation` | Etalase Animasi | state machine + blend tree, galeri easing tween, skeleton cut-out |
| `ecs` | Kawanan Boid ECS | ribuan entitas, sistem paralel, grid spasial |
| `platformer` | Platformer | `CharacterBody2D`, level dengan autotile, item koleksi, peti, efek suara |
| `physics` | Taman Bermain Fisika | tumpukan, joint, ledakan; ganti backend managed ↔ Rust (Rapier) secara langsung |
| `audio` | Lab Audio | efek suara prosedural, musik sequencer, bus dan efek, spektrum, audio spasial |
| `netcode` | Rollback Netcode | dua peer simulasi di jaringan yang lossy, rollback, checksum |
| `ai-agents` | Agen AI | penjaga dengan behavior tree, pengejaran A*, kawanan flow field |
| `procgen` | Generasi Prosedural | dungeon BSP, gua, drunkard walk, wave function collapse |
| `npc-dialogue` | Dialog NPC AI | penduduk desa berbasis LLM dengan persona dan emosi, plus jawaban cadangan offline |
| `gpu` | Backend GPU (wgpu) | 50 ribu sprite HDR, pencahayaan dan bloom di GPU, material WGSL; G mengganti CPU/GPU |
| `shadergraph` | Material Shader Graph | material dissolve, hologram, air, lava, dan toon yang dibuat sebagai node graph |
| `gi` | Global Illumination | radiance cascades: pemancar neon, pantulan warna, bayangan lembut |
| `importers` | Importer Konten | level Tiled, karakter Aseprite, rig Spine dan DragonBones, musik OGG yang di-stream |
| `vscript` | Visual Scripting | turret dan pintu yang sepenuhnya digerakkan graph visual, dengan alur eksekusi langsung |
| `modding` | Modding | overlay manajer mod, mod data dan skrip, mod nakal yang dinonaktifkan dengan aman |
| `online` | Layanan Online | lobby, quick-match, NAT punch-through vs relay, penghitung paket terenkripsi |
| `touch` | Kontrol Sentuh & Gestur | joystick virtual, tombol, dan gestur (mouse berperan sebagai jari) |
| `rl` | Agen Reinforcement Learning | agen yang belajar langsung di arena, kurva reward, heatmap playtest |
| `aicontent` | Pipeline Aset AI | sprite hasil generasi melewati penghapusan latar, pixelasi, palet, dan pemotongan |

Semua demo juga bisa berjalan headless. Screenshot di dokumentasi ini dirender dengan opsi `--capture`:

```bash
dotnet run --project samples/Blitz.Net.Gallery.Avalonia -- --capture docs/images
```

## Menambahkan demo sendiri

1. Buat `samples/Blitz.Net.Samples/Demos/DemoSaya.cs` berisi class turunan `DemoGame`. Ukurannya 640×360, dengan HUD lewat `HudLines` dan `DrawHud()`.
2. Daftarkan dengan `DemoCatalog.Register(new DemoInfo(id, category, title, titleId, description, descriptionId, controls, controlsId, "DemoSaya.cs", features, () => new DemoSaya()))`.
3. Kalau demonya mengeluarkan suara, implementasikan `IAudioDemo`. Kedua galeri akan menyambungkan `AudioMixer`-nya ke speaker.
4. Isi `RunsInBrowser: false` kalau demo butuh kode native atau socket sungguhan. Galeri web lalu menampilkan cara menjalankannya di desktop.

Kedua galeri otomatis menampilkan demo baru itu. Panel kode juga langsung menampilkan file tersebut, karena semua file di `Demos/` di-embed sebagai resource.

## Desain

Tampilan galeri berpusat pada "cartridge": viewport langsung dengan tab **LIVE** berwarna amber dan strip frame-time berpenggaris piksel.
- **Warna:** permukaan indigo gelap (`#16132E`, `#221E44`) dengan dua aksen, yaitu amber `#FFC400` untuk output engine yang sedang berjalan dan cyan `#5EE6D0` untuk kode dan data.
- **Tipografi:** Chakra Petch untuk judul, Inter untuk teks, JetBrains Mono untuk kode.
- **Aksesibilitas:** versi web responsif sampai ukuran ponsel, menampilkan focus ring yang terlihat, dan menghormati pengaturan reduced motion.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

# Blitz.Net 1.0 telah hadir

![Blitz.Net 1.0](../images/blog-header-id.jpg)

*Game engine 2D modern untuk .NET, ditenagai Rust.*

Hari ini kami merilis **Blitz.Net 1.0**, game engine 2D open source untuk .NET 10. Gratis, berlisensi MIT, dan sudah tersedia di NuGet.

## Kenapa perlu game engine 2D lagi?

Developer .NET yang membuat game 2D biasanya harus memilih salah satu dari dua dunia:
- **Engine berbasis editor.** Ada scene, prefab, dan tool lengkap, tapi C# hanya jadi tamu.
- **Framework yang mengutamakan kode.** Kendali ada sepenuhnya di tangan Anda, tapi editor, format scene, pencahayaan, fisika, dan tooling harus dibuat sendiri.

Blitz.Net adalah upaya kami untuk mendapatkan keduanya. Game Anda cukup berupa class C# biasa, dan game loop sepenuhnya milik Anda. Di sekelilingnya kami bangun struktur yang biasa ada di engine lengkap: scene tree dengan prefab, ECS paralel untuk kerumunan objek, tilemap, animasi, fisika, audio, jaringan, dan sekarang editor.

Dua prinsip desain membentuk semuanya:

1. **Native AOT sejak awal.** Tidak ada refleksi tanpa batas; scene diserialisasi lewat factory yang didaftarkan. Game bisa dipublikasikan sebagai executable native yang ringkas.
2. **Rust hanya di tempat yang memang layak.** Fisika (Rapier), pathfinding, partikel, rendering GPU, dan pemrosesan aset punya implementasi Rust, dan **semuanya punya fallback managed**. Game yang sama berjalan di desktop, browser, dan ponsel, dan otomatis memakai kecepatan native bila tersedia.

## Apa saja yang baru di 1.0

### Editor

![Editor](../images/feature-01-editor-id.jpg)

Editornya dibangun di atas Avalonia dan di atas engine itu sendiri. Isinya:
- panel yang bisa di-dock, scene tree, dan inspector;
- gizmo dengan snapping, undo dan redo, serta prefab;
- play mode yang menjalankan salinan scene, sehingga menekan Stop selalu mengembalikan hasil edit persis seperti semula;
- profiler yang menampilkan waktu per node dan per sistem, serta frame debugger yang menelusuri setiap perintah gambar;
- tool konten: brush terrain untuk tilemap, timeline keyframe, graph state machine, dan bone posing dengan IK.

Semuanya berupa plugin di atas SDK publik, jadi Anda bisa menambahkan panel dan tool sendiri.

### CPU atau GPU, kode game tetap sama

![GPU dan GI](../images/feature-02-gpu-id.jpg)

Secara default Blitz.Net menggambar dengan rasterizer software multithread yang deterministik. Hasilnya identik sampai ke piksel di semua platform, sangat cocok untuk test. Cukup ubah satu properti, dan frame yang sama dirender lewat backend **wgpu**. Di GPU terintegrasi Intel UHD 620, 50.000 sprite membutuhkan 60,7 ms di CPU dan 9,6 ms di GPU.

Jalur GPU juga membawa:
- rendering HDR;
- pencahayaan dan efek pasca-proses di GPU;
- **material WGSL** kustom;
- **shader graph** yang mengubah node graph menjadi WGSL;
- **global illumination radiance cascades**, yang menghasilkan pantulan cahaya berwarna dan bayangan lembut.

### Visual scripting yang bisa dikompilasi

![Visual scripting](../images/feature-03-vscript-id.jpg)

Desainer merangkai graph, programmer tetap mendapat C#. Graph berjalan di interpreter dengan breakpoint, eksekusi langkah demi langkah, dan inspeksi nilai pin. Source generator mengubah graph yang sama menjadi class C# untuk build Native AOT. Test kami memastikan kedua jalur menghasilkan jejak eksekusi yang identik.

### Mod yang aman

Game bisa menerima tiga jenis mod:
- **Mod data** meng-override file atau mem-patch JSON.
- **Mod skrip** berjalan sebagai graph visual script di dalam sandbox, dengan izin per mod dan batas jumlah instruksi.
- **Plugin assembly** bisa dimuat dan dilepas untuk ekstensi yang tepercaya.

Paket mod bisa diberi tanda tangan digital. Manajer mod-nya menemukan mod dari folder lokal, Steam Workshop, dan mod.io.

### Dari desktop ke ponsel

![Mobile](../images/feature-05-mobile-id.jpg)

Host Android menjalankan game yang sama dengan multi-touch, joystick virtual, tombol, dan gestur. Template `blitz-mobile` menyiapkan head Android, iOS, dan desktop yang mengelilingi satu project game bersama.

### Dan masih banyak lagi

- Importer **Tiled, Aseprite, Spine, dan DragonBones**.
- Streaming **OGG dan MP3**.
- **Pipeline aset** dengan kompresi tekstur BC.
- **Rollback netcode**, ditambah sesi terenkripsi, NAT punch-through, lobby, dan matchmaking.
- **AI**: dialog NPC dan pembuatan level berbasis LLM, pipeline sprite dan tileset dengan AI, serta agen reinforcement learning berbasis RLNet.

## Coba dalam lima menit

```bash
dotnet new install Blitz.Net.Templates
dotnet new blitz-desktop -n GameSaya
cd GameSaya && dotnet run
```

Ingin melihat semuanya dulu? Clone repository-nya lalu jalankan Galeri Game & Animasi. Ada 23 demo langsung, masing-masing ditampilkan berdampingan dengan kode yang menjalankannya.

```bash
dotnet run --project samples/Blitz.Net.Gallery.Avalonia
```

## Status apa adanya

Kami lebih suka terbuka soal batasannya:
- **iOS:** host-nya dibangun di CI macOS, tapi belum diprofil di perangkat fisik.
- **Steam dan mod.io:** integrasinya mengikuti API resmi dan diuji dengan fake.
- **Backend GPU:** sudah dijalankan di Windows (DX12); build Linux dan macOS dibuat oleh CI.
- **Konsol:** port ke konsol membutuhkan akses partner berlisensi, sehingga belum termasuk di 1.0.

## Terima kasih

Blitz.Net adalah open source berlisensi MIT. Issue, ide, dan pull request sangat kami tunggu di
https://github.com/DotNetVibeCoderz/Vibe_Graphics/tree/main/Blitz.Net.

*Dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.*

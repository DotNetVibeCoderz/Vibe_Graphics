# Memulai

Panduan ini membawa Anda dari folder kosong sampai game yang berjalan dalam beberapa menit, lalu menunjukkan empat cara mengembangkannya: menggambar langsung, scene tree, ECS, dan modul opsional.

## 1. Kebutuhan

| Alat | Versi | Diperlukan untuk |
|---|---|---|
| .NET SDK | 10.0 atau lebih baru | semuanya |
| C++ build tools (Windows) atau clang (Linux/macOS) | versi terbaru apa pun | hanya untuk publish Native AOT |
| Workload `wasm-tools` | sesuai versi SDK | hanya untuk WebAssembly AOT (game web tetap jalan tanpanya) |
| Rust (`cargo`) | 1.80+ | hanya untuk membangun ulang modul native |

Jalankan `blitz doctor` kapan saja untuk memeriksa mesin Anda.

## 2. Pasang template dan CLI

```bash
dotnet new install Blitz.Net.Templates
dotnet tool install -g Blitz.Net.Cli
```

## 3. Buat dan jalankan game

```bash
blitz new desktop SpaceRocks      # same as: dotnet new blitz-desktop -n SpaceRocks
cd SpaceRocks
blitz run                         # same as: dotnet run
```

Sebuah jendela terbuka berisi game starter kecil: kendalikan komet dengan tombol panah atau WASD, lalu kumpulkan bintang. **F11** untuk beralih ke layar penuh.

![Template blitz-desktop](../images/template-desktop.png)

Jenis proyek lainnya:

| Perintah | Yang Anda dapatkan |
|---|---|
| `blitz new desktop <Name>` | Jendela Avalonia, Windows/Linux/macOS, siap Native AOT |
| `blitz new web <Name>` | Halaman Blazor WebAssembly; game berjalan di browser |
| `blitz new ecs <Name>` | 20.000 entity yang digerakkan oleh sistem ECS paralel |
| `blitz new server <Name>` | Dedicated server UDP headless dengan tick loop tetap |

## 4. Anatomi sebuah game

Setiap game adalah subclass dari `Game`. Sebuah host (jendela desktop, canvas browser, atau test headless) memegang jam dan memanggil `Tick`. Game menjalankan simulasi fixed-step, lalu update variable-step, kemudian me-render ke `Framebuffer` yang ditampilkan oleh host.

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

| Override | Dipanggil | Gunakan untuk |
|---|---|---|
| `Initialize()` | sekali, sebelum frame pertama | memuat aset, membangun world |
| `FixedUpdate(in GameTime)` | pada `GameSettings.FixedUpdateHz` (default 60), bisa beberapa kali per frame | fisika, netcode, apa pun yang harus deterministik |
| `Update(in GameTime)` | sekali per frame | input, gameplay, kamera |
| `Draw(in GameTime)` | sekali per frame | rendering |

`GameTime` membawa `Delta` (detik, sudah diskalakan oleh `TimeScale`), `Total`, `Frame`, dan `Alpha` (faktor interpolasi di antara fixed step).

## 5. Mengembangkan game

- **Gambar langsung** dengan `Batch` seperti di atas. Ini cara tercepat untuk membuat prototipe, dan itulah yang dihasilkan perintah `ai` di CLI.
- **Gunakan scene tree.** Setel `Scene = new SceneTree()` lalu tambahkan node (`Sprite2D`, `AnimatedSprite2D`, `TileMapNode`, `ParticleSystem2D`, `Label`, atau subclass `Node2D` buatan Anda sendiri). Tree akan meng-update, culling, mengurutkan z, dan menggambarnya untuk Anda. Lihat [Scene tree dan ECS](scene-and-ecs.md).
- **Gunakan ECS** untuk ribuan objek serupa (peluru, boid, kerumunan). Setiap `SceneTree` punya sebuah `World` dan dua scheduler. Lihat [Scene tree dan ECS](scene-and-ecs.md).
- **Tambahkan modul** saat dibutuhkan: [fisika](physics.md), [audio](audio.md), [jaringan](networking.md), [AI](ai.md), [procedural generation](procedural.md), dan [modul native Rust](native-rust.md).

## 6. Publish

```bash
blitz build --aot -r win-x64      # single native executable (also linux-x64, osx-arm64, ...)
blitz build --web                 # static site in dist/web, host it anywhere
```

## 7. Selanjutnya

- [Arsitektur](architecture.md): bagaimana semua bagian saling terhubung.
- [Rendering](rendering.md): sprite, kamera, atlas, pencahayaan, dan efek post.
- [Galeri](gallery.md): demo langsung beserta kode sumbernya.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

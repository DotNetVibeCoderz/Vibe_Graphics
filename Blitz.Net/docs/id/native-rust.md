# Lapisan Rust native (Blitz.Net.Native + native/blitz_native)

Blitz.Net mengutamakan .NET. Rust dipakai hanya untuk jalur yang paling panas, dan setiap modul Rust punya padanan managed di balik interface yang sama:

| Modul Rust | Wrapper .NET | Interface | Fallback managed |
|---|---|---|---|
| World fisika rapier2d | `RapierPhysicsWorld` | `IPhysicsWorld` | `ManagedPhysicsWorld` |
| A* grid | `NativeGridPathfinder` | `IGridPathfinder` | A* managed (`Blitz.Net.AI`) |
| Kernel partikel (+ rayon) | `NativeParticleKernel` | `IParticleKernel` | `ManagedParticleKernel` |

Ketiganya ada di satu `cdylib` bernama `blitz_native`. Nama filenya `blitz_native.dll`, `libblitz_native.so`, atau `libblitz_native.dylib`, tergantung platform.

## Mulai cepat

```csharp
using Blitz.Net.Native;

if (BlitzNative.IsAvailable)                       // library ditemukan dan versi mayor API-nya cocok
    Console.WriteLine($"blitz_native {BlitzNative.VersionString}");
else
    Console.WriteLine(BlitzNative.UnavailableReason);

IPhysicsWorld world = RapierPhysicsWorld.CreateOrManaged();                         // native kalau ada, kalau tidak managed
IParticleKernel kernel = NativeParticleKernel.CreateOrManaged();
IGridPathfinder finder = NativeGridPathfinder.CreateOrFallback(aStarManagedKamu);

PhysicsWorldNode.DefaultWorldFactory = () => RapierPhysicsWorld.CreateOrManaged(); // semua scene memakai Rapier
```

## Desain FFI

- **Hanya C ABI.** Semua fungsi yang diekspor memakai `extern "C"` dengan `#[no_mangle]`. Data melintasi batas sebagai struct `#[repr(C)]` (`BnBodyDesc`, `BnShape`, `BnHit`, `BnContact`, `BnEvent`, `BnFilter`). Ada tes yang memastikan ukurannya sama dengan pasangannya di C#.
- **Panic tidak pernah menyeberang FFI.** Isi setiap fungsi dibungkus `catch_unwind` (`ffi_guard`). Pointer dicek null dan panjang buffer divalidasi. Kesalahan dikembalikan sebagai kode negatif, handle `0`, atau pointer null, tidak pernah sebagai unwinding.
- **Versi.** `blitz_native_version()` mengembalikan `major << 16 | minor`, dan sisi managed menolak versi mayor yang berbeda. `blitz_native_features()` mengembalikan bit set kemampuan.
- **Binding hasil source generator.** `[LibraryImport]` membuat kode marshalling saat kompilasi, jadi tidak ada stub IL saat runtime dan binding-nya aman untuk Native AOT maupun trimming. Pointer world dipegang oleh `SafeHandle`, yang tetap menghapus world Rust walaupun `Dispose` tidak pernah dipanggil.
- **Pencarian library.** Sebuah module initializer memasang resolver `NativeLibrary`. Urutan pencariannya: pencarian default (folder aplikasi dan `runtimes/` dari deps.json), lalu `runtimes/<rid>/native/` di folder aplikasi dan di folder assembly, lalu folder assembly itu sendiri. Di iOS dipakai `"__Internal"` untuk static linking.
- **Berbagi memory pool.**
  - *Fisika:* setelah setiap step, satu panggilan (`blitz_physics_read_transforms`) menulis x, y, rotasi, vx, vy, dan ω untuk setiap slot body ke buffer unmanaged (aligned 64 byte) milik `RapierPhysicsWorld`. Semua getter membaca dari buffer itu, jadi sinkronisasi N node cukup satu panggilan FFI, bukan N. Handle berbentuk `generation << 32 | slot`, sehingga index slot sekaligus menjadi index buffer.
  - *Partikel:* array SoA milik `ParticleBuffers` di-pin lalu diubah langsung oleh Rust. Tidak ada penyalinan, dan cukup satu panggilan per update.
  - *Pathfinding:* `NavGrid.Costs` di-pin dan dibaca langsung, dan jalurnya ditulis ke buffer yang dipakai ulang. Kalau buffer kurang besar, panggilan mengembalikan `-(dibutuhkan)`, lalu wrapper memperbesar buffer dan mencoba lagi. Rust menyimpan scratch A* di thread-local, jadi query yang sudah panas tidak mengalokasi apa pun.
- **Semantik yang disamakan.** Friction collider memakai rata-rata geometris dan restitusi memakai nilai maksimum, sama seperti solver managed. Pegas pada distance joint diatur lewat frekuensi dan rasio redaman, yang di kedua backend tidak bergantung pada massa. Shape cast mengabaikan tumpang tindih awal kalau arah geraknya menjauh. 26 tes perilaku yang sama dijalankan terhadap kedua backend fisika.

## Fungsi yang diekspor (ringkas)

| Area | Fungsi |
|---|---|
| Library | `blitz_native_version`, `blitz_native_features` |
| World | `blitz_physics_world_create/destroy/set_gravity/set_iterations/step`, `blitz_physics_drain_events`, `blitz_physics_read_transforms`, `blitz_physics_slot_count`, `blitz_physics_body_count`, `blitz_physics_read_contact_points` |
| Body | `blitz_physics_body_create/destroy/set_transform/set_velocity/apply/apply_torque/set_param/set_filter` |
| Joint | `blitz_physics_joint_create_distance`, `blitz_physics_joint_create_revolute`, `blitz_physics_joint_destroy` |
| Query | `blitz_physics_raycast`, `_raycast_all`, `_shapecast`, `_overlap_shape`, `_overlap_aabb`, `_collide_shape` |
| Pathfinding | `blitz_astar_find_path(costs, w, h, sx, sy, gx, gy, connectivity, out_xy, capacity, out_cost)` |
| Partikel | `blitz_particles_update(px, py, vx, vy, life, rot, angvel, count, forces, dt, parallel)` |

## Build

Kebutuhan: Rust 1.80 atau lebih baru (diuji dengan 1.97) dan cargo. Crate ini memakai `rapier2d 0.36` dengan `enhanced-determinism` dan `rayon 1`. Profil release memakai `lto = "fat"`, `codegen-units = 1`, `opt-level = 3`, dan `strip`.

- **Otomatis.** Build `Blitz.Net.Native.csproj`, atau proyek apa pun yang mereferensikannya, menjalankan `cargo build --release` di `native/blitz_native` kalau cargo ada di PATH. Library hasilnya disalin ke folder output dan dimasukkan ke nupkg di `runtimes/<rid-host>/native/`. Tambahkan `-p:SkipNativeBuild=true` untuk melewati cargo, misalnya di CI yang tidak punya Rust. Kalau cargo tidak ada, build hanya menampilkan pesan, dan `BlitzNative.IsAvailable` bernilai false saat runtime.
- **Manual.** Jalankan `native/build.ps1` (PowerShell) atau `native/build.sh`. Tanpa argumen, keduanya melakukan build release untuk host.

### Cross-compile ke RID lain

`./build.ps1 -Targets <triple>[,...]` atau `./build.sh <triple> ...` menambahkan target rustup, mem-build-nya, lalu menyalin hasilnya ke `native/runtimes/<rid>/native/`. Semua isi folder itu ikut dimasukkan ke nupkg di samping binary host.

| RID | Target Rust | Catatan |
|---|---|---|
| win-x64 / win-arm64 | `x86_64-pc-windows-msvc` / `aarch64-pc-windows-msvc` | Butuh MSVC build tools (dengan library ARM64 untuk win-arm64) |
| linux-x64 / linux-arm64 | `x86_64-unknown-linux-gnu` / `aarch64-unknown-linux-gnu` | Build di Linux, atau pakai `cargo zigbuild`/`cross` dari OS lain |
| osx-x64 / osx-arm64 | `x86_64-apple-darwin` / `aarch64-apple-darwin` | Harus di macOS (butuh Apple SDK); `lipo` bisa menggabungkannya jadi dylib universal |
| android-arm64 | `aarch64-linux-android` | Pakai `cargo ndk -t arm64-v8a build --release` (Android NDK) |
| ios-arm64 | `aarch64-apple-ios` | Menghasilkan library statis `libblitz_native.a` (crate juga membuat `staticlib`); tautkan ke aplikasi, dan P/Invoke akan terhubung lewat `__Internal` |

WebAssembly tidak punya library native. Di sana pakai backend managed; helper `CreateOrManaged` sudah memilihnya secara otomatis.

## Benchmark (hasil ukur)

Windows x64, 8 core, .NET 10 Release, Rust 1.97 release dengan LTO:

| Beban kerja | Managed | Native |
|---|---|---|
| Fisika: 500 body campuran di dalam lubang | 1,05 ms/step | 0,05 ms/step |
| Fisika: 2000 body campuran di dalam lubang | 6,9 ms/step | 3,5 ms/step |
| Fisika: piramida 30 baris (465 kotak) | 1,7 ms/step | 0,09 ms/step |
| A* 512×512 (20% terblokir, biaya 1–3), per query | 12,9 ms (A* sederhana dengan `PriorityQueue`) | 11,6 ms |
| Partikel 10 ribu, dengan attractor | 0,056 ms (SIMD) | 0,017 ms (1 thread) |
| Partikel 100 ribu, dengan attractor | 0,46 ms | 0,21 ms (1 thread) / 0,088 ms (rayon) |
| Partikel 1 juta, dengan attractor | 7,0 ms | 5,7 ms (1 thread) / 4,2 ms (rayon) |
| Partikel 1 juta, tanpa attractor | 3,5 ms | 3,5 ms (1 thread) / 3,8 ms (rayon) |

Cara membaca angka-angka ini:
- Fisika mendapat keuntungan paling besar, sebagian karena Rapier menidurkan body yang sudah diam dan solver-nya lebih kuat.
- Loop inti A* dibatasi oleh akses memori, jadi Rust hanya menyamai A* managed yang ditulis dengan baik.
- Integrasi partikel yang sederhana (gravitasi dan drag) sudah dibatasi akses memori di .NET SIMD. Jalur attractor, yang memakai akar kuadrat dan pembagian, menjadi 2–5× lebih cepat.
- Rayon baru membantu di atas sekitar 32 ribu partikel, itulah sebabnya `NativeParallelism.Auto` memakai ambang tersebut.

## Keterbatasan

- Binary prebuilt di repositori ini baru win-x64, yang di-build dari source oleh target MSBuild. RID lain perlu langkah cross-compile di atas.
- Kernel partikel cocok dengan versi managed dalam batas pembulatan float, tapi tidak dijamin identik bit demi bit. Fisika Rapier dan managed memberi hasil yang setara, tapi angkanya tidak identik.
- `RapierPhysicsWorld` tidak thread-safe; pakai satu world per thread. A* native dan kernel partikel thread-safe.
- `GetContactPoints` di Rapier melaporkan titik manifold dari narrow phase, dan hanya ditujukan untuk debug draw.

---
Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

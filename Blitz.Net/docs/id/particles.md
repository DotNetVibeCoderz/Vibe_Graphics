# Partikel

`Blitz.Net.Particles` mensimulasikan sprite berumur pendek dalam jumlah besar (api, asap, percikan, hujan, sihir) memakai buffer structure-of-arrays dan kernel SIMD. Kernel-nya bisa diganti dengan implementasi Rust hanya dengan satu baris.

![Sistem partikel](../images/demo-particles.png)

## Mulai cepat

```csharp
var fire = Scene.Root.AddChild(new ParticleSystem2D(ParticleEmitterSettings.Fire(), capacity: 2048) { Position = new(120, 310) });
var sparks = Scene.Root.AddChild(new ParticleSystem2D(ParticleEmitterSettings.Sparks(), 20_000));
sparks.Burst(260, at: clickPosition);          // one-shot explosion
```

Preset: `Fire()`, `Smoke()`, `Sparks()` (hanya burst), `Rain(width)`, `Magic()`. Masing-masing mengembalikan `ParticleEmitterSettings` baru yang bisa Anda ubah.

## Pengaturan emitter

| Properti | Arti |
|---|---|
| `Rate` | partikel per detik selama `Emitting` (0 = hanya burst) |
| `Shape`, `ShapeSize` | `Point`, `Circle`, `Ring`, `Rectangle`, `Line` |
| `Direction`, `Spread` | sudut emisi dan setengah lebarnya, dalam radian |
| `Speed`, `Lifetime`, `StartSize`, `EndSize`, `AngularVelocity` | rentang `Vector2(min, max)` |
| `StartColor`, `StartColorAlt`, `EndColor` | setiap partikel memilih warna awal di antara keduanya, lalu memudar ke `EndColor` |
| `Forces` | `GravityX/Y`, `Drag`, `AttractorX/Y/Strength` |
| `Blend` | `Additive` (default, untuk glow) atau `Alpha` |
| `WorldSpace` | true: partikel tetap di tempat ia dipancarkan saat node bergerak (jejak); false: partikel ikut bergerak bersama node |

Setel `ParticleSystem2D.Texture` untuk memakai sprite Anda sendiri; defaultnya adalah lingkaran lembut.

## Cara kerja

`ParticleBuffers` menyimpan setiap atribut dalam array float tersendiri (`PositionX`, `PositionY`, `VelocityX`, `VelocityY`, `Life`, …). Kernel update menelusuri array ini dengan `System.Numerics.Vector<float>`, memproses 8 atau 16 partikel per instruksi pada hardware AVX. Partikel yang mati dihapus dengan menukarnya dengan partikel hidup terakhir, sehingga array tetap padat dan iterasi tidak pernah bercabang melewati lubang.

Kernel berupa sebuah interface:

```csharp
public interface IParticleKernel
{
    string Name { get; }
    void Update(ParticleBuffers buffers, in ParticleForces forces, float dt);
}
```

```csharp
using Blitz.Net.Native;
system.Kernel = NativeParticleKernel.CreateOrManaged();   // Rust (multithreaded) when available, else the managed SIMD kernel
```

| Beban kerja | SIMD managed | Rust |
|---|---|---|
| 100 ribu partikel dengan attractor | 0,46 ms | 0,088 ms (multithread) |
| 1 juta partikel dengan attractor | 7,0 ms | 4,2 ms (multithread) |
| 1 juta partikel, hanya gravitasi + drag | 3,5 ms | 3,5 ms (terbatas memori) |

Setel `AutoSimulate = false` lalu panggil `Simulate(dt)` sendiri untuk menggerakkan partikel dari fixed step atau replay.

## Catatan performa

- **Biaya draw:** menggambar biasanya lebih mahal daripada mensimulasikan. Jaga partikel tetap kecil dan gunakan additive blending, yang tidak butuh pengurutan.
- **Kapasitas:** `capacity` dialokasikan di awal, dan emisi yang melebihinya dibuang alih-alih mengalokasikan ulang.
- **Browser:** kernel managed memakai SIMD di browser jika aplikasi dibangun dengan `WasmEnableSIMD` (aktif di template).

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

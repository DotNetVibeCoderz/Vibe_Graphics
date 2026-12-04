# Fisika (Blitz.Net.Physics)

Fisika 2D di Blitz.Net berjalan di belakang satu interface yang netral terhadap backend, yaitu `IPhysicsWorld`. Ada dua implementasi:

| Backend | Paket | Jalan di | Catatan |
|---|---|---|---|
| `ManagedPhysicsWorld` | `Blitz.Net.Physics` | di mana saja, termasuk WebAssembly | C# murni, gaya Box2D, deterministik, tanpa alokasi per step |
| `RapierPhysicsWorld` | `Blitz.Net.Native` | desktop dan mobile yang punya library Rust | rapier2d lewat C ABI, lebih cepat kalau body-nya banyak (lihat [native-rust.md](native-rust.md)) |

Di atasnya tersedia node scene ala Godot: `PhysicsWorldNode`, `RigidBody2D`, `StaticBody2D`, `Area2D`, dan `CharacterBody2D` dengan `MoveAndSlide`.

Konvensinya: satuan dunia adalah **piksel**, **sumbu Y mengarah ke bawah** (gravitasi default `(0, 980)`), dan sudut memakai radian. Setiap body punya tepat satu shape.

## Mulai cepat: world langsung

```csharp
using System.Numerics;
using Blitz.Net.Physics;

IPhysicsWorld world = new ManagedPhysicsWorld();           // atau new RapierPhysicsWorld()
world.CreateBody(BodyDef.Static(PhysicsShape.Box(400, 10), new Vector2(0, 300)));
var bola = world.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(12), Vector2.Zero));

for (int i = 0; i < 60; i++) world.Step(1f / 60f);

if (world.RayCast(new Vector2(-100, 0), new Vector2(300, 0), out RayHit hit))
    Console.WriteLine($"kena {hit.Body} di {hit.Point}");

foreach (var e in world.ContactBeginEvents) { /* e.A, e.B, e.IsSensor */ }
```

## Mulai cepat: node scene dan pemain platformer

```csharp
PhysicsNodes.Register();                         // sekali saja, supaya scene JSON bisa berisi node fisika

var physics = new PhysicsWorldNode("Physics") { DebugDraw = true };
var tree = new SceneTree(physics);
physics.AddStaticRects(kotakSolidTilemap);       // persegi solid hasil penggabungan dari tilemap
physics.AddChild(new Player { Position = new(64, 0) });

public sealed class Player : CharacterBody2D
{
    public Player() : base("Player") { Shape = PhysicsShape.Box(8, 12); }

    protected override void OnFixedUpdate(in GameTime time)
    {
        base.OnFixedUpdate(time);
        var v = Velocity;
        v.Y += 980f * time.Delta;                         // gravitasi
        v.X = InputX() * 160f;                            // lari
        if (TombolLompat() && IsOnFloor()) v.Y = -420f;   // lompat
        Velocity = v;
        MoveAndSlide(time.Delta);                         // sweep, slide, lalu perbarui status lantai/dinding/langit-langit
    }
}
```

Untuk `RigidBody2D`, posisi node-nya diatur oleh simulasi:

```csharp
var peti = physics.AddChild(new RigidBody2D("Peti") { Position = new(100, 0), Shape = PhysicsShape.Box(10, 10) });
peti.ApplyImpulse(new Vector2(0, -peti.Mass * 300));
var koin = physics.AddChild(new Area2D("Koin") { Position = new(200, 80), Shape = PhysicsShape.Circle(8) });
koin.BodyEntered += (node, handle) => { if (node is Player) koin.QueueFree(); };
```

### Mengganti backend

```csharp
// Untuk satu world node:
var physics = new PhysicsWorldNode(new RapierPhysicsWorld());
// Secara global, untuk semua PhysicsWorldNode yang dibuat tanpa world eksplisit:
PhysicsWorldNode.DefaultWorldFactory = () => RapierPhysicsWorld.CreateOrManaged(); // otomatis pakai managed kalau library native tidak ada
```

## Konsep utama

- **Handle.** `BodyHandle` dan `JointHandle` adalah value type kecil (index + generation). Tidak ada objek yang dialokasikan per body, dan handle milik body yang sudah dihapus bisa dikenali lewat `IsAlive`.
- **Shape.** `PhysicsShape.Circle(r)`, `Box(halfW, halfH)` (ikut berputar bersama body), dan `Polygon(titik)` (diambil convex hull-nya, maksimal 8 titik). Shape berupa struct biasa yang menyimpan verteksnya secara inline.
- **Filter.** `CategoryBits` adalah layer tempat body berada, `MaskBits` adalah layer yang ditabraknya. Kedua arah harus cocok. Query memakai `QueryFilter`, yang berisi mask, satu body yang dikecualikan, dan pilihan untuk menyertakan sensor.
- **Sensor.** Body `IsSensor` melaporkan event masuk dan keluar tanpa respons tabrakan. Sensor juga mendeteksi body kinematic, dan dari situlah `Area2D` bisa "melihat" `CharacterBody2D`.
- **Event.** Setelah setiap `Step`, `ContactBeginEvents` dan `ContactEndEvents` berupa span atas buffer internal, jadi membacanya tidak menimbulkan alokasi. Kalau body yang sedang bersentuhan dihapus, event selesainya muncul pada step berikutnya.
- **Sinkronisasi node.** Pada setiap fixed tick, `PhysicsWorldNode` mengirim transform body yang dikendalikan node (static, area, kinematic) kalau kode game memindahkannya. Setelah itu world di-step, transform rigid body disalin balik ke node-nya, lalu `BodyEntered` dan `BodyExited` dipicu. Koordinat fisika sama dengan koordinat global scene.
- **Tilemap.** `AddStaticRects(IEnumerable<Rect>)` membuat satu kotak static per persegi tanpa membuat node. Body static tidak membebani broad phase di setiap step, jadi ribuan pun aman. Gabungkan tile menjadi persegi supaya tidak ada sambungan.

### CharacterBody2D

`MoveAndSlide(velocity, dt)` hanya memakai query `IPhysicsWorld`, sehingga perilakunya sama di kedua backend:

1. **Recover.** `CollideShape` mendorong body keluar dari tumpang tindih, misalnya setelah platform bergerak menabraknya.
2. **Sweep dan slide.** Langkah ini diulang hingga `MaxSlides` kali: `ShapeCast` sepanjang sisa gerakan, maju sampai titik tabrakan sambil mundur sejauh `SafeMargin` (default 0.08) searah normal, menggolongkan permukaan sebagai lantai, dinding, atau langit-langit berdasarkan `UpDirection` dan `FloorMaxAngle`, lalu memproyeksikan sisa gerakan dan kecepatan ke permukaan itu.
3. **Floor snap.** Kalau sebelumnya berdiri di lantai dan tidak sedang naik, karakter menempel ke lantai sampai `FloorSnapLength` di bawahnya. Ini berguna saat menuruni anak tangga.

Karena setiap gerakan berupa sweep, karakter tidak akan menembus apa pun di kecepatan berapa pun. Di pengujian, karakter jatuh dengan kecepatan 20000 unit/detik ke platform setebal 2 unit dan tetap mendarat. Safe margin membuat karakter diam sempurna saat berdiri dan tidak tersangkut di sambungan antar-tile. Fungsi yang tersedia: `IsOnFloor()`, `IsOnWall()`, `IsOnCeiling()`, `GetFloorNormal()`, `GetWallNormal()`, `GetSlideCollision(i)`, dan `MoveAndCollide(motion, out hit)`.

### Isi solver managed

Solver managed mengikuti desain Box2D v2:
- broad phase berupa dynamic AABB tree, dan hanya proxy yang bergerak yang di-query ulang;
- SAT dengan clipping reference face untuk kontak poligon-poligon, ditambah lingkaran-poligon dan lingkaran-lingkaran;
- manifold dua titik dengan feature id untuk warm starting;
- sequential impulse dengan impuls terakumulasi dan block solver dua titik;
- koreksi posisi Gauss-Seidel non-linear;
- speculative contact supaya body cepat tidak menembus geometri tipis;
- restitusi gaya Box2D v3;
- joint distance (kaku, atau pegas yang diatur lewat frekuensi dan rasio redaman) dan joint revolute (pin).

Solver ini deterministik: tanpa thread, tanpa iterasi yang bergantung urutan hash, dan pembuatan pasangan kontak yang terurut. Pengaturannya ada di `PhysicsSettings`. Nilai default cocok untuk dunia sekitar 100 unit per meter; untuk skala lain pakai `PhysicsSettings.ForUnitsPerMeter(x)`.

## Ringkasan API

| Tipe | Fungsi |
|---|---|
| `IPhysicsWorld` | Body (buat/hapus, transform, kecepatan, gaya, impuls, material, filter, user data), joint, `Step`, event, query (`RayCast`, `RayCastAll`, `ShapeCast`, `OverlapCircle`, `OverlapAabb`, `OverlapShape`, `CollideShape`), `GetContactPoints` |
| `BodyDef` | Tipe, shape, posisi, rotasi, kecepatan, density, friction, restitution, gravity scale, damping, fixed rotation, sensor, bullet, category/mask, user data |
| `PhysicsShape` | `Circle`, `Box`, `Polygon`; `ComputeBounds`, `Area` |
| `QueryFilter`, `RayHit`, `ShapeHit`, `ShapeContact`, `ContactEvent`, `ContactPoint` | Data query dan event |
| `ManagedPhysicsWorld`, `PhysicsSettings` | Backend managed beserta pengaturannya |
| `PhysicsWorldExtensions` | `AddStaticRects`, `DestroyBodies`, `RayCast(origin, arah, jarak)` |
| `PhysicsWorldNode` | Memiliki dan menjalankan world; `Gravity`, `SubSteps`, `TimeScale`, `DebugDraw`, `AddStaticRects`, `GetObject(handle)`, `DefaultWorldFactory` |
| `CollisionObject2D` | Node dasar: `Shape`, `CollisionLayer`, `CollisionMask`, `Friction`, `Restitution`, `Density`, `Body`, `BodyEntered`, `BodyExited` |
| `RigidBody2D` | `LinearVelocity`, `AngularVelocity`, `GravityScale`, `LinearDamping`, `FixedRotation`, `IsBullet`, `Mass`, `ApplyImpulse`, `ApplyForce`, `ApplyTorque`, `Teleport` |
| `StaticBody2D` | Collider diam; memindahkan node-nya berarti memindahkan body |
| `Area2D` | Sensor: `OverlappingBodies`, `GetOverlappingNodes()`, `HasOverlappingBodies` |
| `CharacterBody2D` | `Velocity`, `MoveAndSlide`, `MoveAndCollide`, `IsOnFloor`/`IsOnWall`/`IsOnCeiling`, `UpDirection`, `FloorMaxAngle`, `FloorSnapLength`, `SafeMargin`, `MaxSlides` |
| `PhysicsNodes.Register()` | Mendaftarkan node ke `NodeRegistry` untuk scene JSON |
| `PhysicsDebugDraw.Draw(batch, world, options?)` | Menggambar shape sesuai tipe body, titik kontak beserta normalnya, dan joint |

## Catatan performa

- Setelah "panas", world managed sama sekali tidak mengalokasi memori per step maupun per query, dan ada tes yang memastikannya. Hasil query ditulis ke span milik pemanggil.
- Hasil ukur di mesin Windows x64 8 core (Release, step 60 Hz):

| Skenario | Managed | Rapier |
|---|---|---|
| 500 body campuran di dalam lubang | 1,05 ms/step | 0,05 ms/step |
| 2000 body campuran di dalam lubang | 6,9 ms/step | 3,5 ms/step |
| Piramida 30 baris (465 kotak) | 1,7 ms/step | 0,09 ms/step |

  Rapier menidurkan body yang sudah diam. Solver managed tidak punya fitur sleeping, jadi semua kontak diselesaikan di setiap step.
- Solver managed memakai 8 iterasi kecepatan dan 3 iterasi posisi, sedangkan Rapier 4 iterasi. Naikkan `SubSteps` untuk benda yang sangat cepat atau sangat kaku.

## Keterbatasan

- Setiap body hanya punya satu shape: belum ada body compound, dan belum ada shape kapsul atau segmen (pakai poligon dulu).
- Solver managed belum punya sleeping dan CCD time-of-impact. Speculative contact menangani benda cepat yang menabrak geometri static, tapi benda yang sangat kecil dan sangat cepat masih bisa saling tembus.
- Joint baru distance (kaku atau pegas) dan revolute. Limit dan motor belum ada. Debug draw untuk joint hanya tersedia di backend managed.
- `CharacterBody2D` belum punya "stop on slope" dan belum mewarisi kecepatan platform yang bergerak. Body kinematic mendorong rigid body hanya lewat koreksi posisi.
- Rigid body bisa tersangkut di sisi dalam antara kotak yang bersebelahan, seperti di Box2D v2, jadi gabungkan persegi tile. Karakter tidak terpengaruh.
- Kedua backend memberi hasil yang setara, tapi angkanya tidak identik. Masing-masing tetap deterministik.

---
Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

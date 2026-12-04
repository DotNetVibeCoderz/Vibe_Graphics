# Scene tree dan ECS

Blitz.Net memberi Anda dua cara mengatur dunia game, dan keduanya boleh dipakai bersamaan:

- **Scene tree:** node dengan nama, child, lifecycle, dan perilaku. Cocok untuk hal yang punya identitas: pemain, pintu, kotak dialog.
- **ECS (entity-component-system):** komponen struct polos yang diproses secara massal oleh sistem. Cocok untuk ribuan hal yang serupa: peluru, boid, kerumunan, partikel yang punya logika.

![Kawanan boid ECS](../images/demo-ecs.png)

## Scene tree

```csharp
protected override void Initialize()
{
    Scene = new SceneTree();                                   // Game updates and draws it for you

    var level = Scene.Root.AddChild(new Node2D("Level"));
    var hero = level.AddChild(new Sprite2D(heroRegion, "Hero") { Position = new(100, 200), ZIndex = 5 });
    hero.AddToGroup("players");

    var ui = Scene.Root.AddChild(new CanvasLayer { Layer = 10 }); // screen space, drawn after the world
    ui.AddChild(new Label("SCORE 0") { Position = new(8, 8), Color = Color.Blitz });
}
```

### Menulis node sendiri

```csharp
public sealed class Spinner : Node2D
{
    public float Speed { get; set; } = 2f;

    protected override void OnReady() { /* children exist, Tree is set */ }
    protected override void OnUpdate(in GameTime time) => Rotation += Speed * time.Delta;

    public override void Draw(SpriteBatch batch)                 // local space: the batch already has GlobalTransform
        => batch.FillRect(new Rect(-8, -8, 16, 16), Color.Cyan);

    public override Rect? GetBounds() => new Rect(GlobalPosition.X - 12, GlobalPosition.Y - 12, 24, 24); // enables culling
}
```

| Lifecycle | Kapan |
|---|---|
| `OnEnterTree()` | node (atau salah satu ancestor-nya) bergabung ke tree yang sedang berjalan |
| `OnReady()` | sekali, setelah node dan semua child-nya masuk ke tree |
| `OnUpdate(in GameTime)` | setiap frame, jika `ProcessEnabled` aktif dan tree tidak di-pause (atau `ProcessWhenPaused` aktif) |
| `OnFixedUpdate(in GameTime)` | setiap fixed step |
| `OnExitTree()` | node akan keluar dari tree (`RemoveChild`, `QueueFree`, `ChangeScene`) |

### API node yang berguna

| API | Fungsi |
|---|---|
| `AddChild`, `RemoveChild`, `MoveChild`, `QueueFree()` | struktur; `QueueFree` aman dipanggil saat iterasi |
| `GetNode<T>("Level/Hero")`, `FindChild<T>()`, `FindChildren<T>()` | pencarian berdasarkan path atau tipe |
| `AddToGroup`, `Tree.GetNodesInGroup`, `Tree.CallGroup` | tag dan broadcast |
| `Position`, `Rotation`, `Scale`, `GlobalPosition`, `GlobalTransform` | transform; nilai global di-cache dan dihitung ulang hanya saat dirty |
| `ZIndex`, `ZAsRelative`, `Visible`, `Modulate` | urutan gambar dan tint, diwariskan ke bawah tree |
| `ToGlobal`, `ToLocal`, `LookAt` | helper koordinat |
| `Tree.ChangeScene(newRoot)` | berpindah level |

Node bawaan:
- **Core:** `Sprite2D`, `AnimatedSprite2D`, `ColorRect`, `Label`, `CameraFollow2D`, `LightNode2D`, `Timer`, `TileMapNode`, `ParticleSystem2D`, `Skeleton2D`, `AnimationPlayer`, `TweenRunner`, `SceneInstance`, `CanvasLayer`.
- **Modul fisika:** `PhysicsWorldNode`, `CharacterBody2D`, `RigidBody2D`, `StaticBody2D`, `Area2D`.

### Menyimpan scene, prefab, dan nested scene

Scene diserialisasi ke JSON yang mudah dibaca. Agar aman untuk Native AOT, tidak ada reflection: setiap tipe node didaftarkan sekali dengan factory, dan node menyimpan field-nya sendiri.

```csharp
NodeRegistry.Register(() => new Spinner());                   // once at startup

public override void Save(NodeWriter w) { base.Save(w); w.Write("speed", Speed); }
public override void Load(NodeReader r) { base.Load(r); Speed = r.ReadFloat("speed", 2f); }

string json = PackedScene.Serialize(level);                   // save a subtree
var prefab = new PackedScene(json);                           // a prefab
var copy = prefab.Instantiate<Node2D>(Assets);                // as many instances as you like
```

`SceneInstance` merujuk file scene lain lewat path (`ScenePath`) dan meng-instansiasinya saat dimuat, sehingga Anda mendapat nested scene yang selalu sinkron dengan sumbernya.

## ECS

```csharp
public struct Position { public Vector2 Value; }
public struct Velocity { public Vector2 Value; }

var world = Scene.World;                                      // or new World()
Entity e = world.CreateEntity(new Position { Value = p }, new Velocity { Value = v });
world.Add(e, new Health { Value = 3 });
ref var hp = ref world.Get<Health>(e);
world.Destroy(e);

world.ForEach((Entity e, ref Position p, ref Velocity v) => p.Value += v.Value * dt);
world.ParallelForEach((Entity e, ref Position p, ref Velocity v) => p.Value += v.Value * dt);
```

Penyimpanannya berupa **sparse set per tipe komponen**, yang dicari lewat type id generik statis (`ComponentTypeId<T>`): indeks array, bukan lookup dictionary. Query mengiterasi pool terkecil dan memeriksa pool lainnya. Komponen adalah struct yang diakses lewat `ref` tanpa boxing.

### Sistem dan scheduler

```csharp
public sealed class MoveSystem : SystemBase
{
    public MoveSystem() { Reads<Velocity>(); Writes<Position>(); }

    public override void Update(World world, in GameTime time)
    {
        float dt = time.Delta;
        world.ParallelForEach((Entity _, ref Position p, ref Velocity v) => p.Value += v.Value * dt);
    }
}

Scene.Systems.Add(new MoveSystem());          // every frame
Scene.FixedSystems.Add(new PhysicsSystem());  // every fixed step
```

`SystemScheduler` membangun **stage** berdasarkan deklarasi read dan write:
- Sistem yang tidak saling konflik berjalan di stage yang sama, secara paralel.
- Sistem yang menulis sesuatu yang dibaca sistem lain harus menunggu stage berikutnya.

`scheduler.Stages` menampilkan hasilnya, dan `system.LastMilliseconds` memprofil setiap sistem.

### Perubahan struktural saat iterasi

Menambah atau menghapus entity atau komponen saat sedang iterasi tidak diperbolehkan. Rekam perubahan itu di buffer `Commands` milik world yang thread-safe (bisa dipakai juga dari `ParallelForEach`), lalu jalankan setelahnya:

```csharp
world.ForEach((Entity e, ref Health h) => { if (h.Value <= 0) world.Commands.Destroy(e); });
world.Commands.Playback();
```

### Resource

Singleton yang bukan milik per-entity (tilemap, skor, generator acak) disimpan lewat `world.SetResource(x)` / `world.GetResource<T>()`.

## Memilih di antara keduanya

| Anda punya… | Gunakan |
|---|---|
| Beberapa objek unik yang kaya perilaku | node |
| Ratusan hingga ratusan ribu objek serupa | entity + sistem |
| UI | node di bawah `CanvasLayer` |
| Sesuatu yang disimpan dalam file level | node (JSON scene) |

Keduanya bisa dicampur dengan bebas. Sebuah `Node2D` bisa memiliki entity dan menggambarnya di `Draw`, dan sistem bisa membaca state tree yang Anda taruh di resource.

## Catatan performa

- **Boid:** demo kawanan ECS menggerakkan 4.000 boid dengan pencarian tetangga uniform-grid dalam sekitar 5 ms per frame, sebagian besar di sistem flocking.
- **Query ref:** `ForEach` dan `ParallelForEach` menerima delegate `ref`, sehingga tidak ada yang disalin. Jaga agar lambda bebas dari alokasi capture di hot path: cache delegate di field, atau capture hanya variabel lokal seperti pada sampel.
- **Culling:** node yang meng-override `GetBounds()` di-culling terhadap `Camera.VisibleBounds`. `SceneTree.NodesDrawnLastFrame` menunjukkan seberapa efektif culling-nya.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

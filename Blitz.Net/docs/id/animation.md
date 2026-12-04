# Animasi

`Blitz.Net.Animation` mencakup empat jenis gerakan yang dibutuhkan game 2D:

| Alat | Untuk |
|---|---|
| `SpriteAnimation` / `SpriteAnimator` / `AnimatedSprite2D` | sprite frame-by-frame |
| `AnimationStateMachine` + `BlendTree1D` | memilih animasi sprite yang diputar berdasarkan parameter game |
| `Tween` / `TweenRunner` | gerakan prosedural cepat: UI, pickup, juice |
| `AnimationClip` / `AnimationPlayer` / `Skeleton2D` | timeline keyframe hasil authoring dan karakter cut-out (bone) |

![Showcase animasi](../images/demo-animation.png)

## Animasi sprite

```csharp
var hero = Scene.Root.AddChild(new AnimatedSprite2D("Hero") { Position = new(120, 234), Scale = new(2) });
hero.Animator
    .Add(new SpriteAnimation("idle", idleFrames, fps: 3))
    .Add(new SpriteAnimation("run", runFrames, fps: 14).WithEvent(2, "step").WithEvent(6, "step"))
    .Add(new SpriteAnimation("jump", jumpFrames, fps: 1, LoopMode.Once));
hero.Animator.Play("idle");
```

- `LoopMode` bernilai `Loop`, `Once`, atau `PingPong`. Durasi per frame bisa diatur dengan `WithFrameDuration`.
- Frame event (`WithEvent`) dipicu saat frame tersebut tercapai, berguna untuk suara langkah kaki dan frame pukulan.

## State machine dan blend tree

Alih-alih memanggil `Play` dari kode gameplay, definisikan state sekali saja lalu kirim parameter setiap frame:

```csharp
var fsm = new AnimationStateMachine()
    .AddState("idle", "idle")
    .AddState(new AnimationState { Name = "move", BlendTree = new BlendTree1D("speed").Add(1, "walk").Add(140, "run") })
    .AddState("jump", "jump")
    .AddState("fall", "fall");
fsm.AddTransition("idle", "move").When("speed", CompareOp.Greater, 1);
fsm.AddTransition("move", "idle").When("speed", CompareOp.Less, 1);
fsm.AddTransition(null, "jump").When("vy", CompareOp.Less, -1).When("grounded", CompareOp.IsFalse); // from any state
fsm.AddTransition("jump", "fall").When("vy", CompareOp.Greater, 0);
fsm.AddTransition("fall", "idle").When("grounded", CompareOp.IsTrue);
hero.StateMachine = fsm;

// every frame
fsm.SetFloat("speed", MathF.Abs(velocity.X));
fsm.SetFloat("vy", velocity.Y);
fsm.SetBool("grounded", onFloor);
```

Cara kerja transisi:

- **Kondisi.** Semua kondisi dalam sebuah transisi harus terpenuhi. `CompareOp.Trigger` mengonsumsi satu `SetTrigger` sekali saja.
- **`exitTime`.** Menunggu sampai clip yang sedang berjalan telah diputar sebesar fraksi tersebut.
- **`syncTime`.** Mempertahankan posisi playhead saat berpindah, misalnya walk→run.

`BlendTree1D` memilih clip dengan threshold tertinggi yang tidak melebihi parameter (clip pertama jika parameter di bawah semua threshold). `SpeedParameter` dapat menskalakan kecepatan putar dari sebuah parameter, agar kaki tidak tampak meluncur.

## Tween

```csharp
var tweens = Scene.Root.AddChild(new TweenRunner());            // ticks its tweens with the tree
tweens.Create()
    .MoveTo(coin, coin.Position - new Vector2(0, 24), 0.25f, Ease.OutBack)
    .BeginParallel()
        .ScaleTo(coin, new Vector2(1.6f), 0.2f)
        .FadeTo(coin, 0f, 0.2f)
    .EndParallel()
    .Call(coin.QueueFree);

tweens.Create().To(v => panel.Position = v, from, to, 0.4f, Ease.OutCubic).SetLoops(0, yoyo: true);  // 0 = forever
```

- **Easing.** `Easing` menyediakan set standar (Quad, Cubic, Quart, Expo, Sine, Back, Elastic, Bounce, masing-masing In/Out/InOut).
- **Masa hidup.** `Bind(node)` mengikat tween ke sebuah node, sehingga tween berhenti sendiri saat node itu keluar dari tree (tidak ada callback ke objek yang sudah dibebaskan).
- **Kontrol.** `Speed` dan `Paused` memberi slow motion dan pause.

## Keyframe clip

```csharp
var player = Scene.Root.AddChild(new AnimationPlayer());
var clip = player.Add(new AnimationClip("door_open") { Loop = LoopMode.Once });
clip.Add(Tracks.Position(door)).Key(0, closed).Key(0.6f, open, Ease.OutCubic);
clip.Add(Tracks.Modulate(lamp)).Key(0, Color.Black).Key(0.6f, Color.Yellow);
clip.CallAt(0.6f, () => sfx.Play("clunk"));
player.Finished += name => { /* ... */ };
player.Play("door_open");
```

`KeyframeTrack<T>` bekerja untuk tipe apa pun yang punya fungsi lerp. `Tracks` menyediakan helper untuk float, `Vector2`, `Color`, sudut (busur terpendek), dan properti `Node2D` yang umum.

## Skeleton cut-out

```csharp
var robot = Scene.Root.AddChild(new Skeleton2D("Robot") { Position = new(540, 200) });
var body = robot.AddBone("body", null, new(0, 0));            body.Attachment = bodyTex; body.AttachmentPivot = new(14, 30);
var arm  = robot.AddBone("arm", "body", new(-12, -24), 1.9f); arm.Attachment = limbTex;  arm.AttachmentPivot = new(3, 4);

var wave = player.Add(new AnimationClip("wave") { Loop = LoopMode.PingPong });
wave.Add(BoneTracks.Rotation(arm)).Key(0, 1.9f).Key(0.5f, 2.6f, Ease.InOutSine);
```

Bone membawa posisi, rotasi, skala, dan attachment bertekstur dengan pivot. `DrawOrder` mengatur layering, `FlipH` membalik seluruh rig, dan `DrawBones` menampilkan overlay debug. Ini adalah model runtime yang menjadi target importer Spine dan DragonBones (lihat [roadmap](../../PLAN.md)).

## Catatan performa

- **Biaya.** Animator dan state machine tidak melakukan alokasi per frame. Showcase animasi (hero, delapan tween, satu skeleton, dan satu keyframe clip) berjalan di bawah 1 ms.
- **Pilih tween** untuk gerakan sekali pakai, karena tween menghapus dirinya sendiri setelah selesai. Pilih clip untuk gerakan yang ingin Anda edit, periksa, atau simpan.

---

Blitz.Net — dibuat oleh Gravicode Studios dipimpin oleh Kang Fadhil.

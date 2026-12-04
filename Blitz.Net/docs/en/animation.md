# Animation

`Blitz.Net.Animation` covers the four kinds of motion a 2D game needs:

| Tool | For |
|---|---|
| `SpriteAnimation` / `SpriteAnimator` / `AnimatedSprite2D` | frame-by-frame sprites |
| `AnimationStateMachine` + `BlendTree1D` | choosing which sprite animation plays from game parameters |
| `Tween` / `TweenRunner` | quick procedural motion: UI, pickups, juice |
| `AnimationClip` / `AnimationPlayer` / `Skeleton2D` | authored keyframe timelines and cut-out (bone) characters |

![Animation showcase](../images/demo-animation.png)

## Sprite animation

```csharp
var hero = Scene.Root.AddChild(new AnimatedSprite2D("Hero") { Position = new(120, 234), Scale = new(2) });
hero.Animator
    .Add(new SpriteAnimation("idle", idleFrames, fps: 3))
    .Add(new SpriteAnimation("run", runFrames, fps: 14).WithEvent(2, "step").WithEvent(6, "step"))
    .Add(new SpriteAnimation("jump", jumpFrames, fps: 1, LoopMode.Once));
hero.Animator.Play("idle");
```

- `LoopMode` is `Loop`, `Once` or `PingPong`. Per-frame durations can be set with `WithFrameDuration`.
- Frame events (`WithEvent`) fire when the frame is reached, which is useful for footstep sounds and hit frames.

## State machines and blend trees

Instead of calling `Play` from gameplay code, describe the states once and feed parameters every frame:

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

How transitions work:

- **Conditions.** Every condition of a transition must hold. `CompareOp.Trigger` consumes a `SetTrigger` once.
- **`exitTime`.** Waits until the current clip has played that fraction.
- **`syncTime`.** Keeps the playhead when switching, for example walk→run.

A `BlendTree1D` picks the clip with the highest threshold not above the parameter (the first clip when the parameter is below every threshold). `SpeedParameter` can scale playback speed from a parameter, so feet don't slide.

## Tweens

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

- **Easing.** `Easing` provides the standard set (Quad, Cubic, Quart, Expo, Sine, Back, Elastic, Bounce, each In/Out/InOut).
- **Lifetime.** `Bind(node)` ties a tween to a node, so it stops by itself when that node leaves the tree (no callbacks on freed objects).
- **Control.** `Speed` and `Paused` give slow motion and pause.

## Keyframe clips

```csharp
var player = Scene.Root.AddChild(new AnimationPlayer());
var clip = player.Add(new AnimationClip("door_open") { Loop = LoopMode.Once });
clip.Add(Tracks.Position(door)).Key(0, closed).Key(0.6f, open, Ease.OutCubic);
clip.Add(Tracks.Modulate(lamp)).Key(0, Color.Black).Key(0.6f, Color.Yellow);
clip.CallAt(0.6f, () => sfx.Play("clunk"));
player.Finished += name => { /* ... */ };
player.Play("door_open");
```

`KeyframeTrack<T>` works for any type with a lerp function. `Tracks` has helpers for float, `Vector2`, `Color`, angles (shortest arc) and common `Node2D` properties.

## Cut-out skeletons

```csharp
var robot = Scene.Root.AddChild(new Skeleton2D("Robot") { Position = new(540, 200) });
var body = robot.AddBone("body", null, new(0, 0));            body.Attachment = bodyTex; body.AttachmentPivot = new(14, 30);
var arm  = robot.AddBone("arm", "body", new(-12, -24), 1.9f); arm.Attachment = limbTex;  arm.AttachmentPivot = new(3, 4);

var wave = player.Add(new AnimationClip("wave") { Loop = LoopMode.PingPong });
wave.Add(BoneTracks.Rotation(arm)).Key(0, 1.9f).Key(0.5f, 2.6f, Ease.InOutSine);
```

Bones carry position, rotation, scale and a textured attachment with a pivot. `DrawOrder` controls layering, `FlipH` mirrors the whole rig, and `DrawBones` shows a debug overlay. This is the runtime model that Spine and DragonBones importers target (see the [roadmap](../../PLAN.md)).

## Performance notes

- **Cost.** Animators and state machines do no allocation per frame. The animation showcase (hero, eight tweens, a skeleton and a keyframe clip) runs in under 1 ms.
- **Prefer tweens** for one-off motion, because they remove themselves when finished. Prefer clips for motion you want to edit, inspect or save.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

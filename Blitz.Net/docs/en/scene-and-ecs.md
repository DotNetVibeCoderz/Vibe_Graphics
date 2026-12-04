# Scene tree and ECS

Blitz.Net gives you two ways to organize a game world, and lets you use both at once:

- **Scene tree:** nodes with names, children, lifecycles and behaviour. Best for things with identity: the player, a door, a dialog box.
- **ECS (entity-component-system):** plain struct components processed in bulk by systems. Best for thousands of similar things: bullets, boids, crowds, particles with logic.

![ECS boid swarm](../images/demo-ecs.png)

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

### Writing your own node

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

| Lifecycle | When |
|---|---|
| `OnEnterTree()` | the node (or an ancestor) joined a running tree |
| `OnReady()` | once, after the node and all its children entered the tree |
| `OnUpdate(in GameTime)` | every frame, if `ProcessEnabled` and the tree is not paused (or `ProcessWhenPaused`) |
| `OnFixedUpdate(in GameTime)` | every fixed step |
| `OnExitTree()` | the node is leaving the tree (`RemoveChild`, `QueueFree`, `ChangeScene`) |

### Useful node APIs

| API | Purpose |
|---|---|
| `AddChild`, `RemoveChild`, `MoveChild`, `QueueFree()` | structure; `QueueFree` is safe to call during iteration |
| `GetNode<T>("Level/Hero")`, `FindChild<T>()`, `FindChildren<T>()` | lookup by path or type |
| `AddToGroup`, `Tree.GetNodesInGroup`, `Tree.CallGroup` | tags and broadcast |
| `Position`, `Rotation`, `Scale`, `GlobalPosition`, `GlobalTransform` | transforms; globals are cached and recomputed only when dirty |
| `ZIndex`, `ZAsRelative`, `Visible`, `Modulate` | draw order and tint, inherited down the tree |
| `ToGlobal`, `ToLocal`, `LookAt` | coordinate helpers |
| `Tree.ChangeScene(newRoot)` | swap levels |

Built-in nodes:
- **Core:** `Sprite2D`, `AnimatedSprite2D`, `ColorRect`, `Label`, `CameraFollow2D`, `LightNode2D`, `Timer`, `TileMapNode`, `ParticleSystem2D`, `Skeleton2D`, `AnimationPlayer`, `TweenRunner`, `SceneInstance`, `CanvasLayer`.
- **Physics module:** `PhysicsWorldNode`, `CharacterBody2D`, `RigidBody2D`, `StaticBody2D`, `Area2D`.

### Saving scenes, prefabs and nested scenes

Scenes serialize to readable JSON. To stay Native AOT safe there is no reflection: each node type is registered once with a factory, and nodes save their own fields.

```csharp
NodeRegistry.Register(() => new Spinner());                   // once at startup

public override void Save(NodeWriter w) { base.Save(w); w.Write("speed", Speed); }
public override void Load(NodeReader r) { base.Load(r); Speed = r.ReadFloat("speed", 2f); }

string json = PackedScene.Serialize(level);                   // save a subtree
var prefab = new PackedScene(json);                           // a prefab
var copy = prefab.Instantiate<Node2D>(Assets);                // as many instances as you like
```

`SceneInstance` references another scene file by path (`ScenePath`) and instantiates it when loaded, which gives you nested scenes that stay in sync with their source.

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

Storage is a **sparse set per component type**, found by a static generic type id (`ComponentTypeId<T>`): an array index, not a dictionary lookup. Queries iterate the smallest pool and probe the others. Components are structs, accessed by `ref` with no boxing.

### Systems and the scheduler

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

The `SystemScheduler` builds **stages** from the declared reads and writes:
- Systems that do not conflict run in the same stage, in parallel.
- A system that writes something another one reads waits for the next stage.

`scheduler.Stages` shows the result, and `system.LastMilliseconds` profiles each system.

### Structural changes during iteration

Adding or removing entities or components while iterating is not allowed. Record them in the world's thread-safe `Commands` buffer (usable from `ParallelForEach` too) and play it back afterwards:

```csharp
world.ForEach((Entity e, ref Health h) => { if (h.Value <= 0) world.Commands.Destroy(e); });
world.Commands.Playback();
```

### Resources

Singletons that are not per-entity (the tilemap, the score, the random generator) live in `world.SetResource(x)` / `world.GetResource<T>()`.

## Choosing between them

| You have… | Use |
|---|---|
| A handful of unique, behaviour-rich objects | nodes |
| Hundreds to hundreds of thousands of similar objects | entities + systems |
| UI | nodes under a `CanvasLayer` |
| Something saved in level files | nodes (scene JSON) |

They mix freely. A `Node2D` can own entities and draw them in its `Draw`, and systems can read tree state that you put in a resource.

## Performance notes

- **Boids:** the ECS swarm demo moves 4,000 boids with a uniform-grid neighbour search in about 5 ms per frame, most of it in the flocking system.
- **Ref queries:** `ForEach` and `ParallelForEach` take `ref` delegates, so nothing is copied. Keep lambdas free of captured allocations in hot paths: cache delegates in fields, or capture only locals as the samples do.
- **Culling:** nodes that override `GetBounds()` are culled against `Camera.VisibleBounds`. `SceneTree.NodesDrawnLastFrame` tells you how effective it is.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

# Physics (Blitz.Net.Physics)

Blitz.Net ships 2D rigid body physics behind one backend-neutral interface, `IPhysicsWorld`, with two implementations:

| Backend | Package | Where it runs | Notes |
|---|---|---|---|
| `ManagedPhysicsWorld` | `Blitz.Net.Physics` | everywhere, WebAssembly included | Pure C#, Box2D-style, deterministic, no per-step allocations |
| `RapierPhysicsWorld` | `Blitz.Net.Native` | desktop and mobile with the Rust library | rapier2d through a C ABI, faster with many bodies (see [native-rust.md](native-rust.md)) |

On top of the interface there are Godot-style scene nodes: `PhysicsWorldNode`, `RigidBody2D`, `StaticBody2D`, `Area2D` and `CharacterBody2D` with `MoveAndSlide`.

Conventions: world units are **pixels**, **Y points down** (gravity defaults to `(0, 980)`), and angles are radians. Each body has exactly one shape.

## Quick start: raw world

```csharp
using System.Numerics;
using Blitz.Net.Physics;

IPhysicsWorld world = new ManagedPhysicsWorld();           // or new RapierPhysicsWorld()
world.CreateBody(BodyDef.Static(PhysicsShape.Box(400, 10), new Vector2(0, 300)));
var ball = world.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(12), new Vector2(0, 0)));

for (int i = 0; i < 60; i++) world.Step(1f / 60f);
Vector2 p = world.GetPosition(ball);

if (world.RayCast(new Vector2(-100, 0), new Vector2(300, 0), out RayHit hit))
    Console.WriteLine($"hit {hit.Body} at {hit.Point}, normal {hit.Normal}");

foreach (var e in world.ContactBeginEvents) { /* e.A, e.B, e.IsSensor */ }
```

## Quick start: scene nodes and a platformer player

```csharp
using Blitz.Net.Physics;
using Blitz.Net.Scene;

PhysicsNodes.Register();                         // once, so JSON scenes can contain physics nodes

var physics = new PhysicsWorldNode("Physics") { DebugDraw = true };
var tree = new SceneTree(physics);               // or add it anywhere in your scene
physics.AddStaticRects(tilemapSolidRects);       // merged solid rectangles from the tilemap
physics.AddChild(new Player { Position = new(64, 0) });

public sealed class Player : CharacterBody2D
{
    public Player() : base("Player") { Shape = PhysicsShape.Box(8, 12); }

    protected override void OnFixedUpdate(in GameTime time)
    {
        base.OnFixedUpdate(time);
        var v = Velocity;
        v.Y += 980f * time.Delta;                         // gravity
        v.X = InputX() * 160f;                            // run
        if (JumpPressed() && IsOnFloor()) v.Y = -420f;    // jump
        Velocity = v;
        MoveAndSlide(time.Delta);                         // sweeps, slides, updates the floor/wall/ceiling flags
    }
}
```

`RigidBody2D` drives its node from the simulation:

```csharp
var crate = physics.AddChild(new RigidBody2D("Crate") { Position = new(100, 0), Shape = PhysicsShape.Box(10, 10) });
crate.ApplyImpulse(new Vector2(0, -crate.Mass * 300));
var coin = physics.AddChild(new Area2D("Coin") { Position = new(200, 80), Shape = PhysicsShape.Circle(8) });
coin.BodyEntered += (node, handle) => { if (node is Player) coin.QueueFree(); };
```

### Switching backends

```csharp
// Per world node:
var physics = new PhysicsWorldNode(new RapierPhysicsWorld());
// Globally, for every PhysicsWorldNode created without an explicit world:
PhysicsWorldNode.DefaultWorldFactory = () => RapierPhysicsWorld.CreateOrManaged(); // falls back to managed when the native library is missing
```

## Key concepts

- **Handles.** `BodyHandle` and `JointHandle` are small value types (index + generation). No object is allocated per body, and stale handles to destroyed bodies are detected (`IsAlive`).
- **Shapes.** `PhysicsShape.Circle(r)`, `Box(halfW, halfH)` (rotates with the body), `Polygon(points)` (convex hull, at most 8 vertices). The shape is a plain struct with inline vertex storage.
- **Filtering.** `CategoryBits` (the layers a body is on) and `MaskBits` (the layers it collides with). Both directions must agree. Queries use `QueryFilter`: a mask, an excluded body, and whether to include sensors.
- **Sensors.** `IsSensor` bodies report begin and end events but have no collision response. They also detect kinematic bodies, which is how `Area2D` sees a `CharacterBody2D`.
- **Events.** After each `Step`, `ContactBeginEvents` and `ContactEndEvents` are spans over internal buffers, so reading them allocates nothing. Destroying a touching body reports an end event with the next step.
- **Node sync.** On each fixed tick, `PhysicsWorldNode` pushes the transforms of node-driven bodies (static, area, kinematic) that game code moved, steps the world, copies rigid body transforms back to their nodes, then raises `BodyEntered` and `BodyExited`. Physics coordinates are global scene coordinates.
- **Tilemaps.** `AddStaticRects(IEnumerable<Rect>)` creates one static box per rectangle without creating nodes. Static bodies cost nothing per step in the broad phase, so thousands are fine. Merge tiles into rectangles to avoid seams.

### CharacterBody2D

`MoveAndSlide(velocity, dt)` uses only `IPhysicsWorld` queries, so it behaves the same on both backends:

1. **Recover.** `CollideShape` pushes the body out of any overlap, for example after a platform moved into it.
2. **Sweep and slide.** It repeats up to `MaxSlides` times: a `ShapeCast` along the remaining motion, a move up to the hit while backing off `SafeMargin` (0.08 by default) along the normal, a classification of the surface as floor, wall or ceiling against `UpDirection` and `FloorMaxAngle`, then a projection of the remaining motion and the velocity onto the surface.
3. **Floor snap.** If the body was on the floor and is not moving up, it sticks to floors up to `FloorSnapLength` below. This handles walking down steps.

Because every move is a sweep, the character cannot tunnel at any speed. The tests use a 20000 units/s fall onto a 2-unit platform. The safe margin makes resting on a floor perfectly still and lets the character walk over tile seams without snagging. Use `IsOnFloor()`, `IsOnWall()`, `IsOnCeiling()`, `GetFloorNormal()`, `GetWallNormal()`, `GetSlideCollision(i)` and `MoveAndCollide(motion, out hit)`.

### Managed solver internals

The managed solver is a port of the Box2D v2 design:
- a dynamic AABB tree broad phase, where only moved proxies are re-queried;
- SAT with reference-face clipping for polygon-polygon contacts, plus circle-polygon and circle-circle;
- 2-point manifolds with feature ids, used for warm starting;
- sequential impulses with accumulated impulses and a 2-point block solver;
- non-linear Gauss-Seidel position correction;
- speculative contacts, which stop fast bodies tunnelling through thin geometry;
- Box2D v3 style restitution;
- distance joints (rigid, or a spring set by frequency and damping ratio) and revolute (pin) joints.

The solver is deterministic: no threads, no hash-order iteration, sorted pair creation. Tuning lives in `PhysicsSettings`. The defaults suit a world of about 100 units per meter; use `PhysicsSettings.ForUnitsPerMeter(x)` for other scales.

## API overview

| Type | Purpose |
|---|---|
| `IPhysicsWorld` | Bodies (create/destroy, transform, velocity, forces, impulses, material, filter, user data), joints, `Step`, events, queries (`RayCast`, `RayCastAll`, `ShapeCast`, `OverlapCircle`, `OverlapAabb`, `OverlapShape`, `CollideShape`), `GetContactPoints` |
| `BodyDef` | Type, shape, position, rotation, velocity, density, friction, restitution, gravity scale, damping, fixed rotation, sensor, bullet, category/mask, user data |
| `PhysicsShape` | `Circle`, `Box`, `Polygon`; `ComputeBounds`, `Area` |
| `QueryFilter`, `RayHit`, `ShapeHit`, `ShapeContact`, `ContactEvent`, `ContactPoint` | Query and event data |
| `ManagedPhysicsWorld`, `PhysicsSettings` | Managed backend and its tuning |
| `PhysicsWorldExtensions` | `AddStaticRects`, `DestroyBodies`, `RayCast(origin, dir, distance)` |
| `PhysicsWorldNode` | Owns and steps a world; `Gravity`, `SubSteps`, `TimeScale`, `DebugDraw`, `AddStaticRects`, `GetObject(handle)`, `DefaultWorldFactory` |
| `CollisionObject2D` | Base node: `Shape`, `CollisionLayer`, `CollisionMask`, `Friction`, `Restitution`, `Density`, `Body`, `BodyEntered`, `BodyExited` |
| `RigidBody2D` | `LinearVelocity`, `AngularVelocity`, `GravityScale`, `LinearDamping`, `FixedRotation`, `IsBullet`, `Mass`, `ApplyImpulse`, `ApplyForce`, `ApplyTorque`, `Teleport` |
| `StaticBody2D` | Immovable collider; moving the node teleports the body |
| `Area2D` | Sensor: `OverlappingBodies`, `GetOverlappingNodes()`, `HasOverlappingBodies` |
| `CharacterBody2D` | `Velocity`, `MoveAndSlide`, `MoveAndCollide`, `IsOnFloor`/`IsOnWall`/`IsOnCeiling`, `UpDirection`, `FloorMaxAngle`, `FloorSnapLength`, `SafeMargin`, `MaxSlides` |
| `PhysicsNodes.Register()` | Registers the nodes with `NodeRegistry` for JSON scenes |
| `PhysicsDebugDraw.Draw(batch, world, options?)` | Draws shapes by body type, contacts with normals, and joints |

## Performance notes

- Once warm, the managed world allocates nothing per step or per query; a test enforces this. Queries write into caller spans.
- Measured on an 8-core Windows x64 machine (Release, 60 Hz step):

| Scene | Managed | Rapier |
|---|---|---|
| 500 mixed bodies in a pit | 1.05 ms/step | 0.05 ms/step |
| 2000 mixed bodies in a pit | 6.9 ms/step | 3.5 ms/step |
| Pyramid of 30 rows (465 boxes) | 1.7 ms/step | 0.09 ms/step |

  Rapier puts resting bodies to sleep. The managed solver has no sleeping, so it solves every contact on every step.
- The managed solver uses 8 velocity and 3 position iterations; Rapier uses 4 solver iterations. Raise `SubSteps` for very fast or very stiff setups.

## Limitations

- Each body has a single shape: no compound bodies, and no capsule or segment shapes yet (use polygons).
- The managed solver has no sleeping and no time-of-impact CCD. Speculative contacts cover fast bodies against static geometry; very small, very fast bodies against each other can still tunnel.
- Joints are limited to distance (rigid or spring) and revolute. There are no limits or motors yet. Debug drawing of joints is managed-only.
- `CharacterBody2D` has no "stop on slope" and no moving-platform velocity inheritance. Kinematic bodies push rigid bodies only through position correction.
- Rigid bodies can catch on internal edges between adjacent boxes, as in Box2D v2, so merge tile rectangles. Characters are not affected.
- The two backends give equivalent but not identical numbers. Each is deterministic on its own.

---
Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.

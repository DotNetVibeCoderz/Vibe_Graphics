using System.Numerics;
using Blitz.Net.Physics;
using Blitz.Net.Scene;

namespace Blitz.Net.Physics.Tests;

public sealed class ManagedWorldBehaviourTests : WorldBehaviourTests
{
    protected override IPhysicsWorld CreateWorld() => new ManagedPhysicsWorld();
}

public sealed class ManagedNodeBehaviourTests : NodeBehaviourTests
{
    protected override IPhysicsWorld CreateWorld() => new ManagedPhysicsWorld();
}

/// <summary>Tests specific to the managed solver (exact numbers, allocation behaviour, internals).</summary>
public sealed class ManagedPhysicsWorldTests
{
    private const float Dt = 1f / 60f;

    [Fact]
    public void FreeFall_MatchesSemiImplicitEulerExactly()
    {
        var w = new ManagedPhysicsWorld();
        var b = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(1), Vector2.Zero));
        int n = 120;
        for (int i = 0; i < n; i++) w.Step(Dt);
        // y_n = g·dt²·n(n+1)/2
        double expected = 980.0 * Dt * Dt * n * (n + 1) / 2.0;
        Assert.Equal(expected, w.GetPosition(b).Y, 1);
    }

    [Fact]
    public void Stack_HasTightPenetration()
    {
        var w = new ManagedPhysicsWorld();
        w.CreateBody(BodyDef.Static(PhysicsShape.Box(500, 10), new Vector2(0, 10)));
        BodyHandle top = default;
        for (int i = 0; i < 10; i++) top = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Box(15, 15), new Vector2(0, -15 - i * 30)));
        for (int i = 0; i < 600; i++) w.Step(Dt);
        // ideal top centre is -285; each of the 10 contacts may sink by about the linear slop
        Assert.InRange(w.GetPosition(top).Y, -285f, -285f + 10 * w.Settings.LinearSlop * 2f);
    }

    [Fact]
    public void Step_DoesNotAllocate_WhenWarm()
    {
        var w = new ManagedPhysicsWorld();
        w.CreateBody(BodyDef.Static(PhysicsShape.Box(500, 10), new Vector2(0, 10)));
        for (int i = 0; i < 40; i++)
            w.CreateBody(BodyDef.Dynamic(i % 2 == 0 ? PhysicsShape.Box(6, 6) : PhysicsShape.Circle(6), new Vector2((i % 8) * 14 - 50, -20 - (i / 8) * 14)));
        for (int i = 0; i < 120; i++) w.Step(Dt); // warm up pools
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 120; i++) w.Step(Dt);
        Span<RayHit> hits = stackalloc RayHit[16];
        Span<BodyHandle> bodies = stackalloc BodyHandle[16];
        for (int i = 0; i < 50; i++)
        {
            w.RayCast(new Vector2(-100, -50), new Vector2(200, 60), out _);
            w.RayCastAll(new Vector2(-100, -50), new Vector2(200, 60), hits);
            w.ShapeCast(PhysicsShape.Box(4, 4), new Vector2(0, -200), 0, new Vector2(0, 300), out _);
            w.OverlapCircle(new Vector2(0, -10), 20, bodies);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 1024, $"allocated {allocated} bytes");
    }

    [Fact]
    public void Polygon_ConvexHullAndMass()
    {
        // unordered square points → hull of 4
        var s = PhysicsShape.Polygon([new(10, 10), new(-10, -10), new(10, -10), new(-10, 10), new(0, 0)]);
        Assert.Equal(4, s.VertexCount);
        Assert.Equal(400f, s.Area, 3);
        var w = new ManagedPhysicsWorld();
        var b = w.CreateBody(BodyDef.Dynamic(s, Vector2.Zero));
        Assert.Equal(400f, w.GetMass(b), 3);
        Assert.Throws<ArgumentException>(() => PhysicsShape.Polygon([new(0, 0), new(1, 1), new(2, 2)]));
    }

    [Fact]
    public void JointConnectedBodies_DoNotCollide()
    {
        var w = new ManagedPhysicsWorld { Gravity = Vector2.Zero };
        var a = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Box(10, 10), Vector2.Zero));
        var b = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Box(10, 10), new Vector2(15, 0))); // overlapping
        w.CreateRevoluteJoint(a, b, new Vector2(7, 0));
        for (int i = 0; i < 30; i++) w.Step(Dt);
        Assert.Equal(0, w.ContactBeginEvents.Length);
        Assert.Equal(15f, (w.GetPosition(b) - w.GetPosition(a)).Length(), 1);
    }

    [Fact]
    public void SubSteps_ProduceSameFreeFallAsSmallerSteps()
    {
        var w1 = new ManagedPhysicsWorld { SubSteps = 4 };
        var w2 = new ManagedPhysicsWorld();
        var b1 = w1.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(1), Vector2.Zero));
        var b2 = w2.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(1), Vector2.Zero));
        for (int i = 0; i < 30; i++) { w1.Step(Dt); for (int k = 0; k < 4; k++) w2.Step(Dt / 4); }
        Assert.Equal(w2.GetPosition(b2).Y, w1.GetPosition(b1).Y, 3);
    }

    [Fact]
    public void ManyStaticRects_AreCheap()
    {
        var w = new ManagedPhysicsWorld();
        var rects = new List<Blitz.Net.Mathematics.Rect>();
        for (int y = 0; y < 50; y++) for (int x = 0; x < 100; x++) rects.Add(new(x * 16, 400 + y * 16, 16, 16));
        w.AddStaticRects(rects);
        var ball = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(5), new Vector2(800, 0)));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 120; i++) w.Step(Dt);
        sw.Stop();
        Assert.InRange(w.GetPosition(ball).Y, 394f, 396f);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void PhysicsNodes_RegisterAndRoundTrip()
    {
        PhysicsNodes.Register();
        PhysicsNodes.Register(); // idempotent
        var root = new PhysicsWorldNode("World") { Gravity = new Vector2(0, 500), DebugDraw = true };
        root.AddChild(new RigidBody2D("Ball") { Position = new Vector2(5, 6), Shape = PhysicsShape.Circle(7), Restitution = 0.5f, GravityScale = 2 });
        root.AddChild(new StaticBody2D("Tri") { Shape = PhysicsShape.Polygon([new(0, 0), new(10, 0), new(0, 10)]) });
        root.AddChild(new Area2D("Zone") { Shape = PhysicsShape.Box(4, 5), CollisionMask = 6 });
        root.AddChild(new CharacterBody2D("Hero") { FloorSnapLength = 7 });
        var json = PackedScene.Serialize(root);
        var copy = new PackedScene(json).Instantiate();
        Assert.IsType<PhysicsWorldNode>(copy);
        Assert.Equal(new Vector2(0, 500), ((PhysicsWorldNode)copy).Gravity);
        var ball = (RigidBody2D)copy.GetNode<Node>("Ball");
        Assert.Equal(ShapeType.Circle, ball.Shape.Type);
        Assert.Equal(7f, ball.Shape.Radius);
        Assert.Equal(0.5f, ball.Restitution);
        Assert.Equal(2f, ball.GravityScale);
        Assert.Equal(3, copy.GetNode<StaticBody2D>("Tri").Shape.VertexCount);
        Assert.Equal(6u, copy.GetNode<Area2D>("Zone").CollisionMask);
        Assert.Equal(7f, copy.GetNode<CharacterBody2D>("Hero").FloorSnapLength);
    }

    [Fact]
    public void DebugDraw_RendersWithoutErrors()
    {
        var w = new ManagedPhysicsWorld();
        w.CreateBody(BodyDef.Static(PhysicsShape.Box(100, 10), new Vector2(64, 100)));
        var a = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(8), new Vector2(64, 80)));
        var b = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Box(5, 5), new Vector2(80, 60)));
        w.CreateDistanceJoint(a, b, new Vector2(64, 80), new Vector2(80, 60));
        for (int i = 0; i < 30; i++) w.Step(Dt);
        var target = new Blitz.Net.Graphics.Texture2D(128, 128);
        var batch = new Blitz.Net.Graphics.SpriteBatch();
        batch.Begin(target);
        PhysicsDebugDraw.Draw(batch, w);
        batch.End();
        Assert.Contains(target.Pixels, p => p != 0);
    }
}

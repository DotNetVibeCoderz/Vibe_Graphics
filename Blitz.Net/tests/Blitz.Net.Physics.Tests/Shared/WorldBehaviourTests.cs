using System.Numerics;
using Blitz.Net.Mathematics;
using Blitz.Net.Physics;

namespace Blitz.Net.Physics.Tests;

/// <summary>
/// Backend-neutral behaviour tests. Every <see cref="IPhysicsWorld"/> implementation must pass these; the
/// managed tests and the native (Rapier) tests both derive from this class. Tolerances are chosen so a
/// correct solver of either family passes (the two solvers differ in their exact numbers).
/// </summary>
public abstract class WorldBehaviourTests
{
    protected const float Dt = 1f / 60f;

    protected abstract IPhysicsWorld CreateWorld();

    protected static void Run(IPhysicsWorld w, int steps)
    {
        for (int i = 0; i < steps; i++) w.Step(Dt);
    }

    protected static BodyHandle Ground(IPhysicsWorld w, float topY = 0, float halfWidth = 1000, float halfHeight = 20) =>
        w.CreateBody(BodyDef.Static(PhysicsShape.Box(halfWidth, halfHeight), new Vector2(0, topY + halfHeight)));

    [Fact]
    public void FreeFall_MatchesAnalyticResult()
    {
        using var w = CreateWorld();
        w.Gravity = new Vector2(0, 980);
        var ball = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(5), Vector2.Zero));
        Run(w, 60);
        float t = 60 * Dt;
        float analytic = 0.5f * 980f * t * t;                // continuous: 490
        float vy = w.GetLinearVelocity(ball).Y;
        Assert.Equal(980f * t, vy, 1.0f);                    // v = g t
        // Semi-implicit Euler differs from ½gt² by ½·g·dt·t (≈ 8.2 px here); both backends integrate this way.
        Assert.InRange(w.GetPosition(ball).Y, analytic - 1f, analytic + 0.5f * 980f * Dt * t + 1f);
        Assert.Equal(0f, w.GetPosition(ball).X, 3);
    }

    [Fact]
    public void GravityScale_Zero_Floats()
    {
        using var w = CreateWorld();
        var def = BodyDef.Dynamic(PhysicsShape.Circle(5), new Vector2(10, 10));
        def.GravityScale = 0;
        var b = w.CreateBody(def);
        Run(w, 30);
        Assert.Equal(10f, w.GetPosition(b).Y, 3);
    }

    [Fact]
    public void RestingBox_DoesNotDrift()
    {
        using var w = CreateWorld();
        Ground(w);
        var box = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Box(16, 16), new Vector2(0, -16)));
        Run(w, 60);
        var settled = w.GetPosition(box);
        float minY = float.MaxValue, maxY = float.MinValue, maxDx = 0;
        for (int i = 0; i < 600; i++)
        {
            w.Step(Dt);
            var p = w.GetPosition(box);
            minY = MathF.Min(minY, p.Y); maxY = MathF.Max(maxY, p.Y);
            maxDx = MathF.Max(maxDx, MathF.Abs(p.X - settled.X));
        }
        Assert.True(maxY - minY < 0.1f, $"vertical wobble {maxY - minY}");
        Assert.True(maxDx < 0.05f, $"horizontal drift {maxDx}");
        Assert.InRange(settled.Y, -16.6f, -15.4f); // resting on the floor (small allowed penetration)
        Assert.True(MathF.Abs(w.GetRotation(box)) < 0.01f);
    }

    [Fact]
    public void StackOfTenBoxes_StaysUp()
    {
        using var w = CreateWorld();
        Ground(w);
        var boxes = new BodyHandle[10];
        for (int i = 0; i < 10; i++)
            boxes[i] = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Box(15, 15), new Vector2(0, -15 - i * 30.2f)));
        Run(w, 600);
        for (int i = 0; i < 10; i++)
        {
            var p = w.GetPosition(boxes[i]);
            Assert.True(MathF.Abs(p.X) < 3f, $"box {i} slid to x={p.X}");
            Assert.True(MathF.Abs(p.Y - (-15 - i * 30f)) < 6f, $"box {i} at y={p.Y}");
            Assert.True(MathF.Abs(w.GetRotation(boxes[i])) < 0.05f, $"box {i} rotated {w.GetRotation(boxes[i])}");
        }
    }

    [Fact]
    public void Pyramid_StaysUp()
    {
        using var w = CreateWorld();
        Ground(w);
        var boxes = BuildPyramid(w, 8, 10f);
        var start = boxes.Select(w.GetPosition).ToArray();
        Run(w, 600);
        for (int i = 0; i < boxes.Count; i++)
        {
            var d = w.GetPosition(boxes[i]) - start[i];
            Assert.True(d.Length() < 4f, $"pyramid box {i} moved {d}");
        }
    }

    protected static List<BodyHandle> BuildPyramid(IPhysicsWorld w, int rows, float half)
    {
        var list = new List<BodyHandle>();
        float size = half * 2;
        for (int row = 0; row < rows; row++)
        {
            int count = rows - row;
            float x0 = -(count - 1) * size * 0.5f;
            for (int i = 0; i < count; i++)
                list.Add(w.CreateBody(BodyDef.Dynamic(PhysicsShape.Box(half, half), new Vector2(x0 + i * size, -half - row * size))));
        }
        return list;
    }

    [Fact]
    public void Restitution_Bounces()
    {
        using var w = CreateWorld();
        Ground(w);
        var def = BodyDef.Dynamic(PhysicsShape.Circle(8), new Vector2(0, -200));
        def.Restitution = 0.8f;
        var ball = w.CreateBody(def);
        float impact = 0, rebound = 0;
        for (int i = 0; i < 180; i++)
        {
            float before = w.GetLinearVelocity(ball).Y;
            w.Step(Dt);
            float after = w.GetLinearVelocity(ball).Y;
            if (impact == 0 && before > 0 && after < 0) { impact = before; rebound = -after; break; }
        }
        Assert.True(impact > 0, "ball never bounced");
        Assert.InRange(rebound / impact, 0.65f, 0.95f);
    }

    [Fact]
    public void ZeroRestitution_DoesNotBounce()
    {
        using var w = CreateWorld();
        Ground(w);
        var ball = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(8), new Vector2(0, -100)));
        Run(w, 120);
        Assert.True(MathF.Abs(w.GetLinearVelocity(ball).Y) < 5f);
        Assert.InRange(w.GetPosition(ball).Y, -8.6f, -7.4f);
    }

    [Fact]
    public void RayCast_HitsClosest_WithNormal()
    {
        using var w = CreateWorld();
        var near = w.CreateBody(BodyDef.Static(PhysicsShape.Box(10, 10), new Vector2(100, 0)));
        var far = w.CreateBody(BodyDef.Static(PhysicsShape.Circle(10), new Vector2(200, 0)));
        w.Step(Dt);
        Assert.True(w.RayCast(Vector2.Zero, new Vector2(300, 0), out var hit));
        Assert.Equal(near, hit.Body);
        Assert.Equal(90f / 300f, hit.Fraction, 3);
        Assert.Equal(90f, hit.Point.X, 2);
        Assert.Equal(-1f, hit.Normal.X, 3);
        Assert.Equal(0f, hit.Normal.Y, 3);

        Span<RayHit> all = stackalloc RayHit[8];
        int n = w.RayCastAll(Vector2.Zero, new Vector2(300, 0), all);
        Assert.Equal(2, n);
        Assert.Equal(near, all[0].Body);
        Assert.Equal(far, all[1].Body);
        Assert.Equal(190f / 300f, all[1].Fraction, 3);

        // Too short: misses
        Assert.False(w.RayCast(Vector2.Zero, new Vector2(80, 0), out _));
        // Mask filter
        Assert.False(w.RayCast(Vector2.Zero, new Vector2(300, 0), out _, new QueryFilter(mask: 2)));
        // Exclude the near box: hits the circle
        Assert.True(w.RayCast(Vector2.Zero, new Vector2(300, 0), out hit, new QueryFilter(uint.MaxValue, near)));
        Assert.Equal(far, hit.Body);
    }

    [Fact]
    public void RayCast_RotatedBox()
    {
        using var w = CreateWorld();
        // A diamond: box rotated 45° with half extent 10 → corner at x = 100 - 10√2
        w.CreateBody(BodyDef.Static(PhysicsShape.Box(10, 10), new Vector2(100, 0), MathF.PI / 4));
        w.Step(Dt);
        Assert.True(w.RayCast(Vector2.Zero, new Vector2(200, 0), out var hit));
        Assert.Equal(100f - 10f * MathF.Sqrt(2), hit.Point.X, 1);
    }

    [Fact]
    public void ShapeCast_CircleOntoBox_TimeOfImpactAndNormal()
    {
        using var w = CreateWorld();
        var floor = w.CreateBody(BodyDef.Static(PhysicsShape.Box(50, 10), new Vector2(0, 100))); // top at y=90
        w.Step(Dt);
        // circle radius 5 at y=0 moving down 200: touches when centre reaches 85 → fraction 85/200
        Assert.True(w.ShapeCast(PhysicsShape.Circle(5), Vector2.Zero, 0, new Vector2(0, 200), out var hit));
        Assert.Equal(floor, hit.Body);
        Assert.Equal(85f / 200f, hit.Fraction, 3);
        Assert.Equal(0f, hit.Normal.X, 3);
        Assert.Equal(-1f, hit.Normal.Y, 3);
        // Box cast moving sideways past the floor: no hit
        Assert.False(w.ShapeCast(PhysicsShape.Box(5, 5), Vector2.Zero, 0, new Vector2(200, 0), out _));
        // Box cast down: touches when centre reaches 85
        Assert.True(w.ShapeCast(PhysicsShape.Box(5, 5), new Vector2(20, 0), 0, new Vector2(0, 100), out hit));
        Assert.Equal(0.85f, hit.Fraction, 3);
    }

    [Fact]
    public void ShapeCast_StartingInContact_OnlyBlocksMotionInward()
    {
        using var w = CreateWorld();
        w.CreateBody(BodyDef.Static(PhysicsShape.Box(50, 10), new Vector2(0, 100))); // top at y=90
        w.Step(Dt);
        var shape = PhysicsShape.Box(5, 5);
        var resting = new Vector2(0, 85f); // exactly touching
        Assert.False(w.ShapeCast(shape, resting, 0, new Vector2(30, 0), out _));   // slide along
        Assert.False(w.ShapeCast(shape, resting, 0, new Vector2(0, -30), out _));  // jump off
        Assert.True(w.ShapeCast(shape, resting, 0, new Vector2(0, 30), out var hit)); // push in
        Assert.True(hit.Fraction < 0.01f);
    }

    [Fact]
    public void Overlaps_CircleAabbAndPenetration()
    {
        using var w = CreateWorld();
        var a = w.CreateBody(BodyDef.Static(PhysicsShape.Box(10, 10), new Vector2(0, 0)));
        var b = w.CreateBody(BodyDef.Static(PhysicsShape.Circle(10), new Vector2(100, 0)));
        w.Step(Dt);
        Span<BodyHandle> hits = stackalloc BodyHandle[8];
        Assert.Equal(1, w.OverlapCircle(new Vector2(15, 0), 6, hits));
        Assert.Equal(a, hits[0]);
        Assert.Equal(0, w.OverlapCircle(new Vector2(50, 0), 6, hits));
        int n = w.OverlapAabb(new Rect(-20, -20, 200, 40), hits);
        Assert.Equal(2, n);
        Assert.Contains(b, hits[..n].ToArray());

        Span<ShapeContact> contacts = stackalloc ShapeContact[4];
        n = w.CollideShape(PhysicsShape.Box(5, 5), new Vector2(0, -12), 0, contacts);
        Assert.Equal(1, n);
        Assert.Equal(a, contacts[0].Body);
        Assert.Equal(3f, contacts[0].Depth, 2);     // box bottom at -7 vs top at -10 → overlap 3
        Assert.Equal(-1f, contacts[0].Normal.Y, 3); // push up
    }

    [Fact]
    public void Sensor_ReportsBeginAndEnd_WithoutCollision()
    {
        using var w = CreateWorld();
        var def = BodyDef.Static(PhysicsShape.Box(50, 20), new Vector2(0, 100));
        def.IsSensor = true;
        var sensor = w.CreateBody(def);
        var ball = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(5), new Vector2(0, 0)));
        bool began = false, ended = false;
        for (int i = 0; i < 120 && !ended; i++)
        {
            w.Step(Dt);
            foreach (var e in w.ContactBeginEvents)
                if (e.Involves(sensor) && e.Other(sensor) == ball) { began = true; Assert.True(e.IsSensor); }
            foreach (var e in w.ContactEndEvents)
                if (e.Involves(sensor) && e.Other(sensor) == ball) ended = true;
        }
        Assert.True(began, "no begin event");
        Assert.True(ended, "no end event (ball should fall through the sensor)");
        Assert.True(w.GetPosition(ball).Y > 120);
    }

    [Fact]
    public void ContactEvents_ForSolidBodies()
    {
        using var w = CreateWorld();
        var ground = Ground(w);
        var box = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Box(5, 5), new Vector2(0, -30)));
        int begins = 0;
        for (int i = 0; i < 90; i++)
        {
            w.Step(Dt);
            foreach (var e in w.ContactBeginEvents) if (e.Involves(box) && e.Involves(ground)) begins++;
        }
        Assert.Equal(1, begins);
        w.DestroyBody(box);
        w.Step(Dt);
        Assert.Contains(w.ContactEndEvents.ToArray(), e => e.Involves(ground));
        Assert.False(w.IsAlive(box));
    }

    [Fact]
    public void CollisionMask_LetsBodiesPassThrough()
    {
        using var w = CreateWorld();
        var g = BodyDef.Static(PhysicsShape.Box(100, 10), new Vector2(0, 10));
        g.CategoryBits = 2;
        w.CreateBody(g);
        var d = BodyDef.Dynamic(PhysicsShape.Circle(5), new Vector2(0, -20));
        d.MaskBits = ~2u;
        var ball = w.CreateBody(d);
        Run(w, 60);
        Assert.True(w.GetPosition(ball).Y > 50);
    }

    [Fact]
    public void Impulse_ChangesVelocityByImpulseOverMass()
    {
        using var w = CreateWorld();
        w.Gravity = Vector2.Zero;
        var b = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Box(10, 10), Vector2.Zero));
        float m = w.GetMass(b);
        Assert.Equal(400f, m, 1); // density 1 × 20×20
        w.ApplyImpulse(b, new Vector2(800, 0));
        Assert.Equal(2f, w.GetLinearVelocity(b).X, 3);
        w.Step(Dt);
        Assert.Equal(2f * Dt, w.GetPosition(b).X, 3);
    }

    [Fact]
    public void RevoluteJoint_KeepsPinDistance()
    {
        using var w = CreateWorld();
        var anchor = w.CreateBody(BodyDef.Static(PhysicsShape.Circle(2), Vector2.Zero));
        var bob = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Box(5, 5), new Vector2(60, 0)));
        w.CreateRevoluteJoint(anchor, bob, Vector2.Zero);
        float maxErr = 0;
        for (int i = 0; i < 240; i++)
        {
            w.Step(Dt);
            var p = w.GetPosition(bob);
            // the pin is 60 units from the bob centre, in the bob's local frame
            float r = w.GetRotation(bob);
            var pin = p + MathB.Rotate(new Vector2(-60, 0), r);
            maxErr = MathF.Max(maxErr, pin.Length());
        }
        Assert.True(maxErr < 2f, $"pin drifted {maxErr}");
    }

    [Fact]
    public void DistanceJoint_KeepsLength()
    {
        using var w = CreateWorld();
        var anchor = w.CreateBody(BodyDef.Static(PhysicsShape.Circle(2), Vector2.Zero));
        var bob = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(5), new Vector2(80, 0)));
        w.CreateDistanceJoint(anchor, bob, Vector2.Zero, new Vector2(80, 0));
        float maxErr = 0;
        for (int i = 0; i < 240; i++)
        {
            w.Step(Dt);
            maxErr = MathF.Max(maxErr, MathF.Abs(w.GetPosition(bob).Length() - 80f));
        }
        Assert.True(maxErr < 2f, $"length error {maxErr}");
        Assert.True(w.GetPosition(bob).Y > 20f, "the bob should swing down");
    }

    [Fact]
    public void Polygon_FallsAndRests()
    {
        using var w = CreateWorld();
        Ground(w);
        var tri = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Polygon([new(-15, 10), new(15, 10), new(0, -10)]), new Vector2(0, -50)));
        Run(w, 300);
        var p = w.GetPosition(tri);
        Assert.InRange(p.Y, -11f, -9f); // flat side on the ground
        Assert.True(MathF.Abs(w.GetRotation(tri)) < 0.05f);
    }

    [Fact]
    public void StaticRects_FromTilemap()
    {
        using var w = CreateWorld();
        var rects = new List<Rect>();
        for (int i = 0; i < 50; i++) rects.Add(new Rect(i * 16 - 400, 0, 16, 16));
        var handles = w.AddStaticRects(rects);
        Assert.Equal(50, handles.Count);
        Assert.Equal(50, w.BodyCount);
        var ball = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(6), new Vector2(3, -40)));
        Run(w, 120);
        Assert.InRange(w.GetPosition(ball).Y, -6.6f, -5.4f);
        w.DestroyBodies(handles);
        Assert.Equal(1, w.BodyCount);
    }

    [Fact]
    public void Determinism_IdenticalRunsGiveIdenticalState()
    {
        static float[] Simulate(IPhysicsWorld w)
        {
            Ground(w);
            var bodies = BuildPyramid(w, 6, 8f);
            for (int i = 0; i < 6; i++)
            {
                var d = BodyDef.Dynamic(PhysicsShape.Circle(4 + i), new Vector2(-40 + i * 17, -200 - i * 9));
                d.Restitution = 0.3f;
                bodies.Add(w.CreateBody(d));
            }
            for (int s = 0; s < 300; s++) w.Step(Dt);
            var state = new List<float>();
            foreach (var b in bodies)
            {
                var p = w.GetPosition(b); var v = w.GetLinearVelocity(b);
                state.Add(p.X); state.Add(p.Y); state.Add(w.GetRotation(b)); state.Add(v.X); state.Add(v.Y);
            }
            return [.. state];
        }
        using var w1 = CreateWorld();
        using var w2 = CreateWorld();
        var s1 = Simulate(w1);
        var s2 = Simulate(w2);
        Assert.Equal(s1.Length, s2.Length);
        for (int i = 0; i < s1.Length; i++)
            Assert.Equal(BitConverter.SingleToInt32Bits(s1[i]), BitConverter.SingleToInt32Bits(s2[i]));
    }

    [Fact]
    public void StaleHandles_AreDetected()
    {
        using var w = CreateWorld();
        var a = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(3), Vector2.Zero));
        w.DestroyBody(a);
        Assert.False(w.IsAlive(a));
        var b = w.CreateBody(BodyDef.Dynamic(PhysicsShape.Circle(3), Vector2.Zero));
        Assert.True(w.IsAlive(b));
        Assert.False(w.IsAlive(a));
        w.DestroyBody(a); // ignored
        Assert.Equal(1, w.BodyCount);
        var list = new List<BodyHandle>();
        w.GetBodies(list);
        Assert.Equal([b], list);
    }
}

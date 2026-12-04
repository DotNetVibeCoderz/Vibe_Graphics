using Blitz.Net.Ecs;
using Xunit;

namespace Blitz.Net.Tests;

public class EcsTests
{
    private struct Position { public float X, Y; }
    private struct Velocity { public float X, Y; }
    private struct Health { public int Value; }

    [Fact]
    public void CreateAddGetRemove()
    {
        var w = new World();
        var e = w.CreateEntity(new Position { X = 1 }, new Velocity { X = 2 });
        Assert.True(w.Has<Position>(e));
        w.Get<Position>(e).X += 10;
        Assert.Equal(11, w.Get<Position>(e).X);
        w.Remove<Velocity>(e);
        Assert.False(w.Has<Velocity>(e));
    }

    [Fact]
    public void DestroyedHandlesAreStale()
    {
        var w = new World();
        var a = w.CreateEntity(new Health { Value = 5 });
        w.Destroy(a);
        var b = w.CreateEntity(new Health { Value = 9 });
        Assert.Equal(a.Id, b.Id);           // index recycled
        Assert.False(w.IsAlive(a));         // but the old handle is dead
        Assert.False(w.Has<Health>(a));
        Assert.Equal(9, w.Get<Health>(b).Value);
    }

    [Fact]
    public void QueryVisitsOnlyMatchingEntitiesAndToleratesDestroy()
    {
        var w = new World();
        for (int i = 0; i < 100; i++)
        {
            var e = w.CreateEntity(new Position { X = i });
            if (i % 2 == 0) w.Add(e, new Velocity { X = 1 });
        }
        int count = 0;
        foreach (var e in w.Query<Position, Velocity>()) { count++; w.Destroy(e); }
        Assert.Equal(50, count);
        Assert.Equal(50, w.EntityCount);
        Assert.Equal(0, w.Count<Velocity>());
    }

    [Fact]
    public void ParallelForEachUpdatesEveryEntity()
    {
        var w = new World();
        for (int i = 0; i < 20_000; i++) w.CreateEntity(new Position(), new Velocity { X = 1, Y = 2 });
        w.ParallelForEach((Entity _, ref Position p, ref Velocity v) => { p.X += v.X; p.Y += v.Y; });
        float sum = 0;
        w.ForEach((Entity _, ref Position p) => sum += p.X + p.Y);
        Assert.Equal(60_000, sum);
    }

    private sealed class MoveSystem : SystemBase
    {
        public MoveSystem() { Reads<Velocity>(); Writes<Position>(); }
        public override void Update(World world, in GameTime time) =>
            world.ForEach((Entity _, ref Position p, ref Velocity v) => p.X += v.X);
    }

    private sealed class DamageSystem : SystemBase
    {
        public DamageSystem() { Writes<Health>(); }
        public override void Update(World world, in GameTime time) =>
            world.ForEach((Entity e, ref Health h) => { if (--h.Value <= 0) world.Commands.Destroy(e); });
    }

    private sealed class ReadPositionSystem : SystemBase
    {
        public ReadPositionSystem() { Reads<Position>(); }
        public override void Update(World world, in GameTime time) { }
    }

    [Fact]
    public void SchedulerGroupsNonConflictingSystems()
    {
        var s = new SystemScheduler();
        s.Add(new MoveSystem());
        s.Add(new DamageSystem());      // no conflict with Move -> same stage
        s.Add(new ReadPositionSystem()); // reads what Move writes -> new stage
        Assert.Equal(2, s.Stages.Count);
        Assert.Equal(2, s.Stages[0].Count);

        var w = new World();
        var e = w.CreateEntity(new Position(), new Velocity { X = 3 });
        w.Add(e, new Health { Value = 2 });
        s.Update(w, new GameTime(1 / 60f, 0, 0));
        Assert.Equal(3, w.Get<Position>(e).X);
        s.Update(w, new GameTime(1 / 60f, 0, 1));
        Assert.False(w.IsAlive(e)); // destroyed via the command buffer after the stage
    }
}
